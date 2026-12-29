// App updates, passed from friend to friend.
// Every release carries a signature at the end of the .exe, made by build.ps1 with a private key that never leaves the
// maker's PC. An update is only accepted when that signature is right, so it doesn't matter whose PC it came from.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AcHost
{
    public class AppOffer
    {
        public string Version = "";
        public long Bytes;
    }

    public static class Updates
    {
        const string Mark = "ACHSIG01";
        const int SignatureSize = 384;
        const long Biggest = 60 * 1024 * 1024;
        public static string PublicKey = "<RSAKeyValue><Modulus>1gM7xlNuzXkWzQCqNbOSgOGKHSus7B71yYXSGV7x9UPeOHVqVktWUsQizuVeIO2OGqDzpw4pghNvoVRzDHugLnH1GDNqxVFT5cTWJgu72hWKCGaL3SaaWRej+W9KngypW8REkVS1UU/e/64XfIm5s0G3kfVTCxZOviqaTcLDkZaM2x+PjKffWr26daY9mOfTo2F715eJ3gbqTbksLiG0N8sW0AzF2lXUU2PjWTxEOiO0UCxOvRyCys9C0TmfDbDs7r51gGjxCm/t6DGX1dzaBgANQrcayyA2YK6ZMIIG1WePLcUVT+Z52qyS3e+RAtKc98MulVHK8XWx8fMxpJ9LmJG9cKDXsAU58rC7zZqXjjU1UfqSJSwRQoJ5B5CoDtAlc0YDlDnJShLjK0WeDPT08mp7P/KL4e3JXgFa+Rw4kwbM2HNZMNnsEfahQdMu012SPNxatXsK1TgSk0ETzn54ufqJZsQ3FN64/aMLt+ZZhue7BTwtlej7H7yMD5XoBus9</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        public static Version Mine { get { return Assembly.GetExecutingAssembly().GetName().Version; } }
        public static string Nice(Version v) { return v.Major + "." + v.Minor + (v.Build > 0 ? "." + v.Build : ""); }

        // The version inside a properly signed release, or null.
        public static Version Check(string file)
        {
            try
            {
                var info = new FileInfo(file);
                if (info.Length < 1024 || info.Length > Biggest) return null;
                byte[] all = File.ReadAllBytes(file);
                int body = all.Length - SignatureSize - Mark.Length;
                if (Encoding.ASCII.GetString(all, all.Length - Mark.Length, Mark.Length) != Mark) return null;
                byte[] signature = all.Skip(body).Take(SignatureSize).ToArray();
                using (var sha = SHA256.Create())
                using (var rsa = new RSACryptoServiceProvider(new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey }))
                {
                    rsa.FromXmlString(PublicKey);
                    if (!rsa.VerifyHash(sha.ComputeHash(all, 0, body), CryptoConfig.MapNameToOID("SHA256"), signature)) return null;
                }
                var name = AssemblyName.GetAssemblyName(file);
                return name.Name == "AC Server Host" ? name.Version : null;
            }
            catch (Exception) { return null; } // not a program, cut off, or not readable: never an update
        }

        public static AppOffer Ask(string host, int port)
        {
            try
            {
                var o = new JavaScriptSerializer().Deserialize<AppOffer>(Http.Get("http://" + host + ":" + port + "/app", 2000));
                Version v;
                return o != null && Version.TryParse(o.Version, out v) && v > Mine && o.Bytes > 0 && o.Bytes <= Biggest ? o : null;
            }
            catch (Exception) { return null; } // offline, or an older app
        }

        public static void Download(string host, int port, AppOffer o, string file)
        {
            var r = (HttpWebRequest)WebRequest.Create("http://" + host + ":" + port + "/app/download");
            r.Proxy = null; r.Timeout = 20000; r.ReadWriteTimeout = 30000;
            using (var res = r.GetResponse())
            using (var from = res.GetResponseStream())
            using (var to = File.Create(file))
            {
                var buffer = new byte[65536];
                long done = 0;
                int n;
                while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
                {
                    done += n;
                    if (done > o.Bytes) throw new IOException("The update is not what was promised, so it was not installed.");
                    to.Write(buffer, 0, n);
                }
                if (done != o.Bytes) throw new IOException("The connection was cut off. Try again.");
            }
        }

        // Windows lets a running program be renamed, but not overwritten.
        public static void Swap(string app, string fresh)
        {
            string old = Path.Combine(Path.GetDirectoryName(app), Path.GetFileNameWithoutExtension(app) + ".old" + DateTime.Now.ToString("HHmmssfff") + ".exe");
            File.Move(app, old);
            try { File.Move(fresh, app); }
            catch (Exception) { File.Move(old, app); throw; } // put the working version back
        }

        public static void CleanUp(string app)
        {
            foreach (string f in Directory.GetFiles(Path.GetDirectoryName(app), Path.GetFileNameWithoutExtension(app) + ".old*.exe"))
                try { File.Delete(f); } catch (Exception) { } // still closing: next time
        }
    }

    public partial class HostWindow
    {
        public Action<string> Restart = app => Process.Start(new ProcessStartInfo(app, "--updated") { UseShellExecute = true });
        public string UpdateTarget = AppFile; // the self-test points this at a pretend app
        readonly DispatcherTimer updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        AppOffer update;
        Friend updateFrom;
        string later = "";

        void WireUpdates()
        {
            Task.Run(() => Updates.CleanUp(AppFile));
            updateTimer.Tick += async (o, e) => { updateTimer.Interval = TimeSpan.FromMinutes(2); await LookForUpdate(); };
            updateTimer.Start();
            string now = Updates.Nice(Updates.Mine);
            if (set.LastVersion == now) return;
            if (set.LastVersion != "") updatedTo = now;
            set.LastVersion = now;
            if (Agreed) Save();
        }
        string updatedTo;

        // Asks friends' apps which version they have. Only apps that are hosting right now can answer.
        public async Task LookForUpdate()
        {
            if (update != null || !Agreed) return;
            var peers = await Task.Run(() => { try { return FindPeers(); } catch (Exception) { return new Dictionary<string, string>(); } });
            var hosts = set.Friends.Select(f => new Friend { Host = f.Host, Port = f.Port }).Concat(peers.Keys.Where(p => set.Friends.All(f => f.Host != p)).Select(p => new Friend { Host = p })).ToList();
            var all = await Task.WhenAll(hosts.Select(f => Task.Run(() => Updates.Ask(f.Host, f.Port + 1))));
            var best = all.Select((o, i) => new { o, i }).Where(x => x.o != null).OrderByDescending(x => Version.Parse(x.o.Version)).FirstOrDefault();
            if (best == null || best.o.Version == later) return;
            update = best.o;
            updateFrom = hosts[best.i];
            Get<TextBlock>("UpdateText").Text = "Version " + Updates.Nice(Version.Parse(update.Version)) + " of AC Server Host is out. You have " + Updates.Nice(Updates.Mine) + ".";
            Show("UpdateBar", true);
        }

        void UpdateLater() { if (update != null) later = update.Version; update = null; Show("UpdateBar", false); }

        async Task InstallUpdate()
        {
            if (update == null) return;
            if (active != null) { Say("Stop your server first, then update.", Warn); return; }
            var o = update;
            string file = Path.Combine(home, "update.tmp");
            bool ready = false;
            await Work(async () =>
            {
                try
                {
                    await Step(1, "Version " + Updates.Nice(Version.Parse(o.Version)), "Pit stop: getting the new parts...");
                    await Task.Run(() => Updates.Download(updateFrom.Host, updateFrom.Port + 1, o, file));
                    await Step(3, "Version " + Updates.Nice(Version.Parse(o.Version)), "Inspecting them...");
                    var v = await Task.Run(() => Updates.Check(file));
                    if (v == null || v != Version.Parse(o.Version) || v <= Updates.Mine)
                    {
                        UpdateLater();
                        throw new IOException("That update isn't a real AC Server Host release, so it was not installed. Your app is unchanged.");
                    }
                    await Step(5, "Version " + Updates.Nice(v), "Bolting them on...");
                    await Task.Run(() => Updates.Swap(UpdateTarget, file));
                    ready = true;
                    await GreenFlag("Restarting...");
                }
                finally { if (File.Exists(file)) File.Delete(file); }
            });
            if (!ready) return;
            Restart(UpdateTarget);
            closeNow = true;
            Win.Close();
        }
    }
}
