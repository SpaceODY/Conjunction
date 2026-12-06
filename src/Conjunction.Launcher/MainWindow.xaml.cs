using System;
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
using Microsoft.Win32;

namespace Conjunction.Launcher
{
    public partial class MainWindow : Window
    {
        private readonly ObservableCollection<ServerItem> _items = new ObservableCollection<ServerItem>();
        private readonly ServerNet _net = new ServerNet();
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        private readonly string _settingsPath;
        private readonly Settings _settings;
        private string _kspDir = "";
        private DateTime _nextRefresh;

        private static Brush B(string key) { return (Brush)Application.Current.Resources[key]; }

        public MainWindow()
        {
            InitializeComponent();
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            _settingsPath = Settings.PathFor(Writable(exeDir) ? exeDir : AppDataDir());
            _settings = Settings.Load(_settingsPath);
            foreach (var s in _settings.Servers) _items.Add(s);
            List.ItemsSource = _items;
            NameBox.Text = _settings.PlayerName;

            // The launcher belongs in the KSP folder; a remembered folder is the fallback.
            if (IsKspDir(exeDir)) _kspDir = exeDir;
            else if (IsKspDir(_settings.KspDir)) _kspDir = _settings.KspDir;
            ScanInstall();
            UpdateButtons();

            _timer.Tick += (s, e) =>
            {
                _net.Poll();
                if (DateTime.UtcNow > _nextRefresh && EditOverlay.Visibility != Visibility.Visible && JoinOverlay.Visibility != Visibility.Visible) RefreshAll();
            };
            _timer.Start();
            Closed += (s, e) => { _timer.Stop(); _net.Dispose(); };
            DevShot();
        }

