// Voice chat in the window: settings, the talk button, who is nearby, and joining by itself when the game does.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AcHost
{
    public class TalkerRow
    {
        public int Car;
        public string Name { get; set; }
        public string MuteText { get; set; }
        public double Lit { get; set; }
    }

    // Which server the game on this PC is on right now.
    public class GameSession
    {
        public string Host = "", Password = "";
        public int HttpPort;
        public string Key { get { return Host + ":" + HttpPort + "|" + Password; } }

        public static GameSession Read(string ini)
        {
            var part = Regex.Match(ini, @"\[REMOTE\](.*?)(?:\r?\n\[|\z)", RegexOptions.Singleline).Groups[1].Value;
            Func<string, string> get = k => Regex.Match(part, @"^" + k + @"=([^\r\n]*)", RegexOptions.Multiline).Groups[1].Value.Trim();
            int port;
            if (get("ACTIVE") != "1" || get("SERVER_IP") == "" || !int.TryParse(get("SERVER_HTTP_PORT"), out port) || port < 1 || port > 65000) return null;
            return new GameSession { Host = get("SERVER_IP"), HttpPort = port, Password = get("PASSWORD") };
        }

        public static GameSession Now()
        {
            var game = Process.GetProcessesByName("acs");
            try
            {
                if (game.Length == 0) return null;
                string f = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"Assetto Corsa\cfg\race.ini");
                return File.Exists(f) ? Read(File.ReadAllText(f)) : null;
            }
            catch (IOException) { return null; } // being written right now
            finally { foreach (var g in game) g.Dispose(); }
        }

        public static ulong Steam()
        {
            object id = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", 0);
            uint account = id is int ? unchecked((uint)(int)id) : 0;
            return account == 0 ? 0 : 76561197960265728UL + account;
        }
    }

    public partial class HostWindow
    {
        public bool WatchGame = true;                       // the self-test turns this off
        public Func<GameSession> FindGame = GameSession.Now;
        readonly DispatcherTimer voiceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        readonly Mixer mixer = new Mixer();
        readonly Gate gate = new Gate();
        readonly HashSet<int> muted = new HashSet<int>();
        readonly HashSet<string> gameIps = new HashSet<string>();
        VoiceServer voiceServer;
        VoiceLink voice;
        WaveDevice mic, speaker;
        volatile GameSession game;
        string voiceKey = "", voiceProblem = "", voiceShown = "";
        volatile bool talking, sending, testing, micMuted;
        volatile float micLevel;
        List<short[]> recorded;
        int ticks;
        bool looking2;
        volatile bool binding;

        int VoicePort { get { return set.HttpPort + 2; } }

        // ---------- host ----------

        void StartVoiceServer()
        {
            StopVoiceServer();
            if (!set.HostVoice || link == null) return;
            var l = link;
            try
            {
                voiceServer = new VoiceServer(ShareOn, VoicePort, active.Password, set.VoiceRange, l.Players, l.Position,
                    ip => IPAddress.IsLoopback(ip) || Knows(ip));
                l.WatchPositions = true;
            }
            catch (SocketException) { Say("Voice chat is off, because another program uses port " + VoicePort + ".", Warn); }
        }

        bool Knows(IPAddress ip) { lock (gameIps) return gameIps.Contains(ip.ToString()); }
        void StopVoiceServer() { if (voiceServer != null) { voiceServer.Dispose(); voiceServer = null; } lock (gameIps) gameIps.Clear(); }

        // The server's log names the address of everyone who joins. Only those PCs may use voice.
        void VoiceLog(string line)
        {
            var m = Regex.Match(line, @"^NEW PICKUP CONNECTION from\s+(\d+\.\d+\.\d+\.\d+):\d+");
            if (m.Success) lock (gameIps) gameIps.Add(m.Groups[1].Value);
        }

        // ---------- settings ----------

        void WireVoice()
        {
            foreach (var pair in new[] { "VoiceOn:1", "HostVoice:2" })
            {
                var box = Get<CheckBox>(pair.Split(':')[0]);
                bool mine = pair.EndsWith("1");
                box.IsChecked = mine ? set.Voice : set.HostVoice;
                box.Click += (o, e) =>
                {
                    if (mine) { set.Voice = box.IsChecked == true; if (!set.Voice) EndVoice(); }
                    else { set.HostVoice = box.IsChecked == true; if (active != null) StartVoiceServer(); }
                    Save();
                };
            }
            Get<RadioButton>("VoiceHold").IsChecked = !set.OpenMic;
            Get<RadioButton>("VoiceOpen").IsChecked = set.OpenMic;
            Get<RadioButton>("VoiceHold").Click += (o, e) => { set.OpenMic = false; Save(); ShowVoiceSettings(); };
            Get<RadioButton>("VoiceOpen").Click += (o, e) => { set.OpenMic = true; Save(); ShowVoiceSettings(); };
            Slide("VoiceVolume", set.VoiceVolume, v => { set.VoiceVolume = v; mixer.Volume = v / 100.0; });
            Slide("VoiceGate", set.VoiceGate, v => { set.VoiceGate = v; gate.Threshold = Threshold(v); });
            Slide("VoiceRange", set.VoiceRange, v => { set.VoiceRange = v; if (voiceServer != null) voiceServer.Range = v; });
            mixer.Volume = set.VoiceVolume / 100.0;
            gate.Threshold = Threshold(set.VoiceGate);
            ShowVoiceSettings();
            voiceTimer.Tick += async (o, e) => await VoiceTick();
            voiceTimer.Start();
        }

        static double Threshold(int v) { return Math.Pow(10, -3.2 + v / 100.0 * 2.4); } // a slider that feels even to the ear

        void Slide(string name, int value, Action<int> use)
        {
            var s = Get<Slider>(name);
            s.Value = value;
            s.ValueChanged += (o, e) => { use((int)Math.Round(s.Value)); ShowVoiceSettings(); };
            s.PreviewMouseUp += (o, e) => Save();
            s.LostKeyboardFocus += (o, e) => Save();
        }

        public static string ButtonName(string b)
        {
            if (string.IsNullOrEmpty(b)) return "not set";
            if (b[0] == 'K') { int k; return int.TryParse(b.Substring(1), out k) ? "the " + KeyInterop.KeyFromVirtualKey(k) + " key" : "not set"; }
            var p = b.Substring(1).Split(':');
            int n;
            return p.Length == 2 && int.TryParse(p[1], out n) ? "wheel button " + (n + 1) : "not set";
        }

        void ShowVoiceSettings()
        {
            Show("VoiceKeyPart", !set.OpenMic);
            Show("VoiceGatePart", set.OpenMic);
            Get<Button>("VoiceKey").Content = bindingWhat == "talk" ? "Press a key or wheel button... (Esc to cancel)" : "Talk button: " + ButtonName(set.TalkButton) + "  (change)";
            Get<Button>("MicPick").Content = "Microphone: " + (set.Mic == "" ? "Windows default" : set.Mic) + "  (change)";
            Get<Button>("OutPick").Content = "Speakers: " + (set.Speaker == "" ? "Windows default" : set.Speaker) + "  (change)";
            Get<TextBlock>("VoiceVolumeText").Text = "Friends' volume: " + set.VoiceVolume + "%";
            Get<TextBlock>("VoiceGateText").Text = "Mic starts at: " + (set.VoiceGate < 30 ? "a whisper" : set.VoiceGate < 65 ? "normal talking" : "loud talking");
            Get<TextBlock>("VoiceRangeText").Text = "On my server, voices carry " + set.VoiceRange + " meters";
        }

        // Each click moves on to the next device.
        void NextDevice(bool microphone)
        {
            var names = new List<string> { "" };
            names.AddRange(Wave.Names(microphone));
            string now = microphone ? set.Mic : set.Speaker, next = names[(names.IndexOf(now) + 1) % names.Count];
            if (microphone) set.Mic = next; else set.Speaker = next;
            Save();
            ShowVoiceSettings();
            if (voice != null) OpenDevices();
        }

        async Task BindButton(string what)
        {
            if (binding) return;
            binding = true;
            bindingWhat = what;
            ShowVoiceSettings();
            ShowMenuKey();
            try
            {
                for (int i = 0; i < 50 && Wave.Any() != null; i++) await Task.Delay(20); // let go of whatever is down first
                for (int i = 0; i < 400; i++)
                {
                    await Task.Delay(20);
                    if (Wave.Pressed("K27")) return; // Escape, also while the game is in front
                    string b = Wave.Any();
                    if (b == null) continue;
                    if (b == (what == "menu" ? set.TalkButton : set.MenuButton)) { string no = "That button is already used for " + (what == "menu" ? "talking." : "the menu."); Say(no, Warn); Note(no); return; }
                    if (what == "menu") set.MenuButton = b; else set.TalkButton = b;
                    Save();
                    for (int k = 0; k < 50 && Wave.Any() != null; k++) await Task.Delay(20); // so the new button doesn't act right away
                    return;
                }
            }
            finally
            {
                binding = false; bindingWhat = ""; ShowVoiceSettings(); ShowMenuKey();
            }
        }

        async Task TestMic()
        {
            if (testing) return;
            testing = true;
            var b = Get<Button>("MicTest");
            try
            {
                bool own = mic == null;
                if (own && !OpenDevices()) { Say(voiceProblem, Bad); Note(voiceProblem); return; }
                recorded = new List<short[]>();
                for (int i = 3; i > 0; i--) { b.Content = "Say something... " + i; await Task.Delay(1000); }
                var r = recorded;
                recorded = null;
                b.Content = "Playing it back...";
                double loud = r.Count == 0 ? 0 : r.Max(f => Sound.Level(f));
                foreach (var f in r) mixer.Own(f);
                await Task.Delay(r.Count * 40 + 300);
                string heard = loud < 0.004 ? "The microphone was silent. Try another one, or check its mute button." : "That's how friends hear you up close.";
                Say(heard, loud < 0.004 ? Warn : Good);
                Note(heard);
                if (own && voice == null) CloseDevices();
            }
            finally { recorded = null; testing = false; b.Content = "Test my microphone"; }
        }

        // ---------- talking and listening ----------

        bool OpenDevices()
        {
            CloseDevices();
            voiceProblem = "";
            try
            {
                speaker = new WaveDevice(false, set.Speaker, Sound.Block, 4, mixer.Fill);
                mic = new WaveDevice(true, set.Mic, Sound.Frame, 4, Heard);
                return true;
            }
            catch (IOException ex) { voiceProblem = ex.Message; if (mic == null && speaker != null && voice == null) CloseDevices(); return speaker != null; } // listening still works without a microphone
        }

        void CloseDevices()
        {
            if (mic != null) { mic.Dispose(); mic = null; }
            if (speaker != null) { speaker.Dispose(); speaker = null; }
            sending = false;
            micLevel = 0;
        }

        // Every 40 ms of microphone sound comes through here, on its own thread. What isn't sent is thrown away at once.
        void Heard(short[] frame)
        {
            micLevel = (float)Sound.Level(frame);
            var r = recorded;
            if (r != null) { r.Add(frame); return; }
            var v = voice;
            if (v == null || micMuted) { sending = false; return; }
            if (set.OpenMic)
            {
                var send = gate.Take(frame);
                foreach (var f in send) v.Talk(f);
                sending = send.Count > 0;
                return;
            }
            bool down = Wave.Pressed(set.TalkButton);
            if (down != talking) { talking = down; mixer.Own(Click(down)); }
            if (down) v.Talk(frame);
            sending = down;
        }

        // A soft tick, so you know the talk button worked without looking.
        static short[] Click(bool on)
        {
            var s = new short[800];
            for (int i = 0; i < s.Length; i++) s[i] = (short)(1800 * Math.Sin(i * (on ? 0.30 : 0.20)) * Math.Sin(Math.PI * i / s.Length));
            return s;
        }

        void BeginVoice(GameSession g)
        {
            ulong steam = GameSession.Steam();
            if (steam == 0) { voiceProblem = "Steam isn't signed in on this PC."; return; }
            try
            {
                var v = new VoiceLink(g.Host, g.HttpPort + 2, steam, g.Password);
                v.OnVoice = (car, number, metres, pcm) => { lock (muted) if (muted.Contains(car)) return; mixer.Add(car, number, pcm, Sound.Gain(metres, v.Range)); };
                voice = v;
                OpenDevices();
            }
            catch (SocketException) { voiceProblem = "The server's address wasn't found."; }
        }

        void EndVoice()
        {
            var v = voice;
            voice = null;
            if (v != null) v.Dispose();
            if (!testing) CloseDevices();
            voiceKey = "";
            lock (muted) muted.Clear();
        }

        async Task VoiceTick()
        {
            if (WatchGame && Agreed && (set.Voice || set.GameOverlay) && ticks++ % 8 == 0 && !looking2)
            {
                looking2 = true;
                try { game = await Task.Run(() => FindGame()); }
                finally { looking2 = false; }
                string key = game == null || !set.Voice ? "" : game.Key;
                if (game == null) menuOpen = false;
                if (key != voiceKey)
                {
                    EndVoice();
                    if (key != "") { voiceKey = key; BeginVoice(game); }
                }
                else if (voice != null && !testing && ((mic != null && mic.Failed) || (speaker != null && speaker.Failed))) OpenDevices(); // a headset was unplugged
            }
            ShowVoice();
        }

        void ShowVoice()
        {
            var level = Get<Border>("MicLevel");
            if (level.IsVisible) level.Width = MicPart() * 300;
            Show("VoicePart", voice != null);
            if (voice == null) { voiceShown = ""; return; }
            var st = voice.State;
            string text = st == VoiceState.Connected ? (mic == null ? "Listening only. " + voiceProblem : micMuted ? "Your microphone is muted" : sending ? "Talking..." : set.OpenMic ? "Open mic: just talk" : "Hold " + ButtonName(set.TalkButton) + " to talk")
                : st == VoiceState.BadPassword ? "Voice: the server password doesn't match" : st == VoiceState.NotPlaying ? "Voice starts once you're in the game" : st == VoiceState.OtherPc ? "Voice: this player already talks from another PC"
                : st == VoiceState.NoAnswer ? "This server has no voice chat" : "Connecting voice...";
            Get<TextBlock>("VoiceText").Text = text;
            Get<Ellipse>("VoiceDot").Fill = st != VoiceState.Connected ? Brush("#6B5A5E") : sending && !micMuted ? Brush("#FF2B45") : Good;
            Get<Button>("VoiceMute").Content = micMuted ? "Unmute me" : "Mute me";
            var now = mixer.Talking();
            List<TalkerRow> rows;
            lock (muted) rows = voice.Names.Select(n => new TalkerRow { Car = n.Key, Name = n.Value, MuteText = muted.Contains(n.Key) ? "Unmute" : "Mute", Lit = now.Contains(n.Key) ? 1 : 0.15 }).OrderBy(r => r.Name).ToList();
            string shown = string.Join("|", rows.Select(r => r.Car + r.Name + r.MuteText + r.Lit));
            if (shown == voiceShown) return;
            voiceShown = shown;
            Get<ListBox>("Talkers").ItemsSource = rows;
        }

        void MuteTalker(TalkerRow r) { lock (muted) if (!muted.Remove(r.Car)) muted.Add(r.Car); voiceShown = ""; ShowVoice(); }
    }
}
