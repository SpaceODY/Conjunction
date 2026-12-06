using System;
using System.Collections.Generic;
using System.IO;

namespace Conjunction.Shared
{
    /// <summary>
    /// Where the client keeps the player's own files (settings, window layout, issue reports), outside GameData so a mod update
    /// (which replaces GameData/Conjunction) does not wipe them. Pure logic, no Unity: the plugin passes its platform in (ClientPaths).
    /// </summary>
    public static class UserData
    {
        public enum OS { Windows, Linux, Mac }

        /// <summary>Shown to players and written to logs instead of the real path (it holds the OS user name).</summary>
        public static string DisplayRoot(OS os)
        {
            switch (os)
            {
                case OS.Windows: return "%APPDATA%\\Conjunction\\client";
                case OS.Mac: return "~/Library/Application Support/Conjunction/client";
                default: return "~/.config/conjunction/client";
            }
        }

        /// <summary>The client folder for this OS. appData = Environment.SpecialFolder.ApplicationData, home = the user's home folder,
        /// xdg = XDG_CONFIG_HOME (Linux only; null or empty = ~/.config).</summary>
        public static string RootFor(OS os, string appData, string home, string xdg = null)
        {
            return Path.Combine(BaseFor(os, appData, home, xdg), "client");
        }

        /// <summary>16: the Conjunction folder itself: the identity key (PlayerIdentity) lives here, client files in its "client"
        /// folder. One rule for both, so the launcher, the plugin and the identity always agree.</summary>
        public static string BaseFor(OS os, string appData, string home, string xdg = null)
        {
            switch (os)
            {
                case OS.Windows: return Path.Combine(appData, "Conjunction");
                case OS.Mac: return Path.Combine(Path.Combine(Path.Combine(home, "Library"), "Application Support"), "Conjunction");
                default: return Path.Combine(string.IsNullOrEmpty(xdg) ? Path.Combine(home, ".config") : xdg, "conjunction");
            }
        }

        /// <summary>CONJUNCTION_HOME replaces the Conjunction folder everywhere (tests, portable installs); else the KSP-folder
        /// choice (KspFolderBase). Null when neither: the OS user folder.</summary>
        public static string Override()
        {
            string o = Environment.GetEnvironmentVariable("CONJUNCTION_HOME");
            return string.IsNullOrEmpty(o) ? KspFolderBase : o;
        }

        // ---- the player's storage choice (launcher privacy step; KSP forum rule: no files outside the KSP folder without opt-in) ----

        /// <summary>Set by the plugin at load when the player chose to keep Conjunction's data inside this KSP folder.</summary>
        public static string KspFolderBase;

        public const string StorageFile = "storage.cfg";
        public static string PluginData(string kspRoot) { return Path.Combine(Path.Combine(Path.Combine(kspRoot, "GameData"), "Conjunction"), "PluginData"); }
        /// <summary>The Conjunction folder (identity, known servers, client/) when kept inside the KSP folder.</summary>
        public static string KspBase(string kspRoot) { return Path.Combine(PluginData(kspRoot), "UserData"); }

        /// <summary>True when this KSP folder is marked "keep Conjunction's data here" (PluginData/storage.cfg, location=ksp).</summary>
        public static bool InKsp(string kspRoot)
        {
            try
            {
                string f = Path.Combine(PluginData(kspRoot), StorageFile);
                if (string.IsNullOrEmpty(kspRoot) || !File.Exists(f)) return false;
                foreach (var line in File.ReadAllLines(f)) if (line.Trim() == "location=ksp") return true;
            }
            catch (Exception) { }
            return false;
        }

        /// <summary>Marks (or unmarks) this KSP folder as the place for Conjunction's data.</summary>
        public static void SetInKsp(string kspRoot, bool on)
        {
            string f = Path.Combine(PluginData(kspRoot), StorageFile);
            if (on)
            {
                Directory.CreateDirectory(PluginData(kspRoot));
                File.WriteAllText(f, "# Conjunction keeps its data in this KSP folder (GameData/Conjunction/PluginData), not the user folder.\nlocation=ksp\n");
            }
            else if (File.Exists(f)) File.Delete(f);
        }

