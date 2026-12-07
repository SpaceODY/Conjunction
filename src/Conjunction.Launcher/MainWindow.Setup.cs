using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using Conjunction.Shared;
using Conjunction.Launcher.Sync;

namespace Conjunction.Launcher
{
    /// <summary>
    /// First run (launcher.md "First run"): the privacy notice before anything else, then a short setup: a KSP just for
    /// Conjunction, its folder (checked), and Conjunction + Harmony + ModuleManager installed into it. About shows the
    /// CKAN credit, where mods come from, credits and the privacy notice again.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Raise when the notice's content changes: everyone sees it once more.</summary>
        private const int PrivacyVersion = 2; // 2: explicit Accept / Decline with the data location

        /// <summary>PRIVACY.md's "Summary for players", word for word (keep the two in step).</summary>
        private const string PrivacySummary =
            "Conjunction connects your game to servers run by other players, not by us. A server you join sees your player name, "
          + "your identity key, your IP address and an anonymous ID of your PC (used only for bans), and keeps your vessels and "
          + "progress. Everything you do in that universe can be seen by the server's host and, depending on permissions, by "
          + "other players. Your identity key stays on your PC: back it up and never share it. Downloads of mods come straight "
          + "from each mod's own website.";

        /// <summary>The launcher's own details, below the summary.</summary>
        private static readonly string[] PrivacyText =
        {
            "Mods come only from CKAN's public index, downloaded from each mod's own site and checked against its published checksum, or from files you import yourself. Servers and other players never send you files.",
            "Those download sites, and CKAN's index on GitHub, see your IP address, as with any download.",
            "At each start the launcher asks GitHub whether a newer Conjunction release is out and for SpaceODY's list of tested mods. GitHub sees your IP address.",
            "The public server list runs on Cloudflare, which sees your IP address when the launcher reads the list.",
            "Issue reports have names and addresses removed, and are sent only when you choose to send one.",
        };

        private bool _firstRunDone;
        private int _setupPage;
        private string _setupDir = "";
        private KspCheck.Report _setupReport;
        private bool _setupBusy;

        /// <summary>Called once the window is ready: privacy first, then setup if no prepared KSP folder is known.</summary>
        private void FirstRun()
        {
            if (_settings.PrivacySeen < PrivacyVersion) { ShowPrivacy(); return; }
            _firstRunDone = true;
            if (!_settings.SetupDone && IsKspDir(_kspDir) && _installed?.Find("Conjunction") != null) { _settings.SetupDone = true; Save(); } // set up before setup existed
            if (!_settings.SetupDone || !IsKspDir(_kspDir)) { ShowSetup(1); return; }
            UpdateConjunction();
        }

        /// <summary>The notice. First run (or a new notice version): an explicit Accept or Decline, nothing written before.
        /// Later, from About: the same text with a single Close.</summary>
        private void ShowPrivacy()
        {
            bool ask = _settings.PrivacySeen < PrivacyVersion;
            PrivacyBody.Text = PrivacySummary;
            PrivacyPoints.ItemsSource = PrivacyText.Select(t => new Line { Text = t, Glyph = "" }).ToList();
            PrivacyWhere.Text = ask
                ? "If you accept, the launcher keeps your settings and server list in your Windows user folder (%APPDATA%\\Conjunction), and its download cache in %LOCALAPPDATA%\\Conjunction. In game, Conjunction keeps your identity key and its own settings there too, so they survive reinstalling KSP. If you would rather keep everything inside the KSP folder, choose Decline."
                : WhereText();
            PrivacyMain.Visibility = Visibility.Visible; PrivacyDeclinePanel.Visibility = Visibility.Collapsed;
            PrivacyAskButtons.Visibility = Visibility.Visible; PrivacyDeclineButtons.Visibility = Visibility.Collapsed;
            PrivacyDecline.Visibility = ask ? Visibility.Visible : Visibility.Collapsed;
            PrivacyOk.Content = ask ? "Accept" : "Close";
            PrivacyOverlay.Visibility = Visibility.Visible;
        }

        private void PrivacyOk_Click(object sender, RoutedEventArgs e)
        {
            if (_settings.PrivacySeen < PrivacyVersion)
            {
                if (_settings.Storage.Length == 0) _settings.Storage = "user"; // a player who chose the KSP folder before keeps it
                _settings.PrivacySeen = PrivacyVersion; Save();
            }
            PrivacyOverlay.Visibility = Visibility.Collapsed;
            if (!_firstRunDone) FirstRun();
        }

