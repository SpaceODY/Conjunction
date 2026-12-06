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
            if (code != 0 && !DevKsp) OfferReport(code);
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
            if (MessageBox.Show(this, "KSP closed unexpectedly (exit code " + code + ").\n\nReport the problem? This opens a new issue on GitHub and the folder with KSP.log, "
                    + "so you can attach it. Look through the log first: it can contain your Windows user name in file paths.",
                    "KSP closed unexpectedly", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            try { Process.Start(new ProcessStartInfo("https://github.com/SpaceODY/Conjunction/issues/new") { UseShellExecute = true }); } catch (Exception) { }
            try { if (File.Exists(Path.Combine(_kspDir, "KSP.log"))) Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + Path.Combine(_kspDir, "KSP.log") + "\"") { UseShellExecute = true }); } catch (Exception) { }
        }

        private void HideWhilePlaying_Changed(object sender, RoutedEventArgs e)
        {
            if (_settings == null) return;
            _settings.HideWhilePlaying = HideWhilePlayingBox.IsChecked == true;
            Save();
        }
    }
}
