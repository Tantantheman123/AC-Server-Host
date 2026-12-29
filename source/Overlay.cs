// The overlay and menu inside the game. Assetto Corsa runs full screen, so they are drawn by a small Custom Shaders
// Patch app (game/ACServerHost.lua). This file installs it and answers it on an address only this PC can reach.
// Every request needs a secret made fresh each start, so other programs and web pages can't press buttons here.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Controls;
using Microsoft.Win32;

namespace AcHost
{
    // A very small web server for this PC only.
    public class GameLink : IDisposable
    {
        readonly TcpListener listener;
        readonly Func<string[], byte[]> answer;
        readonly string host;
        volatile bool closed;
        public readonly string Secret;

        public GameLink(int port, Func<string[], byte[]> onRequest)
        {
            answer = onRequest;
            host = "127.0.0.1:" + port;
            var b = new byte[24];
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
            Secret = BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            new Thread(Listen) { IsBackground = true }.Start();
        }

        void Listen()
        {
            while (!closed)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (Exception) { if (closed) return; Thread.Sleep(100); continue; }
                Task.Run(() => { try { using (c) Serve(c.GetStream()); } catch (Exception) { } }); // the game closed, or sent nonsense
            }
        }

        void Serve(NetworkStream s)
        {
            s.ReadTimeout = 3000;
            s.WriteTimeout = 3000;
            var head = new StringBuilder();
            while (head.Length < 4 || head.ToString(head.Length - 4, 4) != "\r\n\r\n")
            {
                int b = s.ReadByte();
                if (b < 0 || head.Length > 4096) return;
                head.Append((char)b);
            }
            string h = head.ToString();
            var m = Regex.Match(h, @"^GET /([0-9a-f]+)/(\S*) HTTP/1");
            // A browser always says which page a request came from, and a renamed address shows up as another host.
            bool ok = m.Success && m.Groups[1].Value == Secret && !Regex.IsMatch(h, @"^(Origin|Referer|Sec-Fetch-Site):", RegexOptions.Multiline | RegexOptions.IgnoreCase)
                && Regex.IsMatch(h, "^Host: " + Regex.Escape(host) + "\r$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            byte[] body = ok ? answer(m.Groups[2].Value.Split('/').Select(Uri.UnescapeDataString).ToArray()) : null;
            var top = Encoding.ASCII.GetBytes("HTTP/1.1 " + (body == null ? "404 Not Found" : "200 OK") + "\r\nContent-Length: " + (body == null ? 0 : body.Length) + "\r\nConnection: close\r\n\r\n");
            s.Write(top, 0, top.Length);
            if (body != null) s.Write(body, 0, body.Length);
        }

        public void Dispose() { closed = true; listener.Stop(); }
    }

    public static class GameApp
    {
        static readonly string[] Files = { "manifest.ini", "ACServerHost.lua" };
        public static string Folder(string game) { return Path.Combine(game, @"apps\lua\ACServerHost"); }

