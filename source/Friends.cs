// Joining friends' servers, and the install guide.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AcHost
{
    public class Friend
    {
        public string Name = "";
        public string Host = "";
        public int Port = 8081;
        public string Password = "";
    }

    // What a server says about itself.
    public class ServerInfo
    {
        public string Host, Name, Track;
        public int Port, Players, Max;
        public bool Locked;
        public List<string> Cars = new List<string>();

        // null when nothing answers there.
        public static ServerInfo Ask(string host, int port, int timeout)
        {
            try
            {
                var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(Http.Get("http://" + host + ":" + port + "/INFO", timeout));
                var s = new ServerInfo
                {
                    Host = host, Port = port,
                    Name = Convert.ToString(d["name"]),
                    Track = Convert.ToString(d["track"]),
                    Players = Convert.ToInt32(d["clients"]),
                    Max = Convert.ToInt32(d["maxclients"]),
                    Locked = Convert.ToBoolean(d["pass"])
                };
                s.Cars.AddRange(((object[])d["cars"]).Select(Convert.ToString));
                return s;
            }
            catch (Exception) { return null; } // off, unreachable, or something else is using that port
        }
    }

    public static class Tail
    {
        static readonly string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Tailscale\tailscale.exe");
        public static bool Installed { get { return File.Exists(Exe); } }

        // Address -> name of every PC on your Tailscale that is online, including ones friends shared with you.
        public static Dictionary<string, string> Peers()
        {
            var found = new Dictionary<string, string>();
            if (!Installed) return found;
            string json;
            var si = new ProcessStartInfo(Exe, "status --json") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
            using (var p = Process.Start(si))
            {
                var read = p.StandardOutput.ReadToEndAsync();
                if (!read.Wait(4000)) { p.Kill(); return found; }
                json = read.Result;
            }
            return Read(json);
        }

        public static Dictionary<string, string> Read(string json)
        {
            var found = new Dictionary<string, string>();
            var root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>;
            object o;
            var peers = root != null && root.TryGetValue("Peer", out o) ? o as Dictionary<string, object> : null;
            if (peers == null) return found;
            foreach (var v in peers.Values.OfType<Dictionary<string, object>>())
            {
                object on, ips, name;
                if (!v.TryGetValue("Online", out on) || !(on is bool) || !(bool)on || !v.TryGetValue("TailscaleIPs", out ips) || !(ips is object[])) continue;
                string ip = ((object[])ips).Select(Convert.ToString).FirstOrDefault(x => x.Contains("."));
                if (ip != null) found[ip] = v.TryGetValue("HostName", out name) ? Convert.ToString(name) : ip;
            }
            return found;
        }
    }

    public static class JoinLink
    {
        // Understands the web link, Content Manager's own link, and a plain address with or without a port.
        public static Friend Read(string text)
        {
            text = (text ?? "").Trim();
            string host = null, password = "";
            int port = 8081;
            var m = Regex.Match(text, @"[?&]ip=([^&\s]+)", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                host = Uri.UnescapeDataString(m.Groups[1].Value);
                var p = Regex.Match(text, @"[?&]httpPort=(\d{1,5})", RegexOptions.IgnoreCase);
                if (!p.Success) return null;
                port = int.Parse(p.Groups[1].Value);
                var pw = Regex.Match(text, @"[?&]plainPassword=([^&\s]*)", RegexOptions.IgnoreCase);
                if (pw.Success) password = Uri.UnescapeDataString(pw.Groups[1].Value);
            }
            else if ((m = Regex.Match(text, @"^([A-Za-z0-9.\-]+)(?::(\d{1,5}))?$")).Success)
            {
                host = m.Groups[1].Value;
                if (m.Groups[2].Success) port = int.Parse(m.Groups[2].Value);
            }
            if (host == null || port < 1 || port > 65535) return null;
            var kind = Uri.CheckHostName(host);
            if (kind != UriHostNameType.IPv4 && (kind != UriHostNameType.Dns || !host.Contains("."))) return null;
            return new Friend { Host = host, Port = port, Password = password };
        }
    }

    public class FriendCard : Pic
    {
        public Friend F;
        public ServerInfo Info; // null when offline
        public string Title { get; set; }
        public string Where { get; set; }
        public string TrackName { get; set; }
        public string Need { get; set; }
        public string PlayersText { get; set; }
        public Visibility LockShown { get { return Info != null && Info.Locked ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility NeedShown { get { return string.IsNullOrEmpty(Need) ? Visibility.Collapsed : Visibility.Visible; } }
        public List<ModOffer> Offers = new List<ModOffer>();
        public string InstallText { get { return "Install mods (" + ModStore.Nice(Offers.Sum(o => o.Bytes)) + ")"; } }
        public Visibility InstallShown { get { return Offers.Count > 0 ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility ForgetShown { get; set; }
        public bool Online { get { return Info != null; } }
        public double Fade { get { return Online ? 1 : 0.35; } }
        public string Key { get { return F.Host + ":" + F.Port + "|" + Title + "|" + Where + "|" + TrackName + "|" + Need + "|" + PlayersText + "|" + ForgetShown + "|" + string.Join(",", Offers.Select(o => o.Id + o.Print)); } }
    }

    public class GuideStep
    {
        public bool Ok { get; set; }
        public string Title { get; set; }
        public string Text { get; set; }
        public string Button { get; set; }
        public string Command { get; set; }
        public string Mark { get { return Ok ? "\uE73E" : "\uE783"; } }
        public Brush Color { get { return (Brush)new BrushConverter().ConvertFromString(Ok ? "#5BD08A" : "#F2B84B"); } }
        public Visibility ButtonShown { get { return Ok || Button == null ? Visibility.Collapsed : Visibility.Visible; } }
    }

    public partial class HostWindow
    {
        public Action<string> OpenLink = url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        public Func<Dictionary<string, string>> FindPeers = Tail.Peers;
        public string AutoText; // self-test: typed into a question's text box
        readonly DispatcherTimer friendTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        Task looking;
        string friendsShown = "";

        void WireFriends()
        {
            friendTimer.Tick += async (o, e) => { if (El("PageJoin").IsVisible) await FindFriends(); else friendTimer.Stop(); };
            Get<TextBox>("JoinBox").KeyDown += async (o, e) => { if (e.Key == Key.Enter) await Do("joinlink", null); };
            Get<TextBox>("AskInput").KeyDown += (o, e) => { if (e.Key == Key.Enter) Answer(true); };
        }

        async Task<string> AskText(string title, string text, string yes)
        {
            if (AutoAnswer != null) return AutoAnswer(title) ? AutoText : null;
            var box = Get<TextBox>("AskInput");
            box.Text = "";
            var answer = Ask(title, text, yes);
            box.Visibility = Visibility.Visible;
            box.Focus();
            bool ok = await answer;
            box.Visibility = Visibility.Collapsed;
            return ok ? box.Text.Trim() : null;
        }

        // ---------- joining ----------

        Track TrackOf(ServerInfo s)
        {
            string t = s.Track.Substring(s.Track.LastIndexOf('/') + 1); // some servers put a patch version in front
            return tracks.FirstOrDefault(x => x.Id == t && x.Layout == "") ?? tracks.FirstOrDefault(x => x.Id + "-" + x.Layout == t);
        }

        FriendCard Card(Friend f, ServerInfo s, string where, bool saved)
        {
            var c = new FriendCard { F = f, Info = s, Where = where, ForgetShown = saved ? Visibility.Visible : Visibility.Collapsed };
            c.Title = s != null ? s.Name : f.Name == "" ? f.Host : f.Name;
            if (s == null) { c.TrackName = "Not running right now"; c.PlayersText = "Offline"; return c; }
            var t = TrackOf(s);
            int have = s.Cars.Count(id => cars.Any(x => x.Id == id));
            c.TrackName = t == null ? s.Track : t.Name;
            c.Preview = t == null ? null : t.Preview;
            c.PlayersText = s.Players + " / " + s.Max;
            c.Need = t == null ? "You don't have this track. Ask your friend for it." : have == 0 ? "You don't have any of its cars." : have < s.Cars.Count ? "You have " + have + " of its " + s.Cars.Count + " cars." : "";
            return c;
        }

        public async Task FindFriends()
        {
            // Wait for a search that is already running, then look again, so the newest changes always show.
            while (looking != null) await looking;
            var done = new TaskCompletionSource<bool>();
            looking = done.Task;
            try
            {
                var saved = set.Friends.ToList();
                var peers = await Task.Run(() => { try { return FindPeers(); } catch (Exception) { return new Dictionary<string, string>(); } });
                var asks = saved.Select(f => new { F = f, Where = "Saved", Saved = true })
                    .Concat(peers.Where(p => saved.All(f => f.Host != p.Key)).Select(p => new { F = new Friend { Host = p.Key }, Where = "On " + p.Value, Saved = false })).ToList();
                var infos = await Task.WhenAll(asks.Select(a => Task.Run(() => ServerInfo.Ask(a.F.Host, a.F.Port, 2500))));
                var list = asks.Select((a, i) => new { a, Info = infos[i] }).Where(x => x.Info != null || x.a.Saved)
                    .Select(x => Card(x.a.F, x.Info, x.a.Where, x.a.Saved)).OrderByDescending(c => c.Online).ToList();
                foreach (var c in list.Where(c => c.Online && set.Friends.Contains(c.F))) c.F.Name = c.Info.Name;

                await Task.WhenAll(list.Select(LoadOffers));
                bool on = Net.Tailscale() != null;
                Get<TextBlock>("JoinEmpty").Text = list.Any(c => c.Online) ? "" : on
                    ? "No friends are hosting right now. Servers show up here by themselves when a friend who shared their PC with you on Tailscale starts one."
                    : "Tailscale is off, so friends' servers can't show up here. Turn it on, or see the install guide.";
                Show("JoinEmpty", list.All(c => !c.Online));
                string now = string.Join("\n", list.Select(c => c.Key));
                if (now == friendsShown) return; // redrawing would make a button vanish while it's being clicked
                friendsShown = now;
                Get<ItemsControl>("Friends").ItemsSource = list;
            }
            finally { looking = null; done.SetResult(true); }
        }

        async Task JoinPasted()
        {
            var box = Get<TextBox>("JoinBox");
            var f = JoinLink.Read(box.Text);
            if (f == null) { Say("That doesn't look like a join link. Copy the whole link your friend sent, or type an address like 100.92.56.78.", Warn); return; }
            Say("Looking for that server...", Plain);
            var s = await Task.Run(() => ServerInfo.Ask(f.Host, f.Port, 5000));
            if (s == null)
            {
                Say("No server answered there. Check that your friend's server is running, that you accepted their Tailscale share, and that Tailscale is on.", Bad);
                return;
            }
            var old = set.Friends.FirstOrDefault(x => x.Host == f.Host && x.Port == f.Port);
            if (old == null) set.Friends.Add(old = f); else if (f.Password != "") old.Password = f.Password;
            old.Name = s.Name;
            Save();
            box.Text = "";
            var card = Card(old, s, "Saved", true);
            await LoadOffers(card);
            await JoinServer(card);
            await FindFriends();
        }

        async Task JoinServer(FriendCard c)
        {
            if (c.Info == null) { Say(c.Title + " isn't running right now.", Warn); return; }
            if (!Links.ContentManagerReady()) { Say("Content Manager isn't set up yet. The install guide shows how.", Warn); Go("PageGuide"); return; }
            if (c.Offers.Count > 0 && await Ask("Get the mods first?", c.Need + " Without the same mods the game won't let you in.", "Show me", "Join anyway") && !await InstallFromFriend(c)) return;
            if (TrackOf(c.Info) == null && !await Ask("You don't have this track", "The server uses \"" + c.Info.Track + "\". Ask your friend to send it, then install it in the mod manager. Joining without it won't work.", "Try anyway")) return;
            string password = await PasswordFor(c);
            if (password == null) return;
            OpenLink(Links.Direct(c.F.Host, c.F.Port, password));
            Say("Opening " + c.Title + " in Content Manager. Pick a car there and press Join. Wrong password? Remove the server here and add it again.", Good);
        }

        async Task Forget(FriendCard c)
        {
            if (!await Ask("Remove " + c.Title + "?", "It's only removed from your list. You can add it again with its link.", "Remove")) return;
            set.Friends.Remove(c.F);
            Save();
            await FindFriends();
        }

        // ---------- install guide ----------

        static bool WeatherFxOn()
        {
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"Assetto Corsa\cfg\extension\weather_fx.ini");
            if (!File.Exists(f)) return true; // untouched settings: on by default
            var basic = Regex.Match(File.ReadAllText(f), @"\[BASIC\](.*?)(?:\r?\n\[|\z)", RegexOptions.Singleline);
            return !Regex.IsMatch(basic.Groups[1].Value, @"^\s*ENABLED\s*=\s*0", RegexOptions.Multiline);
        }

        public List<GuideStep> Checks()
        {
            bool patch = File.Exists(Path.Combine(set.GameDir, "dwrite.dll")) && Directory.Exists(Path.Combine(set.GameDir, @"extension\config"));
            return new List<GuideStep>
            {
                new GuideStep { Ok = true, Title = "Assetto Corsa", Text = "Found on this PC." },
                new GuideStep { Ok = Links.ContentManagerReady(), Title = "Content Manager", Button = "Get it", Command = "url:https://assettocorsa.club/content-manager.html",
                    Text = Links.ContentManagerReady() ? "Ready to open join links." : "Download it, unzip it somewhere permanent and open it once. Then press Check again." },
                new GuideStep { Ok = patch, Title = "Custom Shaders Patch",
                    Text = patch ? "Installed." : "In Content Manager, open Settings, then Custom Shaders Patch, and install the recommended version." },
                new GuideStep { Ok = patch && WeatherFxOn(), Title = "Weather FX",
                    Text = patch && WeatherFxOn() ? "On, so the time of day will be right." : "In Content Manager, open Settings, Custom Shaders Patch, Weather FX, and turn it on. Without it the time of day is wrong." },
                new GuideStep { Ok = Tail.Installed, Title = "Tailscale", Button = "Get it", Command = "url:https://tailscale.com/download/windows",
                    Text = Tail.Installed ? "Installed." : "Install it and make a free account. It connects your PC to your friends' PCs without touching your router." },
                new GuideStep { Ok = Net.Tailscale() != null, Title = "Tailscale is on",
                    Text = Net.Tailscale() != null ? "Connected." : "Click the Tailscale icon near the clock, log in and connect." }
            };
        }

        void ShowGuide()
        {
            var steps = Checks();
            int left = steps.Count(s => !s.Ok);
            Get<ItemsControl>("GuideSteps").ItemsSource = steps;
            Get<TextBlock>("GuideHead").Text = left == 0 ? "This PC is ready" : left == 1 ? "1 thing left to do" : left + " things left to do";
        }

        string InviteText()
        {
            string link = active == null ? "(start the server first, then copy this again)" : Get<TextBox>("LinkWeb").Text;
            return "Join my Assetto Corsa server!\n\nDo this once:\n"
                + "1. Install Tailscale, log in, and accept my invite: (paste your Tailscale invite link here)\n"
                + "2. Install Content Manager and Custom Shaders Patch, with Weather FX on.\n"
                + "3. Open AC Server Host and go to Join a friend. Press Install mods if you see it.\n"
                + "4. Its install guide checks that everything is ready.\n\n"
                + "To play: turn on Tailscale, open AC Server Host and go to Join a friend. My server shows up there. Or paste this link: " + link
                + (active != null && active.Password != "" ? "\nPassword: " + active.Password : "");
        }

        void CopyInvite()
        {
            try { Clipboard.SetText(InviteText()); }
            catch (Exception) { Say("The clipboard was busy. Try again.", Warn); return; }
            Say(active != null && active.Password != "" ? "Invite copied. It has your server password in it, so only send it to friends." : "Invite copied. Put your Tailscale invite link in it before you send it.", Good);
        }

        const string ReadMe = "AC SERVER HOST\r\n\r\n1. Unzip this folder somewhere permanent, for example Documents.\r\n2. Open \"AC Server Host.exe\".\r\n"
            + "   Windows may say it protected your PC, because the app isn't signed.\r\n   Only continue (More info, Run anyway) if a friend you trust sent you this.\r\n"
            + "3. Press the question mark on the left for the install guide. It checks what you still need.\r\n4. Press the people icon to join a friend's server.\r\n";

        // Only the program and a short text. Never the settings, because those hold passwords.
        public static void PackApp(string exe, string file)
        {
            string part = file + ".part";
            try
            {
                using (var zip = ZipFile.Open(part, ZipArchiveMode.Create))
                {
                    zip.CreateEntryFromFile(exe, "AC Server Host/AC Server Host.exe");
                    using (var w = new StreamWriter(zip.CreateEntry("AC Server Host/Read me first.txt").Open())) w.Write(ReadMe);
                }
                if (File.Exists(file)) File.Delete(file); // the save window already asked about replacing it
                File.Move(part, file);
            }
            finally { if (File.Exists(part)) File.Delete(part); }
        }

        async Task SaveAppForFriends()
        {
            var save = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save the app for your friends", FileName = "AC Server Host for friends.zip", Filter = "Zip file|*.zip",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            };
            if (save.ShowDialog(Win) != true) return;
            await Work(async () =>
            {
                await Task.Run(() => PackApp(Assembly.GetExecutingAssembly().Location, save.FileName));
                Say("Saved " + save.FileName + ". Your settings and passwords are not in it.", Good);
            });
        }
    }
}