        /// <summary>
        /// Moves Conjunction's own player data between two Conjunction folders (user folder and KSP folder): the identity keys,
        /// known server keys, the client folder, identity exports and imports. Anything else in the folder (a hosted server's data,
        /// files the player put there) stays where it is. Never overwrites. Returns how many files moved.
        /// </summary>
        public static int MoveData(string fromBase, string toBase)
        {
            if (string.IsNullOrEmpty(fromBase) || !Directory.Exists(fromBase)) return 0;
            int n = 0;
            foreach (var pat in new[] { "identity*.cjid", "known_servers*.txt" })
                foreach (var f in Directory.GetFiles(fromBase, pat))
                {
                    string dest = Path.Combine(toBase, Path.GetFileName(f));
                    if (File.Exists(dest)) continue;
                    Directory.CreateDirectory(toBase);
                    File.Move(f, dest); n++;
                }
            foreach (var d in new[] { "client", "exports", "import" }) n += MoveTree(Path.Combine(fromBase, d), Path.Combine(toBase, d));
            try { if (Directory.GetFileSystemEntries(fromBase).Length == 0) Directory.Delete(fromBase); } catch (Exception) { }
            return n;
        }

        /// <summary>
        /// Moves every file under from into to (subfolders kept). A file already in to is left and the old one kept, so nothing is
        /// ever overwritten or lost. Removes from when it is empty afterwards. Returns how many files moved.
        /// </summary>
        public static int MoveTree(string from, string to)
        {
            if (string.IsNullOrEmpty(from) || !Directory.Exists(from)) return 0;
            int n = 0;
            foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                string rel = f.Substring(from.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string dest = Path.Combine(to, rel);
                if (File.Exists(dest)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Move(f, dest); n++;
            }
            try { if (Directory.GetFiles(from, "*", SearchOption.AllDirectories).Length == 0) Directory.Delete(from, true); } catch (Exception) { }
            return n;
        }

        /// <summary>
        /// One-time move from the old place (GameData/Conjunction/PluginData). Files: each named file missing in newDir but present in
        /// oldDir is copied, then the old one renamed to name.migrated (kept, never deleted). Folders (e.g. "reports"): every file in it
        /// not already in the new folder is moved. log gets one line per item, with the name only (no path: paths hold the user name).
        /// Returns how many items moved. Never throws: a failure is logged and the rest goes on.
        /// </summary>
        public static int Migrate(string oldDir, string newDir, IEnumerable<string> files, IEnumerable<string> folders, Action<string> log)
        {
            int moved = 0;
            if (log == null) log = s => { };
            if (string.IsNullOrEmpty(oldDir) || !Directory.Exists(oldDir)) return 0;
            Directory.CreateDirectory(newDir);
            if (files != null)
                foreach (var name in files)
                {
                    try
                    {
                        string from = Path.Combine(oldDir, name), to = Path.Combine(newDir, name);
                        if (!File.Exists(from) || File.Exists(to)) continue;
                        File.Copy(from, to);
                        string old = from + ".migrated";
                        if (File.Exists(old)) File.Delete(old); // an older leftover of the same migration
                        File.Move(from, old);
                        log("Moved " + name + " to the user data folder");
                        moved++;
                    }
                    catch (Exception e) { log("Could not move " + name + " to the user data folder: " + e.GetType().Name); }
                }
            if (folders != null)
                foreach (var name in folders)
                {
                    string from = Path.Combine(oldDir, name), to = Path.Combine(newDir, name);
                    if (!Directory.Exists(from)) continue;
                    int n = 0;
                    try
                    {
                        Directory.CreateDirectory(to);
                        foreach (var f in Directory.GetFiles(from))
                        {
                            string dest = Path.Combine(to, Path.GetFileName(f));
                            if (File.Exists(dest)) continue;
                            File.Move(f, dest); n++;
                        }
                    }
                    catch (Exception e) { log("Could not move " + name + " to the user data folder: " + e.GetType().Name); }
                    if (n > 0) { log("Moved " + name + " (" + n + " file" + (n == 1 ? "" : "s") + ") to the user data folder"); moved++; }
                }
            return moved;
        }
    }
}