        private void PrivacyDecline_Click(object sender, RoutedEventArgs e)
        {
            PrivacyMain.Visibility = Visibility.Collapsed; PrivacyDeclinePanel.Visibility = Visibility.Visible;
            PrivacyAskButtons.Visibility = Visibility.Collapsed; PrivacyDeclineButtons.Visibility = Visibility.Visible;
        }

        private void PrivacyExit_Click(object sender, RoutedEventArgs e) { Close(); }

        private void PrivacyKsp_Click(object sender, RoutedEventArgs e)
        {
            string err = SetStorage("ksp");
            if (err != null) { MessageBox.Show(this, err, "Conjunction"); return; }
            _settings.PrivacySeen = PrivacyVersion; Save();
            PrivacyOverlay.Visibility = Visibility.Collapsed;
            if (!_firstRunDone) FirstRun();
        }

        private void Link_Navigate(object sender, RequestNavigateEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch (Exception) { }
            e.Handled = true;
        }

        // ---------------- setup ----------------

        private void ShowSetup(int page)
        {
            _setupPage = page;
            SetupOverlay.Visibility = Visibility.Visible;
            SetupPage1.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
            SetupPage2.Visibility = page == 2 ? Visibility.Visible : Visibility.Collapsed;
            SetupPage3.Visibility = page == 3 ? Visibility.Visible : Visibility.Collapsed;
            SetupStep.Text = "Setup, step " + page + " of 3";
            SetupBack.Visibility = page > 1 ? Visibility.Visible : Visibility.Collapsed;
            SetupBack.IsEnabled = true;
            if (page == 1)
            {
                SetupTitle.Text = "A KSP just for Conjunction";
                string steam = KspCheck.FindSteamKsp();
                SetupHow.ItemsSource = new List<Line>
                {
                    new Line { Glyph = "", Text = "Steam: copy the whole Kerbal Space Program folder (in Steam: KSP > Manage > Browse local files) to a new folder, for example Documents\\KSP Conjunction." },
                    new Line { Glyph = "", Text = "KSP Store or GOG: install KSP 1.12.5 again into a new folder, or copy the folder you have." },
                    new Line { Glyph = "", Text = "Expansions are optional. A server that needs one says so, and Import DLC copies it from the KSP you already own." },
                };
                OpenSteamBtn.Visibility = steam != null ? Visibility.Visible : Visibility.Collapsed;
                SetupNext.Content = "Next: choose the folder"; SetupNext.IsEnabled = true;
            }
            else if (page == 2)
            {
                SetupTitle.Text = "Choose that KSP";
                if (_setupDir.Length == 0 && IsKspDir(_kspDir)) _setupDir = _kspDir;
                ShowSetupChecks();
                SetupNext.Content = "Next";
            }
            else
            {
                SetupTitle.Text = "Install Conjunction";
                var c = Conjunction();
                SetupInstallList.ItemsSource = new List<Line>
                {
                    new Line { Glyph = "", Brush = B("Good"), Text = "Conjunction " + (c ?? "") + ", which comes with this launcher." },
                    new Line { Glyph = "", Brush = B("Accent"), Text = "Harmony and ModuleManager, which Conjunction needs: from CKAN's index, downloaded from their authors' sites." },
                };
                SetupStartMenu.Visibility = !SelfInstall.IsInstalledCopy && !Dev ? Visibility.Visible : Visibility.Collapsed;
                SetupStatus.Text = ""; SetupStatus.Foreground = B("Muted");
                SetupNext.Content = "Install"; SetupNext.IsEnabled = true;
            }
        }

        private static bool Dev => Environment.GetCommandLineArgs().Contains("--settings");

        private string Conjunction()
        {
            try
            {
                var files = ConjunctionPayload.Read(AppDomain.CurrentDomain.BaseDirectory);
                if (files == null) return null;
                byte[] dll; if (!files.TryGetValue("Plugins/Conjunction.dll", out dll)) return null;
                string tmp = Path.Combine(Path.GetTempPath(), "conj-ver-" + Guid.NewGuid().ToString("N") + ".dll");
                File.WriteAllBytes(tmp, dll);
                try { var v = FileVersionInfo.GetVersionInfo(tmp); string pv = v.ProductVersion ?? v.FileVersion ?? ""; int plus = pv.IndexOf('+'); return plus > 0 ? pv.Substring(0, plus) : pv; }
                finally { try { File.Delete(tmp); } catch (Exception) { } }
            }
            catch (Exception) { return null; }
        }

