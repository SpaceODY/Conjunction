using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Conjunction.Launcher.Sync;

namespace Conjunction.Launcher
{
    /// <summary>Launcher updates (docs/compatibility.md): newer release offered in the sidebar, an older installed copy replaced.</summary>
    public partial class MainWindow
    {
        private LauncherUpdate.Offer _offer;
        private bool _updating;

        private void StartUpdateCheck()
        {
            string exe = SelfInstall.Running;
            LauncherUpdate.CleanUp(exe);
            // A newer launcher run from Downloads (or a KSP folder) replaces an older copy in the Start menu.
            try
            {
                // never from a dev/test run (--settings): a test build must not replace the player's real launcher (playtest feedback 2026-12-08)
                if (!Dev && !SelfInstall.IsInstalledCopy && SelfInstall.IsInstalled
                    && LauncherUpdate.ShouldReplaceInstalled(ConjunctionPayload.DllVersion(SelfInstall.Exe), Version()))
                    SelfInstall.Install(Version(), ShortcutArgs());
            }
            catch (Exception) { }
            bool fakeGitHub = LauncherUpdate.ApiBase.StartsWith("http://127.0.0.1", StringComparison.Ordinal); // tests only
            if (!fakeGitHub && (Dev || DevKsp || Array.IndexOf(Environment.GetCommandLineArgs(), "--shot") >= 0)) return;
            string mine = Version();
            Task.Run(async () =>
            {
                try
                {
                    using (var http = ModInstaller.NewHttp(mine))
                    {
                        http.Timeout = TimeSpan.FromSeconds(20);
                        var o = await LauncherUpdate.Check(http, mine);
                        if (o != null) _ = Dispatcher.BeginInvoke(new Action(() => ShowOffer(o)));
                    }
                }
                catch (Exception) { /* offline or GitHub busy: ask again next start */ }
            });
        }

        private void ShowOffer(LauncherUpdate.Offer o)
        {
            _offer = o;
            UpdateBtn.Content = "Update to " + o.Version + (o.Pre ? " (beta)" : "");
            UpdateBtn.ToolTip = "Shows what is new in " + o.Version + ", then downloads the launcher from GitHub, checks its SHA-256 hash and restarts. The new launcher updates Conjunction in your KSP.";
            UpdateBtn.Visibility = Visibility.Visible;
        }

        // The offer first shows the release notes of every version up to the offered one (playtest feedback 2026-12-07).
        private void Update_Click(object sender, RoutedEventArgs e)
        {
            if (_offer == null || _updating) return;
            UpdateTitle.Text = "Update to " + _offer.Version;
            UpdateSub.Text = "You have " + Version() + ". The launcher and Conjunction in your KSP update together, and we recommend always staying on the newest version."
                           + (_offer.Notes.Count > 1 ? " What changed in each version since yours:" : "");
            UpdateNotes.Children.Clear();
            foreach (var n in _offer.Notes)
            {
                if (_offer.Notes.Count > 1)
                    UpdateNotes.Children.Add(new TextBlock { Text = n.Key, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, UpdateNotes.Children.Count == 0 ? 0 : 18, 0, 4) });
                var lines = LauncherUpdate.NoteLines(n.Value);
                if (lines.Count == 0) UpdateNotes.Children.Add(Note("No release notes for this version.", false, true));
                foreach (var l in lines)
                {
                    if (l.Key == LauncherUpdate.NoteKind.Heading)
                        UpdateNotes.Children.Add(new TextBlock { Text = l.Value, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 4) });
                    else UpdateNotes.Children.Add(Note(l.Value, l.Key == LauncherUpdate.NoteKind.Bullet, false));
                }
            }
            if (_offer.Notes.Count == 0) UpdateNotes.Children.Add(Note("No release notes came with this update. Release page shows it on GitHub.", false, true));
            UpdateOverlay.Visibility = Visibility.Visible;
        }

        private UIElement Note(string text, bool bullet, bool muted)
        {
            var t = new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(bullet ? 16 : 0, 0, 0, 5) };
            if (muted) t.Foreground = (System.Windows.Media.Brush)FindResource("Muted");
            if (!bullet) return t;
            var g = new System.Windows.Controls.Grid();
            g.Children.Add(new TextBlock { Text = "•", FontSize = 14, Margin = new Thickness(2, 0, 0, 0), Foreground = (System.Windows.Media.Brush)FindResource("Accent") });
            g.Children.Add(t);
            return g;
        }

        private void UpdateLater_Click(object sender, RoutedEventArgs e) { UpdateOverlay.Visibility = Visibility.Collapsed; }
        private void UpdatePage_Click(object sender, RoutedEventArgs e)
        {
            if (_offer != null && _offer.PageUrl.StartsWith("https://github.com/", StringComparison.Ordinal))
                try { Process.Start(new ProcessStartInfo(_offer.PageUrl) { UseShellExecute = true }); } catch (Exception) { }
        }
        private void UpdateNow_Click(object sender, RoutedEventArgs e) { UpdateOverlay.Visibility = Visibility.Collapsed; DoUpdate(); }

        private async void DoUpdate()
        {
            if (_offer == null || _updating) return;
            if (KspRunning()) { UpdateBtn.Content = "Close KSP, then update"; return; }
            _updating = true; UpdateBtn.IsEnabled = false; UpdateBtn.Content = "Downloading " + _offer.Version + " …";
            string exe = SelfInstall.Running;
            try
            {
                string fresh;
                using (var http = ModInstaller.NewHttp(Version())) fresh = await LauncherUpdate.Download(http, _offer, exe);
                LauncherUpdate.Swap(exe, fresh);
                var args = Environment.GetCommandLineArgs();
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
                psi.Arguments = string.Join(" ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Skip(args, 1), a => "\"" + a.Replace("\"", "") + "\""));
                Process.Start(psi);
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                _updating = false; UpdateBtn.IsEnabled = true;
                UpdateBtn.Content = "Update failed: " + ex.Message + ". Try again";
            }
        }
    }
}
