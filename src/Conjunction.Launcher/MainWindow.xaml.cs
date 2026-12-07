using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Conjunction.Shared;
using Conjunction.Launcher.Sync;
using Microsoft.Win32;

namespace Conjunction.Launcher
{
    public partial class MainWindow : Window
    {
        private readonly ObservableCollection<ServerItem> _items = new ObservableCollection<ServerItem>();
        private readonly ServerNet _net = new ServerNet();
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        private string _settingsPath;
        private bool _devSettings; // --settings <file>: dev shots, the path never moves
        private readonly Settings _settings;
        private string _kspDir = "";
        private DateTime _nextRefresh;

        private static Brush B(string key) { return (Brush)Application.Current.Resources[key]; }

        public MainWindow()
        {
            InitializeComponent();
            ServerItem.Lit = B("Text"); ServerItem.Unlit = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            // Settings live in %APPDATA%\Conjunction, never beside the exe or in KSP, so an update or a new KSP folder keeps them.
            // An older ConjunctionLauncher.json beside the exe is moved there once. --settings <file>: dev shots only.
            // With the player's choice "keep my data in the KSP folder", they live in that KSP's GameData/Conjunction/PluginData
            // instead; the launcher finds that KSP from its own folder or from --ksp (the Start menu shortcut carries it).
            var args = Environment.GetCommandLineArgs(); int si = Array.IndexOf(args, "--settings"), ki = Array.IndexOf(args, "--ksp");
            string kspArg = ki > 0 && ki + 1 < args.Length && IsKspDir(args[ki + 1]) ? Path.GetFullPath(args[ki + 1]) : null;
            string kspHere = IsKspDir(exeDir) ? exeDir : kspArg;
            _devSettings = si > 0 && si + 1 < args.Length;
            if (_devSettings) _settingsPath = Path.GetFullPath(args[si + 1]);
            else if (kspHere != null && UserData.InKsp(kspHere)) _settingsPath = KspSettingsPath(kspHere);
            else { _settingsPath = Path.Combine(AppDataDir(), "launcher.json"); MigrateSettings(Settings.PathFor(exeDir), _settingsPath); }
            _settings = Settings.Load(_settingsPath);
            if (!_devSettings && kspHere != null && UserData.InKsp(kspHere)) _settings.Storage = "ksp";
            foreach (var s in _settings.Servers) Track(s);
            foreach (var r in _settings.Recent) { Hook(r); _recent.Add(r); } // before anything can Save()

            // The launcher belongs in the KSP folder; a remembered folder is the fallback. (Before the name box: setting it saves.)
            if (IsKspDir(exeDir)) _kspDir = exeDir;
            else if (kspArg != null) _kspDir = kspArg;
            else if (IsKspDir(_settings.KspDir)) _kspDir = _settings.KspDir;
            UpdateCacheRoot();
            LoadCompat();
            NameBox.Text = _settings.PlayerName;
            ScanInstall();
            InitTabs();
            LoadWallpaper();
            Loaded += (s, e) => GlassBackdrop(this);
            DevOffscreen();
            if (Array.IndexOf(args, "--shot") < 0 && Array.IndexOf(args, "--offscreen") < 0) Loaded += (s, e) => FirstRun(); // privacy notice, then setup if needed
            LauncherVer.Text = "Launcher " + Version();
            Loaded += (s, e) => StartUpdateCheck(); // its own update, and an older Start menu copy replaced (docs/compatibility.md)
            Loaded += (s, e) => FetchCompat(); // SpaceODY's mod compatibility data (MainWindow.Compat.cs)
            ShowModLogo();
            SourceInitialized += (s, e) => DarkTitleBar();

            _timer.Tick += (s, e) =>
            {
                _net.Poll();
                if (DateTime.UtcNow > _nextRefresh && EditOverlay.Visibility != Visibility.Visible && JoinOverlay.Visibility != Visibility.Visible) RefreshAll();
            };
            _timer.Start();
            Closed += (s, e) => { _timer.Stop(); _net.Dispose(); };
            DevShot();
            ShotOnRequest();
        }

        // Dev only: with CONJ_SHOT_DIR set, writing a file name into <dir>/shot.req saves the window there as a PNG.
        // Used by the cold end-user test, which drives the real window through UI Automation while it stays off-screen.
        /// <summary>Fills the header's logo slot from Assets/mod-logo.png when the build carries one; the slot stays hidden otherwise.</summary>
        private void ShowModLogo()
        {
            try
            {
                var uri = new Uri("pack://application:,,,/Assets/mod-logo.png");
                if (Application.GetResourceStream(uri) == null) return;
                ModLogo.Source = new System.Windows.Media.Imaging.BitmapImage(uri);
                ModLogo.Visibility = Visibility.Visible;
            }
            catch (Exception) { } // no logo in this build
        }