        // Puts the in-game app in place, or refreshes it when it changed. True when something was written.
        public static bool Install(string game, int port, string secret)
        {
            if (!Directory.Exists(Path.Combine(game, @"extension\config"))) return false; // no Custom Shaders Patch
            string dir = Folder(game);
            Directory.CreateDirectory(dir);
            bool wrote = false;
            foreach (string f in Files)
                using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("game." + f)))
                {
                    string text = r.ReadToEnd(), to = Path.Combine(dir, f);
                    if (File.Exists(to) && File.ReadAllText(to) == text) continue;
                    File.WriteAllText(to, text, new UTF8Encoding(false));
                    wrote = true;
                }
            File.WriteAllText(Path.Combine(dir, "link.txt"), "http://127.0.0.1:" + port + "/" + secret + "/");
            return wrote;
        }

        public static void Remove(string game)
        {
            string dir = Folder(game);
            if (!Directory.Exists(dir)) return;
            foreach (string f in Files.Concat(new[] { "link.txt" })) File.Delete(Path.Combine(dir, f)); // only what this app put there
            if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
        }
    }

    public partial class HostWindow
    {
        public bool UseGameApp = true; // the self-test keeps its hands off the game folder
        GameLink gameLink;
        volatile bool menuOpen;
        string gameNote = "";
        DateTime noteUntil;
        string bindingWhat = "";

        int LinkPort { get { return set.HttpPort + 3; } }

        void WireOverlay()
        {
            var box = Get<CheckBox>("GameOverlay");
            box.IsChecked = set.GameOverlay;
            box.Click += (o, e) => { set.GameOverlay = box.IsChecked == true; Save(); SetGameApp(); };
            ShowMenuKey();
            if (Agreed) SetGameApp();
        }

        void ShowMenuKey() { Get<Button>("MenuKey").Content = bindingWhat == "menu" ? "Press a key or wheel button... (Esc to cancel)" : "Menu button: " + ButtonName(set.MenuButton) + "  (change)"; }

        void SetGameApp()
        {
            if (!UseGameApp) return;
            try
            {
                if (!set.GameOverlay)
                {
                    if (gameLink != null) { gameLink.Dispose(); gameLink = null; }
                    GameApp.Remove(set.GameDir);
                    return;
                }
                if (gameLink == null)
                {
                    gameLink = new GameLink(LinkPort, OnGame);
                    new Thread(WatchMenuButton) { IsBackground = true }.Start(gameLink);
                }
                GameApp.Install(set.GameDir, LinkPort, gameLink.Secret);
            }
            catch (SocketException) { Say("The in-game overlay is off, because another program uses port " + LinkPort + ".", Warn); }
            catch (Exception ex) { Say("The in-game overlay couldn't be set up: " + ex.Message, Warn); } // game folder not writable
        }

        void WatchMenuButton(object mine)
        {
            bool was = false;
            while (gameLink == mine)
            {
                Thread.Sleep(game == null ? 500 : 20);
                bool down = game != null && !binding && Wave.Pressed(set.MenuButton);
                if (down && !was) menuOpen = !menuOpen;
                was = down;
            }
        }

        // Runs on the link's own thread. Everything that touches the window is passed over to it.
        byte[] OnGame(string[] part)
        {
            if (part[0] == "state") return Encoding.UTF8.GetBytes((string)Win.Dispatcher.Invoke(new Func<string>(GameState)));
            if (part[0] == "face" && part.Length == 2) return Face(part[1]);
            if (part[0] != "do" || part.Length < 2) return null;
            int n = 0;
            if (part.Length > 2 && !int.TryParse(part[2], out n)) return null;
            return (bool)Win.Dispatcher.Invoke(new Func<bool>(() => FromGame(part[1], n))) ? Encoding.UTF8.GetBytes(GameStateSafe()) : null;
        }

        string GameStateSafe() { return (string)Win.Dispatcher.Invoke(new Func<string>(GameState)); }

        // Steam keeps the pictures of you and your friends on this PC. Nothing is downloaded.
        static byte[] Face(string id)
        {
            string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (steam == null || !Regex.IsMatch(id, @"^\d{17}$")) return null;
            string f = Path.Combine(steam.Replace('/', '\\'), @"config\avatarcache", id + ".png");
            return File.Exists(f) && new FileInfo(f).Length < 500000 ? File.ReadAllBytes(f) : null;
        }

        string GameState()
        {
            var v = voice;
            var talk = mixer.Talking();
            bool on = v != null && v.State == VoiceState.Connected;
            object[] people;
            lock (muted) people = !on ? new object[0] : v.Names.OrderBy(x => x.Value).Select(x => (object)new { car = x.Key, name = x.Value, id = v.Ids.ContainsKey(x.Key) ? v.Ids[x.Key].ToString() : "", talking = talk.Contains(x.Key) && !muted.Contains(x.Key), muted = muted.Contains(x.Key) }).ToArray();
            string note = DateTime.UtcNow < noteUntil ? gameNote : "";
            return new JavaScriptSerializer().Serialize(new
            {
                menu = menuOpen,
                menuKey = ButtonName(set.MenuButton),
                binding = bindingWhat,
                overlay = set.ShowTalkers,
                corner = set.TalkersCorner,
                size = set.TalkersSize,
                talkX = set.TalkersX, talkY = set.TalkersY, opacity = set.TalkersOpacity, linger = set.TalkersLinger,
                names = set.TalkerNames, showMe = set.TalkersMe, showAll = set.TalkersAll,
                menuX = set.MenuX, menuY = set.MenuY, menuSize = set.MenuSize,
                version = Updates.Nice(Updates.Mine),
                note = note,
                me = new { id = GameSession.Steam().ToString(), talking = on && sending && !micMuted, muted = micMuted },
                voice = new
                {
                    use = set.Voice, on = on, text = v == null ? (set.Voice ? "Voice chat isn't connected" : "Voice chat is off") : Get<TextBlock>("VoiceText").Text,
                    openMic = set.OpenMic, key = ButtonName(set.TalkButton), volume = set.VoiceVolume, gate = set.VoiceGate, level = Math.Round(MicPart(), 2),
                    mic = set.Mic == "" ? "Windows default" : set.Mic, speaker = set.Speaker == "" ? "Windows default" : set.Speaker, test = testing ? Get<Button>("MicTest").Content as string : ""
                },
                people = people,
                host = active == null || link == null ? null : new
                {
                    name = active.ServerName, voice = set.HostVoice, range = set.VoiceRange,
                    players = link.Players().Where(p => p.Guid != GameSession.Steam().ToString()).Select(p => new { car = p.CarId, name = p.Name, model = cars.Where(c => c.Id == p.Model).Select(c => c.Name).FirstOrDefault() ?? p.Model }).ToArray()
                }
            });
        }

        // Where the player on this PC is driving. Only used by the self-test.
        public float[] LivePlace() { var p = link == null ? null : link.Players().FirstOrDefault(x => x.Guid == GameSession.Steam().ToString()); return p == null ? null : link.Position(p.CarId); }

        double MicPart() { return Math.Max(0, Math.Min(1, (Math.Log10(Math.Max(1e-4, micLevel)) + 3.2) / 2.4)); }
        void Note(string text) { gameNote = text; noteUntil = DateTime.UtcNow.AddSeconds(4); }

        // A button in the game's menu was pressed. Goes through the same controls as this window, so both always agree.
        bool FromGame(string what, int n)
        {
            if (!Agreed) return false;
            switch (what)
            {
                case "menu": menuOpen = n != 0; return true;
                case "voice": Tick("VoiceOn", n != 0); return true;
                case "hostvoice": Tick("HostVoice", n != 0); return true;
                case "openmic": set.OpenMic = n != 0; Get<RadioButton>(set.OpenMic ? "VoiceOpen" : "VoiceHold").IsChecked = true; Save(); ShowVoiceSettings(); return true;
                case "volume": Get<Slider>("VoiceVolume").Value = n; Save(); return true;
                case "gate": Get<Slider>("VoiceGate").Value = n; Save(); return true;
                case "range": Get<Slider>("VoiceRange").Value = n; Save(); return true;
                case "mic": NextDevice(true); return true;
                case "speaker": NextDevice(false); return true;
                case "test": Watch(TestMic()); return true;
                case "bindtalk": Watch(BindButton("talk")); return true;
                case "bindmenu": Watch(BindButton("menu")); return true;
                case "muteme": micMuted = !micMuted; return true;
                case "mute": MuteTalker(new TalkerRow { Car = n }); return true;
                case "overlay": set.ShowTalkers = n != 0; Save(); return true;
                case "corner": set.TalkersCorner = Math.Max(0, Math.Min(3, n)); set.TalkersX = set.TalkersY = -1; Save(); return true;
                case "talkpos": if (!Place(n)) return false; set.TalkersX = n / 2000; set.TalkersY = n % 2000; Save(); return true;
                case "menupos": if (!Place(n)) return false; set.MenuX = n / 2000; set.MenuY = n % 2000; Save(); return true;
                case "menuhome": set.MenuX = set.MenuY = -1; Save(); return true;
                case "menusize": set.MenuSize = Math.Max(70, Math.Min(150, n)); Save(); return true;
                case "names": set.TalkerNames = n != 0; Save(); return true;
                case "showme": set.TalkersMe = n != 0; Save(); return true;
                case "showall": set.TalkersAll = n != 0; Save(); return true;
                case "opacity": set.TalkersOpacity = Math.Max(20, Math.Min(100, n)); Save(); return true;
                case "linger": set.TalkersLinger = Math.Max(0, Math.Min(50, n)); Save(); return true;
                case "lookreset": ResetLook(); Note("Back to how it was at first"); return true;
                case "size": set.TalkersSize = Math.Max(60, Math.Min(200, n)); Save(); return true;
                case "kick":
                case "ban":
                    var p = link == null ? null : link.Players().FirstOrDefault(x => x.CarId == n);
                    if (p == null) return false;
                    if (what == "ban") BanPlayer(p); else link.Kick(p.CarId);
                    Note((what == "ban" ? "Banned " : "Kicked ") + p.Name);
                    return true;
            }
            return false;
        }

        // Two numbers from 0 to 1000 in one: x times 2000, plus y.
        static bool Place(int n) { return n >= 0 && n / 2000 <= 1000 && n % 2000 <= 1000; }

        void ResetLook()
        {
            var d = new Settings();
            set.ShowTalkers = d.ShowTalkers; set.TalkersCorner = d.TalkersCorner; set.TalkersSize = d.TalkersSize; set.TalkersOpacity = d.TalkersOpacity; set.TalkersLinger = d.TalkersLinger;
            set.TalkersX = d.TalkersX; set.TalkersY = d.TalkersY; set.TalkerNames = d.TalkerNames; set.TalkersMe = d.TalkersMe; set.TalkersAll = d.TalkersAll;
            set.MenuX = d.MenuX; set.MenuY = d.MenuY; set.MenuSize = d.MenuSize;
            Save();
        }

        async void Watch(Task t) { try { await t; } catch (Exception ex) { Note(ex.Message); } }

        void Tick(string box, bool on)
        {
            var b = Get<CheckBox>(box);
            if (b.IsChecked == on) return;
            b.IsChecked = on;
            b.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b));
        }
    }
}
