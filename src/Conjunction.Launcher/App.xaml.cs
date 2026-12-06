using System;
using System.Windows;

namespace Conjunction.Launcher
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            if (Array.IndexOf(e.Args, "--uninstall") >= 0)
            {   // Settings > Apps > Uninstall: only the program, its shortcut and its Apps entry go
                var r = MessageBox.Show("Uninstall the Conjunction launcher?\n\nYour server list, player name and settings (in %APPDATA%\\Conjunction) and your KSP folders are kept. Delete those yourself if you no longer want them.",
                    "Conjunction", MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.OK)
                {
                    string err = SelfInstall.Uninstall();
                    MessageBox.Show(err ?? "The Conjunction launcher was uninstalled.", "Conjunction", MessageBoxButton.OK, err == null ? MessageBoxImage.Information : MessageBoxImage.Warning);
                }
                Shutdown();
                return;
            }
            var w = new MainWindow();
            MainWindow = w;
            w.Show();
        }
    }
}