        // Dev check without touching the desktop: --shot <png> [--join <row>] [--edit] renders the window off-screen after a
        // few seconds, saves it and exits (used to verify the UI; never needed by players).
        private void DevShot()
        {
            var a = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(a, "--shot");
            if (i < 0 || i + 1 >= a.Length) return;
            string png = a[i + 1];
            int j = Array.IndexOf(a, "--join"); int row = j > 0 && j + 1 < a.Length ? int.Parse(a[j + 1]) : -1;
            bool edit = Array.IndexOf(a, "--edit") > 0;
            _settings.CloseOnLaunch = false;
            WindowStartupLocation = WindowStartupLocation.Manual; Left = -4000; Top = 0; ShowActivated = false; ShowInTaskbar = false;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) }; int step = 0;
            t.Tick += (s, e) =>
            {
                step++;
                if (step == 1)
                {
                    if (row >= 0 && row < _items.Count) { List.SelectedIndex = row; StartJoin(_items[row]); }
                    else if (edit) OpenEditor(_items.Count > 0 ? _items[0] : null);
                    return;
                }
                t.Stop();
                var root = (FrameworkElement)Content;
                var bmp = new RenderTargetBitmap((int)root.ActualWidth * 2, (int)root.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen()) { dc.DrawRectangle(B("Bg"), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight)); dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight)); }
                bmp.Render(dv);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                using (var f = File.Create(png)) enc.Save(f);
                Close();
            };
            t.Start();
        }

        private static string AppDataDir()
        {
            string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Conjunction");
            Directory.CreateDirectory(d); return d;
        }

        private static bool Writable(string dir)
        {
            try { string p = Path.Combine(dir, ".conj-write-test"); File.WriteAllText(p, ""); File.Delete(p); return true; }
            catch (Exception) { return false; }
        }

        private static bool IsKspDir(string d) { return !string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, "KSP_x64.exe")); }

        private void Save()
        {
            _settings.Servers.Clear(); _settings.Servers.AddRange(_items);
            _settings.PlayerName = NameBox.Text.Trim(); _settings.KspDir = _kspDir;
            try { _settings.Save(_settingsPath); } catch (Exception e) { MessageBox.Show(this, "Could not save the server list: " + e.Message, "Conjunction"); }
        }

        // ---------------- install ----------------
        private InstalledMods _installed;
        private void ScanInstall()
        {
            KspDirText.Text = _kspDir.Length > 0 ? _kspDir : "No KSP folder chosen";
            if (_kspDir.Length == 0)
            {
                InstallText.Text = "Put ConjunctionLauncher.exe in your Conjunction KSP folder (next to KSP_x64.exe), or choose the folder.";
                InstallText.Foreground = B("Warn"); _installed = null; return;
            }
            _installed = InstalledMods.Scan(_kspDir);
            var conj = _installed.Find("Conjunction");
            var parts = new List<string> { "KSP " + (_installed.KspVersion.Length > 0 ? _installed.KspVersion : "?") };
            parts.Add(conj != null ? "Conjunction " + conj.Version : "Conjunction not installed");
            int others = _installed.Mods.Count(m => !new[] { "Conjunction", "Harmony2", "ModuleManager" }.Contains(m.Id, StringComparer.OrdinalIgnoreCase));
            var h = _installed.Find("Harmony2"); var mm = _installed.Find("ModuleManager");
            parts.Add(h != null ? "Harmony " + h.Version : "no Harmony");
            parts.Add(mm != null ? "ModuleManager " + mm.Version : "no ModuleManager");
            if (others > 0) parts.Add(others + " other mod" + (others == 1 ? "" : "s"));
            InstallText.Text = string.Join("  ·  ", parts);
            InstallText.Foreground = conj != null && h != null && mm != null ? B("Dim") : B("Warn");
        }

        private void Folder_Click(object sender, RoutedEventArgs e)
        {
            var d = new OpenFileDialog { Title = "Choose KSP_x64.exe in your Conjunction KSP folder", Filter = "KSP|KSP_x64.exe", CheckFileExists = true };
            if (_kspDir.Length > 0) d.InitialDirectory = _kspDir;
            if (d.ShowDialog(this) != true) return;
            _kspDir = Path.GetDirectoryName(d.FileName);
            Save(); ScanInstall();
        }

        // ---------------- list ----------------
        private ServerItem Selected => List.SelectedItem as ServerItem;

        private void UpdateButtons()
        {
            bool has = Selected != null;
            JoinBtn.IsEnabled = has; EditBtn.IsEnabled = has; RemoveBtn.IsEnabled = has;
            EmptyHint.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) { UpdateButtons(); }
        private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e) { if (Selected != null) StartJoin(Selected); }
        private void NameBox_TextChanged(object sender, TextChangedEventArgs e) { if (_settings != null) { _settings.PlayerName = NameBox.Text.Trim(); Save(); } }
        private void Refresh_Click(object sender, RoutedEventArgs e) { RefreshAll(); ScanInstall(); }

        private void RefreshAll()
        {
            _nextRefresh = DateTime.UtcNow.AddSeconds(15);
            foreach (var it in _items) Ping(it);
        }

        private async void Ping(ServerItem it)
        {
            string host; int port;
            if (!LaunchTicket.ParseAddress(it.Address, out host, out port)) { it.SetStatus("Not a valid address: " + it.Address, "", B("Bad")); return; }
            if (it.Status == null) it.SetStatus(it.Address, "asking …", B("Dim"));
            System.Net.IPEndPoint ep;
            try { ep = await ServerNet.Resolve(host, port); }
            catch (Exception) { it.SetStatus(it.Address + "  —  address not found", "", B("Bad")); return; }
            _net.Ping(ep, (st, ms) =>
            {
                if (st == null) { it.SetStatus(it.Address + "  —  no answer", "offline", B("Bad")); return; }
                bool match = st.Protocol == Protocol.Version;
                string line2 = st.Name + "  ·  " + it.Address + (match ? "" : "  ·  runs Conjunction " + st.ModVersion + ", you have " + Protocol.ModVersion);
                string right = st.Players + "/" + st.MaxPlayers + " players   " + ms + " ms" + (st.Password ? "   🔒" : "");
                it.SetStatus(line2, right, match ? (ms < 200 ? B("Good") : B("Warn")) : B("Warn"), st);
            });
        }

        // ---------------- add / edit / remove ----------------
        private ServerItem _editing; // null = adding

        private void Add_Click(object sender, RoutedEventArgs e) { OpenEditor(null); }
        private void Edit_Click(object sender, RoutedEventArgs e) { if (Selected != null) OpenEditor(Selected); }

        private void OpenEditor(ServerItem it)
        {
            _editing = it;
            EditTitle.Text = it == null ? "Add server" : "Edit server";
            EdName.Text = it?.Name ?? ""; EdAddr.Text = it?.Address ?? ""; EdPass.Password = it?.Password ?? "";
            EditOverlay.Visibility = Visibility.Visible;
            EdAddr_TextChanged(null, null);
            (it == null ? EdName : EdAddr).Focus();
        }

        private void EdAddr_TextChanged(object sender, TextChangedEventArgs e)
        {
            string h; int p;
            EdSave.IsEnabled = LaunchTicket.ParseAddress(EdAddr.Text, out h, out p);
        }

        private void EdSave_Click(object sender, RoutedEventArgs e)
        {
            var it = _editing ?? new ServerItem();
            it.Name = EdName.Text.Trim(); it.Address = EdAddr.Text.Trim(); it.Password = EdPass.Password.Replace("\r", "").Replace("\n", "");
            if (_editing == null) { _items.Add(it); List.SelectedItem = it; }
            it.Refresh();
            EditOverlay.Visibility = Visibility.Collapsed;
            Save(); UpdateButtons(); Ping(it);
        }

        private void EdCancel_Click(object sender, RoutedEventArgs e) { EditOverlay.Visibility = Visibility.Collapsed; }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            var it = Selected; if (it == null) return;
            if (MessageBox.Show(this, "Remove " + it.Title + " from your list?\nYour progress on that server is kept by the server.", "Remove server",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            _items.Remove(it); Save(); UpdateButtons();
        }

        // ---------------- join ----------------
        private sealed class Line { public string Text { get; set; } public Brush Brush { get; set; } }
        private ServerItem _joining;
        private int _joinSeq;

        private void Join_Click(object sender, RoutedEventArgs e) { if (Selected != null) StartJoin(Selected); }

        private async void StartJoin(ServerItem it)
        {
            int seq = ++_joinSeq;
            _joining = it;
            JoinTitle.Text = "Joining " + it.Title;
            Findings.ItemsSource = null;
            LaunchBtn.Visibility = Visibility.Collapsed;
            JoinOverlay.Visibility = Visibility.Visible;

            string name = NameBox.Text.Trim();
            if (!Hashing.IsValidName(name)) { JoinFail("Type a player name first (up to " + Protocol.MaxNameLength + " letters, digits, spaces, - or _)."); return; }
            if (_kspDir.Length == 0) { JoinFail("Choose your Conjunction KSP folder first (KSP folder… at the bottom)."); return; }
            if (KspRunning()) { JoinFail("KSP from this folder is already running. Quit it first; the launcher starts it for you."); return; }
            string host; int port;
            if (!LaunchTicket.ParseAddress(it.Address, out host, out port)) { JoinFail("Not a valid address: " + it.Address); return; }

            JoinStatus.Text = "Asking the server for its mod list …";
            System.Net.IPEndPoint ep;
            try { ep = await ServerNet.Resolve(host, port); }
            catch (Exception) { if (seq == _joinSeq) JoinFail("The address " + host + " was not found."); return; }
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

        private void ShowCheck(ServerItem it, ModPack pack)
        {
            ScanInstall();
            var found = ModCompat.Verify(pack, _installed);
            var lines = new List<Line>();
            foreach (var f in found.Where(x => x.Level == ModCompat.Level.Block)) lines.Add(new Line { Text = f.Text, Brush = B("Bad") });
            foreach (var f in found.Where(x => x.Level == ModCompat.Level.Warn)) lines.Add(new Line { Text = f.Text, Brush = B("Warn") });
            if (it.Status != null && it.Status.Password && it.Password.Length == 0)
                lines.Add(new Line { Text = "This server has a password and you have not entered one (Edit the server).", Brush = B("Warn") });
            foreach (var d in pack.Depends)
            {
                var m = _installed.Find(d.Id);
                if (m != null && (d.Version == null || ModCompat.CompareVersions(m.Version, d.Version) == 0))
                    lines.Add(new Line { Text = d.Id + " " + m.Version + ": matches the server.", Brush = B("Good") });
            }
            Findings.ItemsSource = lines;
            JoinStatus.Foreground = B("Dim");
            JoinCancel.Content = "Cancel";

            bool blocked = ModCompat.Blocks(found);
            bool warned = lines.Any(l => l.Brush == B("Warn"));
            if (blocked)
            {
                var blocks = found.Where(x => x.Level == ModCompat.Level.Block).ToList();
                bool fixable = blocks.All(x => x.Fixable);
                string ckan = CkanRunner.Find(AppDomain.CurrentDomain.BaseDirectory, _kspDir);
                JoinStatus.Text = "Your KSP does not match " + it.Title + " (" + pack.Depends.Count + " required mod" + (pack.Depends.Count == 1 ? "" : "s") + "). "
                                + (!fixable ? "Fix the red lines first."
                                   : ckan != null ? "CKAN can install the missing mods from their authors' sites."
                                   : "Put ckan-windows.exe (github.com/KSP-CKAN/CKAN/releases) next to this launcher to install them automatically, or install them by hand.");
                JoinStatus.Foreground = B("Bad");
                LaunchBtn.Visibility = Visibility.Collapsed;
                if (fixable && ckan != null)
                {
                    _sync = () => SyncWithCkan(it, pack, ckan, blocks, lines);
                    LaunchBtn.Content = "Install with CKAN"; LaunchBtn.Visibility = Visibility.Visible;
                }
                return;
            }
            _sync = null;
            JoinStatus.Text = warned ? "Your mods match the server, with warnings." : "Your mods match the server.";
            LaunchBtn.Content = warned ? "Start anyway" : "Start KSP";
            LaunchBtn.Visibility = Visibility.Visible;
            if (!warned) Launch(it);
        }

        private Action _sync; // set while the join dialog offers "Install with CKAN"
        private void Launch_Click(object sender, RoutedEventArgs e) { if (_sync != null) { var s = _sync; _sync = null; s(); } else if (_joining != null) Launch(_joining); }

        private async void SyncWithCkan(ServerItem it, ModPack pack, string ckan, List<ModCompat.Finding> fixable, List<Line> lines)
        {
            int seq = _joinSeq;
            LaunchBtn.Visibility = Visibility.Collapsed;
            JoinStatus.Text = "CKAN is installing the server's mods …"; JoinStatus.Foreground = B("Dim");
            var log = new ObservableCollection<Line>(lines);
            Findings.ItemsSource = log;
            string err = await CkanRunner.Sync(ckan, _kspDir, pack, fixable, _installed,
                line => Dispatcher.BeginInvoke(new Action(() => { log.Add(new Line { Text = line, Brush = B("Dim") }); while (log.Count > 300) log.RemoveAt(0); })));
            if (seq != _joinSeq || JoinOverlay.Visibility != Visibility.Visible) return;
            if (err != null) { JoinFail(err); return; }
            ShowCheck(it, pack); // check again: launches if everything now matches
        }
        private void JoinCancel_Click(object sender, RoutedEventArgs e) { _joinSeq++; JoinOverlay.Visibility = Visibility.Collapsed; JoinStatus.Foreground = B("Dim"); }

        private bool KspRunning()
        {
            string exe = Path.GetFullPath(Path.Combine(_kspDir, "KSP_x64.exe"));
            foreach (var p in Process.GetProcessesByName("KSP_x64"))
                try { if (string.Equals(Path.GetFullPath(p.MainModule.FileName), exe, StringComparison.OrdinalIgnoreCase)) return true; }
                catch (Exception) { }
            return false;
        }

        private void Launch(ServerItem it)
        {
            string host; int port;
            LaunchTicket.ParseAddress(it.Address, out host, out port);
            string server = LaunchTicket.FormatAddress(host, port);
            var t = new LaunchTicket
            {
                Token = LaunchTicket.NewToken(), Server = server, Name = NameBox.Text.Trim(), Password = it.Password,
                ExpiresUnix = LaunchTicket.NowUnix() + (long)LaunchTicket.Lifetime.TotalSeconds,
            };
            try
            {
                string path = LaunchTicket.PathIn(_kspDir);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, t.Write());
                Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(_kspDir, "KSP_x64.exe"), WorkingDirectory = _kspDir, UseShellExecute = false,
                    Arguments = "-conj-server " + server + " -conj-launch " + t.Token,
                });
            }
            catch (Exception e) { JoinFail("Could not start KSP: " + e.Message); return; }
            Save();
            LaunchBtn.Visibility = Visibility.Collapsed;
            JoinStatus.Text = "KSP is starting. When the main menu appears, press Enter Universe to join " + it.Title + ".";
            JoinStatus.Foreground = B("Good");
            JoinCancel.Content = "Close";
            if (_settings.CloseOnLaunch)
            {
                var close = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                close.Tick += (s, e) => { close.Stop(); Close(); };
                close.Start();
            }
        }
    }
}
