// Window logic for AC Server Host. Layout is in Window.xaml, the engine in Core.cs and Mods.cs.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AcHost
{
    // What a setup looks like as a card.
    public class SetupCard : Pic
    {
        public Setup S;
        public string Title { get { return S.ServerName; } }
        public string TrackName { get; set; }
        public string Mode { get { return S.RaceMode ? "Race" : "Drift / cruise"; } }
        public string Spots { get { return S.Slots + (S.Slots == 1 ? " spot" : " spots"); } }
        public string CarCount { get { return S.Cars.Count + (S.Cars.Count == 1 ? " car" : " cars"); } }
        public string Time { get { return HostWindow.Clock(S.Hour); } }
    }

    public partial class HostWindow
    {
        static readonly Brush Good = Brush("#5BD08A"), Warn = Brush("#F2B84B"), Bad = Brush("#FF7B8A"), Plain = Brush("#D8CFD1");
        static readonly string[] Pages = { "PageHome", "PagePick", "PageEdit", "PageLive", "PageMods", "PageSettings", "PageJoin", "PageGuide" };

        public readonly Window Win;
        public Func<string, bool> AutoAnswer; // set by the self-test in place of a person clicking
        readonly string home, settingsFile, serverDir;
        readonly Settings set;
        readonly ServerProcess server = new ServerProcess();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        readonly Dictionary<string, string> sizes = new Dictionary<string, string>();
        List<Track> tracks = new List<Track>();
        List<Car> cars = new List<Car>();
        List<ModItem> mods = new List<ModItem>();
        List<string> weathers = new List<string>();
        Setup draft, active;       // being edited / running now
        Track draftTrack, activeTrack;
        ControlLink link;
        Router router;
        TaskCompletionSource<bool> asking;
        bool stopping, polling, busy, working, pickForLive, closeNow;
        string playersShown = "";
        int run; // goes up on every start and stop, so late network answers from an old run are ignored

        static Brush Brush(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }
        T Get<T>(string name) where T : class { return (T)Win.FindName(name); }
        FrameworkElement El(string name) { return (FrameworkElement)Win.FindName(name); }
        void Show(string name, bool on) { El(name).Visibility = on ? Visibility.Visible : Visibility.Collapsed; }
        public static string Clock(int h) { return (h % 12 == 0 ? 12 : h % 12) + (h >= 12 ? " PM" : " AM"); }
        void Say(string text, Brush color) { var t = Get<TextBlock>("Status"); t.Text = text; t.Foreground = color; }

        public HostWindow(string homeDir)
        {
            home = homeDir;
            settingsFile = System.IO.Path.Combine(home, "settings.json");
            serverDir = System.IO.Path.Combine(home, "server");
            set = Settings.Load(settingsFile);
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml"))
            using (var r = new StreamReader(s)) // the layout uses classes from this program, whose file name differs in the self-test
                Win = (Window)XamlReader.Parse(r.ReadToEnd().Replace("THISAPP", Assembly.GetExecutingAssembly().GetName().Name));
            WireChrome();
            WireTerms();

            if (!Game.IsValid(set.GameDir)) set.GameDir = Game.Find();
            if (!Game.IsValid(set.GameDir))
            {
                foreach (string p in Pages) Show(p, false);
                Say("Assetto Corsa was not found in Steam. Install it, then open this app again.", Bad);
                return;
            }
            weathers = Game.Weathers(set.GameDir);
            LoadContent();
            if (set.Setups == null) set.Setups = new List<Setup>();
            AddExamples();
            Wire();
            ShowSetups();
            ShowBans();
            ShowPlayers(new List<Player>());
            ShowOnline(0);
            Go("PageHome");
            WireUpdates();
            Say(updatedTo != null ? "Updated to version " + updatedTo + "." : "Pick a setup and press Start server.", updatedTo != null ? Good : Plain);
        }

        // ---------- window frame, pages, questions ----------

        void WireChrome()
        {
            Get<Button>("WinClose").Click += (o, e) => Win.Close();
            Get<Button>("WinMin").Click += (o, e) => Win.WindowState = WindowState.Minimized;
            Get<Button>("WinMax").Click += (o, e) => Win.WindowState = Win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            // A maximized window without a normal frame hangs over the screen edge by this much.
            Win.StateChanged += (o, e) => El("Root").Margin = new Thickness(Win.WindowState == WindowState.Maximized ? 7 : 0);
            Get<Button>("AskYes").Click += (o, e) => Answer(true);
            Get<Button>("AskNo").Click += (o, e) => Answer(false);
            Win.Closing += OnClosing;
        }

        void Answer(bool yes)
        {
            Show("AskBox", false);
            var a = asking;
            asking = null;
            if (a != null) a.TrySetResult(yes);
        }

        // no == null shows a message with a single button.
        Task<bool> Ask(string title, string text, string yes, string no = "Cancel")
        {
            if (AutoAnswer != null) return Task.FromResult(AutoAnswer(title));
            if (asking != null) Answer(false);
            asking = new TaskCompletionSource<bool>();
            var result = asking.Task;
            Get<TextBlock>("AskTitle").Text = title;
            Get<TextBlock>("AskText").Text = text;
            Get<Button>("AskYes").Content = yes;
            Get<Button>("AskNo").Content = no;
            Show("AskNo", no != null);
            Show("AskBox", true);
            Get<Button>(no == null ? "AskYes" : "AskNo").Focus();
            return result;
        }

        public void Go(string page)
        {
            if (El(page).Visibility != Visibility.Visible) SlideIn(El(page));
            foreach (string p in Pages) Show(p, p == page);
            string nav = page == "PageLive" ? "NavLive" : page == "PageMods" ? "NavMods" : page == "PageSettings" ? "NavSettings" : page == "PageHome" ? "NavHome"
                : page == "PageJoin" ? "NavJoin" : page == "PageGuide" ? "NavGuide" : null;
            if (nav != null) Get<RadioButton>(nav).IsChecked = true;
            if (page == "PageMods") LoadMods();
            if (page == "PageGuide") ShowGuide();
            if (page == "PageJoin") { friendTimer.Start(); var _ = FindFriends(); }
        }

        void Save()
        {
            try { set.Save(settingsFile); }
            catch (Exception ex) { Say("Your changes could not be saved: " + ex.Message, Bad); }
        }

        // ---------- lists ----------

        void LoadContent()
        {
            tracks = Game.Tracks(set.GameDir);
            cars = Game.Cars(set.GameDir);
            Bind(tracks, "HomeTracks", "HomeSearch");
            Bind(tracks, "PickTracks", "PickSearch");
            var cv = Bind(cars, "Cars", "CarSearch");
            cv.SortDescriptions.Add(new SortDescription("Picked", ListSortDirection.Descending));
            cv.SortDescriptions.Add(new SortDescription("Name", ListSortDirection.Ascending));
        }

        // Each list gets its own view, so searching one page doesn't filter another.
        ICollectionView Bind<T>(List<T> items, string list, string search) where T : class
        {
            var view = new ListCollectionView(items);
            var box = Get<TextBox>(search);
            view.Filter = o =>
            {
                var t = o as Track; var c = o as Car; var m = o as ModItem;
                string text = t != null ? t.Name + " " + t.Id : c != null ? c.Name + " " + c.Id : m.Name + " " + m.Id;
                if (m != null && (m.Kind == "cars") != (Get<RadioButton>("ModCars").IsChecked == true)) return false;
                return box.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(w => text.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            };
            Get<ItemsControl>(list).ItemsSource = view;
            return view;
        }

        void Refresh(string list)
        {
            var v = Get<ItemsControl>(list).ItemsSource as ICollectionView;
            if (v != null) v.Refresh();
        }

        Track FindTrack(string key) { return tracks.FirstOrDefault(t => t.Key == key); }

        void AddExamples()
        {
            if (set.ExamplesAdded) return;
            var drift = new[] { "bmw_m3_e30_drift", "bmw_m3_e92_drift", "bmw_z4_drift", "ks_toyota_ae86_drift" }.Where(id => cars.Any(c => c.Id == id)).ToList();
            Action<string, string, int> add = (name, key, hour) =>
            {
                var t = FindTrack(key);
                if (t != null && set.Setups.All(s => s.ServerName != name))
                    set.Setups.Add(new Setup { ServerName = name, Cars = drift, Hour = hour }.On(t));
            };
            add("Port Orchard drift night", "port_orchard_drift/", 22);
            add("Akina touge", "mount_akina_2017/layout_downhill", 17);
            set.ExamplesAdded = true;
            Save();
        }

        void ShowSetups()
        {
            Get<ItemsControl>("Setups").ItemsSource = set.Setups.Select(s =>
            {
                var t = FindTrack(s.TrackKey);
                return new SetupCard { S = s, TrackName = t == null ? "Track missing or turned off" : t.Name, Preview = t == null ? null : t.Preview };
            }).ToList();
            var first = set.Setups.FirstOrDefault();
            Get<TextBlock>("QuickText").Text = first == null ? "Make a setup first, then start any track with its cars." : "Starts with the cars and settings from \"" + first.ServerName + "\".";
        }

        void ShowBans()
        {
            Show("BanPart", set.Bans.Count > 0);
            Get<TextBlock>("BanHead").Text = "Banned - " + set.Bans.Count;
            Get<ListBox>("Bans").ItemsSource = set.Bans.ToList();
        }

        void ShowPlayers(List<Player> now)
        {
            foreach (var p in now)
            {
                var c = cars.FirstOrDefault(x => x.Id == p.Model);
                p.CarName = c == null ? p.Model : c.Name;
            }
            Get<TextBlock>("PlayerCount").Text = now.Count.ToString();
            Get<TextBlock>("NoPlayers").Text = now.Count > 0 ? "" : active == null ? "Players show up here while your server runs." : "Nobody has joined yet.";
            // Only redraw on a change, or a button could vanish while it is being clicked.
            string shown = string.Join("|", now.Select(p => p.CarId + p.Guid + p.Name + p.Model));
            if (shown == playersShown) return;
            playersShown = shown;
            Get<ListBox>("Players").ItemsSource = now;
        }

        void ShowOnline(int players)
        {
            bool on = active != null;
            Get<Ellipse>("OnlineDot").Fill = on ? Good : Brush("#6B5A5E");
            Get<TextBlock>("OnlineText").Text = !on ? "Server off" : players + (players == 1 ? " player online" : " players online");
            Get<ScrollViewer>("PageHome").Tag = on ? "Switch to this track" : "Quick start";
            Show("StopBar", on);
            Show("LiveOn", on);
            Show("LiveOff", !on);
        }

        // ---------- buttons ----------

        void Wire()
        {
            Get<RadioButton>("NavHome").Click += (o, e) => Go("PageHome");
            Get<RadioButton>("NavLive").Click += (o, e) => Go("PageLive");
            Get<RadioButton>("NavMods").Click += (o, e) => Go("PageMods");
            Get<RadioButton>("NavJoin").Click += (o, e) => Go("PageJoin");
            Get<RadioButton>("NavGuide").Click += (o, e) => Go("PageGuide");
            WireFriends();
            WireVoice();
            WireOverlay();
            Get<RadioButton>("NavSettings").Click += (o, e) => Go("PageSettings");
            Win.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(async (o, e) =>
            {
                var b = e.OriginalSource as ButtonBase;
                if (b == null || !(b.Tag is string)) return;
                try { await Do((string)b.Tag, b.DataContext); }
                catch (Exception ex) { Say("That didn't work: " + ex.Message, Bad); }
            }));

            foreach (var pair in new[] { "HomeSearch:HomeTracks", "PickSearch:PickTracks", "CarSearch:Cars", "ModSearch:Mods" })
            {
                var p = pair.Split(':');
                Get<TextBox>(p[0]).TextChanged += (o, e) => Refresh(p[1]);
            }
            Get<RadioButton>("ModCars").Checked += (o, e) => Refresh("Mods");
            Get<RadioButton>("ModTracks").Checked += (o, e) => Refresh("Mods");

            foreach (string g in new[] { "Setups", "HomeTracks", "PickTracks", "Mods", "Friends" })
            {
                var grid = Get<ItemsControl>(g);
                double want = g == "Setups" ? 270 : 255;
                grid.SizeChanged += (o, e) => { if (e.WidthChanged) grid.Tag = Math.Max(1, (int)(e.NewSize.Width / want)); };
            }

            Get<Slider>("Weather").Maximum = Math.Max(0, weathers.Count - 1);
            foreach (string s in new[] { "Slots", "Minutes", "Laps", "Hour", "Damage", "Weather" })
                Get<Slider>(s).ValueChanged += (o, e) => ShowNumbers();
            Get<RadioButton>("ModeRace").Checked += (o, e) => ShowNumbers();
            Get<RadioButton>("ModeDrift").Checked += (o, e) => ShowNumbers();
            RoutedEventHandler changed = (o, e) => CountCars();
            Get<ListBox>("Cars").AddHandler(ToggleButton.CheckedEvent, changed);
            Get<ListBox>("Cars").AddHandler(ToggleButton.UncheckedEvent, changed);
            Get<Button>("ClearCars").Click += (o, e) => { foreach (var c in cars) c.Picked = false; Refresh("Cars"); CountCars(); };

            var router = Get<CheckBox>("OpenRouter"); var pub = Get<CheckBox>("PublicList");
            router.IsChecked = set.OpenRouter; pub.IsChecked = set.PublicList;
            router.Click += (o, e) => { set.OpenRouter = router.IsChecked == true; Save(); };
            pub.Click += (o, e) => { set.PublicList = pub.IsChecked == true; Save(); };
            Get<TextBlock>("AboutText").Text = "Changes apply the next time you start the server.\n\nGame folder: " + set.GameDir
                + "\nPorts: " + set.GamePort + " (TCP and UDP), " + set.HttpPort + " (TCP)";

            WireCopy("CopyWeb", "LinkWeb"); WireCopy("CopyLan", "LinkLan");
            timer.Tick += async (o, e) => await Poll();
            server.Line += s => Win.Dispatcher.BeginInvoke(new Action(() => AddLog(s)));
            server.Exited += c => Win.Dispatcher.BeginInvoke(new Action(ServerEnded));
            Win.DragOver += (o, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            Win.Drop += async (o, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && Agreed) await InstallMods(files);
            };
        }

        void WireCopy(string button, string box)
        {
            var b = Get<Button>(button);
            b.Click += async (o, e) =>
            {
                try { Clipboard.SetText(Get<TextBox>(box).Text); b.Content = "Copied"; }
                catch (Exception) { b.Content = "Try again"; } // another program had the clipboard open
                await Task.Delay(1500);
                b.Content = "Copy";
            };
        }

        public async Task Do(string what, object item)
        {
            var card = item as SetupCard; var track = item as Track; var player = item as Player; var mod = item as ModItem; var ban = item as Ban;
            if (what == "agree") { AgreeToTerms(); return; }
            if (what == "quit") { Win.Close(); return; }
            if (!Agreed) { ShowTerms(); return; } // nothing works before that
            if (what == "terms") { ShowTerms(); return; }
            if (what == "closeterms") { Show("TermsBox", false); return; }
            if (what.StartsWith("url:https://")) { OpenLink(what.Substring(4)); return; }
            switch (what)
            {
                case "voicekey": await BindButton("talk"); break;
                case "menukey": await BindButton("menu"); break;
                case "lookreset": ResetLook(); Say("The in-game overlay and menu are back in their usual places.", Good); break;
                case "micpick": NextDevice(true); break;
                case "outpick": NextDevice(false); break;
                case "mictest": await TestMic(); break;
                case "voicemute": micMuted = !micMuted; ShowVoice(); break;
                case "mutetalker": MuteTalker((TalkerRow)item); break;
                case "update": await InstallUpdate(); break;
                case "updatelater": UpdateLater(); break;
                case "share": await ToggleShare((ShareRow)item); break;
                case "installfriend": await InstallFromFriend((FriendCard)item); break;
                case "stopload": stopFetch = true; break;
                case "join-page": Go("PageJoin"); break;
                case "joinlink": await JoinPasted(); break;
                case "joinfriend": await JoinServer((FriendCard)item); break;
                case "forget": await Forget((FriendCard)item); break;
                case "refreshfriends": await FindFriends(); break;
                case "mods": Go("PageMods"); break;
                case "recheck": ShowGuide(); break;
                case "copyinvite": CopyInvite(); break;
                case "packapp": await SaveAppForFriends(); break;
                case "home": Go("PageHome"); break;
                case "back": Go(pickForLive ? "PageLive" : "PageEdit"); break;
                case "new":
                    OpenEditor(new Setup { ServerName = "New setup", TrackKey = tracks[0].Key });
                    break;
                case "edit": OpenEditor(card.S.Copy()); break;
                case "delete":
                    if (await Ask("Delete \"" + card.Title + "\"?", "The saved setup goes away. Your tracks and cars stay.", "Delete"))
                    {
                        set.Setups.Remove(card.S);
                        Save();
                        ShowSetups();
                    }
                    break;
                case "start": await StartOrSwitch(card.S.Copy(), FindTrack(card.S.TrackKey)); break;
                case "save": SaveDraft(); Go("PageHome"); break;
                case "savestart":
                    SaveDraft();
                    await StartOrSwitch(draft.Copy(), draftTrack);
                    break;
                case "picktrack": OpenPicker(false); break;
                case "switch": OpenPicker(true); break;
                case "track": await UseTrack(track); break;
                case "stop": await Stop(); break;
                case "join": JoinMyself(); break;
                case "kick":
                    if (link != null) link.Kick(player.CarId);
                    Say("Kicked " + player.Name + ". They can join again.", Plain);
                    break;
                case "ban":
                    if (await Ask("Ban " + player.Name + "?", "They're removed now and can't join your servers again until you unban them.", "Ban"))
                        BanPlayer(player);
                    break;
                case "unban":
                    set.Bans.RemoveAll(x => x.Guid == ban.Guid);
                    Save();
                    ShowBans();
                    Say(ban.Name + (active == null ? " can join again." : " can join again. If the server started while they were banned, restart it first."), Plain);
                    break;
                case "install":
                    var open = new Microsoft.Win32.OpenFileDialog { Title = "Pick mods to install", Multiselect = true, Filter = "Mod archives|*.zip;*.rar;*.7z" };
                    if (open.ShowDialog(Win) == true) await InstallMods(open.FileNames);
                    break;
                case "toggle": await Toggle(mod); break;
                case "remove": await RemoveMod(mod); break;
                case "pack": await Pack(new List<ModItem> { mod }, mod.Id); break;
                case "packlive": await Pack(LiveMods(), active.ServerName); break;
            }
        }

        void BanPlayer(Player p)
        {
            if (set.Bans.All(x => x.Guid != p.Guid)) set.Bans.Add(new Ban { Guid = p.Guid, Name = p.Name });
            if (link != null) link.Kick(p.CarId);
            Save();
            ShowBans();
            Say("Banned " + p.Name + ".", Plain);
        }

        // ---------- setup editor ----------

        int Num(string slider) { return (int)Math.Round(Get<Slider>(slider).Value); }

        void OpenEditor(Setup s)
        {
            draft = s;
            Get<TextBlock>("EditHead").Text = set.Setups.Any(x => x.Id == s.Id) ? "Edit setup" : "New setup";
            Get<TextBox>("ServerName").Text = s.ServerName;
            Get<TextBox>("Password").Text = s.Password;
            Get<RadioButton>("ModeRace").IsChecked = s.RaceMode;
            Get<RadioButton>("ModeDrift").IsChecked = !s.RaceMode;
            SetDraftTrack(FindTrack(s.TrackKey) ?? tracks[0]);
            Get<Slider>("Slots").Value = s.Slots;
            Get<Slider>("Minutes").Value = s.Minutes;
            Get<Slider>("Laps").Value = s.Laps;
            Get<Slider>("Hour").Value = s.Hour;
            Get<Slider>("Damage").Value = s.Damage;
            Get<Slider>("Weather").Value = Math.Max(0, weathers.IndexOf(s.Weather));
            foreach (var c in cars) c.Picked = s.Cars.Contains(c.Id);
            Get<TextBox>("CarSearch").Text = "";
            Refresh("Cars");
            CountCars();
            ShowNumbers();
            Go("PageEdit");
        }

        void SetDraftTrack(Track t)
        {
            draftTrack = t;
            El("EditCard").DataContext = t;
            Get<Slider>("Slots").Maximum = t.Pits;
            ShowNumbers();
        }

        void CountCars()
        {
            int n = cars.Count(c => c.Picked);
            Get<TextBlock>("CarsHead").Text = n == 0 ? "Cars" : "Cars (" + n + " picked)";
        }

        void ShowNumbers()
        {
            bool race = Get<RadioButton>("ModeRace").IsChecked == true;
            Show("Minutes", !race);
            Show("Laps", race);
            Get<TextBlock>("SlotsText").Text = "Player spots: " + Num("Slots") + (draftTrack == null ? "" : " of " + draftTrack.Pits + " on this track");
            Get<TextBlock>("LengthText").Text = race ? "Race length: " + Num("Laps") + " laps" : "Session length: " + (Num("Minutes") / 60.0).ToString("0.#") + " h, then it starts over";
            Get<TextBlock>("HourText").Text = "Time of day: " + Clock(Num("Hour"));
            string w = weathers.Count == 0 ? "" : weathers[Math.Min(Num("Weather"), weathers.Count - 1)];
            Get<TextBlock>("WeatherText").Text = "Weather: " + System.Text.RegularExpressions.Regex.Replace(w, @"^\d+_", "").Replace('_', ' ');
            Get<TextBlock>("DamageText").Text = "Damage: " + (Num("Damage") == 0 ? "off" : Num("Damage") + "%");
        }

        void SaveDraft()
        {
            string name = Get<TextBox>("ServerName").Text.Trim();
            draft.ServerName = name == "" ? "Drift with friends" : name;
            draft.Password = Get<TextBox>("Password").Text.Trim();
            draft.RaceMode = Get<RadioButton>("ModeRace").IsChecked == true;
            draft.Slots = Num("Slots"); draft.Minutes = Num("Minutes"); draft.Laps = Num("Laps");
            draft.Hour = Num("Hour"); draft.Damage = Num("Damage");
            if (weathers.Count > 0) draft.Weather = weathers[Math.Min(Num("Weather"), weathers.Count - 1)];
            draft.TrackKey = draftTrack.Key;
            draft.Cars = cars.Where(c => c.Picked).Select(c => c.Id).ToList();

            int i = set.Setups.FindIndex(x => x.Id == draft.Id);
            if (i >= 0) set.Setups[i] = draft.Copy(); else set.Setups.Add(draft.Copy());
            Save();
            ShowSetups();
            string problem = Config.Check(draft, draftTrack);
            Say(problem == null ? "Saved \"" + draft.ServerName + "\"." : "Saved, but it can't start yet. " + problem, problem == null ? Good : Warn);
        }

        void OpenPicker(bool forLive)
        {
            pickForLive = forLive;
            Get<TextBlock>("PickHead").Text = forLive ? "Change track (the server restarts)" : "Pick a track";
            Get<TextBox>("PickSearch").Text = "";
            Go("PagePick");
        }

        async Task UseTrack(Track t)
        {
            if (El("PagePick").Visibility == Visibility.Visible && !pickForLive) { SetDraftTrack(t); Go("PageEdit"); return; }
            var from = active ?? set.Setups.FirstOrDefault();
            if (from == null) { OpenEditor(new Setup { ServerName = t.Name, TrackKey = t.Key }); return; }
            await StartOrSwitch(from.On(t), t);
        }

        // ---------- server ----------

        public async Task StartOrSwitch(Setup s, Track t)
        {
            if (busy) return;
            busy = true;
            try
            {
                string problem = Config.Check(s, t);
                if (problem == null)
                {
                    var missing = s.Cars.Where(id => cars.All(c => c.Id != id)).ToList();
                    if (missing.Count > 0) problem = "These cars aren't installed or are turned off: " + string.Join(", ", missing);
                }
                if (problem != null) { Say(problem, Bad); return; }
                if (active != null)
                {
                    int n = link == null ? 0 : link.Players().Count;
                    if (!await Ask("Switch to " + t.Name + "?", "The server restarts." + (n == 0 ? "" : " Everyone is disconnected and has to click your link again.") + " The link stays the same.", "Switch"))
                        return;
                    await EndServer();
                }
                await Start(s, t);
            }
            finally { busy = false; HideLoader(); }
        }

        async Task Start(Setup s, Track t)
        {
            if (!Net.PortsFree(set.GamePort, set.HttpPort))
            {
                await Leave();
                Say("Another program is using port " + set.GamePort + " or " + set.HttpPort + ". Is a different server already running?", Bad);
                return;
            }
            string failed = null;
            try
            {
                string exe = Game.ServerExe(set.GameDir);
                await Step(1, t.Name, "Checking the gates...");
                if (!await Task.Run(() => Firewall.Allowed(exe, set.GamePort, set.HttpPort) && Firewall.AppAllowed(AppFile, SharePort, VoicePort))) await AskFirewall();

                Say("Starting " + t.Name + "...", Plain);
                await Step(2, t.Name, "Setting up the track...");
                Get<TextBox>("Log").Clear();
                link = new ControlLink(guid => set.Bans.Any(b => b.Guid == guid));
                await Task.Run(() => Config.Write(set.GameDir, serverDir, set, s, t, link.ServerPort, link.ReplyPort));
                await Step(3, t.Name, "Rolling out " + (s.Cars.Count == 1 ? "the car..." : s.Cars.Count + " cars..."));
                stopping = false;
                server.Start(exe, serverDir);
                await Step(4, t.Name, "Warming up the tires...");

                ServerStatus st = null;
                for (int i = 0; i < 40 && st == null && server.Running; i++)
                {
                    await Task.Delay(250);
                    try { st = await Task.Run(() => ServerProcess.Query(set.HttpPort)); }
                    catch (WebException) { } // not up yet
                }
                if (st == null) failed = "The server did not start. Last message: " + LastLog();
            }
            catch (Exception ex) { failed = "Could not start the server: " + ex.Message; } // file access, or the exe being blocked
            if (failed != null)
            {
                await EndServer();
                await Leave();
                Say(failed, Bad);
                return;
            }

            run++;
            active = s;
            activeTrack = t;
            await Step(5, t.Name, "Lining up on the grid...");
            StartVoiceServer();
            ShowLive();
            Go("PageLive");
            timer.Start();
            await GreenFlag("Green flag! Your server is live.");
            await UpdateShare();
            await Poll();
            await ShareOnline(run);
        }

        string LastLog() { return Get<TextBox>("Log").Text.Trim().Split('\n').Last().Trim(); }

        List<ModItem> LiveMods()
        {
            var all = ModStore.Scan(set.GameDir);
            return all.Where(m => m.Enabled && (m.Kind == "tracks" ? m.Id == activeTrack.Id : active.Cars.Contains(m.Id))).ToList();
        }

        void ShowLive()
        {
            ShowOnline(0);
            Get<TextBlock>("LiveName").Text = active.ServerName;
            El("LiveCard").DataContext = activeTrack;
            Get<TextBox>("LinkWeb").Text = "";
            Get<Button>("CopyWeb").IsEnabled = false;
            var lan = Net.Lan();
            Get<TextBox>("LinkLan").Text = lan == null ? "Not connected to a network" : Links.Web(lan.ToString(), set.HttpPort);
            Get<Button>("CopyLan").IsEnabled = lan != null;

            var need = new List<string>();
            if (activeTrack.IsMod) need.Add(activeTrack.Name + " (track)");
            need.AddRange(cars.Where(c => c.IsMod && active.Cars.Contains(c.Id)).Select(c => c.Name));
            Get<TextBlock>("NeedText").Text =
                "Everyone needs Custom Shaders Patch with Weather FX turned on, or the time of day will be wrong.\n\n"
                + (active.Password == "" ? "" : "Tell friends the password too. It is not in the links: " + active.Password + "\n\n")
                + (need.Count == 0 ? "No mods used. Friends still need any DLC for this track and these cars."
                    : "Friends must install the same version of these mods first:\n- " + string.Join("\n- ", need));
            Show("PackLive", need.Count > 0);
        }

        void NetSay(string text, Brush color) { var t = Get<TextBlock>("NetText"); t.Text = text; t.Foreground = color; }

        // Works out the address for friends, and opens the router ports when asked to.
        async Task ShareOnline(int myRun)
        {
            // With Tailscale on, friends come in through it, so the router is left alone.
            var tail = Net.Tailscale();
            Get<TextBlock>("WebLabel").Text = tail == null ? "Link for friends online" : "Link for friends (Tailscale)";
            if (tail != null)
            {
                Get<TextBox>("LinkWeb").Text = Links.Web(tail.ToString(), set.HttpPort);
                Get<Button>("CopyWeb").IsEnabled = true;
                NetSay("Tailscale is on. This link works for friends who accepted your Tailscale share and have Tailscale turned on.", Good);
                return;
            }
            NetSay("Checking your internet connection...", Plain);
            var lan = Net.Lan();
            bool open = set.OpenRouter;
            Router r = null;
            IPAddress outside = null, shown = null;
            bool opened = false;
            try
            {
                await Task.Run(() =>
                {
                    shown = Net.PublicIp();
                    if (!open) return;
                    r = Router.Find(lan);
                    if (r == null) return;
                    outside = r.ExternalIp();
                    opened = r.Open(set.GamePort, "TCP") & r.Open(set.GamePort, "UDP") & r.Open(set.HttpPort, "TCP");
                    if (share != null) r.Open(SharePort, "TCP");
                    if (voiceServer != null) r.Open(VoicePort, "UDP");
                });
            }
            catch (Exception ex) { AddLog("Network check failed: " + ex.Message); }

            if (myRun != run) // stopped or restarted while we were asking
            {
                if (r != null && active == null) await Task.Run(() => ClosePorts(r));
                return;
            }
            router = r;
            var ip = shown ?? outside;
            if (ip == null) { NetSay("Could not reach the internet, so there is no online link. The house link still works.", Warn); return; }
            Get<TextBox>("LinkWeb").Text = Links.Web(ip.ToString(), set.HttpPort);
            Get<Button>("CopyWeb").IsEnabled = true;

            string manual = "In your router settings, forward ports " + set.GamePort + " (TCP and UDP) and " + set.HttpPort + " (TCP) to " + lan
                + ". Or turn on Tailscale and start the server again.";
            bool shared = outside != null && (Net.IsPrivate(outside) || (shown != null && !outside.Equals(shown)));
            bool twoRouters = outside != null && Net.IsPrivate(outside) && !Net.IsProviderShared(outside);
            if (twoRouters) NetSay("You have two routers in a row, so this link won't work until the first one lets friends through. In the settings of the router your internet company gave you, forward ports "
                + set.GamePort + " (TCP and UDP) and " + set.HttpPort + " (TCP) to " + outside + (opened ? "." : ", and on your own router forward the same ports to " + lan + ".")
                + " Or turn on Tailscale and start the server again.", Warn);
            else if (shared) NetSay("This link won't work: your internet provider shares one address between homes. Turn on Tailscale instead, then start the server again.", Warn);
            else if (opened) NetSay("Router ports are open. Ask a friend to try the link, because this PC can't test it from outside.", Good);
            else if (!open) NetSay("Automatic ports are off. " + manual, Warn);
            else NetSay("Your router didn't open the ports by itself. " + manual, Warn);
        }

        void ClosePorts(Router r)
        {
            r.Close(set.GamePort, "TCP"); r.Close(set.GamePort, "UDP"); r.Close(set.HttpPort, "TCP"); r.Close(SharePort, "TCP"); r.Close(VoicePort, "UDP");
        }

        async Task Poll()
        {
            if (polling || active == null || !server.Running) return;
            polling = true;
            int mine = run;
            try
            {
                var st = await Task.Run(() => ServerProcess.Query(set.HttpPort));
                if (mine != run || link == null) return;
                link.Sync(st.Connected);
                await Task.Delay(150); // the answers arrive on the control channel
                if (mine != run || link == null) return;
                var now = link.Players();
                ShowPlayers(now);
                ShowOnline(now.Count);
                if (!stalled) return;
                stalled = false;
                Say("The server is answering again.", Good);
            }
            catch (WebException) { if (mine == run && !stopping) { stalled = true; Say("The server is not answering right now. Trying again...", Warn); } }
            finally
            {
                polling = false;
                if (mine == run && announced != run && !stalled) { announced = run; Say("Server is running. Keep this window open.", Good); }
            }
        }
        bool stalled;
        int announced;

        void JoinMyself()
        {
            if (!Links.ContentManagerReady()) { Say("Content Manager isn't set up to open links. Open it once, then try again.", Warn); return; }
            OpenLink(Links.Direct("127.0.0.1", set.HttpPort, active.Password));
        }

        void AddLog(string line)
        {
            VoiceLog(line);
            // Skip the lines caused by this app asking for the status every two seconds.
            if (line == "REQ" || line.StartsWith("UDP_PLUGIN: Realtime pos") || line.StartsWith("PAGE: /INFO") || line.StartsWith("PAGE: /JSON") || line.StartsWith("Serve JSON") || line.StartsWith("{ " + set.GamePort)) return;
            var log = Get<TextBox>("Log");
            if (log.Text.Length > 60000) log.Text = log.Text.Substring(30000);
            log.AppendText(line + "\r\n");
            log.ScrollToEnd();
        }

        // Ends the program only. The router ports stay open, because a restart needs them again.
        async Task EndServer()
        {
            stopping = true;
            run++;
            timer.Stop();
            await Task.Run(() => server.Stop());
            StopShare();
            StopVoiceServer();
            if (link != null) { link.Dispose(); link = null; }
        }

        async Task Leave()
        {
            active = null;
            activeTrack = null;
            stalled = false;
            var r = router;
            router = null;
            ShowPlayers(new List<Player>());
            ShowOnline(0);
            if (r != null) await Task.Run(() => ClosePorts(r));
        }

        public async Task Stop()
        {
            if (active == null) return;
            Say("Stopping...", Plain);
            await EndServer();
            await Leave();
            Say("Server stopped.", Plain);
        }

        async void ServerEnded()
        {
            if (stopping || active == null || server.Running) return; // we stopped it, or Start() is reporting the failure
            string last = LastLog();
            await EndServer();
            await Leave();
            Say("The server stopped by itself. Last message: " + last, Bad);
        }

        // ---------- mods ----------

        async void LoadMods()
        {
            mods = await Task.Run(() => ModStore.Scan(set.GameDir));
            Bind(mods, "Mods", "ModSearch");
            Get<RadioButton>("ModTracks").Content = "Tracks (" + mods.Count(m => m.Kind == "tracks") + ")";
            Get<RadioButton>("ModCars").Content = "Cars (" + mods.Count(m => m.Kind == "cars") + ")";
            var list = mods;
            foreach (var m in list.OrderByDescending(x => x.Kind)) // tracks first, that tab opens first
            {
                if (list != mods) return; // a newer scan took over
                string key = m.Kind + "/" + m.Id, size;
                if (!sizes.TryGetValue(key, out size))
                {
                    try { size = await Task.Run(() => ModStore.Nice(ModStore.Bytes(m.Folder))); }
                    catch (IOException) { continue; } // moved or removed meanwhile
                    catch (UnauthorizedAccessException) { size = "?"; }
                    sizes[key] = size;
                }
                m.Size = size;
            }
        }

        // The running server has its own copies, but players in the game need these files.
        bool InUse(ModItem m)
        {
            return active != null && (m.Kind == "tracks" ? m.Id == activeTrack.Id : active.Cars.Contains(m.Id));
        }

        void ContentChanged()
        {
            LoadContent();
            ShowSetups();
            LoadMods();
        }

        // One file job at a time.
        async Task Work(Func<Task> job)
        {
            if (working) { Say("Still busy with the last mod. Try again in a moment.", Warn); return; }
            working = true;
            try { await job(); }
            catch (Exception ex)
            {
                string why = ex is UnauthorizedAccessException || (ex is IOException && Process.GetProcessesByName("acs").Length > 0)
                    ? " Close Assetto Corsa and try again." : "";
                Say(ex.Message + why, Bad);
            }
            finally { working = false; HideLoader(); }
        }

        async Task Toggle(ModItem m)
        {
            if (InUse(m)) { Say("Your running server uses this mod. Stop the server first.", Warn); return; }
            await Work(async () =>
            {
                bool on = !m.Enabled;
                await Task.Run(() => ModStore.SetEnabled(set.GameDir, m, on));
                ContentChanged();
                Say(m.Name + (on ? " is on." : " is off. The files are kept, so you can turn it back on."), Plain);
            });
        }

        async Task RemoveMod(ModItem m)
        {
            if (InUse(m)) { Say("Your running server uses this mod. Stop the server first.", Warn); return; }
            var used = set.Setups.Where(s => m.Kind == "tracks" ? s.TrackKey.StartsWith(m.Id + "/") : s.Cars.Contains(m.Id)).Select(s => s.ServerName).ToList();
            if (!await Ask("Remove " + m.Name + "?", "It goes to the Recycle Bin (" + m.Size + ")." + (used.Count == 0 ? "" : "\n\nThese setups use it: " + string.Join(", ", used)), "Remove")) return;
            await Work(async () =>
            {
                Say("Removing " + m.Name + "...", Plain);
                await Task.Run(() => ModStore.Remove(set.GameDir, m));
                sizes.Remove(m.Kind + "/" + m.Id);
                ContentChanged();
                Say(m.Name + " was moved to the Recycle Bin.", Plain);
            });
        }

        public async Task InstallMods(string[] files)
        {
            await Work(async () =>
            {
                Go("PageMods");
                var done = new List<string>(); var notes = new List<string>();
                foreach (string file in files)
                {
                    string shortName = System.IO.Path.GetFileName(file);
                    Incoming inc = null;
                    try
                    {
                        Say("Opening " + shortName + "...", Plain);
                        await Step(1, shortName, "Unloading the truck...");
                        inc = await Task.Run(() => ModStore.Open(file, System.IO.Path.Combine(home, "incoming")));
                        if (inc.Mods.Count == 0) notes.Add(shortName + ": no car or track found inside.");
                        foreach (var m in inc.Mods)
                        {
                            if (InUse(m)) { notes.Add(m.Name + ": your running server uses it. Stop the server first."); continue; }
                            if (ModStore.Exists(set.GameDir, m) && !ModStore.IsOriginal(set.GameDir, m.Kind, m.Id)
                                && !await Ask("Replace " + m.Name + "?", "You already have this mod (" + m.Id + "). The old copy goes to the Recycle Bin.", "Replace", "Keep old"))
                                continue;
                            Say("Installing " + m.Name + "...", Plain);
                            await Step(3, m.Name, m.Kind == "tracks" ? "Setting up the track..." : "Rolling it into the garage...");
                            try { await Task.Run(() => ModStore.Install(set.GameDir, inc, m)); }
                            catch (IOException ex) { notes.Add(ex.Message); continue; } // the other mods in the archive can still go in
                            sizes.Remove(m.Kind + "/" + m.Id);
                            done.Add(m.Name);
                        }
                        if (inc.Blocked > 0) notes.Add(shortName + ": " + inc.Blocked + " program file(s) were left out, because cars and tracks don't need them.");
                        if (inc.Extras.Count > 0) notes.Add(shortName + ": extra folders were not installed (" + string.Join(", ", inc.Extras.Distinct()) + "). If something is missing in the game, install this one with Content Manager.");
                    }
                    catch (Exception ex) { notes.Add(shortName + ": " + ex.Message); }
                    if (inc != null) await Task.Run(() => ModStore.Clean(inc));
                }
                if (done.Count > 0) { await Step(5, done.Count == 1 ? done[0] : done.Count + " mods", "Final checks..."); ContentChanged(); await GreenFlag("Ready to race!"); }
                HideLoader();
                Say(done.Count == 0 ? "Nothing was installed." : "Installed: " + string.Join(", ", done), done.Count == 0 ? Warn : Good);
                if (notes.Count > 0) await Ask("Good to know", string.Join("\n\n", notes), "OK", null);
            });
        }

        async Task Pack(List<ModItem> list, string name)
        {
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            var save = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save the zip for your friends", FileName = name + " mods.zip", Filter = "Zip file|*.zip",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            };
            if (save.ShowDialog(Win) != true) return;
            await Work(async () =>
            {
                int last = -1;
                await Step(0, name, "Loading the trailer...");
                await Task.Run(() => ModStore.Pack(list, save.FileName, p =>
                {
                    if (p == last) return;
                    last = p;
                    Win.Dispatcher.BeginInvoke(new Action(() => { if (!working) return; Lights(p / 20, "#FF2B45"); Get<TextBlock>("LoadText").Text = "Loading the trailer... " + p + "%"; }));
                }));
                Say("Saved " + save.FileName + " (" + ModStore.Nice(new FileInfo(save.FileName).Length) + "). Friends can drop it into Content Manager.", Good);
            });
        }

        async void OnClosing(object o, CancelEventArgs e)
        {
            if (closeNow || active == null) { EndVoice(); return; }
            e.Cancel = true;
            if (!await Ask("Stop the server?", "Closing this window stops the server for everyone.", "Stop and close")) return;
            await Stop();
            closeNow = true;
            Win.Close();
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            using (var one = new Mutex(false, "AcServerHost.SingleWindow"))
            {
                bool first;
                // After an update the old window is still closing, so wait for it.
                try { first = one.WaitOne(args.Contains("--updated") ? 15000 : 0); }
                catch (AbandonedMutexException) { first = true; }
                if (!first) { MessageBox.Show("AC Server Host is already open.", "AC Server Host"); return; }
                string home = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                new Application().Run(new HostWindow(home).Win);
            }
        }
    }
}
