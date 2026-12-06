using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Conjunction.Launcher
{
    /// <summary>
    /// The launcher installs itself for the current Windows user, without admin rights: %LOCALAPPDATA%\Programs\Conjunction,
    /// a Start menu shortcut, and an entry in Settings > Apps (HKCU). Uninstalling removes exactly those three. It never
    /// touches the player's settings (%APPDATA%\Conjunction), the download cache or any KSP folder.
    /// </summary>
    internal static class SelfInstall
    {
        public const string AppName = "Conjunction";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ConjunctionLauncher";

        public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Conjunction");
        public static string Exe => Path.Combine(Dir, "ConjunctionLauncher.exe");
        public static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Conjunction.lnk");
        public static string Running => Process.GetCurrentProcess().MainModule.FileName;

        public static bool IsInstalledCopy => string.Equals(Path.GetFullPath(Running), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase);
        public static bool IsInstalled => File.Exists(Exe);

        /// <summary>Copies this exe into place (replacing an older one), adds the shortcut and the Apps entry. Null on success.</summary>
        public static string Install(string version, string args = "")
        {
            try
            {
                Directory.CreateDirectory(Dir);
                if (!IsInstalledCopy)
                {
                    string tmp = Exe + ".new";
                    File.Copy(Running, tmp, true);
                    if (File.Exists(Exe)) File.Replace(tmp, Exe, null); else File.Move(tmp, Exe);
                }
                MakeShortcut(Shortcut, Exe, args);
                using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
                {
                    k.SetValue("DisplayName", "Conjunction launcher");
                    k.SetValue("DisplayVersion", version);
                    k.SetValue("Publisher", "SpaceODY");
                    k.SetValue("DisplayIcon", Exe + ",0");
                    k.SetValue("InstallLocation", Dir);
                    k.SetValue("UninstallString", "\"" + Exe + "\" --uninstall");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    k.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024), RegistryValueKind.DWord);
                }
                return null;
            }
            catch (Exception e) { return "Could not install the launcher: " + e.Message; }
        }

        /// <summary>Removes the program folder (after this process exits), the shortcut and the Apps entry. Nothing else.</summary>
        public static string Uninstall()
        {
            try
            {
                if (File.Exists(Shortcut)) File.Delete(Shortcut);
                Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
                if (Directory.Exists(Dir))
                {   // the exe cannot delete itself while running: a hidden cmd waits for it to close, then removes the folder
                    Process.Start(new ProcessStartInfo("cmd.exe", "/c timeout /t 3 /nobreak >nul & rmdir /s /q \"" + Dir + "\"")
                    { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
                }
                return null;
            }
            catch (Exception e) { return "Could not uninstall: " + e.Message; }
        }

        /// <summary>Remakes the Start menu shortcut with new arguments (the KSP folder, when data lives there), if installed.</summary>
        public static void UpdateShortcut(string args)
        {
            try { if (File.Exists(Shortcut) && IsInstalled) MakeShortcut(Shortcut, Exe, args); } catch (Exception) { }
        }

        private static void MakeShortcut(string lnk, string target, string args)
        {
            // WScript.Shell through late binding: no extra reference needed
            var t = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(t);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(lnk));
                dynamic sc = shell.CreateShortcut(lnk);
                sc.TargetPath = target; sc.Arguments = args ?? ""; sc.WorkingDirectory = Path.GetDirectoryName(target);
                sc.IconLocation = target + ",0"; sc.Description = "Conjunction: KSP multiplayer launcher";
                sc.Save();
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        }
    }
}