        private void ShotOnRequest()
        {
            string dir = Environment.GetEnvironmentVariable("CONJ_SHOT_DIR");
            if (string.IsNullOrEmpty(dir)) return;
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            t.Tick += (s, e) =>
            {
                string req = Path.Combine(dir, "shot.req");
                if (!File.Exists(req)) return;
                try
                {
                    string name = Path.GetFileName(File.ReadAllText(req).Trim());
                    File.Delete(req);
                    var root = (FrameworkElement)Content;
                    var bmp = new RenderTargetBitmap((int)root.ActualWidth * 2, (int)root.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                    using (var f = File.Create(Path.Combine(dir, name))) enc.Save(f);
                }
                catch (Exception) { }
            };
            t.Start();
        }

        // Dev check without touching the desktop: --shot <png> [--join <row>] [--select <row>] [--edit] renders the window off-screen after a
        // few seconds, saves it and exits (used to verify the UI; never needed by players).
        /// <summary>
        /// Dev tests only (--offscreen DIR, with --settings): the window opens off-screen without taking focus, for a test to
        /// drive through UI Automation; a file DIR\shot asks for a picture of the window (DIR\shot.png).
        /// </summary>
        private void DevOffscreen()
        {
            var a = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(a, "--offscreen");
            if (i < 0 || i + 1 >= a.Length || !_devSettings) return;
            string dir = a[i + 1];
            WindowStartupLocation = WindowStartupLocation.Manual; Left = -4000; Top = 0; ShowActivated = false; ShowInTaskbar = false;
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            t.Tick += (s, e) =>
            {
                string req = Path.Combine(dir, "shot");
                if (!File.Exists(req)) return;
                try
                {
                    var root = (FrameworkElement)Content;
                    var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                    using (var f = File.Create(Path.Combine(dir, "shot.png"))) enc.Save(f);
                }
                finally { File.Delete(req); }
            };
            t.Start();
        }

        private void DevShot()
        {
            var a = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(a, "--shot");
            if (i < 0 || i + 1 >= a.Length) return;
            string png = a[i + 1];
            int j = Array.IndexOf(a, "--join"); int row = j > 0 && j + 1 < a.Length ? int.Parse(a[j + 1]) : -1;
            bool edit = Array.IndexOf(a, "--edit") > 0;
            bool click = Array.IndexOf(a, "--click") > 0; // press the dialog's main button once (e.g. Install mods), shoot when done
            _devShot = true;
            WindowStartupLocation = WindowStartupLocation.Manual; Left = -4000; Top = 0; ShowActivated = false; ShowInTaskbar = false;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) }; int step = 0;
            t.Tick += (s, e) =>
            {
                step++;
                if (step == 1)
                {
                    if (row >= 0 && row < _items.Count) { ShowSaved(); UpdateConjunction(); List.SelectedIndex = row; StartJoin(_items[row]); } // as on a normal start
                    else if (edit) OpenEditor(_items.Count > 0 ? _items[0] : null);
                    else if (Array.IndexOf(a, "--privacy") > 0) ShowPrivacy();
                    else if (Array.IndexOf(a, "--about") > 0) About_Click(null, null);
                    else if (Array.IndexOf(a, "--setup") > 0) { int q = Array.IndexOf(a, "--setup"); if (q + 2 < a.Length && a[q + 2] == "--dir") _setupDir = a[q + 3]; ShowSetup(int.Parse(a[q + 1])); }
                    else if (Array.IndexOf(a, "--mods") > 0) { int q = Array.IndexOf(a, "--mods"); if (q + 1 < a.Length && !a[q + 1].StartsWith("--")) ModSearch.Text = a[q + 1];
                        int pk = Array.IndexOf(a, "--pick"); if (pk > 0 && pk + 1 < a.Length) foreach (var id in a[pk + 1].Split(',')) _picked[id.Split('@')[0]] = id; // --pick id,id: picked, not installed
                        OpenPersonal(); }
                    else if (_items.Count > 0) { int q = Array.IndexOf(a, "--select"); List.SelectedIndex = q > 0 && q + 1 < a.Length ? Math.Min(int.Parse(a[q + 1]), _items.Count - 1) : 0; } // --select N: that row, expanded
                    return;
                }
                if (click && (step == 2 || (_confirm != null && step < 60)) && LaunchBtn.Visibility == Visibility.Visible)
                {
                    if (_confirm != null && Array.IndexOf(a, "--confirm-shot") > 0) { click = false; } // stop at the confirmation to photograph it
                    else { Launch_Click(null, null); return; }
                }
                if (click && step < 60 && !JoinCancel.IsEnabled) return;
                if (ModsOverlay.Visibility == Visibility.Visible && (_catalog == null || ModResults.ItemsSource == null) && step < 60) return; // CKAN's list still loading
                if (Array.IndexOf(a, "--showall") > 0 && step == 2 && ShowAllBtn.Visibility == Visibility.Visible) { ShowAll_Click(null, null); return; }
                t.Stop();
                var root = (FrameworkElement)Content;
                var bmp = new RenderTargetBitmap((int)root.ActualWidth * 2, (int)root.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
                bmp.Render(root);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                using (var f = File.Create(png)) enc.Save(f);
                Close();
            };
            t.Start();
        }

        /// <summary>%APPDATA%\Conjunction. Not created here: nothing is written there unless the player chose it.</summary>
        private static string AppDataDir() { return Path.Combine(DevUserFolder("CONJ_APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Conjunction"); }
        /// <summary>Dev tests only: CONJ_APPDATA / CONJ_LOCALAPPDATA stand in for the user folders, so a test never touches real data.</summary>
        private static string DevUserFolder(string env) { string v = Environment.GetEnvironmentVariable(env); return string.IsNullOrEmpty(v) ? null : v; }
        private static string KspSettingsPath(string ksp) { return Path.Combine(UserData.PluginData(ksp), "launcher.json"); }

        private static void MigrateSettings(string old, string now)
        {
            try
            {
                if (!File.Exists(old) || File.Exists(now)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(now));
                File.Copy(old, now);
                File.Move(old, old + ".moved"); // kept for reference; the launcher no longer reads it
            }
            catch (Exception) { }
        }

        private static bool IsKspDir(string d) { return !string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, "KSP_x64.exe")); }

