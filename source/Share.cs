// Sending mods from the host to friends, app to app.
// The host only ever sends mods they ticked, and only ones the running server uses. Requests are matched against that
// list, never against file paths. If the server has a password, a download needs it too.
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
using System.Windows;
using System.Windows.Controls;

namespace AcHost
{
    public class ModOffer
    {
        public string Kind = "", Id = "", Name = "", Print = "";
        public long Bytes;
        public string Path() { return "/mod/" + Kind + "/" + Uri.EscapeDataString(Id); }

        // Changes when the mod's models, physics or settings change. Big models count by name and size, so this stays quick.
        // Pictures and other extras are left out, because other programs rewrite them on their own.
        public static string PrintOf(string kind, string folder)
        {
            var files = new[] { "*.kn5", "*.acd", "*.ini" }.SelectMany(p => Directory.GetFiles(folder, p, SearchOption.AllDirectories))
                .Select(f => new { File = f, Name = f.Substring(folder.Length).ToLowerInvariant() })
                .Where(f => !f.Name.Contains(@"\skins\")).OrderBy(f => f.Name, StringComparer.Ordinal);
            using (var md5 = MD5.Create())
            {
                var all = new StringBuilder();
                foreach (var f in files) all.Append(f.Name).Append('|').Append(f.Name.EndsWith(".kn5") ? new FileInfo(f.File).Length.ToString() : Convert.ToBase64String(md5.ComputeHash(File.ReadAllBytes(f.File)))).Append('\n');
                return Convert.ToBase64String(md5.ComputeHash(Encoding.UTF8.GetBytes(all.ToString())));
            }
        }
    }

    public class ModShare : IDisposable
    {
        readonly TcpListener listener;
        readonly string password, cache;
        readonly List<TcpClient> clients = new List<TcpClient>();
        readonly SemaphoreSlim few = new SemaphoreSlim(8);
        readonly object packing = new object();
        volatile Dictionary<string, ModItem> mods = new Dictionary<string, ModItem>();
        volatile string list = "[]";
        volatile bool closed;
        volatile string app; // this program, when it is a signed release
        volatile string appInfo = "";

        public void OfferApp(string file)
        {
            var v = Updates.Check(file);
            if (v == null) return;
            appInfo = new JavaScriptSerializer().Serialize(new AppOffer { Version = v.ToString(), Bytes = new FileInfo(file).Length });
            app = file;
        }

        public ModShare(IPAddress bind, int port, string serverPassword, string cacheDir)
        {
            password = serverPassword;
            cache = cacheDir;
            listener = new TcpListener(bind, port);
            listener.Start();
            new Thread(Listen) { IsBackground = true }.Start();
        }

        // The app calls this with the ticked mods. Everything else is refused.
        public void Offer(List<ModItem> items)
        {
            var offers = items.Select(m => new ModOffer { Kind = m.Kind, Id = m.Id, Name = m.Name, Bytes = ModStore.Bytes(m.Folder), Print = ModOffer.PrintOf(m.Kind, m.Folder) }).ToList();
            list = new JavaScriptSerializer().Serialize(offers);
            mods = items.Zip(offers, (m, o) => new { m, o }).ToDictionary(x => x.o.Path(), x => x.m);
        }

        public static string Key(string password, string path)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes("ACHOST|" + password + "|" + path))).Replace("-", "");
        }

