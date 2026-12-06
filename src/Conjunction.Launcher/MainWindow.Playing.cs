using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Conjunction.Launcher
{
    /// <summary>
    /// While KSP runs the launcher steps out of the way (launcher.md "While you play"): a few seconds after KSP starts the
    /// window hides (no taskbar button, no tray icon), and when that KSP process ends it comes back on the server list.
    /// A KSP that ended with an error code brings it back with an offer to report the problem. Setting: HideWhilePlaying.
    /// </summary>
    public partial class MainWindow
    {
        private Process _ksp;
        private bool _devShot;   // dev --shot runs never hide
        private bool _hidden;

        private static bool DevKsp => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CONJ_KSP_ARGS"));

        private void WatchKsp()
        {
            var p = _ksp;
            if (p == null || !_settings.HideWhilePlaying || _devShot) return;
            try { p.EnableRaisingEvents = true; p.Exited += (s, e) => Dispatcher.BeginInvoke(new Action(() => KspEnded(p))); }
            catch (Exception) { return; } // cannot watch it: stay as we are
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (p.HasExited || _ksp != p) return; // ended at once: KspEnded shows what happened
                _hidden = true;
                JoinOverlay.Visibility = Visibility.Collapsed;
                Hide();
            };
            t.Start();
        }

        private void KspEnded(Process p)
        {
            if (_ksp != p) return;
            // a Steam copy can hand over to a second KSP process and exit: keep waiting on the one that is still running
            var other = RunningKsp();
            if (other != null && other.Id != p.Id)
            {
                _ksp = other;
                try { other.EnableRaisingEvents = true; other.Exited += (s, e) => Dispatcher.BeginInvoke(new Action(() => KspEnded(other))); return; }
                catch (Exception) { }
            }
            _ksp = null;
            int code = 0; try { code = p.ExitCode; } catch (Exception) { }
            if (_hidden)
            {
                _hidden = false;
                Show();
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                if (!DevKsp) Activate(); // dev runs stay off-screen and never take focus
            }
            JoinOverlay.Visibility = Visibility.Collapsed;
            ScanInstall();
            RefreshAll();
            if (code != 0) OfferReport(code);
        }

        /// <summary>The KSP process started from this KSP folder, if one is running.</summary>
        private Process RunningKsp()
        {
            try
            {
                string exe = Path.GetFullPath(Path.Combine(_kspDir, "KSP_x64.exe"));
                foreach (var q in Process.GetProcessesByName("KSP_x64"))
                    try { if (!q.HasExited && string.Equals(Path.GetFullPath(q.MainModule.FileName), exe, StringComparison.OrdinalIgnoreCase)) return q; }
                    catch (Exception) { }
            }
            catch (Exception) { }
            return null;
        }

        private void OfferReport(int code)
        {
            Ask("KSP closed unexpectedly", "KSP stopped with exit code " + code + ". Report the problem? This opens a new issue on GitHub and the folder with KSP.log, "
                + "so you can attach it. Look through the log first: it can contain your Windows user name in file paths.", "Report the problem", "Not now", Report);
        }

        private void Report()
        {
            string log = Path.Combine(_kspDir, "KSP.log");
            if (DevKsp) { DevLog("crash report: would open " + IssuesUrl + " and select KSP.log (exists=" + File.Exists(log) + ")"); return; } // dev runs never open windows
            try { Process.Start(new ProcessStartInfo(IssuesUrl) { UseShellExecute = true }); } catch (Exception) { }
            try { if (File.Exists(log)) Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + log + "\"") { UseShellExecute = true }); } catch (Exception) { }
        }

        // ---- in-window question: one at a time; yes == null shows a notice with a single button ----
        private Action _dialogYes;

        private void Ask(string title, string text, string yes, string no, Action onYes)
        {
            DialogTitle.Text = title; DialogText.Text = text;
            DialogYes.Content = yes; DialogNo.Content = no;
            DialogNo.Visibility = no == null ? Visibility.Collapsed : Visibility.Visible;
            _dialogYes = onYes;
            DialogOverlay.Visibility = Visibility.Visible;
        }

        private void Tell(string title, string text) { Ask(title, text, "OK", null, null); }

        private void DialogNo_Click(object sender, RoutedEventArgs e) { DialogOverlay.Visibility = Visibility.Collapsed; _dialogYes = null; }

        private void DialogYes_Click(object sender, RoutedEventArgs e)
        {
            var a = _dialogYes; _dialogYes = null;
            DialogOverlay.Visibility = Visibility.Collapsed;
            a?.Invoke();
        }

        private static void DevLog(string line)
        {
            string dbg = Environment.GetEnvironmentVariable("CONJ_DEBUG_LOG"); // dev only
            try { if (!string.IsNullOrEmpty(dbg)) File.AppendAllText(dbg, DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + Environment.NewLine); } catch (Exception) { }
        }

        private const string RepoUrl = "https://github.com/SpaceODY/Conjunction";
        private const string IssuesUrl = RepoUrl + "/issues/new";

        /// <summary>Opens the project's GitHub page in the browser (dev runs only log it).</summary>
        private void GitHub_Click(object sender, RoutedEventArgs e)
        {
            if (DevKsp) { DevLog("github: would open " + RepoUrl); return; }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(RepoUrl) { UseShellExecute = true }); } catch (Exception) { }
        }

        private void HideWhilePlaying_Changed(object sender, RoutedEventArgs e)
        {
            if (_settings == null) return;
            _settings.HideWhilePlaying = HideWhilePlayingBox.IsChecked == true;
            Save();
        }
    }
}
