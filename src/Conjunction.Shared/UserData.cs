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

        /// <summary>The folder for this OS. appData = Environment.SpecialFolder.ApplicationData, home = the user's home folder.</summary>
        public static string RootFor(OS os, string appData, string home)
        {
            switch (os)
            {
                case OS.Windows: return Path.Combine(Path.Combine(appData, "Conjunction"), "client");
                case OS.Mac: return Path.Combine(Path.Combine(Path.Combine(Path.Combine(home, "Library"), "Application Support"), "Conjunction"), "client");
                default: return Path.Combine(Path.Combine(Path.Combine(home, ".config"), "conjunction"), "client");
            }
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
