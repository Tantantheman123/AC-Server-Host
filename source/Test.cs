// Self-test: runs the real window off screen against the real game files and acServer.exe,
// checks the results and saves pictures. Mod installs and removals only touch a pretend game folder.
// Never changes the router, the firewall or the real game folder.
//   SelfTest.exe <folder> tracks | window | mods | friends | share | voice    (and "live", which waits for the real game to join)
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AcHost
{
    // Speaks just enough of the game's join protocol to show up as a connected player.
    class PretendPlayer : IDisposable
    {
        readonly TcpClient tcp = new TcpClient();
        readonly UdpClient udp = new UdpClient(0);
        readonly int port;
        public volatile int slot; // the server picks it; a rejoining player can get another one
        byte[] last = new byte[0];
        public byte Reply;

        static byte[] Str(string s, Encoding e, int width) { var b = e.GetBytes(s); return new[] { (byte)(b.Length / width) }.Concat(b).ToArray(); }

        public PretendPlayer(int port, string guid, string name, string car, string password, int slot)
        {
            this.port = port; this.slot = slot;
            tcp.Connect("127.0.0.1", port);
            tcp.ReceiveTimeout = 4000;
            var body = new byte[] { 0x3D }.Concat(BitConverter.GetBytes((ushort)202)).Concat(Str(guid, Encoding.UTF8, 1)).Concat(Str(name, Encoding.UTF32, 4))
                .Concat(Str("", Encoding.UTF8, 1)).Concat(Str("USA", Encoding.UTF8, 1)).Concat(Str(car, Encoding.UTF8, 1)).Concat(Str(password, Encoding.UTF8, 1)).ToArray();
            var s = tcp.GetStream();
            s.Write(BitConverter.GetBytes((ushort)body.Length), 0, 2);
            s.Write(body, 0, body.Length);
            Reply = Next(s);
            tcp.ReceiveTimeout = 0;
            // Like the real game: leave when the server says so.
            new Thread(() => { while (Next(s) != 0) if (last.Length > 1 && last[0] == 0x68 && last[1] == this.slot) { KickedOut = true; tcp.Close(); } }) { IsBackground = true }.Start();
        }

        // The rest of joining: file checksums, then the first position updates.
        public void FinishLoading(string serverDir, string track, string car)
        {
            var s = tcp.GetStream();
            udp.Connect("127.0.0.1", port);
            udp.Send(new byte[] { 0x4E, (byte)slot }, 2);
            var sums = new List<byte> { 0x44 };
            using (var md5 = System.Security.Cryptography.MD5.Create())
                foreach (string f in new[] { @"system\data\surfaces.ini", @"content\tracks\" + track + @"\data\surfaces.ini", @"content\cars\" + car + @"\data.acd" })
                    sums.AddRange(md5.ComputeHash(File.ReadAllBytes(Path.Combine(serverDir, f))));
            s.Write(BitConverter.GetBytes((ushort)sums.Count), 0, 2);
            s.Write(sums.ToArray(), 0, sums.Count);
            Thread.Sleep(200);
            for (byte i = 1; i < 4; i++) { var move = new byte[61]; move[0] = 0x46; move[1] = i; udp.Send(move, move.Length); Thread.Sleep(50); }
        }

        public volatile bool KickedOut;

        // Reads one message and returns its type, or 0 when the connection is gone.
        byte Next(NetworkStream s)
        {
            try
            {
                var size = Read(s, 2);
                last = Read(s, BitConverter.ToUInt16(size, 0));
                return last[0];
            }
            catch (IOException) { return 0; }
            catch (ObjectDisposedException) { return 0; }
        }

        static byte[] Read(NetworkStream s, int count)
        {
            var b = new byte[count];
            for (int n = 0; n < count; ) { int r = s.Read(b, n, count - n); if (r == 0) throw new IOException("closed"); n += r; }
            return b;
        }

        byte moves = 10;
        public void Move(float x, float y, float z)
        {
            var m = new byte[61];
            m[0] = 0x46; m[1] = moves++;
            BitConverter.GetBytes((uint)(5000 + moves * 100)).CopyTo(m, 2);
            BitConverter.GetBytes(x).CopyTo(m, 6); BitConverter.GetBytes(y).CopyTo(m, 10); BitConverter.GetBytes(z).CopyTo(m, 14);
            udp.Send(m, m.Length);
        }

        public void Dispose() { tcp.Close(); udp.Close(); }
    }

    public static class TestProgram
    {
        static int bad;
        static string home, game;
        static void Check(bool ok, string what) { if (!ok) Interlocked.Increment(ref bad); Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what); }

        static void Shot(Window w, string name)
        {
            w.UpdateLayout();
            var r = new RenderTargetBitmap((int)w.ActualWidth, (int)w.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            r.Render(w);
            var e = new PngBitmapEncoder();
            e.Frames.Add(BitmapFrame.Create(r));
            using (var f = File.Create(Path.Combine(home, name + ".png"))) e.Save(f);
        }

        [STAThread]
        public static int Main(string[] args)
        {
            home = Path.Combine(args[0], args[1]);
            Directory.CreateDirectory(home);
            game = Game.Find();
            if (args[1] == "tracks") Tracks();
            else if (args[1] == "voice") Voices();
            else
            {
                if (args[1] == "mods" || args[1] == "share") MakeGame();
                else File.WriteAllText(Path.Combine(home, "settings.json"), // a version 1 file, as on the real PC
                    (args[1] == "window" ? "{" : "{\"TermsAgreed\":" + Terms.Edition + ",") + "\"GameDir\":\"\",\"ServerName\":\"Drift with friends\",\"Password\":\"abc\",\"AdminPassword\":\"test\",\"TrackKey\":\"port_orchard_drift/\",\"Cars\":[\"bmw_m3_e30_drift\",\"ks_toyota_ae86_drift\"],\"Slots\":8,\"OpenRouter\":false,\"GamePort\":9640,\"HttpPort\":9641}");
                var app = new Application();
                var host = new HostWindow(home) { Pace = 0, ShareOn = IPAddress.Loopback, WatchGame = false, UseGameApp = args[1] == "live" };
                host.Win.WindowStartupLocation = WindowStartupLocation.Manual;
                host.Win.Left = -9000; host.Win.ShowInTaskbar = false; host.Win.ShowActivated = false;
                host.Win.Loaded += async (o, e) =>
                {
                    try { if (args[1] == "mods") await Mods(host); else if (args[1] == "friends") await Friends(host); else if (args[1] == "share") await Share(host); else if (args[1] == "live") await Live(host); else await Window(host); }
                    catch (Exception ex) { Check(false, "crash: " + ex); }
                    await host.Stop();
                    app.Shutdown();
                };
                app.Run(host.Win);
            }
            Console.WriteLine(args[1] + ": " + (bad == 0 ? "ALL PASSED" : bad + " FAILED"));
            return bad;
        }

        // Every installed track must start on the real server.
        static void Tracks()
        {
            var tracks = Game.Tracks(game);
            var cars = Game.Cars(game);
            Check(tracks[0].Id == "port_orchard_drift" && tracks[0].Pits == 10 && tracks[0].IsMod, "Port Orchard first, 10 spots, marked as mod");
            Check(cars.All(c => c.Id != "ks_ferrari_f138"), "cars you don't own are hidden");
            int fine = 0;
            // Four at a time, each with its own folder and ports, to keep this quick without loading the PC.
            Parallel.For(0, tracks.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, n =>
            {
                var t = tracks[n];
                var g = new Settings { GamePort = 9700 + n * 2, HttpPort = 9701 + n * 2, AdminPassword = "x" };
                var s = new Setup { Cars = { "bmw_m3_e30_drift", "bmw_z4_drift", "abarth500" }, Slots = 3, RaceMode = n % 2 == 0 }.On(t);
                string dir = Path.Combine(home, "each" + n);
                Config.Write(game, dir, g, s, t, 0, 0);
                var p = new ServerProcess();
                p.Start(Game.ServerExe(game), dir);
                ServerStatus st = null;
                for (int i = 0; i < 30 && st == null && p.Running; i++)
                {
                    Thread.Sleep(200);
                    try { st = ServerProcess.Query(g.HttpPort); } catch (WebException) { }
                }
                p.Stop();
                if (st != null && st.Max == s.Slots) Interlocked.Increment(ref fine); else Check(false, "server runs on " + t.Key);
            });
            Check(fine == tracks.Count, "server runs on " + fine + " of " + tracks.Count + " tracks");
        }

        static IEnumerable<T> All<T>(DependencyObject o) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                var c = VisualTreeHelper.GetChild(o, i);
                if (c is T) yield return (T)c;
                foreach (var x in All<T>(c)) yield return x;
            }
        }

        // Plays the hover animations by hand, because the window is off screen and has no mouse over it.
        static void Hovers(Window w)
        {
            int ran = 0;
            foreach (var c in All<Control>(w).Where(c => c.IsVisible && c.Template != null))
                foreach (var t in c.Template.Triggers.OfType<Trigger>())
                    foreach (var a in t.EnterActions.Concat(t.ExitActions).OfType<System.Windows.Media.Animation.BeginStoryboard>()) { a.Storyboard.Begin(c, c.Template, true); ran++; }
            Check(ran > 20, "hover animations run: " + ran);
            var b = All<Button>(w).First(x => x.IsVisible && x.Content as string == "Join in Content Manager");
            var ring = (RaceRing)b.Template.FindName("ring", b);
            var body = (FrameworkElement)b.Template.FindName("body", b);
            ring.BeginAnimation(UIElement.OpacityProperty, null); ring.BeginAnimation(RaceRing.LapProperty, null); ring.Opacity = 1; ring.Lap = 0.1;
            body.RenderTransform = new TranslateTransform(0, -3);
            Shot(w, "0_hover");
            ring.Opacity = 0; body.RenderTransform = new TranslateTransform();
        }

        // Cards grow and buttons get a ring when the mouse is over them. Nothing of that may be cut off by a scrolling area.
        static int CutOff(Window w, string page)
        {
            w.UpdateLayout();
            int cut = 0;
            var card = w.FindResource("Card");
            foreach (var e in All<FrameworkElement>((DependencyObject)w.FindName(page)).Where(x => x.IsVisible && (x is Button || x.Style == card)))
            {
                DependencyObject up = e;
                while (up != null && !(up is ScrollContentPresenter)) up = VisualTreeHelper.GetParent(up);
                var view = up as ScrollContentPresenter;
                if (view == null || VisualTreeHelper.GetChildrenCount(view) == 0) continue;
                var content = VisualTreeHelper.GetChild(view, 0) as FrameworkElement;
                var r = e.TransformToAncestor(content).TransformBounds(new Rect(e.RenderSize));
                if (e is Button) { r.Inflate(4, 4); r.Y -= 3; } else r.Inflate(r.Width * 0.009 + 1, r.Height * 0.009 + 1);
                r.Offset(content.Margin.Left, content.Margin.Top); // margins are inside the scrolling area too
                double wide = view.ActualWidth, tall = Math.Max(view.ActualHeight, content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
                if (r.Left < -0.5 || r.Top < -0.5 || r.Right > wide + 0.5 || r.Bottom > tall + 0.5) { cut++; if (cut == 1) Console.WriteLine("      " + page + ": " + (e is Button ? "button " + ((Button)e).Content : "card") + " reaches " + r); }
            }
            return cut;
        }

        static void Shown(HostWindow h, params string[] pages)
        {
            foreach (var p in pages) { h.Go(p); int n = CutOff(h.Win, p); Check(n == 0, "nothing is cut off on hover: " + p + (n == 0 ? "" : " (" + n + ")")); }
        }

        static Func<string, object> Finder(HostWindow h) { return n => h.Win.FindName(n); }

        static async Task<bool> Until(Func<bool> ok, int ms = 9000)
        {
            for (int t = 0; t < ms; t += 100) { if (ok()) return true; await Task.Delay(100); }
            return ok();
        }

        static async Task Window(HostWindow h)
        {
            var f = Finder(h);
            Func<string, string> text = n => { var t = f(n) as TextBlock; return t != null ? t.Text : ((TextBox)f(n)).Text; };
            Func<string, bool> seen = n => ((UIElement)f(n)).Visibility == Visibility.Visible;
            Func<List<SetupCard>> cards = () => ((ItemsControl)f("Setups")).Items.Cast<SetupCard>().ToList();
            Func<List<Player>> players = () => ((ListBox)f("Players")).Items.Cast<Player>().ToList();
            string lastAsk = "";
            h.AutoAnswer = title => { if (title.Contains("firewall")) return false; lastAsk = title; return true; };

            // a new user has to agree first
            Check(seen("TermsBox") && !((Button)f("TermsYes")).IsEnabled, "terms come up first");
            await Task.Delay(300);
            Shot(h.Win, "0_terms");
            await h.Do("start", cards()[0]);
            await h.Do("agree", null);
            Check(seen("TermsBox") && !seen("LiveOn"), "nothing works before agreeing, and the box must be ticked");
            ((CheckBox)f("TermsTick")).IsChecked = true;
            await h.Do("agree", null);
            Check(!seen("TermsBox") && Settings.Load(Path.Combine(home, "settings.json")).TermsAgreed == Terms.Edition, "agreeing is remembered");
            await h.Do("terms", null);
            Check(seen("TermsBox") && seen("TermsClose") && !seen("TermsYes"), "terms can be read again");
            await h.Do("closeterms", null);
            var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            Check(text("VersionText").StartsWith("v" + v.Major + "." + v.Minor), "title shows " + text("VersionText"));

            Check(cards().Select(c => c.Title).SequenceEqual(new[] { "Drift with friends", "Port Orchard drift night", "Akina touge" }), "old setup kept, two examples added");
            var disk = Settings.Load(Path.Combine(home, "settings.json"));
            Check(disk.ExamplesAdded && disk.Setups.Count == 3, "examples are added once and saved");
            Check(cards()[0].S.Password == "abc" && cards()[0].S.Cars.Count == 2, "old password and cars kept");
            await Task.Delay(2500);
            Shot(h.Win, "1_setups");

            Check(HostWindow.Clock(0) == "12 AM" && HostWindow.Clock(12) == "12 PM" && HostWindow.Clock(22) == "10 PM", "clock text");
            Check(cards()[1].Time == "10 PM", "drift night is at 10 PM");
            // editor
            await h.Do("edit", cards()[1]);
            await Task.Delay(1200);
            Shot(h.Win, "2_editor");
            ((TextBox)f("ServerName")).Text = "Renamed";
            await h.Do("picktrack", null);
            Check(seen("PagePick"), "track picker opens");
            ((TextBox)f("PickSearch")).Text = "magione";
            var magione = ((ItemsControl)f("PickTracks")).Items.Cast<Track>().Single();
            Check(((ItemsControl)f("HomeTracks")).Items.Count > 50, "searching one page leaves the other alone");
            await h.Do("track", magione);
            Check(seen("PageEdit"), "picking returns to the editor");
            await h.Do("save", null);
            Check(cards()[1].Title == "Renamed" && cards()[1].TrackName == "Magione", "edits saved");
            Check(Settings.Load(Path.Combine(home, "settings.json")).Setups[1].TrackKey == "magione/", "edits are on disk");
            await h.Do("new", null);
            foreach (Car c in ((ListBox)f("Cars")).Items) c.Picked = false;
            await h.Do("savestart", null);
            Check(text("Status") == "Pick at least one car.", "no cars: " + text("Status"));
            await h.Do("delete", cards()[3]);
            Check(cards().Count == 3 && lastAsk.StartsWith("Delete"), "delete asks first and works");

            // live server, players, kick, ban
            await h.Do("start", cards()[0]);
            Check(seen("LiveOn") && seen("PageLive"), "server started: " + text("Status"));
            Check(!text("LinkWeb").Contains("abc") && text("LinkWeb").Contains("httpPort=9641"), "link made, password not in it");
            using (var wrong = new PretendPlayer(9640, "76561190000000009", "Wrong", "bmw_m3_e30_drift", "nope", 0)) Check(wrong.Reply != 0x3E, "wrong password refused");
            using (var one = new PretendPlayer(9640, "76561190000000001", "Test Driver", "bmw_m3_e30_drift", "abc", 0))
            using (var two = new PretendPlayer(9640, "76561190000000002", "Second Driver", "ks_toyota_ae86_drift", "abc", 1))
            {
                string dir = Path.Combine(home, "server");
                await Task.Run(() => { one.FinishLoading(dir, "port_orchard_drift", "bmw_m3_e30_drift"); two.FinishLoading(dir, "port_orchard_drift", "ks_toyota_ae86_drift"); });
                Check(one.Reply == 0x3E && two.Reply == 0x3E, "two players joined");
                Check(await Until(() => players().Count == 2), "both listed: " + string.Join(", ", players().Select(p => p.Name + " / " + p.CarName)));
                // voice chat through this app, with the cars' real positions on the real server
                using (var va = new VoiceLink("127.0.0.1", 9643, 76561190000000001, "abc"))
                using (var vb = new VoiceLink("127.0.0.1", 9643, 76561190000000002, "abc"))
                using (var stranger = new VoiceLink("127.0.0.1", 9643, 76561190000000077, "abc"))
                {
                    double metres = -1; int got = 0, car = -1;
                    vb.OnVoice = (c, n, d, pcm) => { car = c; metres = d; got++; };
                    var tone = Tone(440, 9000);
                    Check(await Until(() => va.State == VoiceState.Connected && vb.State == VoiceState.Connected), "both players' voice connects");
                    Check(stranger.State == VoiceState.NotPlaying, "someone who isn't in the game can't listen");
                    Check(await Until(() => vb.Names.Count == 1 && vb.Names.Values.First() == "Test Driver"), "the list shows the other player, not yourself");
                    Check(vb.Ids.Count == 1 && vb.Ids.Values.First() == 76561190000000001, "with the Steam ID for the picture");
                    Func<float, Task<int>> talkAt = async x =>
                    {
                        for (int i = 0; i < 4; i++) { one.Move(0, 5, 0); two.Move(x, 5, 0); await Task.Delay(120); }
                        await Task.Delay(300);
                        got = 0;
                        for (int i = 0; i < 10; i++) { va.Talk(tone); await Task.Delay(20); }
                        await Task.Delay(200);
                        return got;
                    };
                    Check(await talkAt(30) >= 9 && Math.Abs(metres - 30) < 1 && car == one.slot, "30 m apart: heard, from " + metres + " m");
                    Check(await talkAt(80) >= 9 && Math.Abs(metres - 80) < 1, "80 m apart: heard, from " + metres + " m");
                    Check(await talkAt(400) == 0, "400 m apart: silence");
                    await talkAt(10);
                }
                ((TextBox)f("LinkWeb")).Text = Links.Web("100.100.1.2", 8081); // example address for the picture
                await Task.Delay(300);
                Shot(h.Win, "3_live");
                await h.Do("kick", players().First(p => p.Name == "Test Driver"));
                Check(await Until(() => players().Count == 1) && one.KickedOut && !two.KickedOut, "kick removes only that player");
            }
            await Until(() => players().Count == 0);
            using (var back = new PretendPlayer(9640, "76561190000000001", "Test Driver", "bmw_m3_e30_drift", "abc", 0))
            {
                // Still loading when the ban comes in: it must hold once loading is done.
                Check(back.Reply == 0x3E && await Until(() => players().Count == 1), "a kicked player can come back");
                back.slot = players()[0].CarId;
                await h.Do("ban", players()[0]);
                await Task.Run(() => back.FinishLoading(Path.Combine(home, "server"), "port_orchard_drift", "bmw_m3_e30_drift"));
                Check(await Until(() => back.KickedOut && players().Count == 0), "ban removes a player, even one who was still loading");
            }
            using (var again = new PretendPlayer(9640, "76561190000000001", "Test Driver", "bmw_m3_e30_drift", "abc", 0))
            {
                Check(await Until(() => players().Count == 1), "banned player shows up while loading");
                again.slot = players()[0].CarId;
                await Task.Run(() => again.FinishLoading(Path.Combine(home, "server"), "port_orchard_drift", "bmw_m3_e30_drift"));
                Check(await Until(() => again.KickedOut && players().Count == 0), "a banned player is thrown out again");
            }
            Check(seen("BanPart"), "ban list shown");

            // sharing: Port Orchard is ticked from the start, and stops with the server
            Check(ModFetch.Offers("127.0.0.1", 9642).Select(o => o.Id).SequenceEqual(new[] { "port_orchard_drift" }), "host offers the ticked track");
            var row = (ShareRow)((ItemsControl)f("ShareList")).Items[0];
            await h.Do("share", row);
            Check(ModFetch.Offers("127.0.0.1", 9642).Count == 0, "unticking stops the offer");
            await h.Do("share", ((ItemsControl)f("ShareList")).Items[0]);
            Check(lastAsk.StartsWith("Share ") && ModFetch.Offers("127.0.0.1", 9642).Count == 1, "ticking asks if you may share it");

            // every hover animation has to run without errors, and the loading screen has to come and go
            Hovers(h.Win);
            h.Pace = 260;
            var start = h.Do("start", cards()[0]); // the same setup again: a restart
            var steps = new List<string>();
            while (!start.IsCompleted)
            {
                if (((UIElement)f("Loader")).IsVisible && !steps.Contains(text("LoadText"))) { steps.Add(text("LoadText")); if (steps.Count == 3) { await Task.Delay(200); Shot(h.Win, "0_loading"); } }
                await Task.Delay(20);
            }
            h.Pace = 0;
            Console.WriteLine("      " + string.Join(" | ", steps));
            Check(steps.Count == 6 && steps[1] == "Setting up the track..." && steps[5].StartsWith("Green flag"), "loading steps follow the real start");
            await Task.Delay(300);
            Check(!((UIElement)f("Loader")).IsVisible, "loading screen leaves");

            // change track while running
            await h.Do("switch", null);
            Check(seen("PagePick") && text("PickHead").StartsWith("Change track"), "change track opens the picker");
            await Task.Delay(300);
            await h.Do("track", magione);
            Check(lastAsk == "Switch to Magione?" && ServerProcess.Query(9641).Max == 8, "server restarted on the new track");
            using (var banned = new PretendPlayer(9640, "76561190000000001", "Test Driver", "bmw_m3_e30_drift", "abc", 0)) Check(banned.Reply != 0x3E, "ban still holds after the restart, refused at the door");
            await h.Do("start", cards()[2]);
            Check(text("Status").StartsWith("Server is running"), "switching to another setup works: " + ((Track)((FrameworkElement)f("LiveCard")).DataContext).Name);
            Check(text("Log").Contains("_time=61200_mult=1_start=1790035200"), "5 PM setup sends 5 PM");
            await h.Do("start", cards()[1]);
            Check(await Until(() => text("Log").Contains("Graphics: 3_clear_type=15_time=79200_mult=1_start=1790035200")), "drift night sends 10 PM");
            Check(ServerProcess.Query(9641).SunAngle == -80, "sun angle stays at 8 AM, as the patch needs");
            Check(text("NeedText").StartsWith("Everyone needs Custom Shaders Patch"), "tells friends what they need");
            await h.Do("unban", ((ListBox)f("Bans")).Items[0]);
            Check(!seen("BanPart"), "unban empties the list");
            await h.Do("stop", null);
            Check(Net.PortsFree(9640, 9641) && Net.PortsFree(9642, 9642) && Net.PortsFree(9643, 9643) && seen("LiveOff"), "stopped, ports free");

            var hold = new TcpListener(IPAddress.Any, 9640);
            hold.Start();
            await h.Do("start", cards()[0]);
            Check(text("Status").StartsWith("Another program"), "notices ports in use");
            hold.Stop();

            Net.PretendTailscale = IPAddress.Parse("100.100.1.2");
            await h.Do("start", cards()[0]);
            Check(text("LinkWeb") == Links.Web("100.100.1.2", 9641), "Tailscale link is the main link when Tailscale is on");
            h.Go("PageMods");
            await Task.Delay(2000);
            Shot(h.Win, "4_mods");
            ((RadioButton)f("ModCars")).IsChecked = true;
            await Task.Delay(2000);
            Shot(h.Win, "5_mods_cars");
            h.Go("PageSettings");
            Shot(h.Win, "6_settings");
            Shown(h, "PageHome", "PagePick", "PageLive", "PageMods", "PageSettings", "PageGuide");
            await h.Do("edit", cards()[0]);
            Check(new Func<bool>(() => { h.Go("PageSettings"); ((RadioButton)f("VoiceOpen")).IsChecked = true; h.Win.UpdateLayout(); Shot(h.Win, "6_voice"); h.Go("PageEdit"); return true; })(), "voice settings open");
            Check(CutOff(h.Win, "PageEdit") == 0, "nothing is cut off on hover: PageEdit");
            h.Go("PageHome");
            var first = All<FrameworkElement>((DependencyObject)f("PageHome")).First(x => x.Style == h.Win.FindResource("Card"));
            first.RenderTransform = new ScaleTransform(1.018, 1.018); ((Border)first).BorderBrush = Brushes.Red;
            Shot(h.Win, "0_card_hover");
            h.Go("PageSettings");
            h.AutoAnswer = null;
            var t2 = h.Do("delete", cards()[0]);
            Shot(h.Win, "7_question");
        }

        // ---------- voice chat ----------

        // Needs the real game to be started on 127.0.0.1:9640 with the password "abc" while this runs.
        static async Task Live(HostWindow h)
        {
            var f = Finder(h);
            Func<string> voice = () => ((UIElement)f("VoicePart")).Visibility == Visibility.Visible ? ((TextBlock)f("VoiceText")).Text : "(hidden)";
            h.AutoAnswer = t => !t.Contains("firewall");
            await h.Do("start", ((ItemsControl)f("Setups")).Items[0]);
            h.WatchGame = true;
            Console.WriteLine("READY"); Console.Out.Flush();
            string last = "";
            bool ok = await Until(() => { if (voice() != last) { last = voice(); Console.WriteLine("      " + last); } return last.StartsWith("Hold "); }, 60000);
            Check(ok, "the real game's player gets voice by itself: " + voice());
            Check(((ListBox)f("Players")).Items.Count == 1, "and is on the player list");
            // two pretend friends park next to the player and "talk" (silent sound), until a file named stop appears
            string dir = Path.Combine(home, "server");
            using (var a = new PretendPlayer(9640, "76561190000000001", "Anna", "bmw_m3_e30_drift", "abc", 0))
            using (var b = new PretendPlayer(9640, "76561190000000002", "Ben Speedster", "ks_toyota_ae86_drift", "abc", 0))
            {
                await Until(() => ((ListBox)f("Players")).Items.Count == 3);
                foreach (Player p in ((ListBox)f("Players")).Items) { if (p.Name == "Anna") a.slot = p.CarId; if (p.Name == "Ben Speedster") b.slot = p.CarId; }
                await Task.Run(() => { a.FinishLoading(dir, "port_orchard_drift", "bmw_m3_e30_drift"); b.FinishLoading(dir, "port_orchard_drift", "ks_toyota_ae86_drift"); });
                var me = h.LivePlace();
                using (var va = new VoiceLink("127.0.0.1", 9643, 76561190000000001, "abc"))
                using (var vb = new VoiceLink("127.0.0.1", 9643, 76561190000000002, "abc"))
                {
                    await Until(() => va.State == VoiceState.Connected && vb.State == VoiceState.Connected);
                    Console.WriteLine("TALKING"); Console.Out.Flush();
                    var quiet = Tone(100, 3);
                    for (int i = 0; i < 6000 && !File.Exists(Path.Combine(home, "stop")); i++)
                    {
                        me = h.LivePlace() ?? me;
                        if (me != null && i % 5 == 0) { a.Move(me[0] + 8, me[1], me[2]); b.Move(me[0] - 12, me[1], me[2]); }
                        va.Talk(quiet);
                        if (i / 100 % 2 == 0) vb.Talk(quiet);
                        await Task.Delay(35);
                    }
                }
                var s = Settings.Load(Path.Combine(home, "settings.json"));
                Console.WriteLine("SETTINGS openMic=" + s.OpenMic + " volume=" + s.VoiceVolume + " corner=" + s.TalkersCorner + " size=" + s.TalkersSize + " overlay=" + s.ShowTalkers + " talkers at " + s.TalkersX + "," + s.TalkersY + " menu at " + s.MenuX + "," + s.MenuY + " menuSize=" + s.MenuSize + " names=" + s.TalkerNames + " all=" + s.TalkersAll + " opacity=" + s.TalkersOpacity + " linger=" + s.TalkersLinger + " range=" + s.VoiceRange + " voice=" + s.Voice + " bans=" + s.Bans.Count);
            }
            Check(await Until(() => voice() == "(hidden)", 20000), "voice ends when the game closes");
        }

        static short[] Tone(double hz, double loud) { var s = new short[Sound.Frame]; for (int i = 0; i < s.Length; i++) s[i] = (short)(loud * Math.Sin(i * hz * 2 * Math.PI / Sound.Rate)); return s; }
        static bool Wait(Func<bool> ok, int ms = 5000) { for (int t = 0; t < ms; t += 20) { if (ok()) return true; Thread.Sleep(20); } return ok(); }

        static void Voices()
        {
            // compression
            int index = 0; double noise = 0, signal = 0;
            var random = new Random(3); double phase = 0, v = 0;
            for (int k = 0; k < 50; k++)
            {
                var a = new short[Sound.Frame]; // something like speech: gliding tones with changing loudness
                for (int i = 0; i < a.Length; i++) { phase += (150 + 80 * Math.Sin(k * 0.3)) * 2 * Math.PI / Sound.Rate; v += (0.3 + 0.7 * Math.Abs(Math.Sin(k * 0.7)) - v) * 0.001; a[i] = (short)(9000 * v * (Math.Sin(phase) + 0.5 * Math.Sin(3 * phase) + 0.25 * Math.Sin(7 * phase))); }
                var p = Adpcm.Encode(a, ref index); var b = Adpcm.Decode(p, 0, p.Length);
                if (k == 0) Check(p.Length == 323 && b.Length == Sound.Frame, "a 40 ms packet is " + p.Length + " bytes, " + (p.Length + 13) * 25 / 1024 + " KB a second while talking");
                for (int i = 0; i < a.Length; i++) { signal += (double)a[i] * a[i]; noise += Math.Pow(a[i] - b[i], 2); }
            }
            double db = 10 * Math.Log10(signal / noise);
            Check(db > 25, "speech survives compression: noise is " + db.ToString("0") + " dB quieter");
            Check(Adpcm.Decode(new byte[] { 1, 2, 99, 4, 5 }, 0, 5) == null, "a broken packet is dropped");

            // loudness by distance
            var g = new[] { 0.0, 6, 20, 50, 80, 99, 100, 500 }.Select(d => Sound.Gain(d, 100)).ToArray();
            Check(g[0] == 1 && g[1] == 1 && g[6] == 0 && g[7] == 0 && g.Zip(g.Skip(1), (x, y) => x >= y).All(x => x), "louder up close, silent at the edge: " + string.Join(" ", g.Select(x => x.ToString("0.00"))));
            var mixer = new Mixer(); var block = new short[Sound.Block];
            Func<double, double> heardAt = gain => { mixer = new Mixer(); for (int i = 0; i < 6; i++) mixer.Add(1, i + 1, Tone(440, 9000), gain); double max = 0; for (int i = 0; i < 8; i++) { mixer.Fill(block); max = Math.Max(max, Sound.Level(block)); } return max; };
            double near = heardAt(1), far = heardAt(0.25);
            Check(near > 0.15 && Math.Abs(far / near - 0.25) < 0.03, "the speakers follow the distance");
            for (int c = 0; c < 6; c++) for (int i = 0; i < 4; i++) mixer.Add(10 + c, i + 1, Tone(300 + c * 50, 20000), 1);
            bool wild = false; for (int i = 0; i < 6; i++) { mixer.Fill(block); wild |= block.Zip(block.Skip(1), (x, y) => Math.Abs(x - y)).Max() > 45000; }
            Check(!wild, "six loud people at once don't crackle");
            mixer = new Mixer(); mixer.Fill(block); Check(Sound.Level(block) == 0, "silence is silent");

            // open mic
            var gate = new Gate { Threshold = 0.02 };
            Check(gate.Take(Tone(200, 200)).Count == 0 && gate.Take(Tone(200, 300)).Count == 0, "open mic ignores background noise");
            Check(gate.Take(Tone(200, 5000)).Count == 2, "open mic starts at a voice, first letters included");
            int kept = 0; while (gate.Take(Tone(200, 100)).Count > 0 && kept < 100) kept++;
            Check(kept > 5 && kept < 20, "open mic holds on through a short pause, then stops");

            // the network
            var players = new List<Player> { new Player { CarId = 0, Guid = "76561190000000001", Name = "Anna" }, new Player { CarId = 1, Guid = "76561190000000002", Name = "Ben" }, new Player { CarId = 2, Guid = "76561190000000003", Name = "Cleo" } };
            var at = new Dictionary<int, float[]> { { 0, new float[] { 0, 0, 0 } }, { 1, new float[] { 0, 0, 20 } }, { 2, new float[] { 0, 0, 900 } } };
            bool known = true;
            using (var server = new VoiceServer(IPAddress.Loopback, 9671, "pw", 100, () => { lock (at) return players.ToList(); }, c => { lock (at) return at.ContainsKey(c) ? at[c] : null; }, ip => known))
            {
                var wrong = new VoiceLink("127.0.0.1", 9671, 76561190000000001, "nope");
                Check(Wait(() => wrong.State == VoiceState.BadPassword), "wrong password: no voice");
                wrong.Dispose();
                known = false;
                var other = new VoiceLink("127.0.0.1", 9671, 76561190000000001, "pw");
                Check(Wait(() => other.State == VoiceState.OtherPc), "a PC that didn't join the game: no voice");
                other.Dispose(); known = true;
                using (var raw = new UdpClient())
                {
                    raw.Client.ReceiveTimeout = 400;
                    raw.Connect("127.0.0.1", 9671);
                    var junk = new Random(5);
                    for (int i = 0; i < 400; i++) { var b = new byte[junk.Next(0, 420)]; junk.NextBytes(b); if (b.Length > 2) { b[0] = 0xAC; b[1] = 0x56; b[2] = (byte)junk.Next(0, 12); } raw.Send(b, b.Length); }
                }
                using (var anna = new VoiceLink("127.0.0.1", 9671, 76561190000000001, "pw"))
                using (var ben = new VoiceLink("127.0.0.1", 9671, 76561190000000002, "pw"))
                using (var cleo = new VoiceLink("127.0.0.1", 9671, 76561190000000003, "pw"))
                {
                    int b = 0, c = 0, self = 0; short[] last = null; double metres = 0;
                    ben.OnVoice = (car, n, d, pcm) => { b++; last = pcm; metres = d; };
                    cleo.OnVoice = (car, n, d, pcm) => c++;
                    anna.OnVoice = (car, n, d, pcm) => self++;
                    Check(Wait(() => anna.State == VoiceState.Connected && ben.State == VoiceState.Connected && cleo.State == VoiceState.Connected), "three friends connect, after 400 junk packets");
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    anna.Talk(Tone(440, 9000)); Wait(() => b > 0);
                    long ms = clock.ElapsedMilliseconds;
                    for (int i = 0; i < 9; i++) { Thread.Sleep(15); anna.Talk(Tone(440, 9000)); }
                    Wait(() => b == 10, 1000);
                    Check(b == 10 && c == 0 && self == 0, "only the friend in range hears it, " + ms + " ms later");
                    Check(Math.Abs(metres - 20) < 0.2 && Math.Abs(Sound.Level(last) - Sound.Level(Tone(440, 9000))) < 0.02, "with the right distance and sound");
                    for (int i = 0; i < 150; i++) anna.Talk(Tone(440, 9000));
                    Thread.Sleep(300);
                    Check(b < 60, "flooding is cut off: " + (b - 10) + " of 150 passed on");
                    lock (at) players.RemoveAt(0); // kicked from the game
                    Check(Wait(() => anna.State == VoiceState.NotPlaying, 4000), "a kicked player loses voice too");
                    int before = b; Thread.Sleep(1000); anna.Talk(Tone(440, 9000)); Thread.Sleep(200);
                    Check(b == before, "and can't be heard");
                }
            }
            // the link to the in-game app
            var got = new List<string>();
            using (var l = new GameLink(9675, p => { got.Add(string.Join("/", p)); return p[0] == "state" ? Encoding.UTF8.GetBytes("{}") : null; }))
            {
                string h = " HTTP/1.1\r\nHost: 127.0.0.1:9675\r\n";
                Check(Raw(9675, "GET /" + l.Secret + "/state" + h + "\r\n").Contains("200") && got.Count == 1, "the in-game app gets answers");
                Check(Raw(9675, "GET /state" + h + "\r\n").Contains("404") && Raw(9675, "GET /" + new string('0', 48) + "/do/ban/1" + h + "\r\n").Contains("404"), "nobody without the secret does");
                Check(Raw(9675, "GET /" + l.Secret + "/do/ban/1" + h + "Origin: http://evil.example\r\n\r\n").Contains("404") && Raw(9675, "GET /" + l.Secret + "/state HTTP/1.1\r\nHost: evil.example\r\n\r\n").Contains("404") && got.Count == 1, "web pages can't press buttons, even with it");
            }
            string pretend = Path.Combine(home, "game");
            Directory.CreateDirectory(Path.Combine(pretend, @"extension\config"));
            Check(GameApp.Install(pretend, 1234, "abc") && !GameApp.Install(pretend, 1234, "def") && File.ReadAllText(Path.Combine(GameApp.Folder(pretend), "link.txt")).EndsWith("/def/"), "in-game app installs once, its link is refreshed");
            File.WriteAllText(Path.Combine(GameApp.Folder(pretend), "mine.txt"), "x");
            GameApp.Remove(pretend);
            Check(Directory.GetFiles(GameApp.Folder(pretend)).Length == 1, "removing leaves other people's files alone");

            var alone = new VoiceLink("127.0.0.1", 9671, 1, "pw");
            Check(Wait(() => alone.State == VoiceState.NoAnswer, 10000), "a server without voice chat is noticed");
            alone.Dispose();

            // the game's own file, and this PC's devices
            var s = GameSession.Read("[HEADER]\r\nVERSION=2\r\n\r\n[REMOTE]\r\nSERVER_IP=100.92.56.78\r\nSERVER_HTTP_PORT=8081\r\nPASSWORD=a b\r\nACTIVE=1\r\n\r\n[RACE]\r\nACTIVE=0\r\n");
            Check(s != null && s.Host == "100.92.56.78" && s.HttpPort == 8081 && s.Password == "a b" && GameSession.Read("[REMOTE]\r\nACTIVE=0\r\nSERVER_IP=1.2.3.4\r\nSERVER_HTTP_PORT=1\r\n") == null, "finds the server the game is on");
            Check(GameSession.Steam() > 76561197960265728UL, "finds the Steam ID");
            Check(HostWindow.ButtonName("K86") == "the V key" && HostWindow.ButtonName("J0:4") == "wheel button 5" && HostWindow.ButtonName("Jx") == "not set" && HostWindow.ButtonName("") == "not set", "talk button names");
            int played = 0, pieces = 0;
            using (new WaveDevice(false, "", Sound.Block, 4, x => played++)) using (new WaveDevice(true, "", Sound.Frame, 4, x => pieces++)) Thread.Sleep(900); // plays silence; what the microphone hears is thrown away
            Check(played > 30 && pieces > 12, "this PC's speaker and microphone run: " + played + " and " + pieces + " pieces in 0.9 s");
        }

        // ---------- joining a friend: a second real server on this PC plays the friend ----------

        static async Task Friends(HostWindow h)
        {
            var f = Finder(h);
            Func<string> status = () => ((TextBlock)f("Status")).Text;
            Func<List<FriendCard>> cards = () => ((ItemsControl)f("Friends")).Items.Cast<FriendCard>().ToList();
            var opened = new List<string>(); var asks = new List<string>();
            h.OpenLink = opened.Add;
            h.AutoAnswer = t => { asks.Add(t); return true; };
            h.AutoText = "p&w 1";

            Func<string, string> read = t => { var x = JoinLink.Read(t); return x == null ? "no" : x.Host + ":" + x.Port + "/" + x.Password; };
            Check(read(Links.Web("100.92.56.78", 8081)) == "100.92.56.78:8081/", "reads the web link");
            Check(read(" acmanager://race/online/join?ip=100.92.56.78&httpPort=9001&plainPassword=a%26b ") == "100.92.56.78:9001/a&b", "reads Content Manager's link");
            Check(read("100.92.56.78") == "100.92.56.78:8081/" && read("my-pc.tail1.ts.net:9000") == "my-pc.tail1.ts.net:9000/", "reads plain addresses");
            Check(new[] { "", "hello", "https://example.com", "1.2.3.4:99999", "?ip=a b&httpPort=1", "?ip=../x&httpPort=80" }.All(x => read(x) == "no"), "refuses things that are not links");
            var peers = Tail.Read("{\"Peer\":{\"a\":{\"HostName\":\"FriendPc\",\"Online\":true,\"TailscaleIPs\":[\"100.1.1.1\",\"fd7a::1\"]},\"b\":{\"HostName\":\"Off\",\"Online\":false,\"TailscaleIPs\":[\"100.1.1.2\"]}}}");
            Check(peers.Count == 1 && peers["100.1.1.1"] == "FriendPc" && Tail.Read("{\"Peer\":null}").Count == 0, "reads Tailscale's list, online PCs only");

            h.FindPeers = () => new Dictionary<string, string> { { "127.0.0.1", "FriendPc" } }; // nothing on its port 8081 yet, unless a server is running here
            ((TextBox)f("JoinBox")).Text = "127.0.0.1:9651";
            await h.Do("joinlink", null);
            Check(status().StartsWith("No server answered") && opened.Count == 0, "says so when the server is off");

            var g = new Settings { GamePort = 9650, HttpPort = 9651, AdminPassword = "x" };
            var akina = Game.Tracks(game).FirstOrDefault(t => t.Id == "mount_akina_2017");
            var s = new Setup { ServerName = "Friend's touge", Password = "p&w 1", Cars = { "bmw_m3_e30_drift", "bmw_z4_drift" }, Slots = 4 }.On(akina);
            string dir = Path.Combine(home, "friend");
            Config.Write(game, dir, g, s, akina, 0, 0);
            Directory.CreateDirectory(Path.Combine(dir, "x"));
            var server = new ServerProcess();
            server.Start(Game.ServerExe(game), dir);
            try
            {
                Check(await Until(() => ServerInfo.Ask("127.0.0.1", 9651, 300) != null), "friend's server is up");
                Console.WriteLine("      it calls its track: " + ServerInfo.Ask("127.0.0.1", 9651, 1000).Track);
                h.Go("PageJoin");
                ((TextBox)f("JoinBox")).Text = Links.Web("127.0.0.1", 9651);
                await h.Do("joinlink", null);
                Check(asks.Any(a => a.StartsWith("Password for")), "asks for the password");
                Check(!asks.Any(a => a.StartsWith("You don't have")), "knows the track is installed");
                Check(opened.Count == 1 && opened[0] == "acmanager://race/online/join?ip=127.0.0.1&httpPort=9651&plainPassword=p%26w%201", "opens Content Manager directly, no browser");
                var c = cards().First(x => x.F.Port == 9651);
                Check(c.Title == "Friend's touge" && c.PlayersText == "0 / 4" && c.TrackName == akina.Name && c.Need == "", "card: " + c.Title + ", " + c.TrackName + ", " + c.PlayersText);
                Check(Settings.Load(Path.Combine(home, "settings.json")).Friends.Count == 1, "server and password remembered");
                asks.Clear();
                await h.Do("joinfriend", c);
                Check(opened.Count == 2 && asks.Count == 0, "second time joins without asking");
                await Task.Delay(600);
                Shot(h.Win, "1_join");
            }
            finally { server.Stop(); }
            await h.FindFriends();
            var off = cards().First(x => x.F.Port == 9651);
            Check(!off.Online && off.PlayersText == "Offline", "shows offline when the server stops");
            await h.Do("joinfriend", off);
            Check(opened.Count == 2, "an offline server can't be joined");
            await h.Do("forget", off);
            Check(cards().All(x => x.F.Port != 9651), "removed from the list");

            var odd = new FriendCard { F = new Friend { Host = "1.2.3.4" }, Info = new ServerInfo { Track = "some_missing_track", Name = "Odd" }, Title = "Odd" };
            asks.Clear();
            await h.Do("joinfriend", odd);
            Check(asks.SequenceEqual(new[] { "You don't have this track" }), "warns about a missing track");

            h.Go("PageGuide");
            var steps = h.Checks();
            foreach (var x in steps) Console.WriteLine("      " + (x.Ok ? "ok    " : "TO DO ") + x.Title);
            Check(steps.Count == 6 && steps.First(x => x.Title == "Custom Shaders Patch").Ok && steps.First(x => x.Title == "Content Manager").Ok, "guide checks this PC");
            await Task.Delay(300);
            Shot(h.Win, "2_guide");
            opened.Clear();
            await h.Do("url:https://tailscale.com/download/windows", null);
            await h.Do("url:file:///c:/x", null);
            Check(opened.SequenceEqual(new[] { "https://tailscale.com/download/windows" }), "guide buttons open web pages only");
            string zip = Path.Combine(home, "app.zip");
            HostWindow.PackApp(System.Reflection.Assembly.GetExecutingAssembly().Location, zip);
            using (var z = ZipFile.OpenRead(zip)) Check(z.Entries.Select(e => e.Name).OrderBy(x => x).SequenceEqual(new[] { "AC Server Host.exe", "Read me first.txt" }), "app zip has no settings in it");
        }

        // ---------- downloading a host's mods into a pretend game folder ----------

        static string Raw(int port, string request)
        {
            using (var c = new TcpClient("127.0.0.1", port))
            {
                var s = c.GetStream(); s.ReadTimeout = 5000;
                var b = Encoding.ASCII.GetBytes(request); s.Write(b, 0, b.Length);
                using (var r = new StreamReader(s)) return r.ReadLine() ?? "";
            }
        }

        // A tiny pretend release, signed with the given key.
        static string Release(string name, string version, System.Security.Cryptography.RSACryptoServiceProvider key, string assembly = "AC Server Host")
        {
            string dir = Path.Combine(home, "release", name), file = Path.Combine(dir, assembly + ".exe");
            Directory.CreateDirectory(dir);
            var p = new System.CodeDom.Compiler.CompilerParameters { GenerateExecutable = true, OutputAssembly = file };
            var r = new Microsoft.CSharp.CSharpCodeProvider().CompileAssemblyFromSource(p, "[assembly: System.Reflection.AssemblyVersion(\"" + version + "\")] class P { static void Main() {} }");
            if (r.Errors.HasErrors) throw new Exception(r.Errors[0].ToString());
            var b = File.ReadAllBytes(file);
            if (key == null) return file;
            using (var sha = System.Security.Cryptography.SHA256.Create())
                File.WriteAllBytes(file, b.Concat(key.SignHash(sha.ComputeHash(b), System.Security.Cryptography.CryptoConfig.MapNameToOID("SHA256"))).Concat(Encoding.ASCII.GetBytes("ACHSIG01")).ToArray());
            return file;
        }

        static async Task UpdateTest(HostWindow h)
        {
            var f = Finder(h);
            Func<string> status = () => ((TextBlock)f("Status")).Text;
            var csp = new System.Security.Cryptography.CspParameters(24) { Flags = System.Security.Cryptography.CspProviderFlags.CreateEphemeralKey };
            var maker = new System.Security.Cryptography.RSACryptoServiceProvider(3072, csp); var crook = new System.Security.Cryptography.RSACryptoServiceProvider(3072, csp);
            string realKey = Updates.PublicKey;
            Updates.PublicKey = maker.ToXmlString(false);
            string good = Release("good", "9.1.0.0", maker), wrong = Release("wrong", "9.2.0.0", crook), bare = Release("bare", "9.3.0.0", null), old = Release("old", "1.0.0.0", maker), other = Release("other", "9.4.0.0", maker, "Something Else");
            var bytes = File.ReadAllBytes(good); bytes[2000] ^= 1; string bent = Path.Combine(home, "release", "bent.exe"); File.WriteAllBytes(bent, bytes);
            Check(Updates.Check(good) == new Version(9, 1, 0, 0), "a real release is accepted");
            Check(new[] { wrong, bare, other, bent }.All(x => Updates.Check(x) == null), "wrong key, no signature, other program or one changed byte: refused");

            // the pretend installed app
            string app = Path.Combine(home, "installed", "AC Server Host.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(app));
            File.WriteAllText(app, "old version");
            var restarted = new List<string>();
            h.UpdateTarget = app;
            h.Restart = restarted.Add;
            h.FindPeers = () => new Dictionary<string, string>();
            Func<string, ModShare> host = file => { var s = new ModShare(IPAddress.Loopback, 9662, "secret", Path.Combine(home, "cache2")); s.OfferApp(file); return s; };

            using (host(bare)) { await h.LookForUpdate(); Check(Raw(9662, "GET /app HTTP/1.1\r\n\r\n").Contains("404") && ((UIElement)f("UpdateBar")).Visibility != Visibility.Visible, "an unsigned app offers nothing"); }
            using (host(old)) { await h.LookForUpdate(); Check(((UIElement)f("UpdateBar")).Visibility != Visibility.Visible, "an older version is ignored"); }
            // a crook's server that lies about what it sends
            Updates.PublicKey = crook.ToXmlString(false);
            using (host(wrong))
            {
                Updates.PublicKey = maker.ToXmlString(false);
                await h.LookForUpdate();
                await h.Do("update", null);
                Check(status().Contains("isn't a real AC Server Host release") && File.ReadAllText(app) == "old version" && restarted.Count == 0, "a fake update is refused: " + status());
            }
            using (host(good))
            {
                await h.LookForUpdate();
                Check(((UIElement)f("UpdateBar")).Visibility == Visibility.Visible, "tells about it: " + ((TextBlock)f("UpdateText")).Text);
                h.Go("PageHome");
                await Task.Delay(200);
                Shot(h.Win, "2_update");
                bool closed = false; h.Win.Closing += (o, e) => { closed = true; e.Cancel = true; };
                await h.Do("update", null);
                Check(File.ReadAllBytes(app).SequenceEqual(File.ReadAllBytes(good)) && restarted.Count == 1 && closed, "update installed and restarted");
                Updates.CleanUp(app);
                Check(Directory.GetFiles(Path.GetDirectoryName(app)).Length == 1 && !File.Exists(Path.Combine(home, "update.tmp")), "old version and leftovers removed");
            }
            Updates.PublicKey = realKey;
        }

        static async Task Share(HostWindow h)
        {
            var f = Finder(h);
            Func<string> status = () => ((TextBlock)f("Status")).Text;
            Func<FriendCard> card = () => ((ItemsControl)f("Friends")).Items.Cast<FriendCard>().First(x => x.F.Port == 9661);
            Func<string, ModItem> mine = id => ModStore.Scan(game).FirstOrDefault(m => m.Id == id);
            var opened = new List<string>(); var asks = new List<string>();
            h.OpenLink = opened.Add;
            h.FindPeers = () => new Dictionary<string, string>();
            h.AutoAnswer = t => { asks.Add(t); return true; };

            // the friend: the real server program, and mods of their own
            string real = Game.Find(), dir = Path.Combine(home, "friend"), theirs = Path.Combine(home, "friendgame");
            var g = new Settings { GamePort = 9660, HttpPort = 9661, AdminPassword = "x" };
            var track = Game.Tracks(real).First(t => t.Id == "magione");
            var setup = new Setup { ServerName = "Friend's server", Password = "secret", Cars = { "bmw_z4_drift" }, Slots = 2 }.On(track);
            Config.Write(real, dir, g, setup, track, 0, 0);
            FakeTrack(Path.Combine(theirs, @"content\tracks"), "magione", "Friend's Magione");
            FakeCar(Path.Combine(theirs, @"content\cars"), "bmw_z4_drift", "Friend's Z4");
            FakeCar(Path.Combine(theirs, @"content\cars"), "private_car", "Private Car");
            var big = new byte[3000000]; new Random(1).NextBytes(big);
            File.WriteAllBytes(Path.Combine(theirs, @"content\tracks\magione\big.bin"), big);
            Make(theirs, "content", "tracks", "magione", "tool.exe");
            var server = new ServerProcess();
            var share = new ModShare(IPAddress.Loopback, 9662, "secret", Path.Combine(home, "cache"));
            share.Offer(ModStore.Scan(theirs).Where(m => m.Id != "private_car").ToList());
            server.Start(Game.ServerExe(real), dir);
            try
            {
                Check(await Until(() => ServerInfo.Ask("127.0.0.1", 9661, 300) != null), "friend's server is up");
                string k = "\r\nX-Key: " + ModShare.Key("secret", "/mod/cars/private_car") + "\r\n\r\n";
                Check(Raw(9662, "GET /mod/cars/private_car HTTP/1.1" + k).Contains("404"), "a mod that isn't ticked can't be fetched");
                Check(Raw(9662, "GET /mod/cars/../../settings.json HTTP/1.1" + k).Contains("404") && Raw(9662, "GET /mod/tracks/magione/data HTTP/1.1" + k).Contains("404"), "other files can't be fetched");
                Check(Raw(9662, "GET /mod/tracks/magione HTTP/1.1\r\n\r\n").Contains("403"), "no password, no download");
                Check(Raw(9662, "POST / HTTP/1.1\r\n\r\n").Contains("400"), "nonsense is refused");

                h.Go("PageJoin");
                h.AutoText = "wrong";
                ((TextBox)f("JoinBox")).Text = Links.Web("127.0.0.1", 9661);
                await h.Do("joinlink", null);
                Check(asks.Contains("Get the mods first?") && status().Contains("didn't accept that password") && opened.Count == 0 && mine("magione") == null, "wrong password: " + status());
                Check(card().Offers.Count == 2 && card().Need.Contains("can send you"), "card offers: " + card().InstallText);
                await Task.Delay(300);
                Check(CutOff(h.Win, "PageJoin") == 0, "nothing is cut off on hover: PageJoin");
                Shot(h.Win, "1_install");

                h.AutoText = "secret";
                await h.Do("installfriend", card());
                Check(mine("magione") != null && mine("bmw_z4_drift") != null && mine("private_car") == null, "both mods installed: " + status());
                Check(File.ReadAllBytes(Path.Combine(game, @"content\tracks\magione\big.bin")).SequenceEqual(big), "files arrive exactly the same");
                Check(!File.Exists(Path.Combine(game, @"content\tracks\magione\tool.exe")), "programs inside a mod are left out");
                Check(Directory.GetFileSystemEntries(Path.Combine(home, "incoming")).Length == 0, "no leftovers");
                Check(card().Offers.Count == 0 && card().TrackName == "Friend's Magione", "nothing left to install, track recognised");
                asks.Clear();
                await h.Do("joinfriend", card());
                Check(asks.Count == 0 && opened.Count == 1, "joins without more questions");

                File.WriteAllText(Path.Combine(game, @"content\tracks\magione\map.png"), "redrawn by another program");
                await h.FindFriends();
                Check(card().Offers.Count == 0, "a changed picture is not a new version");
                File.WriteAllText(Path.Combine(theirs, @"content\tracks\magione\magione.kn5"), "a longer model");
                share.Offer(ModStore.Scan(theirs).Where(m => m.Kind == "tracks").ToList());
                await h.FindFriends();
                Check(card().Offers.Count == 1 && card().Need.Contains("another version"), "notices a newer version: " + card().Need);
            }
            finally { server.Stop(); share.Dispose(); }
            Check(!Directory.Exists(Path.Combine(home, "cache")), "host's temporary zips are removed");
            await UpdateTest(h);
        }

        // ---------- mod manager, on a pretend game folder ----------

        static string Make(params string[] p) { string f = Path.Combine(p); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, "x"); return f; }

        static void FakeCar(string root, string id, string name)
        {
            Make(root, id, "body.kn5"); Make(root, id, "data.acd"); Make(root, id, "skins", "red", "livery.png");
            File.WriteAllText(Make(root, id, "ui", "ui_car.json"), "{\"name\": \"" + name + "\"}");
        }

        static void FakeTrack(string root, string id, string name)
        {
            Make(root, id, id + ".kn5"); Make(root, id, "data", "surfaces.ini");
            File.WriteAllText(Make(root, id, "ui", "ui_track.json"), "{\"name\": \"" + name + "\", \"pitboxes\": \"5\"}");
        }

        static void MakeGame()
        {
            game = Path.Combine(home, "game");
            Make(game, "server", "acServer.exe");
            Directory.CreateDirectory(Path.Combine(game, @"content\weather\3_clear"));
            foreach (string r in new[] { @"content\cars", @"server\content\cars" }) FakeCar(Path.Combine(game, r), "official_car", "Official");
            foreach (string r in new[] { @"content\tracks", @"server\content\tracks" }) FakeTrack(Path.Combine(game, r), "official_track", "Official Track");
            FakeCar(Path.Combine(game, @"content\cars"), "old_mod", "Old Mod");
            new Settings { GameDir = game, AdminPassword = "x", TermsAgreed = Terms.Edition }.Save(Path.Combine(home, "settings.json"));
        }

        static async Task Mods(HostWindow h)
        {
            var asks = new List<string>();
            h.AutoAnswer = title => { asks.Add(title); return true; };
            var f = Finder(h);
            Func<string> status = () => ((TextBlock)f("Status")).Text;
            Func<string, ModItem> mod = id => ModStore.Scan(game).FirstOrDefault(m => m.Id == id);
            string cars = Path.Combine(game, @"content\cars");

            Check(ModStore.Scan(game).Select(m => m.Id).SequenceEqual(new[] { "old_mod" }), "only mods listed, not the game's own content");

            // zip with a car, a track, a program and an extra folder
            string src = Path.Combine(home, "src");
            FakeCar(Path.Combine(src, @"content\cars"), "new_car", "New Car");
            Make(src, "content", "cars", "new_car", "virus.exe");
            FakeTrack(Path.Combine(src, @"content\tracks"), "new_track", "New Track");
            Make(src, "extension", "config", "x.ini");
            string zip = Path.Combine(home, "pack one.zip");
            ZipFile.CreateFromDirectory(src, zip);
            await h.InstallMods(new[] { zip });
            Check(mod("new_car") != null && mod("new_track") != null, "zip: car and track installed: " + status());
            Check(!File.Exists(Path.Combine(cars, @"new_car\virus.exe")), "program inside a mod is left out");
            Check(asks.Contains("Good to know"), "tells about left-out files");
            Check(((ItemsControl)f("HomeTracks")).Items.Count == 2, "new track shows up on the track page");

            // 7z, made with Windows' own tar
            string src7 = Path.Combine(home, "src7"), z7 = Path.Combine(home, "seven mod.7z");
            FakeCar(src7, "seven_car", "Seven Car");
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"),
                "--format=7zip -cf \"" + z7 + "\" -C \"" + src7 + "\" seven_car") { UseShellExecute = false });
            p.WaitForExit();
            await h.InstallMods(new[] { z7 });
            Check(mod("seven_car") != null, "7z installed: " + status());

            // replacing, official content, a trick archive, junk
            string src2 = Path.Combine(home, "src2"), zip2 = Path.Combine(home, "update.zip");
            FakeCar(src2, "old_mod", "Old Mod v2");
            FakeCar(src2, "official_car", "Fake Official");
            ZipFile.CreateFromDirectory(src2, zip2);
            asks.Clear();
            await h.InstallMods(new[] { zip2 });
            Check(asks.Contains("Replace Old Mod v2?") && mod("old_mod").Name == "Old Mod v2", "asks, then replaces an old mod");
            Check(File.ReadAllText(Path.Combine(cars, @"official_car\ui\ui_car.json")).Contains("\"Official\""), "never replaces the game's own car");
            string evil = Path.Combine(home, "evil.zip");
            using (var z = ZipFile.Open(evil, ZipArchiveMode.Create)) using (var w = new StreamWriter(z.CreateEntry("../../escaped.txt").Open())) w.Write("x");
            await h.InstallMods(new[] { evil });
            Check(!File.Exists(Path.Combine(home, "escaped.txt")) && !File.Exists(Path.Combine(home, @"incoming\escaped.txt")), "archive can't write outside its folder");
            string junk = Make(home, "junk.rar");
            await h.InstallMods(new[] { junk });
            Check(status() == "Nothing was installed.", "broken archive handled");
            Check(!Directory.Exists(Path.Combine(home, "incoming")) || Directory.GetFileSystemEntries(Path.Combine(home, "incoming")).Length == 0, "temporary files cleaned up");

            // on / off / pack / remove
            await h.Do("toggle", mod("new_track"));
            Check(Directory.Exists(Path.Combine(game, @"content\tracks-off\new_track")) && !mod("new_track").Enabled, "turned off: " + status());
            Check(((ItemsControl)f("HomeTracks")).Items.Count == 1, "a turned-off track can't be picked");
            await h.Do("toggle", mod("new_track"));
            Check(mod("new_track").Enabled, "turned on again");
            string made = Path.Combine(home, "friends.zip");
            int last = 0;
            ModStore.Pack(new List<ModItem> { mod("new_track"), mod("seven_car") }, made, x => last = x);
            using (var z = ZipFile.OpenRead(made))
                Check(last == 100 && z.Entries.Any(e => e.FullName == "content/tracks/new_track/data/surfaces.ini") && z.Entries.Any(e => e.FullName == "content/cars/seven_car/data.acd"), "pack makes a zip friends can install");
            await h.Do("remove", mod("seven_car"));
            Check(mod("seven_car") == null && asks.Last() == "Remove Seven Car?", "remove asks first and works: " + status());
            await h.InstallMods(new[] { made });
            Check(mod("seven_car") != null, "a packed zip installs again");
        }
    }
}