        private void Save()
        {
            _settings.Servers.Clear(); _settings.Servers.AddRange(_items);
            _settings.Recent.Clear(); _settings.Recent.AddRange(_recent);
            _settings.PlayerName = NameBox.Text.Trim(); _settings.KspDir = _kspDir;
            if (_settings.Storage.Length == 0 && !_devSettings) return; // nothing is written anywhere before the privacy choice
            if (_settings.Storage == "ksp" && !_devSettings)
            {
                if (!IsKspDir(_kspDir)) return; // kept in memory until setup has a KSP folder
                _settingsPath = KspSettingsPath(_kspDir);
                try { if (!UserData.InKsp(_kspDir)) UserData.SetInKsp(_kspDir, true); } catch (Exception) { }
            }
            UpdateCacheRoot();
            try { Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)); _settings.Save(_settingsPath); } catch (Exception e) { MessageBox.Show(this, "Could not save the server list: " + e.Message, "Conjunction"); }
        }

        // ---------------- install ----------------
        private InstalledMods _installed;
        private void ScanInstall()
        {
            try { UpdateCacheLink(); } catch (Exception) { }
            // the full path carries the Windows user name: only the folder's own name unless addresses are shown
            KspDirText.Text = _kspDir.Length == 0 ? "" : ServerItem.ShowAddresses ? _kspDir : "…\\" + Path.GetFileName(_kspDir.TrimEnd('\\', '/'));
            KspDirText.ToolTip = ServerItem.ShowAddresses ? _kspDir : null;
            if (_kspDir.Length == 0)
            {
                KspVer.Text = "No KSP folder"; ConjVer.Text = "";
                InstallText.Text = "Choose the KSP copy for Conjunction (Change folder).";
                InstallText.Foreground = B("Warn"); _installed = null; return;
            }
            _installed = InstalledMods.Scan(_kspDir);
            var conj = _installed.Find("Conjunction"); var h = _installed.Find("Harmony2"); var mm = _installed.Find("ModuleManager");
            KspVer.Text = "KSP " + (_installed.KspVersion.Length > 0 ? _installed.KspVersion : "version unknown");
            ConjVer.Text = conj != null ? "Conjunction " + conj.Version : "Conjunction not installed";
            ConjVer.Foreground = conj != null ? B("Text") : B("Warn");
            var missing = new List<string>();
            if (h == null) missing.Add("Harmony"); if (mm == null) missing.Add("ModuleManager");
            int others = _installed.Mods.Count(m => m.Source != "dlc" && !new[] { "Conjunction", "Harmony2", "ModuleManager" }.Contains(m.Id, StringComparer.OrdinalIgnoreCase));
            InstallText.Text = missing.Count > 0 ? "Missing " + string.Join(" and ", missing) + ", which Conjunction needs."
                             : "Harmony " + h.Version + ", ModuleManager " + mm.Version + (others > 0 ? ", and " + others + " other mod" + (others == 1 ? "" : "s") : "") + ".";
            InstallText.Foreground = missing.Count > 0 ? B("Warn") : B("Muted");
            var have = ModCompat.Dlcs.Select(d => _installed.Find(d.Id)).Where(m => m != null).Select(m => ModCompat.FindDlc(m.Id).Name + (m.Version.Length > 0 ? " " + m.Version : "")).ToList();
            DlcText.Text = have.Count > 0 ? "Expansions: " + string.Join(", ", have) + "." : "No expansions (Making History, Breaking Ground).";
            ImportDlcBtn.Visibility = have.Count < ModCompat.Dlcs.Length ? Visibility.Visible : Visibility.Collapsed;
            if (_items != null) foreach (var it in _items) ShowNeeds(it);
        }

        private static string Version()
        {
            return Protocol.ModVersion; // = the csproj <Version> (unit test), with "-b" for a beta
        }

        // Theme.md: the newest photo whose release is not after this version (a photo with no release counts as the oldest).
        private static List<object> Wallpapers()
        {
            try
            {
                var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Wallpapers/wallpapers.json"));
                using (var r = new StreamReader(res.Stream)) return MiniJson.Parse(r.ReadToEnd()) as List<object>;
            }
            catch (Exception) { return null; }
        }

        /// <summary>The photo this launcher version brings: the one with the newest "release" not above its own version.</summary>
        private static object NewestWallpaper(List<object> list)
        {
            object pick = null; string best = null;
            foreach (var o in list ?? new List<object>())
            {
                string rel = MiniJson.Str(o, "release") ?? "";
                if (rel.Length > 0 && ModCompat.CompareVersions(rel, Version()) > 0) continue;
                if (pick == null || (rel.Length > 0 && (best == null || best.Length == 0 || ModCompat.CompareVersions(rel, best) >= 0))) { pick = o; best = rel; }
            }
            return pick;
        }

        private void LoadWallpaper()
        {
            try
            {
                var list = Wallpapers();
                object pick = NewestWallpaper(list);
                // the player's own choice (About), if this launcher still has that photo
                if (!string.IsNullOrEmpty(_settings?.Wallpaper)) foreach (var o in list) if (MiniJson.Str(o, "id") == _settings.Wallpaper) pick = o;
                // dev: --wall <id> shows a given photo (used to check button contrast on every wallpaper)
                var a = Environment.GetCommandLineArgs(); int w = Array.IndexOf(a, "--wall");
                if (w > 0 && w + 1 < a.Length) foreach (var o in list) if (MiniJson.Str(o, "id") == a[w + 1]) pick = o;
                if (pick == null) return;
                Wallpaper.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/Wallpapers/" + MiniJson.Str(pick, "id") + ".jpg"));
                CreditText.Text = MiniJson.Str(pick, "title") + ". " + MiniJson.Str(pick, "credit");
            }
            catch (Exception) { /* the plain background is fine */ }
        }

        // Glass buttons show the blurred wallpaper behind them (BlurHost), cut to their own rectangle, the way CSS backdrop-filter
        // does on the web admin. Each one gets its own VisualBrush whose viewbox follows the button's position.
        private void GlassBackdrop(DependencyObject root)
        {
            var glass = (Style)FindResource("GlassButton");
            foreach (var child in LogicalTreeHelper.GetChildren(root))
            {
                var d = child as DependencyObject; if (d == null) continue;
                var b = d as Button;
                if (b != null && b.Style == glass)
                {
                    var brush = new VisualBrush(BlurHost) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
                    b.Tag = brush;
                    EventHandler sync = (s, e) =>
                    {
                        if (!b.IsVisible || b.ActualWidth <= 0) return;
                        try
                        {
                            var r = b.TransformToVisual(BlurHost).TransformBounds(new Rect(0, 0, b.ActualWidth, b.ActualHeight));
                            if (brush.Viewbox != r) brush.Viewbox = r;
                        }
                        catch (InvalidOperationException) { /* not in the tree yet */ }
                    };
                    b.LayoutUpdated += sync;
                }
                GlassBackdrop(d);
            }
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        private void DarkTitleBar()
        {
            try { int on = 1; DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle, 20, ref on, 4); } catch (Exception) { }
        }

        private void UpdateCacheLink()
        {
            long b = new Sync.LocalCache().Size();
            ClearCacheBtn.Content = b > 0 ? "Clear download cache (" + (b / 1048576.0).ToString(b < 10L << 20 ? "0.0" : "0") + " MB)" : "Download cache is empty";
            ClearCacheBtn.IsEnabled = b > 0;
        }
        private void ClearCache_Click(object sender, RoutedEventArgs e)
        {
            if (JoinOverlay.Visibility == Visibility.Visible) return; // not while a sync may be using it
            new Sync.LocalCache().Clear();
            UpdateCacheLink();
        }

        private void Folder_Click(object sender, RoutedEventArgs e)
        {
            // the same checked path as the first run: version, single-player saves, Steam's own folder, then Conjunction installed
            _setupDir = _kspDir; ShowSetup(2);
        }

        // ---------------- list ----------------
        private ServerItem Selected => List.SelectedItem as ServerItem;
        private void Track(ServerItem it) { _items.Add(it); Hook(it); }

        private void UpdateButtons()
        {
            var it = Selected; bool has = it != null;
            JoinBtn.IsEnabled = has; EditBtn.IsEnabled = has; RemoveBtn.IsEnabled = has;
            EditBtn.Visibility = _tab == Tab.Saved ? Visibility.Visible : Visibility.Collapsed;
            RemoveBtn.Visibility = _tab == Tab.Public ? Visibility.Collapsed : Visibility.Visible;
            SaveBtn.Visibility = _tab == Tab.Saved ? Visibility.Collapsed : Visibility.Visible;
            SaveBtn.IsEnabled = has && !IsSaved(it);
            UpdateHero();
            UpdateCounts();
            EmptyHint.Text = EmptyText();
            EmptyHint.Visibility = Current.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RetryPublicBtn.Visibility = _tab == Tab.Public && _publicDown && Current.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateButtons();
            var it = Selected;
            // clicking a server opens its details (launcher.md "Server details"); one row open at a time
            foreach (var o in e.RemovedItems) if (o is ServerItem r) r.Expanded = false;
            if (it != null) { it.Expanded = true; ShowWhole(it); }
            // the server punches back a moment after the order: ping right away and once more 2 s later, so the first
            // answer does not read "Not answering" while the path is still opening
            if (it != null && it.Punch) OpenPath(it, err => { if (err == null) { Ping(it); PingLater(it, 2000); } else it.SetStatus(it.Address, "Could not open the connection: " + err, tag: "Unreachable", tagBrush: B("Muted"), dim: true); });
        }

        private void UpdateHero()
        {
            var it = Selected;
            if (it == null) { HeroTitle.Text = _tab == Tab.Saved && _items.Count == 0 ? "Add your first server" : "Choose a server"; HeroStat.Text = "Pick one from the list to see who is playing."; HeroSignal.DataContext = null; return; }
            HeroTitle.Text = it.Title;
            HeroStat.Text = (it.Summary.Length > 0 ? it.Summary : "Asking the server …") + (it.NeedsLong.Length > 0 ? ". " + it.NeedsLong : "");
            HeroSignal.DataContext = it;
        }
        /// <summary>After a row opens, scroll so all of it shows (the list is short; a lower row would open out of sight).</summary>
        private void ShowWhole(ServerItem it)
        {
            Dispatcher.BeginInvoke(new Action(() => (List.ItemContainerGenerator.ContainerFromItem(it) as FrameworkElement)?.BringIntoView()), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        /// <summary>The row's chevron: folds or opens that row's details (and selects it when opening).</summary>
        private void Details_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is ServerItem it)) return;
            e.Handled = true;
            if (it.Expanded) { it.Expanded = false; return; }
            if (Selected != it) List.SelectedItem = it; else { it.Expanded = true; ShowWhole(it); }
        }
        private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e) { if (Selected != null) StartJoin(Selected); }
        private void NameBox_TextChanged(object sender, TextChangedEventArgs e) { if (_settings != null) { _settings.PlayerName = NameBox.Text.Trim(); Save(); } }
        private void Refresh_Click(object sender, RoutedEventArgs e) { RefreshAll(); ScanInstall(); }

        private void ShowAddresses_Click(object sender, RoutedEventArgs e)
        {
            ServerItem.ShowAddresses = !ServerItem.ShowAddresses; // never saved: every start is hidden again
            ShowAddrBtn.Content = ServerItem.ShowAddresses ? "Hide addresses" : "Show addresses";
            foreach (var it in _items.Concat(_recent).Concat(_public)) it.Remask();
            ScanInstall(); UpdateHero();
        }

        private void RefreshAll()
        {
            _nextRefresh = DateTime.UtcNow.AddSeconds(15);
            FetchOfficial(); // SpaceODY's official servers (MainWindow.Official.cs), at most every 10 min
            if (_tab == Tab.Public) RefreshPublic();
            else { foreach (var it in Current) Ping(it); if (_official != null && _official.Servers.Count > 0) RefreshPublic(false); }
        }

        private async void PingLater(ServerItem it, int ms)
        {
            await System.Threading.Tasks.Task.Delay(ms);
            if (Selected == it) Ping(it);
        }

        private async void Ping(ServerItem it)
        {
            string host; int port;
            if (!LaunchTicket.ParseAddress(it.Address, out host, out port)) { it.SetStatus("Not a valid address: " + it.Address, "This address is not valid. Edit the server to fix it.", tag: "Bad address", tagBrush: B("Bad"), dim: true); return; }
            // the selected server behind a home router stays live: its path is reopened (at most every 20 s) and pinged again,
            // so ping and the exact player count keep updating; other punch rows show their signed listing until selected
            if (it.Punch && DateTime.UtcNow - it.PunchedUtc > TimeSpan.FromSeconds(25) && it == Selected && _tab == Tab.Public)
            { OpenPath(it, err => { if (err == null && DateTime.UtcNow - it.PunchedUtc <= TimeSpan.FromSeconds(25)) Ping(it); }); return; }
            if (it.Punch && DateTime.UtcNow - it.PunchedUtc > TimeSpan.FromSeconds(25)) { if (it.Listing != null) ShowListed(it); else if (it.Status == null) it.SetStatus(it.Address + ", behind a home router", "Hosted behind a home router: select it to open the connection."); return; }
            if (it.Status == null) it.SetStatus(it.Address, "", tag: "Checking", tagBrush: B("Muted"));
            System.Net.IPEndPoint ep;
            try { ep = await ServerNet.Resolve(host, port); }
            catch (Exception) { it.SetStatus(it.Address + ", address not found", "The address " + host + " was not found. Check it with your host.", tag: "Not found", tagBrush: B("Bad"), dim: true); return; }
            _net.Ping(ep, (st, ms) =>
            {
                if (st == null) { it.SetStatus(it.Address + ", not answering", "Not answering. The server may be off, or the address or port is wrong.", tag: "Offline", tagBrush: B("Muted"), dim: true); return; }
                bool match = Protocol.Common(st.MinProtocol, st.Protocol) != 0; // a protocol both speak (docs/compatibility.md)
                string line2 = WordFilter.Default.MaskText(st.Name ?? "") + ", " + it.Address + (match ? "" : ". Runs Conjunction " + st.ModVersion + ", you have " + Protocol.ModVersion);
                string summary = (match ? "Online" : "Online, Conjunction " + st.ModVersion) + ", " + st.Players + " of " + st.MaxPlayers + " players, " + ms + " ms";
                it.SetStatus(line2, summary, st, ms, match ? (st.Password ? "Password" : "") : "Other version", match ? B("Muted") : B("Warn"));
                // which paid expansions it needs: read from its modpack now and then (a few small packets)
                if (match && DateTime.UtcNow - it.PackCheckedUtc > TimeSpan.FromMinutes(5))
                {
                    it.PackCheckedUtc = DateTime.UtcNow;
                    _net.FetchModPack(ep, (pack, err) =>
                    {
                        if (pack == null) { it.PackCheckedUtc = DateTime.MinValue; return; }
                        it.Pack = pack;
                        it.NeedDlc = pack.Depends.Where(d => ModCompat.IsDlc(d.Id)).Select(d => ModCompat.FindDlc(d.Id).Id).Distinct().ToList();
                        ShowNeeds(it);
                    });
                }
            });
        }

        /// <summary>"Needs Breaking Ground" on the row: red while this KSP lacks it, muted once it is there.</summary>
        private void ShowNeeds(ServerItem it)
        {
            if (it.NeedDlc.Count == 0) { it.SetNeeds("", "", null); return; }
            var names = it.NeedDlc.Select(id => ModCompat.FindDlc(id).Name).ToList();
            var lacking = it.NeedDlc.Where(id => _installed == null || _installed.Find(id) == null).Select(id => ModCompat.FindDlc(id).Name).ToList();
            string list = string.Join(" and ", names);
            it.SetNeeds("Needs " + list,
                        lacking.Count == 0 ? "Needs " + list + ", which you have." : "Needs " + list + ": use Import DLC.",
                        lacking.Count == 0 ? B("Muted") : B("Bad"));
        }

        // ---------------- add / edit / remove ----------------
        private ServerItem _editing; // null = adding

        private void Add_Click(object sender, RoutedEventArgs e) { OpenEditor(null); }
        private void Edit_Click(object sender, RoutedEventArgs e) { if (Selected != null) OpenEditor(Selected); }

        private void OpenEditor(ServerItem it)
        {
            _editing = it;
            EditTitle.Text = it == null ? "Add server" : "Edit server";
            EdName.Text = it?.Name ?? ""; EdPass.Password = it?.Password ?? "";
            _keepAddr = it != null && !ServerItem.ShowAddresses; // streamer-safe: an existing address is not put on screen
            EdAddr.Text = _keepAddr ? "" : it?.Address ?? "";
            EdAddrHint.Text = _keepAddr ? "Hidden. Leave it empty to keep the address, or type a new one." : "Host name or IP, with :port unless it is 7654.";
            EditOverlay.Visibility = Visibility.Visible;
            EdAddr_TextChanged(null, null);
            (it == null ? EdName : EdAddr).Focus();
        }

        private bool _keepAddr;
        private void EdAddr_TextChanged(object sender, TextChangedEventArgs e)
        {
            string h; int p;
            EdSave.IsEnabled = (_keepAddr && EdAddr.Text.Trim().Length == 0) || LaunchTicket.ParseAddress(EdAddr.Text, out h, out p);
        }

        private void EdSave_Click(object sender, RoutedEventArgs e)
        {
            var it = _editing ?? new ServerItem();
            it.Name = EdName.Text.Trim(); if (!(_keepAddr && EdAddr.Text.Trim().Length == 0)) it.Address = EdAddr.Text.Trim(); it.Password = EdPass.Password.Replace("\r", "").Replace("\n", "");
            if (_editing == null) { Track(it); ShowSaved(); List.SelectedItem = it; }
            it.Refresh();
            EditOverlay.Visibility = Visibility.Collapsed;
            Save(); UpdateButtons(); Ping(it);
        }

        private void EdCancel_Click(object sender, RoutedEventArgs e) { EditOverlay.Visibility = Visibility.Collapsed; }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            var it = Selected; if (it == null || _tab == Tab.Public) return;
            if (_tab == Tab.Recent) { _recent.Remove(it); Save(); UpdateButtons(); return; }
            if (MessageBox.Show(this, "Remove " + it.Title + " from your list?\nYour progress on that server is kept by the server.", "Remove server",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            _items.Remove(it); Save(); UpdateButtons();
        }

        // ---------------- join ----------------
        private sealed class Line
        {
            public string Text { get; set; } public Brush Brush { get; set; }
            /// <summary>Segoe Fluent glyph that says what the line is: blocked, warning, matches, or nothing for log lines.</summary>
            public string Glyph { get; set; } = "";
        }
        private ServerItem _joining;
        private int _joinSeq;

        private void Join_Click(object sender, RoutedEventArgs e) { if (Selected != null) StartJoin(Selected); }

        private bool _tidied; // the launcher already synced mods during this join: don't offer it again
        private async void StartJoin(ServerItem it)
        {
            _tidied = false;
            UpdateConjunction(); // the launcher and its Conjunction.dll are a pair: catch up if KSP was running when the launcher started
            int seq = ++_joinSeq;
            _joining = it;
            JoinTitle.Text = "Joining " + it.Title;
            Findings.ItemsSource = null; ShowAllBtn.Visibility = Visibility.Collapsed;
            LaunchBtn.Visibility = Visibility.Collapsed;
            JoinOverlay.Visibility = Visibility.Visible;

            string name = NameBox.Text.Trim();
            if (!Hashing.IsValidName(name)) { JoinFail("Type a player name first (up to " + Protocol.MaxNameLength + " letters, digits, spaces, - or _)."); return; }
            if (_kspDir.Length == 0) { JoinFail("Choose your Conjunction KSP folder first (Change folder, bottom left)."); return; }
            if (KspRunning()) { JoinFail("KSP from this folder is already running. Quit it first; the launcher starts it for you."); return; }
            string host; int port;
            if (!LaunchTicket.ParseAddress(it.Address, out host, out port)) { JoinFail(it.Mask("Not a valid address: " + it.Address)); return; }

            if (it.Punch)
            {
                JoinStatus.Text = "Opening the connection through your router …";
                var opened = new TaskCompletionSource<string>();
                OpenPath(it, err => opened.TrySetResult(err));
                string perr = await opened.Task;
                if (seq != _joinSeq) return;
                if (perr != null) { JoinFail("Could not reach this server through its home router: " + perr + " Some home networks block this; the host can use playit.gg instead."); return; }
            }
            JoinStatus.Text = "Asking the server for its mod list …";
            System.Net.IPEndPoint ep;
            try { ep = await ServerNet.Resolve(host, port); }
            catch (Exception) { if (seq == _joinSeq) JoinFail(it.Mask("The address " + host + " was not found.")); return; }
            if (seq != _joinSeq) return;
            _net.FetchModPack(ep, (pack, err) =>
            {
                if (seq != _joinSeq || JoinOverlay.Visibility != Visibility.Visible) return;
                if (pack == null) { JoinFail(err); return; }
                ShowCheck(it, pack);
            });
        }

        private void JoinFail(string text)
        {
            JoinStatus.Text = text; JoinStatus.Foreground = B("Bad");
            LaunchBtn.Visibility = Visibility.Collapsed; JoinCancel.Content = "Close";
        }

        // the installed mods a server's mods depend on (ClickThroughBlocker for HangerExtenderExtended): not extras, never "for
        // another server" (#6). Worked out off the UI thread from the CKAN-meta copy the launcher already has; none yet: none.
        private readonly Dictionary<string, HashSet<string>> _packDeps = new Dictionary<string, HashSet<string>>();
        private string DepsKey(ModPack pack)
        {
            string man = ""; try { man = string.Join(",", Manifest.Load(_kspDir).Mods.Values.Select(e => e.Id + "=" + e.Version).OrderBy(x => x, StringComparer.Ordinal)); } catch (Exception) { }
            return _kspDir + "|" + string.Join(",", pack.Depends.Select(d => d.Id + "=" + d.Version)) + "|" + man;
        }
        private HashSet<string> PackDeps(ModPack pack, InstalledMods mine)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string archive = Path.Combine(Manifest.DataDir(_kspDir), "ckan-meta.tar.gz");
                if (!File.Exists(archive)) return set;
                var server = new ModPack { Name = "server", KspVersion = pack.KspVersion };
                server.Depends.AddRange(pack.Depends);
                var plan = Resolver.Plan(server, mine, Manifest.Load(_kspDir), new CkanMeta(archive));
                set.UnionWith(plan.Kept); foreach (var m in plan.Install) set.Add(m.Id);
            }
            catch (Exception) { }
            return set;
        }

        private void ShowCheck(ServerItem it, ModPack pack)
        {
            ScanInstall();
            string depsKey = _installed != null ? DepsKey(pack) : null;
            HashSet<string> deps = null;
            if (depsKey != null && !_packDeps.TryGetValue(depsKey, out deps))
            {
                JoinStatus.Text = "Checking your mods …";
                var mine = _installed;
                Task.Run(() => PackDeps(pack, mine)).ContinueWith(t =>
                {
                    _packDeps[depsKey] = t.Status == TaskStatus.RanToCompletion ? t.Result : new HashSet<string>();
                    if (seqOk(it)) ShowCheck(it, pack);
                }, TaskScheduler.FromCurrentSynchronizationContext());
                return;
            }
            var found = ModCompat.Verify(pack, _installed, deps);
            // Theme.md "Mod lists": counts, not a pillar of mods. Only a mod with an actual problem gets its own line;
            // everything else is one summary line each, with the full list behind "Show all".
            var lines = new List<Line>();
            foreach (var f in found.Where(x => x.Level == ModCompat.Level.Block)) lines.Add(new Line { Text = f.Text, Brush = B("Bad"), Glyph = "\uE711" });
            var extras = found.Where(x => x.Status == "extra").Select(x => x.Mod).ToList();
            if (extras.Count > 0)
                lines.Add(new Line { Text = Count(extras.Count, "other mod") + " installed that this server does not list (" + Names(extras) + "). If " + (extras.Count == 1 ? "it adds or changes" : "they add or change") + " parts, the server will refuse you.", Brush = B("Warn"), Glyph = "\uE7BA" });
            if (it.Status != null && it.Status.Password && it.Password.Length == 0)
                lines.Add(new Line { Text = "This server has a password and you have not entered one (Edit the server).", Brush = B("Warn"), Glyph = "\uE7BA" });
            var all = new List<Line>(lines);
            int ready = 0;
            foreach (var d in pack.Depends)
            {
                var m = _installed.Find(d.Id);
                if (m == null || (d.Version != null && ModCompat.CompareVersions(m.Version, d.Version) != 0)) continue;
                ready++;
                all.Add(new Line { Text = (ModCompat.IsDlc(d.Id) ? ModCompat.FindDlc(d.Id).Name : d.Id) + " " + m.Version + ": ready.", Brush = B("Good"), Glyph = "\uE73E" });
            }
            var untested = found.Where(x => (x.Status == "untested" || x.Status == "newer") && pack.Find(x.Mod) != null).ToList(); // the server's mods; extras have their own line
            foreach (var f in untested) all.Add(new Line { Text = f.Text, Brush = B("Muted"), Glyph = "\uE946" });
            if (ready > 0) lines.Add(new Line { Text = Count(ready, "mod") + (_synced ? " synced" : " ready") + (ready == pack.Depends.Count ? ", everything the server lists." : "."), Brush = B("Good"), Glyph = "\uE73E" });
            // a modded server: one plain disclaimer, never a claim that a mod is approved (blocked mods are refused outright)
            if (pack.Depends.Any(d => !ModCompat.IsDlc(d.Id) && !CoreMods.Contains(d.Id)))
                lines.Add(new Line { Text = "This server is modded. Modded installs aren't guaranteed to work; expect bugs and continue at your own risk.", Brush = B("Accent"), Glyph = "" });
            var personal = found.Where(x => x.Status == "personal").ToList();
            foreach (var f in personal) all.Add(new Line { Text = f.Text, Brush = B("Muted"), Glyph = "" });
            if (personal.Count > 0) lines.Add(new Line { Text = Count(personal.Count, "personal mod") + " of yours come" + (personal.Count == 1 ? "s" : "") + " along. The server checks " + (personal.Count == 1 ? "it" : "them") + " when you join.", Brush = B("Muted"), Glyph = "" });
            _synced = false;
            ShowLines(lines, all);
            JoinStatus.Foreground = B("Muted");
            JoinCancel.Content = "Cancel";

            bool blocked = ModCompat.Blocks(found);
            bool warned = lines.Any(l => l.Brush == B("Warn"));
            if (blocked)
            {
                var blocks = found.Where(x => x.Level == ModCompat.Level.Block).ToList();
                if (blocks.Any(x => x.Dlc))
                {   // expansions first: they come from the player's own KSP, then the mods can be checked again
                    var need = blocks.Where(x => x.Dlc).Select(x => x.Text).ToList();
                    JoinStatus.Text = it.Title + " needs a paid expansion this KSP does not have. Expansions are never downloaded: Import DLC copies them from the KSP you normally play (Steam, GOG or the KSP Store).";
                    JoinStatus.Foreground = B("Bad");
                    _sync = async () => { if (await ImportDlc() && seqOk(it)) ShowCheck(it, pack); else if (seqOk(it)) { _sync = null; ShowCheck(it, pack); } };
                    LaunchBtn.Content = "Import DLC"; LaunchBtn.Visibility = Visibility.Visible;
                    return;
                }
                bool fixable = blocks.All(x => x.Fixable);
                JoinStatus.Text = "Your KSP does not match " + it.Title + " (" + pack.Depends.Count + " required mod" + (pack.Depends.Count == 1 ? "" : "s") + "). "
                                + (fixable ? "The launcher can download the missing mods from their authors' own sites (via CKAN's public mod list) and install them here."
                                           : "Fix the red lines first.");
                JoinStatus.Foreground = B("Bad");
                LaunchBtn.Visibility = Visibility.Collapsed;
                if (fixable)
                {
                    _sync = () => InstallMods(it, pack, lines);
                    LaunchBtn.Content = "Install mods"; LaunchBtn.Visibility = Visibility.Visible;
                }
                return;
            }
            _sync = null;
            // switching from another server: mods the launcher installed for it can come out (once per join)
            var leftovers = _installed.Mods.Where(m => m.Source == "launcher" && !m.Personal && pack.Find(m.Id) == null && (deps == null || !deps.Contains(m.Id))).ToList();
            if (leftovers.Count > 0 && !_tidied)
            {
                JoinStatus.Text = "Your required mods match. " + leftovers.Count + " mod" + (leftovers.Count == 1 ? "" : "s") + " the launcher installed for another server can be removed (kept in its cache, so switching back is quick).";
                _sync = () => InstallMods(it, pack, lines);
                LaunchBtn.Content = "Update mods"; LaunchBtn.Visibility = Visibility.Visible;
                return;
            }
            JoinStatus.Text = warned ? "Your mods match the server, with warnings." : "Your mods match the server.";
            LaunchBtn.Content = warned ? "Start anyway" : "Start KSP";
            LaunchBtn.Visibility = Visibility.Visible;
            if (!warned) Launch(it);
        }

        private Action _sync; // set while the join dialog offers "Install mods"
        private bool _synced; // the launcher just synced mods: the summary says "synced" instead of "ready"

        private static string Count(int n, string what) { return n + " " + what + (n == 1 ? "" : "s"); }
        private static string Names(List<string> ids) { return ids.Count <= 4 ? string.Join(", ", ids) : string.Join(", ", ids.Take(3)) + " and " + (ids.Count - 3) + " more"; }

        // The join dialog's list: the summary, and the full list behind "Show all" when there is more to see.
        private List<Line> _summary, _all; private bool _showingAll;
        private void ShowLines(List<Line> summary, List<Line> all)
        {
            _summary = summary; _all = all ?? summary; _showingAll = false;
            Findings.ItemsSource = _summary;
            ShowAllBtn.Content = "Show all";
            ShowAllBtn.Visibility = _all.Count > _summary.Count ? Visibility.Visible : Visibility.Collapsed;
        }
        private void ShowAll_Click(object sender, RoutedEventArgs e)
        {
            _showingAll = !_showingAll;
            Findings.ItemsSource = _showingAll ? _all : _summary;
            ShowAllBtn.Content = _showingAll ? "Show less" : "Show all";
        }
        private bool seqOk(ServerItem it) { return _joining == it && JoinOverlay.Visibility == Visibility.Visible; }

        private void ImportDlc_Click(object sender, RoutedEventArgs e) { var _ = ImportDlc(); }

        private bool _importing;
        /// <summary>
        /// Import DLC: the player picks the KSP they normally play; only its official SquadExpansion folders are copied here.
        /// Nothing is downloaded, uploaded or shared, and the chosen KSP is only read.
        /// </summary>
        private async System.Threading.Tasks.Task<bool> ImportDlc()
        {
            if (_importing) return false;
            if (_kspDir.Length == 0) { MessageBox.Show(this, "Choose your Conjunction KSP folder first.", "Import DLC"); return false; }
            var d = new OpenFileDialog
            {
                Title = "Choose KSP_x64.exe in the KSP you normally play (Steam, GOG or the KSP Store)",
                Filter = "KSP|KSP_x64.exe", CheckFileExists = true
            };
            string steam = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steamapps", "common", "Kerbal Space Program");
            if (Directory.Exists(steam)) d.InitialDirectory = steam;
            if (d.ShowDialog(this) != true) return false;
            string src = Path.GetDirectoryName(d.FileName), dst = _kspDir;
            string why = Sync.DlcImport.CheckSource(src, dst, out var found);
            if (why != null) { MessageBox.Show(this, why, "Import DLC"); return false; }

            _importing = true; ImportDlcBtn.IsEnabled = false;
            bool inJoin = JoinOverlay.Visibility == Visibility.Visible;
            Action<string> say = t => Dispatcher.BeginInvoke(new Action(() => { if (inJoin) { JoinStatus.Text = t; JoinStatus.Foreground = B("Muted"); } else DlcText.Text = t; }));
            if (inJoin) { LaunchBtn.Visibility = Visibility.Collapsed; JoinCancel.IsEnabled = false; }
            Sync.DlcImport.Result r;
            try { r = await System.Threading.Tasks.Task.Run(() => Sync.DlcImport.Import(src, dst, say)); }
            finally { _importing = false; ImportDlcBtn.IsEnabled = true; JoinCancel.IsEnabled = true; }
            ScanInstall();
            if (!r.Ok) { MessageBox.Show(this, string.Join(Environment.NewLine, r.Errors), "Import DLC"); return false; }
            if (!inJoin)
                MessageBox.Show(this, (r.Copied.Count > 0 ? "Imported " + string.Join(" and ", r.Copied) + "." : "Nothing to import.")
                                    + (r.Present.Count > 0 ? " Already here: " + string.Join(" and ", r.Present) + "." : ""), "Import DLC");
            return true;
        }
        private System.Threading.Tasks.TaskCompletionSource<bool> _confirm; // set while the dialog asks "Download and install"
        private void Launch_Click(object sender, RoutedEventArgs e) { if (_confirm != null) { _confirm.TrySetResult(true); return; } if (_sync != null) { var s = _sync; _sync = null; s(); } else if (_joining != null) Launch(_joining); }

        private static System.Net.Http.HttpClient _http;
        private async void InstallMods(ServerItem it, ModPack pack, List<Line> lines)
        {
            int seq = _joinSeq;
            LaunchBtn.Visibility = Visibility.Collapsed;
            JoinCancel.IsEnabled = false; // an install is all-or-nothing: let it finish
            JoinStatus.Text = "Installing the server's mods …"; JoinStatus.Foreground = B("Muted");
            var log = new ObservableCollection<Line>();
            ShowLines(lines.Where(l => l.Brush == B("Bad")).ToList(), null);
            if (_http == null) _http = Sync.ModInstaller.NewHttp(Version());
            var inst = new Sync.ModInstaller(_kspDir, _http,
                line => Dispatcher.BeginInvoke(new Action(() =>
                {   // one status line while it works; every step stays available behind Show all afterwards
                    log.Add(new Line { Text = line, Brush = B("Muted") }); while (log.Count > 300) log.RemoveAt(0);
                    if (_confirm == null) JoinStatus.Text = line;
                })));
            // Nothing is downloaded until the player has seen every mod, version and the site it comes from.
            inst.Confirm = plan =>
            {
                var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (seq != _joinSeq) { tcs.TrySetResult(false); return; }
                    long total = plan.Install.Sum(m => m.Size);
                    var list = plan.Install.Select(m => new Line
                    {
                        Text = m.Name.Length > 0 && m.Name != m.Id ? m.Name + " " + m.Version + "  (" + m.Id + ")" : m.ToString(),
                        Brush = B("Muted"), Glyph = "",
                    }).ToList();
                    for (int k = 0; k < list.Count; k++)
                    {
                        var m = plan.Install[k]; Uri u; Uri.TryCreate(m.Urls.FirstOrDefault() ?? "", UriKind.Absolute, out u);
                        list[k].Text += Environment.NewLine + "Source: CKAN index, downloaded from " + (u != null ? u.Host : "?") + (m.Size > 0 ? ", " + (m.Size / 1048576.0).ToString("0.0") + " MB" : "") + (m.License.Length > 0 ? ", " + m.License : "");
                    }
                    foreach (var e in plan.Unneeded)
                        list.Add(new Line { Text = "Remove " + e.Id + " " + e.Version + Environment.NewLine + "not used by this server (switching back reuses the download)", Brush = B("Muted"), Glyph = "" });
                    int n = plan.Install.Count;
                    var hosts = plan.Install.Select(m => { Uri u; return Uri.TryCreate(m.Urls.FirstOrDefault() ?? "", UriKind.Absolute, out u) ? u.Host : "?"; }).Distinct().ToList();
                    var sum = new List<Line>();
                    if (n > 0) sum.Add(new Line { Text = Count(n, "mod") + " to download" + (total > 0 ? ", " + (total / 1048576.0).ToString("0.0") + " MB" : "") + ", from " + Names(hosts) + ".", Brush = B("Muted"), Glyph = "\uE896" });
                    if (n > 0) sum.Add(new Line { Text = "Mod sync is powered by CKAN's open mod index (github.com/KSP-CKAN). Each file comes from the mod's own site and is checked against CKAN's published checksum; the server only sent mod names.", Brush = B("Muted"), Glyph = "" });
                    if (plan.Unneeded.Count > 0) sum.Add(new Line { Text = Count(plan.Unneeded.Count, "mod") + " only another server uses will come out (kept in the cache, so switching back is quick).", Brush = B("Muted"), Glyph = "\uE74D" });
                    ShowLines(sum, list);
                    JoinStatus.Text = (n > 0 ? "The launcher will download " + n + " mod" + (n == 1 ? "" : "s") + (total > 0 ? " (" + (total / 1048576.0).ToString("0.0") + " MB)" : "")
                                          + " from their authors' own sites (or its cache), check each file against CKAN's published checksum, and install them into GameData."
                                        : "The launcher will remove mods it installed for another server.")
                                    + (plan.Unneeded.Count > 0 && n > 0 ? " Mods only another server uses come out." : "");
                    JoinStatus.Foreground = B("Muted");
                    LaunchBtn.Content = plan.Install.Count > 0 ? "Download and install" : "Remove"; LaunchBtn.Visibility = Visibility.Visible;
                    JoinCancel.IsEnabled = true;
                    _confirm = tcs;
                }));
                return tcs.Task.ContinueWith(t =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _confirm = null; JoinCancel.IsEnabled = false; LaunchBtn.Visibility = Visibility.Collapsed;
                        if (t.Result) { ShowLines(new List<Line>(), log.ToList()); JoinStatus.Text = "Installing the server's mods …"; }
                    }));
                    return t.Result;
                });
            };
            _tidied = true;
            string err;
            try { err = await inst.Sync(pack, _installed); }
            catch (Exception e) { err = "Install failed: " + e.Message; }
            JoinCancel.IsEnabled = true;
            if (seq != _joinSeq || JoinOverlay.Visibility != Visibility.Visible) { ScanInstall(); return; }
            if (err != null) { JoinFail(err); ScanInstall(); return; }
            _synced = true;
            ShowCheck(it, pack); // check again: launches if everything now matches
        }
        private void JoinCancel_Click(object sender, RoutedEventArgs e) { _confirm?.TrySetResult(false); _joinSeq++; JoinOverlay.Visibility = Visibility.Collapsed; JoinStatus.Foreground = B("Muted"); }

        private static readonly HashSet<string> CoreMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Conjunction", "Harmony2", "ModuleManager" };

        private bool KspRunning()
        {
            string exe = Path.GetFullPath(Path.Combine(_kspDir, "KSP_x64.exe"));
            foreach (var p in Process.GetProcessesByName("KSP_x64"))
                try
                {
                    if (!string.Equals(Path.GetFullPath(p.MainModule.FileName), exe, StringComparison.OrdinalIgnoreCase)) continue;
                    string dbg = Environment.GetEnvironmentVariable("CONJ_DEBUG_LOG"); // dev only
                    if (!string.IsNullOrEmpty(dbg)) File.AppendAllText(dbg, DateTime.Now.ToString("HH:mm:ss.fff") + " KspRunning: pid " + p.Id + " started " + p.StartTime.ToString("HH:mm:ss.fff") + " exited " + p.HasExited + Environment.NewLine);
                    if (!p.HasExited) return true;
                }
                catch (Exception) { }
            return false;
        }

        /// <summary>Copies the player's Personal GameData into the game (after the server's mods are in place), then starts KSP.</summary>
        private async void Launch(ServerItem it)
        {
            int seq = _joinSeq;
            LaunchBtn.Visibility = Visibility.Collapsed;
            string drop = PersonalDir, err = null; var notes = new List<string>();
            bool any = Directory.Exists(drop);
            try { any = any || Manifest.Load(_kspDir).Mods.Values.Any(m => m.Dropped); } catch (Exception) { }
            if (any)
            {
                JoinStatus.Text = "Copying your Personal GameData into the game …"; JoinStatus.Foreground = B("Muted");
                var inst = new ModInstaller(_kspDir, _http ?? (_http = ModInstaller.NewHttp(Version())), l => Dispatcher.BeginInvoke(new Action(() => JoinStatus.Text = l)));
                try { err = await Task.Run(() => inst.MirrorPersonal(drop, notes)); }
                catch (Exception e) { err = "Could not copy your Personal GameData: " + e.Message; }
                if (seq != _joinSeq || JoinOverlay.Visibility != Visibility.Visible) return;
                if (err != null) { JoinFail(err); return; }
                if (notes.Count > 0) { var ls = notes.Select(n => new Line { Text = n, Brush = B("Muted"), Glyph = "" }).ToList(); ShowLines(ls, ls); }
            }
            StartKsp(it);
        }

        private void StartKsp(ServerItem it)
        {
            string host; int port;
            LaunchTicket.ParseAddress(it.Address, out host, out port);
            string server = LaunchTicket.FormatAddress(host, port);
            var t = new LaunchTicket
            {
                Token = LaunchTicket.NewToken(), Server = server, Name = NameBox.Text.Trim(), Password = it.Password, Key = it.Key, Punch = it.Punch,
                ExpiresUnix = LaunchTicket.NowUnix() + (long)LaunchTicket.Lifetime.TotalSeconds,
            };
            try
            {
                string path = LaunchTicket.PathIn(_kspDir);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, t.Write());
                WriteOfficialForGame();
                // CONJ_KSP_ARGS: dev tests only (extra KSP arguments, window started minimized without focus); players never set it
                string dev = Environment.GetEnvironmentVariable("CONJ_KSP_ARGS");
                _ksp = Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(_kspDir, "KSP_x64.exe"), WorkingDirectory = _kspDir, UseShellExecute = !string.IsNullOrEmpty(dev),
                    WindowStyle = string.IsNullOrEmpty(dev) ? ProcessWindowStyle.Normal : ProcessWindowStyle.Minimized,
                    Arguments = "-conj-server " + server + " -conj-launch " + t.Token + (string.IsNullOrEmpty(dev) ? "" : " " + dev),
                });
            }
            catch (Exception e) { JoinFail("Could not start KSP: " + e.Message); return; }
            AddRecent(it);
            Save();
            LaunchBtn.Visibility = Visibility.Collapsed;
            JoinStatus.Text = "KSP is starting. When the main menu appears, press Enter Universe to join " + it.Title + ".";
            JoinStatus.Foreground = B("Good");
            JoinCancel.Content = "Close";
            WatchKsp();
        }
    }
}