        void Listen()
        {
            while (!closed)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (Exception) { if (closed) return; Thread.Sleep(200); continue; }
                if (!few.Wait(0)) { c.Close(); continue; } // too many at once
                lock (clients) clients.Add(c);
                Task.Run(() =>
                {
                    try { Serve(c.GetStream()); }
                    catch (Exception) { } // the friend left, or sent nonsense: only this one connection ends
                    finally { lock (clients) clients.Remove(c); c.Close(); few.Release(); }
                });
            }
        }

        void Serve(NetworkStream s)
        {
            s.ReadTimeout = 10000;
            s.WriteTimeout = 60000;
            var head = new StringBuilder();
            int b;
            while (!head.ToString(Math.Max(0, head.Length - 4), Math.Min(4, head.Length)).Equals("\r\n\r\n"))
            {
                if (head.Length > 4096 || (b = s.ReadByte()) < 0) return;
                head.Append((char)b);
            }
            var m = Regex.Match(head.ToString(), @"^GET (\S+) HTTP/1");
            if (!m.Success) { Reply(s, "400 Bad Request", ""); return; }
            string path = m.Groups[1].Value;
            if (path == "/mods") { Reply(s, "200 OK", list); return; }
            if (app != null && path == "/app") { Reply(s, "200 OK", appInfo); return; }
            if (app != null && path == "/app/download") { SendFile(s, app); return; } // no password: it's the same free app for everyone
            ModItem mod;
            if (!mods.TryGetValue(path, out mod)) { Reply(s, "404 Not Found", ""); return; }
            var key = Regex.Match(head.ToString(), @"^X-Key: ([0-9A-F]{64})\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (password != "" && !key.Groups[1].Value.Equals(Key(password, path), StringComparison.OrdinalIgnoreCase)) { Reply(s, "403 Forbidden", ""); return; }

            string zip = Path.Combine(cache, mod.Kind + "-" + mod.Id + ".zip");
            lock (packing)
                if (!File.Exists(zip)) { Directory.CreateDirectory(cache); ModStore.Pack(new List<ModItem> { mod }, zip, p => { if (closed) throw new IOException("stopped"); }); }
            SendFile(s, zip);
        }

        static void SendFile(NetworkStream s, string file)
        {
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                var h = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: " + f.Length + "\r\nConnection: close\r\n\r\n");
                s.Write(h, 0, h.Length);
                f.CopyTo(s, 131072);
            }
        }

        static void Reply(NetworkStream s, string status, string body)
        {
            var data = Encoding.UTF8.GetBytes(body);
            var h = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: " + data.Length + "\r\nConnection: close\r\n\r\n");
            s.Write(h, 0, h.Length);
            s.Write(data, 0, data.Length);
        }

        public void Dispose()
        {
            closed = true;
            listener.Stop();
            lock (clients) foreach (var c in clients) c.Close();
            try { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
            catch (IOException) { } // a transfer is just ending: the next start cleans up
            catch (UnauthorizedAccessException) { }
        }
    }

    // The friend's side.
    public static class ModFetch
    {
        public static List<ModOffer> Offers(string host, int port)
        {
            try
            {
                var all = new JavaScriptSerializer().Deserialize<List<ModOffer>>(Http.Get("http://" + host + ":" + port + "/mods", 2000));
                // Names come from another PC: only plain folder names are accepted.
                return all.Where(o => (o.Kind == "cars" || o.Kind == "tracks") && Regex.IsMatch(o.Id ?? "", @"^[\w\-. ]{1,100}$") && o.Id.Trim('.', ' ') == o.Id && o.Bytes > 0).Take(200).ToList();
            }
            catch (Exception) { return new List<ModOffer>(); } // host doesn't share, or uses an older version
        }

        public static void Download(string host, int port, ModOffer o, string password, string file, Action<long, long> progress, Func<bool> cancelled)
        {
            var r = (HttpWebRequest)WebRequest.Create("http://" + host + ":" + port + o.Path());
            r.Proxy = null;
            r.Timeout = 300000; // the host may still be zipping a big mod
            r.ReadWriteTimeout = 60000;
            r.Headers["X-Key"] = ModShare.Key(password, o.Path());
            using (var res = r.GetResponse())
            using (var from = res.GetResponseStream())
            using (var to = File.Create(file))
            {
                long total = res.ContentLength, done = 0;
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(file)));
                if (drive.AvailableFreeSpace < total + 2 * o.Bytes) throw new IOException("There isn't enough free space on this PC for " + o.Name + ".");
                var buffer = new byte[131072];
                int n;
                while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (cancelled()) throw new OperationCanceledException();
                    to.Write(buffer, 0, n);
                    done += n;
                    progress(done, total);
                }
                if (done != total) throw new IOException("The connection was cut off. Try again.");
            }
        }
    }

    public class ShareRow
    {
        public ModItem Mod;
        public string Name { get { return Mod.Name; } }
        public bool On { get; set; }
    }

    public partial class HostWindow
    {
        public IPAddress ShareOn = IPAddress.Any; // the self-test only listens on this PC
        ModShare share;
        volatile bool stopFetch;

        int SharePort { get { return set.HttpPort + 1; } }
        static string ModKey(ModItem m) { return m.Kind + "/" + m.Id; }
        static string AppFile { get { return Assembly.GetExecutingAssembly().Location; } }

        // ---------- host ----------

        async Task UpdateShare()
        {
            if (active == null) return;
            var live = await Task.Run(() => LiveMods());
            if (active == null) return;
            Get<ItemsControl>("ShareList").ItemsSource = live.Select(m => new ShareRow { Mod = m, On = set.SharedMods.Contains(ModKey(m)) }).ToList();
            Show("SharePart", live.Count > 0);
            var ticked = live.Where(m => set.SharedMods.Contains(ModKey(m))).ToList();
            try
            {
                bool fresh = share == null;
                if (fresh) share = new ModShare(ShareOn, SharePort, active.Password, Path.Combine(home, "share"));
                var s = share;
                if (fresh) await Task.Run(() => s.OfferApp(UpdateTarget));
                await Task.Run(() => s.Offer(ticked));
            }
            catch (SocketException) { Say("Friends can't download mods right now, because another program uses port " + SharePort + ".", Warn); }
        }

        void StopShare() { if (share != null) { share.Dispose(); share = null; } }

        async Task ToggleShare(ShareRow row)
        {
            string key = ModKey(row.Mod);
            if (set.SharedMods.Contains(key)) set.SharedMods.Remove(key);
            else if (await Ask("Share " + row.Name + "?", "Friends who can reach your server can download it from your PC. Only share it if you made it or its maker allows that. Paid mods usually can't be shared.", "I may share it")) set.SharedMods.Add(key);
            Save();
            await UpdateShare();
            if (share != null && !await Task.Run(() => Firewall.AppAllowed(AppFile, SharePort, VoicePort))) await AskFirewall();
        }

        async Task<bool> AskFirewall()
        {
            string exe = Game.ServerExe(set.GameDir);
            if (!await Ask("Let friends through the firewall?", "Windows Firewall needs rules so friends can reach your server, and talk, and get the mods you share and app updates. They open only the ports this needs. Windows asks for permission next.", "Allow", "Not now")) return false;
            return await Task.Run(() => Firewall.Allow(exe, set.GamePort, set.HttpPort, AppFile, SharePort, VoicePort));
        }

        // ---------- friend ----------

        // Which of the host's mods this PC is missing, or has in another version.
        async Task LoadOffers(FriendCard c)
        {
            if (c.Info == null) return;
            string game = set.GameDir;
            c.Offers = await Task.Run(() => ModFetch.Offers(c.F.Host, c.F.Port + 1).Where(o =>
            {
                if (ModStore.IsOriginal(game, o.Kind, o.Id)) return false;
                string dir = Path.Combine(game, "content", o.Kind, o.Id);
                return !Directory.Exists(dir) || ModOffer.PrintOf(o.Kind, dir) != o.Print;
            }).ToList());
            if (c.Offers.Count == 0) return;
            bool newer = c.Offers.All(o => Directory.Exists(Path.Combine(game, "content", o.Kind, o.Id)));
            c.Need = newer ? "Your friend has another version of " + (c.Offers.Count == 1 ? c.Offers[0].Name : c.Offers.Count + " mods") + "."
                : "Your friend can send you the mods you're missing.";
        }

        async Task<string> PasswordFor(FriendCard c)
        {
            if (!c.Info.Locked) return "";
            if (c.F.Password != "") return c.F.Password;
            string password = await AskText("Password for " + c.Title, "Ask your friend for the server's password. It's remembered for next time.", "OK");
            if (string.IsNullOrEmpty(password)) return null;
            c.F.Password = password;
            if (!set.Friends.Contains(c.F)) { c.F.Name = c.Info.Name; set.Friends.Add(c.F); }
            Save();
            return password;
        }

        // True when everything was installed.
        async Task<bool> InstallFromFriend(FriendCard c)
        {
            if (c.Offers.Count == 0) return false;
            if (c.Offers.Any(o => InUse(new ModItem { Kind = o.Kind, Id = o.Id }) && active != null)) { Say("Your own running server uses one of these mods. Stop it first.", Warn); return false; }
            string names = string.Join("\n", c.Offers.Take(8).Select(o => "- " + o.Name + " (" + ModStore.Nice(o.Bytes) + ")")) + (c.Offers.Count > 8 ? "\n- and " + (c.Offers.Count - 8) + " more" : "");
            if (!await Ask("Install mods from " + c.Title + "?", names + "\n\nThey come straight from your friend's PC. Only do this if you trust them. An older copy goes to the Recycle Bin.", "Install")) return false;
            string password = await PasswordFor(c);
            if (password == null) return false;

            bool all = false;
            await Work(async () =>
            {
                stopFetch = false;
                string dir = Path.Combine(home, "incoming");
                Directory.CreateDirectory(dir);
                Show("LoadStop", true);
                try
                {
                    int number = 0;
                    foreach (var o in c.Offers)
                    {
                        number++;
                        string file = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".zip"), of = c.Offers.Count > 1 ? " (" + number + " of " + c.Offers.Count + ")" : "";
                        await Step(0, o.Name + of, "Your friend is loading the truck...");
                        long shown = -1;
                        try
                        {
                            await Task.Run(() => ModFetch.Download(c.F.Host, c.F.Port + 1, o, password, file, (done, total) =>
                            {
                                long p = done * 100 / Math.Max(1, total);
                                if (p == shown) return;
                                shown = p;
                                Win.Dispatcher.BeginInvoke(new Action(() => { if (!working || !loaderUp) return; Lights((int)p / 20, "#FF2B45"); Get<TextBlock>("LoadText").Text = "Driving it over... " + p + "% of " + ModStore.Nice(total); }));
                            }, () => stopFetch));
                            await Step(5, o.Name + of, o.Kind == "tracks" ? "Setting up the track..." : "Rolling it into the garage...");
                            var inc = await Task.Run(() => ModStore.Open(file, dir));
                            try
                            {
                                var m = inc.Mods.SingleOrDefault(x => x.Kind == o.Kind && x.Id == o.Id);
                                if (m == null || inc.Mods.Count != 1) throw new IOException("What arrived isn't " + o.Name + ", so it was not installed.");
                                await Task.Run(() => ModStore.Install(set.GameDir, inc, m));
                                sizes.Remove(o.Kind + "/" + o.Id);
                            }
                            finally { ModStore.Clean(inc); }
                        }
                        finally { if (File.Exists(file)) File.Delete(file); }
                    }
                    all = true;
                    ContentChanged();
                    Say("Installed everything from " + c.Title + ". You can join now.", Good);
                    await GreenFlag("Ready to race!");
                }
                catch (OperationCanceledException) { Say("Stopped. Mods that were already finished stay installed.", Plain); ContentChanged(); }
                catch (WebException ex)
                {
                    var res = ex.Response as HttpWebResponse;
                    if (res == null || res.StatusCode != HttpStatusCode.Forbidden) throw new IOException("The download failed. Is your friend's app still open?", ex);
                    c.F.Password = "";
                    Save();
                    Say("Your friend's server didn't accept that password. Try again with the right one.", Bad);
                }
                finally { Show("LoadStop", false); }
            });
            await FindFriends();
            return all;
        }
    }
}
