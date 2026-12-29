// Pictures, the server's control channel (players, kick) and the mod manager's file work.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualBasic.FileIO;

namespace AcHost
{
    // Anything shown with a picture. The file is only read when the picture is first needed.
    public class Pic : INotifyPropertyChanged
    {
        static readonly SemaphoreSlim Few = new SemaphoreSlim(3);
        ImageSource thumb;
        bool asked;
        public string Preview { get; set; }
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Changed(string name) { var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(name)); }

        public ImageSource Thumb
        {
            get { if (!asked && Preview != null) { asked = true; LoadThumb(); } return thumb; }
        }

        async void LoadThumb()
        {
            await Few.WaitAsync();
            try { thumb = await Task.Run(() => Read(Preview)); }
            catch (Exception) { return; } // damaged picture in a mod: the card stays plain
            finally { Few.Release(); }
            Changed("Thumb");
        }

        static ImageSource Read(string file)
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            img.DecodePixelWidth = 440;
            img.UriSource = new Uri(file);
            img.EndInit();
            img.Freeze();
            return img;
        }
    }

    public class Player
    {
        public int CarId { get; set; }
        public string Name { get; set; }
        public string Guid { get; set; }
        public string Model { get; set; }
        public string CarName { get; set; }
    }

    // acServer's UDP plugin channel: reports who is connected and accepts kick commands.
    public class ControlLink : IDisposable
    {
        const byte NewConnection = 51, ConnectionClosed = 52, CarUpdate = 53, CarInfo = 54, WatchCars = 200, GetCarInfo = 201, KickUser = 206;
        readonly Dictionary<int, float[]> places = new Dictionary<int, float[]>();
        public volatile bool WatchPositions;

        // Where a car is, or null when it is not driving yet.
        public float[] Position(int car) { float[] p; lock (places) return places.TryGetValue(car, out p) ? p : null; }
        readonly UdpClient udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        readonly Dictionary<int, Player> players = new Dictionary<int, Player>();
        readonly Func<string, bool> banned;
        readonly Dictionary<int, string> leaving = new Dictionary<int, string>(); // kicked, but still connected
        List<int> connected = new List<int>();
        volatile bool closed;
        public readonly int ServerPort;
        public int ReplyPort { get { return ((IPEndPoint)udp.Client.LocalEndPoint).Port; } }

        public ControlLink(Func<string, bool> isBanned)
        {
            banned = isBanned;
            using (var free = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0))) ServerPort = ((IPEndPoint)free.Client.LocalEndPoint).Port;
            new Thread(Listen) { IsBackground = true }.Start();
        }

        void Listen()
        {
            while (!closed)
            {
                try
                {
                    IPEndPoint from = null;
                    byte[] b = udp.Receive(ref from);
                    if (from.Port == ServerPort) Read(b);
                }
                catch (SocketException) { if (!closed) Thread.Sleep(100); } // server not up yet
                catch (ObjectDisposedException) { return; }
                catch (ArgumentException) { } // cut-off message
            }
        }

        static string Text(byte[] b, ref int at, int width)
        {
            int n = b[at++] * width;
            string s = (width == 4 ? Encoding.UTF32 : Encoding.UTF8).GetString(b, at, n);
            at += n;
            return s;
        }

        void Read(byte[] b)
        {
            if (b.Length < 2) return;
            if (b[0] == CarUpdate)
            {
                if (b.Length >= 14) lock (places) places[b[1]] = new[] { BitConverter.ToSingle(b, 2), BitConverter.ToSingle(b, 6), BitConverter.ToSingle(b, 10) };
                return;
            }
            int at = 1;
            var p = new Player();
            if (b[0] == CarInfo)
            {
                p.CarId = b[at++];
                bool on = b[at++] != 0;
                p.Model = Text(b, ref at, 4);
                Text(b, ref at, 4); // skin
                p.Name = Text(b, ref at, 4);
                Text(b, ref at, 4); // team
                p.Guid = Text(b, ref at, 4);
                // "on" stays false until the player has finished loading, and an empty car can still carry an old name.
                lock (players) if (!on && !connected.Contains(p.CarId)) return;
            }
            else if (b[0] == NewConnection || b[0] == ConnectionClosed)
            {
                p.Name = Text(b, ref at, 4);
                p.Guid = Text(b, ref at, 4);
                p.CarId = b[at++];
                p.Model = Text(b, ref at, 1);
                if (b[0] == ConnectionClosed) { lock (players) players.Remove(p.CarId); return; }
            }
            else return;
            lock (players) players[p.CarId] = p;
            if (banned(p.Guid)) Kick(p.CarId);
        }

        void Send(params byte[] data)
        {
            try { udp.Send(data, data.Length, "127.0.0.1", ServerPort); }
            catch (SocketException) { } // server is going down
            catch (ObjectDisposedException) { }
        }

        // Drops players the server no longer lists (a kick sends no message) and asks about ones we don't know yet.
        public void Sync(List<int> now)
        {
            if (WatchPositions) Send(WatchCars, 100, 0); // ten times a second; asked again each time in case the message got lost
            lock (places) foreach (int gone in places.Keys.Except(now).ToList()) places.Remove(gone);
            var ask = new List<int>();
            lock (players)
            {
                connected = now;
                foreach (int gone in players.Keys.Except(now).ToList()) players.Remove(gone);
                ask.AddRange(now.Except(players.Keys));
                // The server drops a kick that arrives while the player is still loading, so repeat it until they are gone.
                foreach (int id in leaving.Keys.ToList()) if (!players.ContainsKey(id) || players[id].Guid != leaving[id]) leaving.Remove(id);
                foreach (var p in players.Values) if (leaving.ContainsKey(p.CarId) || banned(p.Guid)) Send(KickUser, (byte)p.CarId);
            }
            foreach (int i in ask) Send(GetCarInfo, (byte)i);
        }
        public void Kick(int carId)
        {
            lock (players) if (players.ContainsKey(carId)) leaving[carId] = players[carId].Guid;
            Send(KickUser, (byte)carId);
        }
        public List<Player> Players() { lock (players) return players.Values.OrderBy(p => p.CarId).ToList(); }
        public void Dispose() { closed = true; udp.Close(); }
    }

    public class ModItem : Pic
    {
        string size = "...";
        public string Kind { get; set; } // "cars" or "tracks", same as the game's folder names
        public string Id { get; set; }
        public string Name { get; set; }
        public string Folder { get; set; }
        public bool Enabled { get; set; }
        public string Size { get { return size; } set { size = value; Changed("Size"); } }
        public double Fade { get { return Enabled ? 1 : 0.35; } }
        public string StateText { get { return Enabled ? "On" : "Off"; } }
        public string ToggleText { get { return Enabled ? "Turn off" : "Turn on"; } }
    }

    // What was found inside a dropped archive or folder.
    public class Incoming
    {
        public string Temp; // null when the user gave a folder of their own, which is copied and left alone
        public List<ModItem> Mods = new List<ModItem>();
        public List<string> Extras = new List<string>();
        public int Blocked;
    }

    public static class ModStore
    {
        static readonly string[] Kinds = { "cars", "tracks" };
        // Cars and tracks never need these. A mod that has them could be trying to run something.
        static readonly HashSet<string> Programs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".exe", ".dll", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".msi", ".scr", ".com", ".lnk", ".url", ".hta", ".reg" };

        static string On(string game, string kind) { return Path.Combine(game, "content", kind); }
        // Same "off" folders Content Manager uses, so both programs agree on what is turned off.
        static string Off(string game, string kind) { return Path.Combine(game, "content", kind + "-off"); }

        public static bool IsOriginal(string game, string kind, string id) { return Directory.Exists(Path.Combine(game, @"server\content", kind, id)); }

        static bool IsCar(string d)
        {
            // Tracks also have .kn5 files and a data folder, so they have to be ruled out.
            return TrackUis(d).Count == 0 && Directory.GetFiles(d, "*.kn5").Length > 0 && (File.Exists(Path.Combine(d, "data.acd")) || Directory.Exists(Path.Combine(d, "data")));
        }

        static List<string> TrackUis(string d)
        {
            string ui = Path.Combine(d, "ui");
            if (!Directory.Exists(ui)) return new List<string>();
            return new[] { ui }.Concat(Directory.GetDirectories(ui)).Where(x => File.Exists(Path.Combine(x, "ui_track.json"))).ToList();
        }

        static ModItem Describe(string kind, string dir, bool on)
        {
            string id = Path.GetFileName(dir), name, pic;
            if (kind == "cars")
            {
                name = Game.Value(Game.ReadUi(Path.Combine(dir, @"ui\ui_car.json")), "name");
                pic = Game.CarPicture(dir);
            }
            else
            {
                var uis = TrackUis(dir);
                name = uis.Count == 1 ? Game.Value(Game.ReadUi(Path.Combine(uis[0], "ui_track.json")), "name") : "";
                pic = uis.Select(u => Path.Combine(u, "preview.png")).FirstOrDefault(File.Exists);
            }
            // A track with several layouts has no single name, so its folder name is tidied up instead.
            if (name == "") name = System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(id.Replace('_', ' '));
            return new ModItem { Kind = kind, Id = id, Name = name, Folder = dir, Enabled = on, Preview = pic };
        }

        public static List<ModItem> Scan(string game)
        {
            var list = new List<ModItem>();
            foreach (string kind in Kinds)
                foreach (bool on in new[] { true, false })
                {
                    string root = on ? On(game, kind) : Off(game, kind);
                    if (!Directory.Exists(root)) continue;
                    foreach (string d in Directory.GetDirectories(root))
                        if (!IsOriginal(game, kind, Path.GetFileName(d)) && (kind == "cars" ? IsCar(d) : TrackUis(d).Count > 0))
                            list.Add(Describe(kind, d, on));
                }
            return list.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static long Bytes(string dir) { return new DirectoryInfo(dir).EnumerateFiles("*", System.IO.SearchOption.AllDirectories).Sum(f => f.Length); }

        public static string Nice(long bytes)
        {
            double mb = bytes / 1048576.0;
            return mb >= 1024 ? (mb / 1024).ToString("0.0") + " GB" : mb.ToString(mb < 10 ? "0.0" : "0") + " MB";
        }

        public static void SetEnabled(string game, ModItem m, bool on)
        {
            string root = on ? On(game, m.Kind) : Off(game, m.Kind), to = Path.Combine(root, m.Id);
            if (Directory.Exists(to)) throw new IOException("There are two copies of " + m.Id + ". Remove one of them first.");
            Directory.CreateDirectory(root);
            Directory.Move(m.Folder, to);
        }

        public static void Remove(string game, ModItem m)
        {
            if (IsOriginal(game, m.Kind, m.Id)) throw new IOException("This came with the game and can't be removed.");
            FileSystem.DeleteDirectory(m.Folder, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        }

        // Unpacks an archive to a temporary folder (or looks inside a folder) and lists the cars and tracks in it.
        public static Incoming Open(string path, string tempRoot)
        {
            var inc = new Incoming();
            string root = path;
            if (!Directory.Exists(path))
            {
                inc.Temp = root = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                try { Unpack(path, root); }
                catch (Exception) { Clean(inc); throw; }
            }
            Search(new DirectoryInfo(root), Path.GetFileNameWithoutExtension(path), true, inc, 0);
            return inc;
        }

        static void Unpack(string file, string root)
        {
            if (Path.GetExtension(file).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string full = Path.GetFullPath(root) + "\\";
                using (var zip = ZipFile.OpenRead(file))
                    foreach (var e in zip.Entries)
                    {
                        string to = Path.GetFullPath(Path.Combine(root, e.FullName));
                        if (!to.StartsWith(full, StringComparison.OrdinalIgnoreCase)) throw new IOException("This archive tries to write outside its own folder, so it was not opened.");
                        if (e.FullName.EndsWith("/") || e.FullName.EndsWith("\\")) { Directory.CreateDirectory(to); continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(to));
                        e.ExtractToFile(to, true);
                    }
                return;
            }
            // Windows' own tar.exe reads .rar and .7z, and refuses paths that leave the target folder.
            var si = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"), "-xf \"" + file + "\" -C \"" + root + "\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using (var p = Process.Start(si))
            {
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0) throw new IOException("Windows couldn't open this archive. It may have a password or be damaged. (" + err.Trim().Split('\n')[0].Trim() + ")");
            }
        }

        static void Search(DirectoryInfo d, string archiveName, bool top, Incoming inc, int depth)
        {
            if ((d.Attributes & FileAttributes.ReparsePoint) != 0 && !top) return; // never follow links out of the archive
            string kind = IsCar(d.FullName) ? "cars" : TrackUis(d.FullName).Count > 0 && d.GetFiles("*.kn5").Length > 0 ? "tracks" : null;
            if (kind != null)
            {
                var m = Describe(kind, d.FullName, true);
                // Files sitting loose in the archive: the archive's name is the best guess for the folder name.
                if (top && inc.Temp != null) m.Id = Regex.Replace(archiveName, @"[^\w\-.]+", "_").Trim('.', '_');
                if (m.Id != "") inc.Mods.Add(m);
                return;
            }
            if (depth > 8) return;
            foreach (var sub in d.GetDirectories())
            {
                if (new[] { "extension", "driver", "fonts", "apps", "system", "weather", "texture" }.Contains(sub.Name.ToLowerInvariant())) { inc.Extras.Add(sub.Name); continue; }
                Search(sub, archiveName, false, inc, depth + 1);
            }
        }

        public static bool Exists(string game, ModItem m)
        {
            return Directory.Exists(Path.Combine(On(game, m.Kind), m.Id)) || Directory.Exists(Path.Combine(Off(game, m.Kind), m.Id));
        }

        // Puts one found mod into the game. An older copy goes to the Recycle Bin.
        public static void Install(string game, Incoming inc, ModItem m)
        {
            if (IsOriginal(game, m.Kind, m.Id)) throw new IOException(m.Id + " came with the game, so the mod was not allowed to replace it.");
            string to = Path.Combine(On(game, m.Kind), m.Id), part = to + ".installing";
            if (Directory.Exists(part)) Directory.Delete(part, true); // left over from an install that was cut off
            Copy(new DirectoryInfo(m.Folder), part, inc);
            foreach (string old in new[] { to, Path.Combine(Off(game, m.Kind), m.Id) })
                if (Directory.Exists(old)) FileSystem.DeleteDirectory(old, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            Directory.Move(part, to);
        }

        static void Copy(DirectoryInfo from, string to, Incoming inc)
        {
            Directory.CreateDirectory(to);
            foreach (var f in from.GetFiles())
            {
                if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (Programs.Contains(f.Extension)) { inc.Blocked++; continue; }
                f.CopyTo(Path.Combine(to, f.Name), true);
            }
            foreach (var d in from.GetDirectories())
                if ((d.Attributes & FileAttributes.ReparsePoint) == 0) Copy(d, Path.Combine(to, d.Name), inc);
        }

        public static void Clean(Incoming inc)
        {
            if (inc.Temp != null && Directory.Exists(inc.Temp)) Directory.Delete(inc.Temp, true);
        }

        // One zip a friend can drop into this app or Content Manager.
        public static void Pack(List<ModItem> mods, string file, Action<int> percent)
        {
            string part = file + ".part";
            long total = Math.Max(1, mods.Sum(m => Bytes(m.Folder))), done = 0;
            try
            {
                using (var zip = ZipFile.Open(part, ZipArchiveMode.Create))
                    foreach (var m in mods)
                        foreach (var f in new DirectoryInfo(m.Folder).EnumerateFiles("*", System.IO.SearchOption.AllDirectories))
                        {
                            string name = "content/" + m.Kind + "/" + m.Id + f.FullName.Substring(m.Folder.Length).Replace('\\', '/');
                            zip.CreateEntryFromFile(f.FullName, name, CompressionLevel.Fastest);
                            done += f.Length;
                            percent((int)(done * 100 / total));
                        }
                if (File.Exists(file)) File.Delete(file); // the save window already asked about replacing it
                File.Move(part, file);
            }
            finally { if (File.Exists(part)) File.Delete(part); }
        }
    }
}
