using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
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
                if (!SelfInstall.IsInstalledCopy && SelfInstall.IsInstalled
                    && LauncherUpdate.ShouldReplaceInstalled(ConjunctionPayload.DllVersion(SelfInstall.Exe), Version()))
                    SelfInstall.Install(Version(), ShortcutArgs());
            }
            catch (Exception) { }
            if (Dev || DevKsp || Array.IndexOf(Environment.GetCommandLineArgs(), "--shot") >= 0) return;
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
            UpdateBtn.ToolTip = "Downloads the Conjunction " + o.Version + " launcher from GitHub, checks its SHA-256 hash and restarts. The new launcher updates Conjunction in your KSP.";
            UpdateBtn.Visibility = Visibility.Visible;
        }

        private async void Update_Click(object sender, RoutedEventArgs e)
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
