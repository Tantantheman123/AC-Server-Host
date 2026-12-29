// Proximity voice chat: sound in and out, compression, and the network between friends' apps and the host's app.
// The host's app passes voices on. It knows where every car is, sends a voice only to players in range, and tells
// them how far away it was. Loudness is worked out by the listener.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace AcHost
{
    public static class Sound
    {
        public const int Rate = 16000, Frame = 640, Block = 320; // a voice packet is 40 ms, a speaker block 20 ms

        public static double Level(short[] pcm)
        {
            double sum = 0;
            foreach (short s in pcm) sum += (double)s * s;
            return Math.Sqrt(sum / Math.Max(1, pcm.Length)) / 32768;
        }

        // Full volume next to you, silent at the edge of the range.
        public static double Gain(double distance, double range)
        {
            if (distance <= 6) return 1;
            if (distance >= range || range <= 6) return 0;
            double part = (range - distance) / (range - 6);
            return part * part;
        }
    }

    // IMA ADPCM: a quarter of the size of plain sound. Every packet starts fresh, so a lost one only costs 40 ms.
    public static class Adpcm
    {
        static readonly int[] Steps = MakeSteps();
        static readonly int[] Turn = { -1, -1, -1, -1, 2, 4, 6, 8 };

        static int[] MakeSteps()
        {
            var s = new int[89];
            double v = 7;
            for (int i = 0; i < 89; i++) { s[i] = (int)Math.Min(32767, v); v = Math.Max(v + 1, v * 1.1); }
            return s;
        }

        static int Next(int code, ref int value, ref int index)
        {
            int step = Steps[index], diff = step >> 3;
            if ((code & 4) != 0) diff += step;
            if ((code & 2) != 0) diff += step >> 1;
            if ((code & 1) != 0) diff += step >> 2;
            value = Math.Max(-32768, Math.Min(32767, (code & 8) != 0 ? value - diff : value + diff));
            index = Math.Max(0, Math.Min(88, index + Turn[code & 7]));
            return value;
        }

        // Layout: first sample (2 bytes), step index (1 byte), then half a byte per sample.
        public static byte[] Encode(short[] pcm, ref int index)
        {
            var o = new byte[3 + (pcm.Length + 1) / 2];
            int value = pcm[0];
            o[0] = (byte)value; o[1] = (byte)(value >> 8); o[2] = (byte)index;
            for (int i = 0; i < pcm.Length; i++)
            {
                int diff = pcm[i] - value, code = 0, step = Steps[index];
                if (diff < 0) { code = 8; diff = -diff; }
                if (diff >= step) { code |= 4; diff -= step; }
                if (diff >= step >> 1) { code |= 2; diff -= step >> 1; }
                if (diff >= step >> 2) code |= 1;
                Next(code, ref value, ref index);
                o[3 + i / 2] |= (byte)(i % 2 == 0 ? code : code << 4);
            }
            return o;
        }

        public static short[] Decode(byte[] data, int at, int length)
        {
            if (length < 4 || data[at + 2] > 88) return null;
            int value = (short)(data[at] | data[at + 1] << 8), index = data[at + 2];
            var pcm = new short[(length - 3) * 2];
            for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)Next(data[at + 3 + i / 2] >> (i % 2 * 4) & 15, ref value, ref index);
            return pcm;
        }
    }

    // Decides when open mic sends: starts at a loud enough sound, and holds on through short pauses.
    public class Gate
    {
        public double Threshold = 0.02;
        int hold;
        short[] before;

        // Returns the frames to send now. The frame before the start is included, so first letters aren't cut off.
        public List<short[]> Take(short[] frame)
        {
            var send = new List<short[]>();
            bool loud = Sound.Level(frame) >= Threshold;
            if (loud) { if (hold == 0 && before != null) send.Add(before); hold = 12; }
            else if (hold > 0) hold--;
            if (hold > 0) send.Add(frame);
            before = hold > 0 ? null : frame;
            return send;
        }
    }

    // Collects everyone's voice and mixes it into one stream.
    public class Mixer
    {
        class Talker { public readonly Queue<short[]> Frames = new Queue<short[]>(); public int At; public bool Playing; public double Gain, Target; public int Seq; public DateTime Last; }
        readonly Dictionary<int, Talker> talkers = new Dictionary<int, Talker>();
        readonly Queue<short[]> own = new Queue<short[]>();
        int ownAt;
        public double Volume = 1;

        public void Add(int car, int seq, short[] pcm, double gain)
        {
            lock (talkers)
            {
                Talker t;
                if (!talkers.TryGetValue(car, out t)) talkers[car] = t = new Talker();
                bool resumed = (DateTime.UtcNow - t.Last).TotalSeconds > 1;
                if (!resumed && (short)(seq - t.Seq) <= 0) return; // arrived twice or too late
                t.Seq = seq;
                t.Last = DateTime.UtcNow;
                t.Target = gain;
                if (resumed) { t.Frames.Clear(); t.At = 0; t.Playing = false; t.Gain = gain; }
                t.Frames.Enqueue(pcm);
                while (t.Frames.Count > 8) { t.Frames.Dequeue(); t.At = 0; } // never fall more than a third of a second behind
            }
        }

        // Sounds only you hear: the talk click and the microphone test.
        public void Own(short[] pcm) { lock (talkers) own.Enqueue(pcm); }

        public List<int> Talking() { lock (talkers) return talkers.Where(t => (DateTime.UtcNow - t.Value.Last).TotalMilliseconds < 400).Select(t => t.Key).ToList(); }

        public void Fill(short[] block)
        {
            var sum = new double[block.Length];
            lock (talkers)
            {
                foreach (var t in talkers.Values)
                {
                    if (!t.Playing && t.Frames.Count < 2 && !(t.Frames.Count == 1 && (DateTime.UtcNow - t.Last).TotalMilliseconds > 90)) continue; // a little head start evens out the network
                    t.Playing = true;
                    for (int i = 0; i < sum.Length; i++)
                    {
                        if (t.Frames.Count == 0) { t.Playing = false; break; }
                        var f = t.Frames.Peek();
                        t.Gain += (t.Target - t.Gain) * 0.002; // glide, so passing cars don't crackle
                        sum[i] += f[t.At] * t.Gain * Volume;
                        if (++t.At >= f.Length) { t.At = 0; t.Frames.Dequeue(); }
                    }
                }
                for (int i = 0; i < sum.Length && own.Count > 0; i++) { sum[i] += own.Peek()[ownAt]; if (++ownAt >= own.Peek().Length) { ownAt = 0; own.Dequeue(); } }
            }
            for (int i = 0; i < block.Length; i++)
            {
                double v = sum[i] / 32768;
                if (Math.Abs(v) > 0.8) v = Math.Sign(v) * (0.8 + 0.2 * Math.Tanh((Math.Abs(v) - 0.8) / 0.2)); // several loud voices bend instead of cracking
                block[i] = (short)(v * 32767);
            }
        }
    }

    // ---------- Windows sound devices and controllers ----------

    static class Wave
    {
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        public struct Format { public ushort Tag, Channels; public uint Rate, Bytes; public ushort Align, Bits, Extra; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct InCaps { public ushort Maker, Product; public uint Version; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public uint Formats; public ushort Channels, Reserved; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OutCaps { public ushort Maker, Product; public uint Version; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public uint Formats; public ushort Channels, Reserved; public uint Support; }
        [StructLayout(LayoutKind.Sequential)]
        struct Joy { public int Size, Flags, X, Y, Z, R, U, V, Buttons, Number, Pov, R1, R2; }

        [DllImport("winmm.dll")] static extern int waveInGetNumDevs();
        [DllImport("winmm.dll")] static extern int waveOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveInGetDevCapsW(IntPtr id, out InCaps c, int size);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveOutGetDevCapsW(IntPtr id, out OutCaps c, int size);
        [DllImport("winmm.dll")] public static extern int waveInOpen(out IntPtr h, IntPtr id, ref Format f, IntPtr callback, IntPtr instance, int flags);
        [DllImport("winmm.dll")] public static extern int waveInPrepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] public static extern int waveInAddBuffer(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] public static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveInUnprepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] public static extern int waveInClose(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveOutOpen(out IntPtr h, IntPtr id, ref Format f, IntPtr callback, IntPtr instance, int flags);
        [DllImport("winmm.dll")] public static extern int waveOutPrepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] public static extern int waveOutWrite(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] public static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveOutUnprepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] public static extern int waveOutClose(IntPtr h);
        [DllImport("winmm.dll")] static extern int joyGetPosEx(int id, ref Joy j);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

        public const int HeaderSize = 48, FlagsAt = 24, RecordedAt = 12, Done = 1, UseEvent = 0x50000;

        public static Format Voice() { return new Format { Tag = 1, Channels = 1, Rate = Sound.Rate, Bytes = Sound.Rate * 2, Align = 2, Bits = 16 }; }

        public static List<string> Names(bool microphones)
        {
            var l = new List<string>();
            int n = microphones ? waveInGetNumDevs() : waveOutGetNumDevs();
            for (int i = 0; i < n; i++)
            {
                InCaps a; OutCaps b;
                if (microphones) l.Add(waveInGetDevCapsW((IntPtr)i, out a, Marshal.SizeOf(typeof(InCaps))) == 0 ? a.Name : "?");
                else l.Add(waveOutGetDevCapsW((IntPtr)i, out b, Marshal.SizeOf(typeof(OutCaps))) == 0 ? b.Name : "?");
            }
            return l;
        }

        // Devices are remembered by name, because their numbers change when something is plugged in. -1 is Windows' default.
        public static IntPtr Find(bool microphone, string name) { return (IntPtr)(string.IsNullOrEmpty(name) ? -1 : Names(microphone).IndexOf(name)); }

        // "K86" is a key, "J1:5" is button 5 on controller 1.
        public static bool Pressed(string button)
        {
            if (string.IsNullOrEmpty(button)) return false;
            if (button[0] == 'K') { int k; return int.TryParse(button.Substring(1), out k) && (GetAsyncKeyState(k) & 0x8000) != 0; }
            var p = button.Substring(1).Split(':');
            int id, b;
            return p.Length == 2 && int.TryParse(p[0], out id) && int.TryParse(p[1], out b) && (Buttons(id) >> b & 1) != 0;
        }

        static int Buttons(int id) { var j = new Joy { Size = 52, Flags = 0x80 }; return joyGetPosEx(id, ref j) == 0 ? j.Buttons : 0; }

        // The key or button that is down right now, or null. Mouse buttons and Escape can't be used.
        public static string Any()
        {
            for (int k = 8; k < 255; k++) if (k != 27 && k != 0x10 && k != 0x11 && k != 0x12 && k != 0x5B && k != 0x5C && (GetAsyncKeyState(k) & 0x8000) != 0) return "K" + k;
            for (int id = 0; id < 8; id++) { int b = Buttons(id); if (b != 0) for (int i = 0; i < 32; i++) if ((b >> i & 1) != 0) return "J" + id + ":" + i; }
            return null;
        }
    }

    // One open microphone or speaker. Buffers live outside .NET's memory, because Windows keeps writing to them.
    class WaveDevice : IDisposable
    {
        readonly bool input;
        readonly int samples;
        readonly Action<short[]> work;
        readonly IntPtr[] headers;
        readonly IntPtr memory;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly Thread thread;
        IntPtr handle;
        volatile bool closing;
        public volatile bool Failed;

        // input: work gets every recorded piece. output: work fills the next piece to play.
        public WaveDevice(bool isInput, string name, int samplesEach, int count, Action<short[]> action)
        {
            input = isInput; samples = samplesEach; work = action;
            var f = Wave.Voice();
            IntPtr id = Wave.Find(input, name), ev = wake.SafeWaitHandle.DangerousGetHandle();
            int e = input ? Wave.waveInOpen(out handle, id, ref f, ev, IntPtr.Zero, Wave.UseEvent) : Wave.waveOutOpen(out handle, id, ref f, ev, IntPtr.Zero, Wave.UseEvent);
            if (e != 0) throw new IOException((input ? "The microphone" : "The speaker") + " could not be opened." + (input ? " Check Windows' microphone privacy settings." : ""));
            int each = Wave.HeaderSize + samples * 2;
            memory = Marshal.AllocHGlobal(each * count);
            for (int i = 0; i < each * count; i++) Marshal.WriteByte(memory, i, 0);
            headers = Enumerable.Range(0, count).Select(i => memory + i * each).ToArray();
            foreach (var h in headers)
            {
                Marshal.WriteIntPtr(h, h + Wave.HeaderSize);
                Marshal.WriteInt32(h, 8, samples * 2);
                if (input) { Wave.waveInPrepareHeader(handle, h, Wave.HeaderSize); Wave.waveInAddBuffer(handle, h, Wave.HeaderSize); }
                else Wave.waveOutPrepareHeader(handle, h, Wave.HeaderSize);
            }
            thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            if (input) Wave.waveInStart(handle);
            thread.Start();
        }

        void Run()
        {
            if (!input) foreach (var h in headers) Play(h);
            int next = 0;
            while (!closing)
            {
                wake.WaitOne(100);
                while (!closing && (Marshal.ReadInt32(headers[next], Wave.FlagsAt) & Wave.Done) != 0)
                {
                    var h = headers[next];
                    if (input)
                    {
                        if (Marshal.ReadInt32(h, Wave.RecordedAt) == samples * 2)
                        {
                            var pcm = new short[samples];
                            Marshal.Copy(h + Wave.HeaderSize, pcm, 0, samples);
                            work(pcm);
                        }
                        if (Wave.waveInAddBuffer(handle, h, Wave.HeaderSize) != 0) { Failed = true; return; } // unplugged
                    }
                    else if (!Play(h)) { Failed = true; return; }
                    next = (next + 1) % headers.Length;
                }
            }
        }

        bool Play(IntPtr h)
        {
            var pcm = new short[samples];
            work(pcm);
            Marshal.Copy(pcm, 0, h + Wave.HeaderSize, samples);
            return Wave.waveOutWrite(handle, h, Wave.HeaderSize) == 0;
        }

        public void Dispose()
        {
            if (closing) return;
            closing = true;
            wake.Set();
            if (Thread.CurrentThread != thread) thread.Join(1000);
            if (input) Wave.waveInReset(handle); else Wave.waveOutReset(handle);
            foreach (var h in headers) if (input) Wave.waveInUnprepareHeader(handle, h, Wave.HeaderSize); else Wave.waveOutUnprepareHeader(handle, h, Wave.HeaderSize);
            if (input) Wave.waveInClose(handle); else Wave.waveOutClose(handle);
            Marshal.FreeHGlobal(memory);
        }
    }

    // ---------- network ----------

    static class Wire
    {
        public const byte M0 = 0xAC, M1 = 0x56, Hello = 1, Challenge = 2, Auth = 3, Welcome = 4, Voice = 5, Alive = 6, Audio = 7, Roster = 8, Refused = 9, Bye = 10;
        public const byte BadPassword = 1, NotPlaying = 2, OtherPc = 3;

        public static byte[] Pack(byte type, Action<BinaryWriter> body)
        {
            var m = new MemoryStream();
            var w = new BinaryWriter(m, Encoding.UTF8);
            w.Write(M0); w.Write(M1); w.Write(type);
            if (body != null) body(w);
            return m.ToArray();
        }

        public static byte[] Proof(string password, byte[] nonce, ulong steam)
        {
            using (var h = new HMACSHA256(Encoding.UTF8.GetBytes("ACVOICE|" + password))) return h.ComputeHash(nonce.Concat(BitConverter.GetBytes(steam)).ToArray());
        }

        public static bool Same(byte[] a, byte[] b)
        {
            int d = a.Length ^ b.Length;
            for (int i = 0; i < a.Length && i < b.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }
    }

    // Runs in the host's app.
    public class VoiceServer : IDisposable
    {
        class Session { public IPEndPoint End; public ulong Steam; public byte[] Token; public DateTime Seen, Second; public int Packets; }
        readonly UdpClient udp;
        readonly string password;
        readonly Func<List<Player>> players;
        readonly Func<int, float[]> position;
        readonly Func<IPAddress, bool> inGame;
        readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>(); // by address
        readonly Dictionary<string, KeyValuePair<byte[], DateTime>> nonces = new Dictionary<string, KeyValuePair<byte[], DateTime>>();
        readonly RandomNumberGenerator random = RandomNumberGenerator.Create();
        DateTime roster;
        volatile bool closed;
        public volatile int Range;

        public VoiceServer(IPAddress bind, int port, string serverPassword, int range, Func<List<Player>> getPlayers, Func<int, float[]> getPosition, Func<IPAddress, bool> isInGame)
        {
            password = serverPassword; Range = range; players = getPlayers; position = getPosition; inGame = isInGame;
            udp = new UdpClient(new IPEndPoint(bind, port));
            try { udp.Client.IOControl(-1744830452, new byte[] { 0 }, null); } catch (SocketException) { } // a friend leaving must not disturb the socket
            udp.Client.ReceiveTimeout = 500;
            new Thread(Listen) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        }

        public int Connected { get { lock (sessions) return sessions.Count; } }

        void Listen()
        {
            while (!closed)
            {
                try
                {
                    IPEndPoint from = null;
                    byte[] b = udp.Receive(ref from);
                    if (b.Length >= 3 && b.Length <= 400 && b[0] == Wire.M0 && b[1] == Wire.M1) lock (sessions) Handle(b, from);
                }
                catch (SocketException) { }
                catch (ObjectDisposedException) { return; }
                catch (EndOfStreamException) { } // cut-off message
                if ((DateTime.UtcNow - roster).TotalSeconds > 2) { roster = DateTime.UtcNow; lock (sessions) Tidy(); }
            }
        }

        void Send(byte[] b, IPEndPoint to) { try { udp.Send(b, b.Length, to); } catch (SocketException) { } catch (ObjectDisposedException) { } }
        void Refuse(IPEndPoint to, byte why) { Send(Wire.Pack(Wire.Refused, w => w.Write(why)), to); }
        byte[] Random(int n) { var b = new byte[n]; random.GetBytes(b); return b; }

        void Handle(byte[] b, IPEndPoint from)
        {
            string key = from.ToString();
            var r = new BinaryReader(new MemoryStream(b, 3, b.Length - 3));
            if (b[2] == Wire.Hello)
            {
                if (nonces.Count > 200) nonces.Clear();
                var n = Random(16);
                nonces[key] = new KeyValuePair<byte[], DateTime>(n, DateTime.UtcNow);
                Send(Wire.Pack(Wire.Challenge, w => w.Write(n)), from);
            }
            else if (b[2] == Wire.Auth)
            {
                KeyValuePair<byte[], DateTime> n;
                if (b.Length != 43 || !nonces.TryGetValue(key, out n)) return;
                nonces.Remove(key); // every question can be answered once
                if ((DateTime.UtcNow - n.Value).TotalSeconds > 10) return;
                ulong steam = r.ReadUInt64();
                if (!Wire.Same(r.ReadBytes(32), Wire.Proof(password, n.Key, steam))) { Refuse(from, Wire.BadPassword); return; }
                if (!inGame(from.Address)) { Refuse(from, Wire.OtherPc); return; }
                if (CarOf(steam) < 0) { Refuse(from, Wire.NotPlaying); return; }
                var old = sessions.FirstOrDefault(s => s.Value.Steam == steam);
                if (old.Value != null && !old.Value.End.Address.Equals(from.Address)) { Refuse(from, Wire.OtherPc); return; } // someone else already talks as this player
                if (old.Value != null) sessions.Remove(old.Key);
                var fresh = new Session { End = from, Steam = steam, Token = Random(8), Seen = DateTime.UtcNow };
                sessions[key] = fresh;
                Send(Wire.Pack(Wire.Welcome, w => { w.Write(fresh.Token); w.Write((ushort)Range); }), from);
                roster = DateTime.MinValue;
            }
            else
            {
                Session s;
                if (!sessions.TryGetValue(key, out s) || b.Length < 11 || !Wire.Same(r.ReadBytes(8), s.Token)) return;
                s.Seen = DateTime.UtcNow;
                if (b[2] == Wire.Bye) { sessions.Remove(key); return; }
                if (b[2] != Wire.Voice || b.Length < 18) return;
                if ((s.Seen - s.Second).TotalSeconds >= 1) { s.Second = s.Seen; s.Packets = 0; }
                if (++s.Packets > 40) return; // normal speech is 25 a second
                int car = CarOf(s.Steam);
                float[] me = car < 0 ? null : position(car);
                if (me == null) return;
                foreach (var o in sessions.Values)
                {
                    if (o == s) continue;
                    int other = CarOf(o.Steam);
                    float[] it = other < 0 ? null : position(other);
                    if (it == null) continue;
                    double d = Math.Sqrt(Math.Pow(me[0] - it[0], 2) + Math.Pow(me[1] - it[1], 2) + Math.Pow(me[2] - it[2], 2));
                    if (d >= Range) continue;
                    Send(Wire.Pack(Wire.Audio, w => { w.Write((byte)car); w.Write((ushort)(d * 10)); w.Write(b, 11, b.Length - 11); }), o.End);
                }
            }
        }

        int CarOf(ulong steam) { var p = players().FirstOrDefault(x => x.Guid == steam.ToString()); return p == null ? -1 : p.CarId; }

        void Tidy()
        {
            // Players who left the game, were kicked, or went quiet lose their place.
            foreach (var k in sessions.Where(s => (DateTime.UtcNow - s.Value.Seen).TotalSeconds > 12 || CarOf(s.Value.Steam) < 0).Select(s => s.Key).ToList())
            {
                Refuse(sessions[k].End, Wire.NotPlaying);
                sessions.Remove(k);
            }
            var here = players().Where(p => sessions.Values.Any(s => s.Steam.ToString() == p.Guid)).Take(24).ToList();
            Func<ulong, byte[]> list = me => Wire.Pack(Wire.Roster, w =>
            {
                var others = here.Where(p => p.Guid != me.ToString()).ToList();
                w.Write((ushort)Range);
                w.Write((byte)others.Count);
                foreach (var p in others) { var n = Encoding.UTF8.GetBytes(p.Name ?? ""); int len = Math.Min(24, n.Length); w.Write((byte)p.CarId); w.Write((byte)len); w.Write(n, 0, len); }
                foreach (var p in others) { ulong id; ulong.TryParse(p.Guid, out id); w.Write(id); }
            });
            foreach (var s in sessions.Values) Send(list(s.Steam), s.End);
        }

        public void Dispose() { closed = true; udp.Close(); }
    }

    public enum VoiceState { Off, Connecting, Connected, BadPassword, NotPlaying, OtherPc, NoAnswer }

    // Runs in every player's app: the connection to the host.
    public class VoiceLink : IDisposable
    {
        readonly UdpClient udp = new UdpClient(AddressFamily.InterNetwork);
        readonly IPEndPoint host;
        readonly ulong steam;
        readonly string password;
        readonly Timer timer;
        volatile byte[] token;
        volatile bool closed;
        DateTime heard = DateTime.UtcNow;
        int seq = new Random().Next(1000), index;
        public volatile VoiceState State = VoiceState.Connecting;
        public volatile int Range = 100;
        public Action<int, int, double, short[]> OnVoice; // car, number, metres away, sound
        volatile Dictionary<int, string> names = new Dictionary<int, string>();
        public Dictionary<int, string> Names { get { return names; } }
        volatile Dictionary<int, ulong> ids = new Dictionary<int, ulong>();
        public Dictionary<int, ulong> Ids { get { return ids; } }

        public VoiceLink(string address, int port, ulong steamId, string serverPassword)
        {
            steam = steamId; password = serverPassword;
            var ip = Dns.GetHostAddresses(address).First(a => a.AddressFamily == AddressFamily.InterNetwork);
            host = new IPEndPoint(ip, port);
            try { udp.Client.IOControl(-1744830452, new byte[] { 0 }, null); } catch (SocketException) { }
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            new Thread(Listen) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
            timer = new Timer(x => Beat(), null, 0, 2000);
        }

        void Send(byte[] b) { try { if (!closed) udp.Send(b, b.Length, host); } catch (SocketException) { } catch (ObjectDisposedException) { } }

        void Beat()
        {
            var t = token;
            if (t != null && (DateTime.UtcNow - heard).TotalSeconds > 9) { token = t = null; State = VoiceState.NoAnswer; }
            if (t != null) Send(Wire.Pack(Wire.Alive, w => w.Write(t)));
            else
            {
                if (State == VoiceState.Connecting && (DateTime.UtcNow - heard).TotalSeconds > 6) State = VoiceState.NoAnswer;
                Send(Wire.Pack(Wire.Hello, null));
            }
        }

        public void Talk(short[] frame)
        {
            var t = token;
            if (t == null) return;
            var data = Adpcm.Encode(frame, ref index);
            seq++;
            Send(Wire.Pack(Wire.Voice, w => { w.Write(t); w.Write((ushort)seq); w.Write(data); }));
        }

        void Listen()
        {
            while (!closed)
            {
                try
                {
                    IPEndPoint from = null;
                    byte[] b = udp.Receive(ref from);
                    if (!from.Equals(host) || b.Length < 3 || b[0] != Wire.M0 || b[1] != Wire.M1) continue;
                    heard = DateTime.UtcNow;
                    Handle(b);
                }
                catch (SocketException) { if (!closed) Thread.Sleep(50); }
                catch (ObjectDisposedException) { return; }
                catch (EndOfStreamException) { }
            }
        }

        void Handle(byte[] b)
        {
            var r = new BinaryReader(new MemoryStream(b, 3, b.Length - 3));
            switch (b[2])
            {
                case Wire.Challenge:
                    if (token != null || b.Length != 19) return;
                    var nonce = r.ReadBytes(16);
                    Send(Wire.Pack(Wire.Auth, w => { w.Write(steam); w.Write(Wire.Proof(password, nonce, steam)); }));
                    break;
                case Wire.Welcome:
                    token = r.ReadBytes(8);
                    Range = r.ReadUInt16();
                    State = VoiceState.Connected;
                    break;
                case Wire.Refused:
                    token = null;
                    byte why = r.ReadByte();
                    State = why == Wire.BadPassword ? VoiceState.BadPassword : why == Wire.OtherPc ? VoiceState.OtherPc : VoiceState.NotPlaying;
                    break;
                case Wire.Roster:
                    Range = r.ReadUInt16();
                    var n = new Dictionary<int, string>();
                    for (int i = r.ReadByte(); i > 0; i--) { int car = r.ReadByte(); n[car] = Encoding.UTF8.GetString(r.ReadBytes(r.ReadByte())); }
                    var order = new List<int>(n.Keys);
                    var d = new Dictionary<int, ulong>();
                    if (r.BaseStream.Length - r.BaseStream.Position >= order.Count * 8) foreach (int car in order) d[car] = r.ReadUInt64();
                    ids = d;
                    names = n;
                    break;
                case Wire.Audio:
                    if (token == null || b.Length < 12) return;
                    int from = r.ReadByte();
                    double metres = r.ReadUInt16() / 10.0;
                    int number = r.ReadUInt16();
                    var pcm = Adpcm.Decode(b, 8, b.Length - 8);
                    var h = OnVoice;
                    if (pcm != null && h != null) h(from, number, metres, pcm);
                    break;
            }
        }

        public void Dispose()
        {
            var t = token;
            if (t != null) Send(Wire.Pack(Wire.Bye, w => w.Write(t)));
            closed = true;
            timer.Dispose();
            udp.Close();
        }
    }
}
