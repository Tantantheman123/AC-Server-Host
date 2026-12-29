// Engine for AC Server Host: finds content, writes config, runs acServer.exe,
// opens router ports (UPnP) and builds Content Manager join links.
// C# 5 only: this is compiled with the csc.exe that ships with Windows.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AcHost
{
    public class Track : Pic
    {
        public string Id { get; set; }
        public string Layout { get; set; }
        public string Name { get; set; }
        public int Pits { get; set; }
        public bool IsMod { get; set; }
        public string Key { get { return Id + "/" + Layout; } }
        public string Detail { get { return Pits + " spots" + (IsMod ? "  |  mod" : ""); } }
    }

    public class Car : Pic
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsMod { get; set; }
        public bool Picked { get; set; }
        public string Detail { get { return Id + (IsMod ? "  |  mod" : ""); } }
    }

    // One saved favorite: everything needed to start a server. The name is also the server name.
    public class Setup
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string ServerName = "Drift with friends";
        public string Password = "";
        public string TrackKey = "port_orchard_drift/";
        public List<string> Cars = new List<string>();
        public int Slots = 8;
        public bool RaceMode = false;
        public int Minutes = 120;
        public int Laps = 5;
        public int Hour = 13;
        public string Weather = "3_clear";
        public int Damage = 0;

        public Setup Copy()
        {
            var c = (Setup)MemberwiseClone();
            c.Cars = new List<string>(Cars);
            return c;
        }

        // The same setup on another track, trimmed to what that track has room for.
        public Setup On(Track t)
        {
            var c = Copy();
            c.TrackKey = t.Key;
            c.Slots = Math.Min(Slots, t.Pits);
            c.Cars = c.Cars.Take(c.Slots).ToList();
            return c;
        }
    }

    public class Ban
    {
        public string Guid { get; set; }
        public string Name { get; set; }
    }

    public class Settings
    {
        public string GameDir = "";
        public string AdminPassword = "";
        public bool PublicList = false;
        public bool OpenRouter = true;
        public int GamePort = 9600;
        public int HttpPort = 8081;
        public List<Setup> Setups = null;
        public bool ExamplesAdded = false; // so deleted examples stay deleted
        public List<Ban> Bans = new List<Ban>();
        public List<Friend> Friends = new List<Friend>();
        public List<string> SharedMods = new List<string> { "tracks/port_orchard_drift" }; // friends may download these
        public int TermsAgreed = 0; // which edition of the terms was agreed to
        public string TermsAgreedOn = "";
        public bool Voice = true, HostVoice = true, OpenMic = false;
        public string TalkButton = "K86", Mic = "", Speaker = ""; // K86 is V; empty means Windows' default device
        public bool GameOverlay = true, ShowTalkers = true;
        public string MenuButton = "K45"; // Insert
        public int TalkersCorner = 0, TalkersSize = 100, TalkersOpacity = 100, TalkersLinger = 5; // linger in tenths of a second
        public int TalkersX = -1, TalkersY = -1, MenuX = -1, MenuY = -1, MenuSize = 100; // places in thousandths of the screen, -1 is the usual place
        public bool TalkerNames = true, TalkersMe = true, TalkersAll = false;
        public int VoiceVolume = 100, VoiceGate = 40, VoiceRange = 100;
        public string LastVersion = ""; // version that ran last, to tell when an update went in

        public static Settings Load(string file)
        {
            Settings s = null;
            var js = new JavaScriptSerializer();
            try
            {
                if (File.Exists(file))
                {
                    string json = File.ReadAllText(file);
                    s = js.Deserialize<Settings>(json);
                    // Version 1 kept a single setup at the top level.
                    if (s != null && s.Setups == null) s.Setups = new List<Setup> { js.Deserialize<Setup>(json) };
                }
            }
            catch (Exception) // unreadable settings: keep a copy and start from defaults
            {
                s = null;
                File.Copy(file, file + ".bad", true);
            }
            if (s == null) s = new Settings();
            if (s.Bans == null) s.Bans = new List<Ban>();
            if (s.Friends == null) s.Friends = new List<Friend>();
            if (s.SharedMods == null) s.SharedMods = new List<string>();
            s.SharedMods = s.SharedMods.Distinct().ToList();
            if (string.IsNullOrEmpty(s.AdminPassword)) s.AdminPassword = Guid.NewGuid().ToString("N").Substring(0, 12);
            return s;
        }

        // Written to a second file first, so a crash can't leave half a settings file.
        public void Save(string file)
        {
            File.WriteAllText(file + ".new", new JavaScriptSerializer().Serialize(this));
            if (File.Exists(file)) File.Replace(file + ".new", file, null); else File.Move(file + ".new", file);
        }
    }
    public static class Game
    {
        public static string Find()
        {
            string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (steam == null) return null;
            var roots = new List<string> { steam.Replace('/', '\\') };
            string vdf = Path.Combine(roots[0], @"steamapps\libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    roots.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            return roots.Select(r => Path.Combine(r, @"steamapps\common\assettocorsa")).FirstOrDefault(IsValid);
        }

        public static bool IsValid(string dir)
        {
            return !string.IsNullOrEmpty(dir) && File.Exists(ServerExe(dir)) && Directory.Exists(Path.Combine(dir, @"content\cars"));
        }

        public static string ServerExe(string game) { return Path.Combine(game, @"server\acServer.exe"); }

        // Many ui_*.json files are not valid JSON (raw line breaks), so single values are picked out by pattern.
        internal static string Value(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"?((?:\\\\.|[^\"\\\\,\\r\\n])*(?:,(?=[^\"\\r\\n]*\")[^\"\\r\\n]*)?)");
            return m.Success ? Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1").Trim() : "";
        }

        internal static string ReadUi(string file) { return File.Exists(file) ? File.ReadAllText(file) : ""; }

        public static List<Track> Tracks(string game)
        {
            var list = new List<Track>();
            foreach (string dir in Directory.GetDirectories(Path.Combine(game, @"content\tracks")))
            {
                string id = Path.GetFileName(dir), ui = Path.Combine(dir, "ui");
                if (!Directory.Exists(ui)) continue;
                if (File.Exists(Path.Combine(ui, "ui_track.json"))) AddTrack(list, game, dir, id, "", ui);
                foreach (string lay in Directory.GetDirectories(ui))
                    if (File.Exists(Path.Combine(lay, "ui_track.json")))
                        AddTrack(list, game, dir, id, Path.GetFileName(lay), lay);
            }
            return list.OrderByDescending(t => t.Id == "port_orchard_drift").ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static void AddTrack(List<Track> list, string game, string dir, string id, string layout, string ui)
        {
            if (!File.Exists(Path.Combine(dir, layout, @"data\surfaces.ini"))) return; // not installed or DLC not owned
            string json = ReadUi(Path.Combine(ui, "ui_track.json"));
            string name = Value(json, "name");
            var pits = Regex.Match(Value(json, "pitboxes"), @"\d+");
            string preview = Path.Combine(ui, "preview.png");
            list.Add(new Track
            {
                Id = id,
                Layout = layout,
                Name = name == "" ? id + (layout == "" ? "" : " " + layout) : name,
                Pits = pits.Success ? Math.Max(1, Math.Min(99, int.Parse(pits.Value))) : 10,
                Preview = File.Exists(preview) ? preview : null,
                IsMod = !Directory.Exists(Path.Combine(game, @"server\content\tracks", id))
            });
        }

        public static List<Car> Cars(string game)
        {
            var list = new List<Car>();
            foreach (string dir in Directory.GetDirectories(Path.Combine(game, @"content\cars")))
            {
                // DLC you do not own leaves a folder with no model or skins.
                if (Directory.GetFiles(dir, "*.kn5").Length == 0) continue;
                if (!File.Exists(Path.Combine(dir, "data.acd")) && !Directory.Exists(Path.Combine(dir, "data"))) continue;
                string id = Path.GetFileName(dir);
                string name = Value(ReadUi(Path.Combine(dir, @"ui\ui_car.json")), "name");
                list.Add(new Car
                {
                    Id = id,
                    Name = name == "" ? id : name,
                    Preview = CarPicture(dir),
                    IsMod = !Directory.Exists(Path.Combine(game, @"server\content\cars", id))
                });
            }
            return list.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static string CarPicture(string dir)
        {
            string skins = Path.Combine(dir, "skins");
            return !Directory.Exists(skins) ? null
                : Directory.GetDirectories(skins).Select(s => Path.Combine(s, "preview.jpg")).FirstOrDefault(File.Exists);
        }

        public static List<string> Skins(string game, string car)
        {
            string dir = Path.Combine(game, @"content\cars", car, "skins");
            return Directory.Exists(dir) ? Directory.GetDirectories(dir).Select(Path.GetFileName).ToList() : new List<string>();
        }

        public static List<string> Weathers(string game)
        {
            string dir = Path.Combine(game, @"content\weather");
            return Directory.Exists(dir) ? Directory.GetDirectories(dir).Select(Path.GetFileName).ToList() : new List<string> { "3_clear" };
        }
    }

    public static class Config
    {
        static string Clean(string s) { return Regex.Replace(s ?? "", @"[\r\n\[\]=;]", " ").Trim(); }

        // Returns a plain-language problem, or null when the choices work.
        public static string Check(Setup s, Track track)
        {
            if (track == null) return "This setup's track isn't installed or is turned off. Pick another track.";
            if (s.Cars.Count == 0) return "Pick at least one car.";
            if (s.Slots > track.Pits) return "This track only has " + track.Pits + " spots. Lower the player count.";
            if (s.Cars.Count > s.Slots) return "You picked " + s.Cars.Count + " cars but only " + s.Slots + " player spots. Raise the spots or pick fewer cars.";
            return null;
        }

        // Writes a private server folder. The game's own server folder is never changed.
        public static void Write(string game, string dir, Settings g, Setup s, Track track, int controlPort, int replyPort)
        {
            foreach (string d in new[] { "cfg", "results", "logs", "setups", @"system\data" })
                Directory.CreateDirectory(Path.Combine(dir, d));
            string content = Path.Combine(dir, "content");
            if (Directory.Exists(content)) Directory.Delete(content, true);

            CopyFile(Path.Combine(game, @"server\system\data\surfaces.ini"), Path.Combine(dir, @"system\data\surfaces.ini"));
            string trackFrom = Path.Combine(game, @"content\tracks", track.Id), trackTo = Path.Combine(content, "tracks", track.Id);
            foreach (string f in new[] { "surfaces.ini", "drs_zones.ini" })
                CopyFile(Path.Combine(trackFrom, track.Layout, "data", f), Path.Combine(trackTo, track.Layout, "data", f));
            string models = track.Layout == "" ? "models.ini" : "models_" + track.Layout + ".ini";
            CopyFile(Path.Combine(trackFrom, models), Path.Combine(trackTo, models));
            foreach (string car in s.Cars)
                CopyFile(Path.Combine(game, @"content\cars", car, "data.acd"), Path.Combine(content, "cars", car, "data.acd"));
            File.WriteAllLines(Path.Combine(dir, "blacklist.txt"), g.Bans.Select(b => b.Guid));

            var u = new UTF8Encoding(false);
            File.WriteAllText(Path.Combine(dir, @"cfg\server_cfg.ini"), ServerIni(g, s, track, controlPort, replyPort), u);
            File.WriteAllText(Path.Combine(dir, @"cfg\entry_list.ini"), EntryIni(game, s), u);
        }

        static void CopyFile(string from, string to)
        {
            if (!File.Exists(from)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            File.Copy(from, to, true);
        }

        static string ServerIni(Settings g, Setup s, Track t, int controlPort, int replyPort)
        {
            bool race = s.RaceMode;
            var b = new StringBuilder();
            Action<string, object> kv = (k, v) => b.Append(k).Append('=').Append(v).Append("\r\n");
            b.Append("[SERVER]\r\n");
            kv("NAME", Clean(s.ServerName));
            kv("CARS", string.Join(";", s.Cars));
            kv("CONFIG_TRACK", t.Layout);
            kv("TRACK", t.Id);
            kv("SUN_ANGLE", -80); // 8 AM. The patch adds this to the time below, so it must stay here. See PatchWeather.
            kv("PASSWORD", Clean(s.Password));
            kv("ADMIN_PASSWORD", Clean(g.AdminPassword));
            kv("UDP_PORT", g.GamePort);
            kv("TCP_PORT", g.GamePort);
            kv("HTTP_PORT", g.HttpPort);
            kv("PICKUP_MODE_ENABLED", 1);
            kv("LOOP_MODE", 1);
            kv("SLEEP_TIME", 1);
            kv("CLIENT_SEND_INTERVAL_HZ", 18);
            kv("SEND_BUFFER_SIZE", 0);
            kv("RECV_BUFFER_SIZE", 0);
            kv("RACE_OVER_TIME", 180);
            kv("RESULT_SCREEN_TIME", 30);
            kv("KICK_QUORUM", 85);
            kv("VOTING_QUORUM", 80);
            kv("VOTE_DURATION", 20);
            kv("BLACKLIST_MODE", 0); // a kicked player may come back; bans are kept by this app
            kv("MAX_CONTACTS_PER_KM", -1);
            kv("FUEL_RATE", race ? 100 : 0);
            kv("DAMAGE_MULTIPLIER", s.Damage);
            kv("TYRE_WEAR_RATE", race ? 100 : 0);
            kv("ALLOWED_TYRES_OUT", race ? 2 : -1);
            kv("ABS_ALLOWED", 1);
            kv("TC_ALLOWED", 1);
            kv("STABILITY_ALLOWED", 0);
            kv("AUTOCLUTCH_ALLOWED", 1);
            kv("TYRE_BLANKETS_ALLOWED", 1);
            kv("FORCE_VIRTUAL_MIRROR", 0);
            kv("REGISTER_TO_LOBBY", g.PublicList ? 1 : 0);
            kv("MAX_CLIENTS", s.Slots);
            kv("UDP_PLUGIN_LOCAL_PORT", controlPort);
            kv("UDP_PLUGIN_ADDRESS", controlPort == 0 ? "" : "127.0.0.1:" + replyPort);
            kv("AUTH_PLUGIN_ADDRESS", "");
            kv("LEGAL_TYRES", "");
            b.Append("\r\n[PRACTICE]\r\n");
            kv("NAME", race ? "Practice" : "Drift");
            kv("TIME", race ? 10 : s.Minutes);
            kv("IS_OPEN", 1);
            if (race)
            {
                b.Append("\r\n[QUALIFY]\r\n"); kv("NAME", "Qualify"); kv("TIME", 10); kv("IS_OPEN", 1);
                b.Append("\r\n[RACE]\r\n"); kv("NAME", "Race"); kv("LAPS", s.Laps); kv("WAIT_TIME", 60); kv("IS_OPEN", 1);
            }
            b.Append("\r\n[DYNAMIC_TRACK]\r\n");
            kv("SESSION_START", 98); kv("RANDOMNESS", 0); kv("SESSION_TRANSFER", 100); kv("LAP_GAIN", 10);
            b.Append("\r\n[WEATHER_0]\r\n");
            kv("GRAPHICS", PatchWeather(s));
            kv("BASE_TEMPERATURE_AMBIENT", 20); kv("BASE_TEMPERATURE_ROAD", 6);
            kv("VARIATION_AMBIENT", 1); kv("VARIATION_ROAD", 1);
            return b.ToString();
        }

        // Weather folder, patch weather type, time in seconds after midnight, speed, date.
        // Measured in the game (patch 0.3.1): clock = date + time + (hour of SUN_ANGLE - 8). With the sun angle at 8 AM
        // the clock is exactly the time asked for, in every time zone. The date is fixed so the sun is always the same.
        static string PatchWeather(Setup s)
        {
            var types = new Dictionary<string, int> { { "1", 20 }, { "2", 21 }, { "3", 15 }, { "4", 16 }, { "5", 17 }, { "6", 18 }, { "7", 19 } };
            int type;
            if (!types.TryGetValue(s.Weather.Split('_')[0], out type)) type = 15; // clear
            return s.Weather + "_type=" + type + "_time=" + s.Hour * 3600 + "_mult=1_start=1790035200"; // 22 September 2026: day and night are about equally long
        }

        static string EntryIni(string game, Setup s)
        {
            var b = new StringBuilder();
            var skins = s.Cars.ToDictionary(c => c, c => Game.Skins(game, c));
            for (int i = 0; i < s.Slots; i++)
            {
                string car = s.Cars[i % s.Cars.Count];
                var sk = skins[car];
                b.Append("[CAR_" + i + "]\r\nMODEL=" + car + "\r\nSKIN=" + (sk.Count == 0 ? "" : sk[(i / s.Cars.Count) % sk.Count])
                    + "\r\nSPECTATOR_MODE=0\r\nDRIVERNAME=\r\nTEAM=\r\nGUID=\r\nBALLAST=0\r\nRESTRICTOR=0\r\n\r\n");
            }
            return b.ToString();
        }
    }

    public class ServerStatus
    {
        public string Name = "";
        public int Max, SecondsLeft, SunAngle;
        public List<int> Connected = new List<int>(); // car numbers with a player in them
    }

    // Runs acServer.exe. The job object makes Windows stop the server if this app dies, so it can't be left behind.
    public class ServerProcess
    {
        Process proc;
        IntPtr job = IntPtr.Zero;
        public event Action<string> Line;
        public event Action<int> Exited;

        public bool Running { get { return proc != null && !proc.HasExited; } }

        public void Start(string exe, string dir)
        {
            var p = new Process();
            p.StartInfo = new ProcessStartInfo(exe)
            {
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            DataReceivedEventHandler onLine = (o, e) => { var h = Line; if (e.Data != null && h != null) h(e.Data); };
            p.OutputDataReceived += onLine;
            p.ErrorDataReceived += onLine;
            p.EnableRaisingEvents = true;
            p.Exited += (o, e) => { var h = Exited; if (h != null) h(p.ExitCode); };
            p.Start();
            proc = p;
            if (job == IntPtr.Zero) job = Native.KillOnCloseJob();
            Native.AssignProcessToJobObject(job, p.Handle);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
        }

        public void Stop()
        {
            if (!Running) return;
            try { proc.Kill(); proc.WaitForExit(3000); }
            catch (InvalidOperationException) { } // it ended by itself in between
        }

        public static ServerStatus Query(int httpPort)
        {
            var js = new JavaScriptSerializer();
            string root = "http://127.0.0.1:" + httpPort + "/";
            var info = (Dictionary<string, object>)js.DeserializeObject(Http.Get(root + "INFO", 2000));
            var st = new ServerStatus
            {
                Name = Convert.ToString(info["name"]),
                Max = Convert.ToInt32(info["maxclients"]),
                SunAngle = Convert.ToInt32(info["timeofday"]),
                SecondsLeft = Convert.ToInt32(info["timeleft"])
            };
            var cars = (Dictionary<string, object>)js.DeserializeObject(Http.Get(root + "JSON%7C0", 2000));
            int n = 0;
            foreach (Dictionary<string, object> c in (object[])cars["Cars"])
            {
                if (Convert.ToBoolean(c["IsConnected"])) st.Connected.Add(n);
                n++;
            }
            return st;
        }
    }

    static class Native
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, IntPtr info, uint len);
        [DllImport("kernel32.dll")] public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr proc);

        public static IntPtr KillOnCloseJob()
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            // JOBOBJECT_EXTENDED_LIMIT_INFORMATION: 144 bytes on x64, LimitFlags at offset 16.
            IntPtr mem = Marshal.AllocHGlobal(144);
            for (int i = 0; i < 144; i++) Marshal.WriteByte(mem, i, 0);
            Marshal.WriteInt32(mem, 16, 0x2000); // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            SetInformationJobObject(job, 9, mem, 144);
            Marshal.FreeHGlobal(mem);
            return job;
        }
    }

    static class Http
    {
        public static string Get(string url, int timeout) { return Send(url, timeout, null, null); }

        public static string Send(string url, int timeout, string soapAction, string body)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.Timeout = timeout; r.ReadWriteTimeout = timeout; r.Proxy = null;
            if (body != null)
            {
                byte[] data = Encoding.UTF8.GetBytes(body);
                r.Method = "POST";
                r.ContentType = "text/xml; charset=\"utf-8\"";
                r.Headers["SOAPAction"] = soapAction;
                using (var s = r.GetRequestStream()) s.Write(data, 0, data.Length);
            }
            using (var res = r.GetResponse())
            using (var sr = new StreamReader(res.GetResponseStream())) return sr.ReadToEnd();
        }
    }

    public static class Net
    {
        public static bool PortsFree(int gamePort, int httpPort)
        {
            var p = IPGlobalProperties.GetIPGlobalProperties();
            return !p.GetActiveTcpListeners().Any(e => e.Port == gamePort || e.Port == httpPort)
                && !p.GetActiveUdpListeners().Any(e => e.Port == gamePort);
        }

        static bool InRange(IPAddress ip, byte a, int bLow, int bHigh)
        {
            byte[] x = ip.GetAddressBytes();
            return x.Length == 4 && x[0] == a && x[1] >= bLow && x[1] <= bHigh;
        }

        // Addresses that cannot be reached from the internet (home networks, or a provider sharing one address: CGNAT).
        public static bool IsPrivate(IPAddress ip)
        {
            return InRange(ip, 10, 0, 255) || InRange(ip, 172, 16, 31) || InRange(ip, 192, 168, 168) || InRange(ip, 100, 64, 127) || InRange(ip, 0, 0, 255);
        }

        // CGNAT: the provider puts many homes behind one address, so port forwarding cannot work.
        public static bool IsProviderShared(IPAddress ip) { return InRange(ip, 100, 64, 127); }

        static IEnumerable<NetworkInterface> Up()
        {
            return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up);
        }

        public static IPAddress Lan()
        {
            return Up().Where(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !InRange(a, 100, 64, 127));
        }

        public static IPAddress PretendTailscale; // only set by the self-test

        // This PC's Tailscale address, or null when Tailscale is missing or turned off.
        public static IPAddress Tailscale()
        {
            if (PretendTailscale != null) return PretendTailscale;
            return Up().Where(n => (n.Name + n.Description).IndexOf("tailscale", StringComparison.OrdinalIgnoreCase) >= 0)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
                .FirstOrDefault(a => InRange(a, 100, 64, 127));
        }

        // Asks a public service which address this connection has. Nothing else is sent.
        public static IPAddress PublicIp()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            IPAddress ip;
            try { return IPAddress.TryParse(Http.Get("https://api.ipify.org", 5000).Trim(), out ip) ? ip : null; }
            catch (WebException) { return null; }
        }
    }

    public static class Links
    {
        // Clickable in Discord etc. The password is left out on purpose: this link passes through a website.
        public static string Web(string ip, int httpPort)
        {
            return "https://acstuff.club/s/q:race/online/join?ip=" + ip + "&httpPort=" + httpPort;
        }

        // Opens Content Manager directly on this PC.
        public static string Direct(string ip, int httpPort, string password)
        {
            return "acmanager://race/online/join?ip=" + ip + "&httpPort=" + httpPort
                + (string.IsNullOrEmpty(password) ? "" : "&plainPassword=" + Uri.EscapeDataString(password));
        }

        public static bool ContentManagerReady()
        {
            using (var k = Registry.ClassesRoot.OpenSubKey(@"acmanager\shell\open\command")) return k != null;
        }
    }

    public static class Firewall
    {
        // True when Windows lets other PCs reach the server on the current network type.
        public static bool Allowed(string exe, int gamePort, int httpPort)
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2"));
            int profile = policy.CurrentProfileTypes;
            // Tailscale can count as a different network type than the home network, so every active type must be covered.
            int game = 0, game2 = 0, http = 0;
            foreach (dynamic r in policy.Rules)
            {
                string app = r.ApplicationName as string;
                if (app == null || !string.Equals(app, exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (!(bool)r.Enabled || (int)r.Direction != 1 || ((int)r.Profiles & profile) == 0) continue;
                if ((int)r.Action == 0) return false; // a block rule always wins
                // The server's control channel listens on every network. A rule for all ports would let
                // other people send kick commands, so only the ports players need may be open.
                string ports = r.LocalPorts as string;
                if (string.IsNullOrEmpty(ports) || ports == "*") return false;
                var open = ports.Split(',');
                int proto = r.Protocol, profiles = r.Profiles;
                if (proto == 6 && open.Contains(gamePort.ToString())) game |= profiles;
                if (proto == 17 && open.Contains(gamePort.ToString())) game2 |= profiles;
                if (proto == 6 && open.Contains(httpPort.ToString())) http |= profiles;
            }
            return (game & game2 & http & profile) == profile;
        }

        // Shows the Windows admin prompt. Replaces any old rules for acServer.exe with one that allows it.
        // Same check for this app itself, which sends the mods.
        public static bool AppAllowed(string app, int port, int voicePort)
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2"));
            int profile = policy.CurrentProfileTypes, open = 0, voice = 0;
            foreach (dynamic r in policy.Rules)
            {
                string file = r.ApplicationName as string;
                if (file == null || !string.Equals(file, app, StringComparison.OrdinalIgnoreCase)) continue;
                if (!(bool)r.Enabled || (int)r.Direction != 1 || ((int)r.Profiles & profile) == 0) continue;
                if ((int)r.Action == 0) return false;
                string ports = r.LocalPorts as string;
                if ((int)r.Protocol == 6 && ports != null && ports.Split(',').Contains(port.ToString())) open |= (int)r.Profiles;
                if ((int)r.Protocol == 17 && ports != null && ports.Split(',').Contains(voicePort.ToString())) voice |= (int)r.Profiles;
            }
            return (open & voice & profile) == profile;
        }

        public static bool Allow(string exe, int gamePort, int httpPort, string app, int sharePort, int voicePort)
        {
            string q = "\"" + exe + "\"";
            string add = " & netsh advfirewall firewall add rule name=\"AC Server Host\" dir=in action=allow program=" + q + " enable=yes profile=any protocol=";
            var si = new ProcessStartInfo("cmd.exe", "/c \"netsh advfirewall firewall delete rule name=all program=" + q
                + add + "TCP localport=" + gamePort + "," + httpPort + add + "UDP localport=" + gamePort
                + " & netsh advfirewall firewall delete rule name=all program=\"" + app + "\""
                + " & netsh advfirewall firewall add rule name=\"AC Server Host mods\" dir=in action=allow program=\"" + app + "\" enable=yes profile=any protocol=TCP localport=" + sharePort
                + " & netsh advfirewall firewall add rule name=\"AC Server Host voice\" dir=in action=allow program=\"" + app + "\" enable=yes profile=any protocol=UDP localport=" + voicePort + "\"")
            { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
            try { using (var p = Process.Start(si)) { p.WaitForExit(20000); } }
            catch (System.ComponentModel.Win32Exception) { return false; } // the user said no
            return Allowed(exe, gamePort, httpPort);
        }
    }

    // Minimal UPnP client: asks the router to forward ports, and to remove them again.
    public class Router
    {
        string control, service;
        IPAddress lan;

        public static Router Find(IPAddress lan)
        {
            if (lan == null) return null;
            using (var udp = new UdpClient(new IPEndPoint(lan, 0)))
            {
                udp.Client.ReceiveTimeout = 700;
                var to = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
                foreach (string st in new[] { "urn:schemas-upnp-org:device:InternetGatewayDevice:1", "urn:schemas-upnp-org:device:InternetGatewayDevice:2" })
                {
                    byte[] q = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: " + st + "\r\n\r\n");
                    udp.Send(q, q.Length, to);
                }
                DateTime end = DateTime.UtcNow.AddSeconds(4);
                var seen = new HashSet<string>();
                while (DateTime.UtcNow < end)
                {
                    try
                    {
                        IPEndPoint from = null;
                        string reply = Encoding.ASCII.GetString(udp.Receive(ref from));
                        var m = Regex.Match(reply, @"^LOCATION:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                        Uri loc;
                        if (!m.Success || !Uri.TryCreate(m.Groups[1].Value, UriKind.Absolute, out loc)) continue;
                        if (loc.Host != from.Address.ToString() || !seen.Add(loc.AbsoluteUri)) continue; // only trust a device describing itself
                        var r = Describe(loc, lan);
                        if (r != null) return r;
                    }
                    catch (SocketException) { }
                    catch (WebException) { }
                }
            }
            return null;
        }

        static Router Describe(Uri loc, IPAddress lan)
        {
            string xml = Http.Get(loc.AbsoluteUri, 3000);
            foreach (Match m in Regex.Matches(xml, @"<service>(.*?)</service>", RegexOptions.Singleline))
            {
                var type = Regex.Match(m.Groups[1].Value, @"<serviceType>\s*(urn:schemas-upnp-org:service:WAN(?:IP|PPP)Connection:\d)\s*</serviceType>");
                var ctl = Regex.Match(m.Groups[1].Value, @"<controlURL>\s*(.*?)\s*</controlURL>");
                if (!type.Success || !ctl.Success) continue;
                var url = new Uri(loc, WebUtility.HtmlDecode(ctl.Groups[1].Value));
                if (url.Host != loc.Host) continue;
                return new Router { control = url.AbsoluteUri, service = type.Groups[1].Value, lan = lan };
            }
            return null;
        }

        string Call(string action, string args)
        {
            string body = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:"
                + action + " xmlns:u=\"" + service + "\">" + args + "</u:" + action + "></s:Body></s:Envelope>";
            return Http.Send(control, 4000, "\"" + service + "#" + action + "\"", body);
        }

        public IPAddress ExternalIp()
        {
            IPAddress ip;
            try
            {
                var m = Regex.Match(Call("GetExternalIPAddress", ""), @"<NewExternalIPAddress>\s*([\d.]+)");
                return m.Success && IPAddress.TryParse(m.Groups[1].Value, out ip) ? ip : null;
            }
            catch (WebException) { return null; }
        }

        public bool Open(int port, string proto)
        {
            try
            {
                Call("AddPortMapping", "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + port + "</NewExternalPort><NewProtocol>" + proto
                    + "</NewProtocol><NewInternalPort>" + port + "</NewInternalPort><NewInternalClient>" + lan
                    + "</NewInternalClient><NewEnabled>1</NewEnabled><NewPortMappingDescription>AC Server Host</NewPortMappingDescription><NewLeaseDuration>0</NewLeaseDuration>");
                return true;
            }
            catch (WebException) { return false; }
        }

        public void Close(int port, string proto)
        {
            try { Call("DeletePortMapping", "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + port + "</NewExternalPort><NewProtocol>" + proto + "</NewProtocol>"); }
            catch (WebException) { } // router already dropped it
        }
    }
}
