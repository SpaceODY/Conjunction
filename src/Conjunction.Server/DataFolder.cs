using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Conjunction.Server
{
    /// <summary>
    /// Where the server keeps everything it must not lose (universe, vessels, config, admin password hash, bans, identities,
    /// modpack, backups): a data folder next to the program, one subfolder per server, data/servers/&lt;name&gt;/ ("main" for
    /// now; several servers under one program later). Replacing the program file never touches it; --data overrides.
    /// Data from earlier versions (%APPDATA%\ConjunctionServer, ~/.local/share/conjunction-server, or a flat ./data folder)
    /// is copied over once; the old folder is left as it was, with MOVED.txt.
    /// </summary>
    public static class DataFolder
    {
        public const string DefaultServer = "main";

        public static string Root => Path.Combine(AppContext.BaseDirectory, "data");

        public static string Default() => Path.Combine(Root, "servers", DefaultServer);

        /// <summary>The folders older versions used: the per-user folder, and ./data next to where the server was started
        /// or next to the program (the flat layout before servers/).</summary>
        public static IEnumerable<string> Legacy()
        {
            string user;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ConjunctionServer");
            else
            {
                string xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
                if (string.IsNullOrEmpty(xdg)) xdg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
                user = Path.Combine(xdg, "conjunction-server");
            }
            return new[] { Root, Path.GetFullPath("data"), user }.Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>A warning when the program runs from a temporary folder (opened inside the zip): data next to it would be lost.</summary>
        public static string TempWarning(string dataDir)
        {
            string tmp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('/', '\\');
            string d = Path.GetFullPath(dataDir);
            return d.StartsWith(tmp + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? "WARNING: the data folder " + d + " is inside a temporary folder (was the server started from inside its zip?). Extract the zip to a folder of its own and start it from there, or the world will be lost when the temporary folder is cleaned."
                : null;
        }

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
                CopyTree(old, target, n => n == "servers" || n == "upgrade-backups");
                try { File.WriteAllText(Path.Combine(old, "MOVED.txt"), "This server's data now lives in " + target + "\nThis folder is an untouched copy from before " + DateTime.Now.ToString("yyyy-MM-dd") + ". Delete it once the server runs fine.\n"); }
                catch (Exception) { /* read-only: the copy still happened */ }
                say?.Invoke("Server data from an earlier version: copied " + old + " to " + target + " (the old folder is left as it was).");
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