        private void OpenSteam_Click(object sender, RoutedEventArgs e)
        {
            string p = KspCheck.FindSteamKsp();
            if (p != null) try { Process.Start("explorer.exe", "\"" + p + "\""); } catch (Exception) { }
        }

        private void SetupChoose_Click(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "Choose KSP_x64.exe in the KSP copy for Conjunction", Filter = "KSP|KSP_x64.exe", CheckFileExists = true };
            if (_setupDir.Length > 0) d.InitialDirectory = _setupDir;
            if (d.ShowDialog(this) != true) return;
            _setupDir = Path.GetDirectoryName(d.FileName);
            SetupConfirm.IsChecked = false;
            ShowSetupChecks();
        }

        private void ShowSetupChecks()
        {
            var lines = new List<Line>();
            _setupReport = _setupDir.Length > 0 ? KspCheck.Inspect(_setupDir) : null;
            SetupPath.Text = _setupDir.Length == 0 ? "No folder chosen yet." : ServerItem.ShowAddresses ? _setupDir : "…\\" + Path.GetFileName(_setupDir.TrimEnd('\\', '/'));
            if (_setupReport != null)
            {
                foreach (var p in _setupReport.Problems) lines.Add(new Line { Text = p, Brush = B("Bad"), Glyph = "" });
                if (_setupReport.Ok) lines.Add(new Line { Text = "KSP " + _setupReport.Version + ", the version Conjunction needs.", Brush = B("Good"), Glyph = "" });
                foreach (var w in _setupReport.Warnings) lines.Add(new Line { Text = w, Brush = B("Warn"), Glyph = "" });
                if (_setupReport.Ok)
                    lines.Add(new Line { Text = _setupReport.Expansions.Count > 0 ? "Expansions: " + string.Join(", ", _setupReport.Expansions) + "." : "No expansions. That is fine; you can import them later.", Brush = B("Muted"), Glyph = "" });
            }
            SetupChecks.ItemsSource = lines;
            SetupConfirm.Visibility = _setupReport != null && _setupReport.Ok && _setupReport.NeedsConfirm ? Visibility.Visible : Visibility.Collapsed;
            SetupConfirm_Changed(null, null);
        }

        private void SetupConfirm_Changed(object sender, RoutedEventArgs e)
        {
            if (_setupPage != 2) return;
            SetupNext.IsEnabled = _setupReport != null && _setupReport.Ok && (!_setupReport.NeedsConfirm || SetupConfirm.IsChecked == true);
        }

        private void SetupBack_Click(object sender, RoutedEventArgs e) { if (!_setupBusy && _setupPage > 1) ShowSetup(_setupPage - 1); }

        private async void SetupNext_Click(object sender, RoutedEventArgs e)
        {
            if (_setupBusy) return;
            if (_setupPage == 1) { ShowSetup(2); return; }
            if (_setupPage == 2) { _kspDir = _setupDir; Save(); ScanInstall(); ShowSetup(3); return; }
            if (_setupPage == 4) // finished: "Open the server list"; a new player still needs a name before Join works
            {
                SetupOverlay.Visibility = Visibility.Collapsed; RefreshAll();
                if (NameBox.Text.Trim().Length == 0) { NameBox.Focus(); System.Windows.Input.Keyboard.Focus(NameBox); }
                return;
            }
            if (KspRunning()) { SetupStatus.Text = "Close KSP first."; SetupStatus.Foreground = B("Warn"); return; }

            _setupBusy = true; SetupNext.IsEnabled = false; SetupBack.IsEnabled = false;
            SetupStatus.Foreground = B("Muted");
            string err = null;
            try
            {
                var files = ConjunctionPayload.Read(AppDomain.CurrentDomain.BaseDirectory);
                if (files == null && _installed?.Find("Conjunction") == null)
                    err = "This launcher build does not carry Conjunction. Download the full launcher from the Conjunction releases page.";
                else
                {
                    string ksp = _kspDir, ver = Version();
                    await System.Threading.Tasks.Task.Run(() => ConjunctionPayload.Install(files, ksp, l => Dispatcher.BeginInvoke(new Action(() => SetupStatus.Text = l)), ver));
                    ScanInstall();
                    if (_http == null) _http = ModInstaller.NewHttp(Version());
                    var inst = new ModInstaller(_kspDir, _http, l => Dispatcher.BeginInvoke(new Action(() => SetupStatus.Text = l)));
                    err = await inst.InstallRequirements(_installed);
                }
            }
            catch (Exception ex) { err = "Setup failed: " + ex.Message; }
            _setupBusy = false; SetupBack.IsEnabled = true;
            ScanInstall();
            if (err != null) { SetupStatus.Text = err; SetupStatus.Foreground = B("Bad"); SetupNext.Content = "Try again"; SetupNext.IsEnabled = true; return; }

            string note = "";
            if (SetupStartMenu.Visibility == Visibility.Visible && SetupStartMenu.IsChecked == true)
            {
                string ie = SelfInstall.Install(Version(), ShortcutArgs());
                note = ie != null ? " " + ie : " The launcher is in the Start menu as Conjunction.";
            }
            _settings.SetupDone = true; Save();
            SetupStatus.Text = "Your KSP for Conjunction is ready." + note; SetupStatus.Foreground = B("Good");
            _setupPage = 4; SetupBack.Visibility = Visibility.Collapsed;
            SetupNext.Content = "Open the server list"; SetupNext.IsEnabled = true;
        }

        /// <summary>Every start: the Conjunction this launcher carries replaces an older one in the KSP folder.</summary>
        private void UpdateConjunction()
        {
            if (!IsKspDir(_kspDir) || KspRunning()) return;
            try
            {
                var files = ConjunctionPayload.Read(AppDomain.CurrentDomain.BaseDirectory);
                if (ConjunctionPayload.Install(files, _kspDir, null, Version()) > 0) ScanInstall();
            }
            catch (Exception) { /* a locked or read-only file: the join check reports a version mismatch */ }
        }

        // ---------------- about ----------------

        private void About_Click(object sender, RoutedEventArgs e)
        {
            var c = _installed?.Find("Conjunction");
            AboutVersion.Text = "Launcher " + Version() + (c != null ? ", Conjunction " + c.Version + " in your KSP" : "");
            ShowDataSection();
            HideWhilePlayingBox.IsChecked = _settings.HideWhilePlaying;
            ShowWallPicker();
            AboutOverlay.Visibility = Visibility.Visible;
        }

        // Wallpaper: "Newest" (the photo this launcher version brings) or one the player picks; remembered in the settings.
        private void ShowWallPicker()
        {
            WallPicker.Children.Clear();
            var list = Wallpapers();
            if (list == null) return;
            var newest = NewestWallpaper(list);
            var tiles = new List<(string id, string label, string file)> { ("", "Newest", MiniJson.Str(newest, "id")) };
            foreach (var o in list) tiles.Add((MiniJson.Str(o, "id"), MiniJson.Str(o, "title"), MiniJson.Str(o, "id")));
            foreach (var t in tiles)
            {
                bool on = (_settings.Wallpaper ?? "") == t.id;
                var img = new System.Windows.Controls.Image { Stretch = Stretch.UniformToFill, Height = 74, Width = 132 };
                try { var bi = new BitmapImage(); bi.BeginInit(); bi.UriSource = new Uri("pack://application:,,,/Assets/Wallpapers/" + t.file + ".jpg"); bi.DecodePixelWidth = 264; bi.EndInit(); img.Source = bi; } catch (Exception) { }
                var frame = new Border { Child = img, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), ClipToBounds = true,
                                         BorderBrush = on ? (Brush)FindResource("Accent") : Brushes.Transparent };
                var label = new TextBlock { Text = t.label, FontSize = 12.5, Margin = new Thickness(2, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Width = 132,
                                            Foreground = on ? (Brush)FindResource("Accent") : (Brush)FindResource("Muted") };
                var stack = new StackPanel(); stack.Children.Add(frame); stack.Children.Add(label);
                var b = new Button { Content = stack, Tag = t.id, Margin = new Thickness(4, 0, 4, 8), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = t.label,
                                     Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><ContentPresenter/></ControlTemplate>") };
                System.Windows.Automation.AutomationProperties.SetName(b, "Wallpaper " + t.label);
                b.Click += (s, e) => { _settings.Wallpaper = (string)((Button)s).Tag; _settings.Save(_settingsPath); LoadWallpaper(); ShowWallPicker(); };
                WallPicker.Children.Add(b);
            }
        }
        private void AboutClose_Click(object sender, RoutedEventArgs e) { AboutOverlay.Visibility = Visibility.Collapsed; }
        private void ShowPrivacy_Click(object sender, RoutedEventArgs e) { AboutOverlay.Visibility = Visibility.Collapsed; ShowPrivacy(); }
        private void AboutSetup_Click(object sender, RoutedEventArgs e) { AboutOverlay.Visibility = Visibility.Collapsed; _setupDir = ""; ShowSetup(1); }
    }
}
