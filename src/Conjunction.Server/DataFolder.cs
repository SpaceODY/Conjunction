using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Conjunction.Server
{
    /// <summary>
    /// Where the server keeps everything it must not lose (universe, vessels, config, admin password hash, bans, identities,
    /// modpack, backups): outside the program folder, so replacing or upgrading the program never touches it.
    /// Windows %APPDATA%\ConjunctionServer, Linux/macOS $XDG_DATA_HOME/conjunction-server (~/.local/share/...); --data overrides.
    /// A server that used the old ./data folder is copied over once; the old folder is left as it was, with MOVED.txt.
    /// </summary>
    public static class DataFolder
    {
        public static string Default()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ConjunctionServer");
            string xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrEmpty(xdg)) xdg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            return Path.Combine(xdg, "conjunction-server");
        }

        /// <summary>The folders older versions used: ./data next to where the server was started, and next to the program.</summary>
        public static IEnumerable<string> Legacy() =>
            new[] { Path.GetFullPath("data"), Path.Combine(AppContext.BaseDirectory, "data") }.Distinct(StringComparer.OrdinalIgnoreCase);

        public static bool HasData(string dir) =>
            Directory.Exists(dir) && (File.Exists(Path.Combine(dir, "config.json")) || File.Exists(Path.Combine(dir, "universe.json")));

        /// <summary>--data wins; otherwise the default folder, filled from an old ./data folder the first time.</summary>
        public static string Resolve(string given, Action<string> say) => Resolve(given, Default(), Legacy(), say);

        public static string Resolve(string given, string target, IEnumerable<string> legacy, Action<string> say)
        {
            if (!string.IsNullOrEmpty(given)) return given;
            if (HasData(target)) return target;
            foreach (var old in legacy)
            {
                if (!HasData(old) || string.Equals(Path.GetFullPath(old).TrimEnd('/', '\\'), Path.GetFullPath(target).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase)) continue;
                CopyTree(old, target);
                try { File.WriteAllText(Path.Combine(old, "MOVED.txt"), "This server's data now lives in " + target + "\nThis folder is an untouched copy from before " + DateTime.Now.ToString("yyyy-MM-dd") + ". Delete it once the server runs fine.\n"); }
                catch (Exception) { /* read-only: the copy still happened */ }
                say?.Invoke("Data moved out of the program folder: copied " + old + " to " + target + " (the old folder is left as it was).");
                return target;
            }
            Directory.CreateDirectory(target);
            return target;
        }

        public static void CopyTree(string from, string to, Func<string, bool> skipDir = null)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(from))
                if (skipDir == null || !skipDir(Path.GetFileName(d))) CopyTree(d, Path.Combine(to, Path.GetFileName(d)), null);
        }
    }
}
