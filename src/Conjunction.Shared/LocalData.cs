using System;
using System.Collections.Generic;
using System.IO;

// Compiled into the KSP plugin (and the tests). No Unity or KSP types here.
namespace Conjunction.Shared
{
    /// <summary>
    /// The in-game Privacy page (Options): what Conjunction keeps on this PC, where, and deleting it (legal audit 1c, KSP forum rules).
    /// Paths are resolved by the caller (ClientPaths / PlayerIdentity, which honour the launcher's storage choice); this class only
    /// lists and deletes. Display text never holds a real path: the caller passes the display form of each folder
    /// (%APPDATA%\Conjunction, GameData/Conjunction/PluginData/UserData, ...), so the page is safe on stream.
    /// </summary>
    public static class LocalData
    {
        public sealed class Item
        {
            public string What = "", Where = "", Note = "";
            public bool Exists;
            public long Bytes;
            public int Files;
        }

        /// <summary>The resolved folders for one player profile. Real paths: never shown.</summary>
        public sealed class Places
        {
            public string Base = "", Client = "", PluginData = "", KspLog = "", Profile = "";
            public string BaseShown = "", ClientShown = "", PluginDataShown = "GameData/Conjunction/PluginData";
            public string Suffix => string.IsNullOrEmpty(Profile) ? "" : "-" + Profile;
            public string IdentitySuffix => string.IsNullOrEmpty(Profile) ? "" : "-" + PlayerIdentity.SafeProfile(Profile);
        }

        /// <summary>The Conjunction folder in display form (the client folder is its "client" subfolder).</summary>
        public static string DisplayBase(UserData.OS os, bool inKsp, bool envOverride)
        {
            if (envOverride) return "CONJUNCTION_HOME";
            if (inKsp) return "GameData/Conjunction/PluginData/UserData";
            switch (os)
            {
                case UserData.OS.Windows: return "%APPDATA%\\Conjunction";
                case UserData.OS.Mac: return "~/Library/Application Support/Conjunction";
                default: return "~/.config/conjunction";
            }
        }

        public static string Join(string shownFolder, string name)
        {
            char sep = shownFolder.IndexOf('\\') >= 0 ? '\\' : '/';
            return shownFolder.TrimEnd('\\', '/') + sep + name;
        }

        public const string ChatFile = "chat"; // chat[-profile].cfg: muted players + filter choice (client folder)

        /// <summary>Everything Conjunction keeps for this profile, in the order the page shows it.</summary>
        public static List<Item> Inventory(Places p)
        {
            var l = new List<Item>();
            string id = "identity" + p.IdentitySuffix + ".cjid", known = "known_servers" + p.IdentitySuffix + ".txt";
            l.Add(FileItem("Identity key (who you are on every server; private key inside)", Path.Combine(p.Base, id), Join(p.BaseShown, id),
                "Never share it. Without a backup it cannot be recovered."));
            l.Add(FileItem("Known server keys (servers you joined and their addresses)", Path.Combine(p.Base, known), Join(p.BaseShown, known), ""));
            l.Add(FolderItem("Identity backups you exported", Path.Combine(p.Base, "exports"), Join(p.BaseShown, "exports"), "Your only way back if the key is lost."));
            string set = "settings" + p.Suffix + ".cfg", ui = "ui" + p.Suffix + ".cfg", chat = ChatFile + p.Suffix + ".cfg";
            l.Add(FileItem("Settings (player name, last server, server password if saved)", Path.Combine(p.Client, set), Join(p.ClientShown, set), ""));
            l.Add(FileItem("Window layout and display choices", Path.Combine(p.Client, ui), Join(p.ClientShown, ui), ""));
            l.Add(FileItem("Chat: players you muted, filter choice", Path.Combine(p.Client, chat), Join(p.ClientShown, chat), "Chat messages themselves are not saved."));
            l.Add(FolderItem("Issue reports you made, and diagnostics you sent (scrubbed)", Path.Combine(p.Client, "reports"), Join(p.ClientShown, "reports"), ""));
            l.Add(FileItem("Launch ticket from the launcher (one use)", Path.Combine(p.PluginData, LaunchTicket.FileName), Join(p.PluginDataShown, LaunchTicket.FileName),
                "Deleted as soon as the game reads it."));
            var mig = new Item { What = "Old settings copies from before 0.11 (*.migrated)", Where = Join(p.PluginDataShown, "*.migrated") };
            foreach (var f in Migrated(p)) { var fi = new FileInfo(f); mig.Files++; mig.Bytes += fi.Length; }
            mig.Exists = mig.Files > 0;
            l.Add(mig);
            l.Add(FileItem("KSP.log (Conjunction lines: player names, server address)", p.KspLog, "KSP folder\\KSP.log", "KSP's own log, rewritten at every start."));
            return l;
        }

        private static Item FileItem(string what, string path, string shown, string note)
        {
            var it = new Item { What = what, Where = shown, Note = note };
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) { it.Exists = true; it.Files = 1; it.Bytes = new FileInfo(path).Length; } } catch (Exception) { }
            return it;
        }

        private static Item FolderItem(string what, string dir, string shown, string note)
        {
            var it = new Item { What = what, Where = shown, Note = note };
            try
            {
                if (Directory.Exists(dir))
                    foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) { it.Files++; it.Bytes += new FileInfo(f).Length; }
            }
            catch (Exception) { }
            it.Exists = it.Files > 0;
            return it;
        }

        private static IEnumerable<string> Migrated(Places p)
        {
            var l = new List<string>();
            try
            {
                if (Directory.Exists(p.PluginData))
                    foreach (var pat in new[] { "settings" + p.Suffix + ".cfg.migrated", "ui" + p.Suffix + ".cfg.migrated" })
                        l.AddRange(Directory.GetFiles(p.PluginData, pat));
            }
            catch (Exception) { }
            return l;
        }

        public static string Size(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("F1") + " KB";
            return (bytes / 1048576.0).ToString("F1") + " MB";
        }

        /// <summary>
        /// "Delete my local Conjunction data" for this profile: identity key, known server keys, settings, window layout, chat
        /// choices, the launch ticket and the old *.migrated copies. Reports and identity exports only when asked. Other profiles,
        /// a hosted server's data and the launcher's own files are left alone. Returns the display names of what was deleted;
        /// failures go to errors (display names only).
        /// </summary>
        public static List<string> Delete(Places p, bool exports, bool reports, List<string> errors)
        {
            var done = new List<string>();
            string id = "identity" + p.IdentitySuffix + ".cjid", known = "known_servers" + p.IdentitySuffix + ".txt";
            Kill(Path.Combine(p.Base, id), id, done, errors);
            Kill(Path.Combine(p.Base, id + ".tmp"), id + ".tmp", done, errors);
            Kill(Path.Combine(p.Base, known), known, done, errors);
            Kill(Path.Combine(p.Base, known + ".tmp"), known + ".tmp", done, errors);
            foreach (var n in new[] { "settings" + p.Suffix + ".cfg", "ui" + p.Suffix + ".cfg", ChatFile + p.Suffix + ".cfg" })
                Kill(Path.Combine(p.Client, n), n, done, errors);
            Kill(Path.Combine(p.PluginData, LaunchTicket.FileName), LaunchTicket.FileName, done, errors);
            foreach (var f in Migrated(p)) Kill(f, Path.GetFileName(f), done, errors);
            if (exports) KillTree(Path.Combine(p.Base, "exports"), "exports", done, errors);
            if (reports) KillTree(Path.Combine(p.Client, "reports"), "reports", done, errors);
            return done;
        }

        private static void Kill(string path, string shown, List<string> done, List<string> errors)
        {
            try { if (File.Exists(path)) { File.Delete(path); done.Add(shown); } }
            catch (Exception e) { errors.Add(shown + " (" + e.GetType().Name + ")"); }
        }

        private static void KillTree(string dir, string shown, List<string> done, List<string> errors)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                int n = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length;
                Directory.Delete(dir, true);
                if (n > 0) done.Add(shown + " (" + n + " files)");
            }
            catch (Exception e) { errors.Add(shown + " (" + e.GetType().Name + ")"); }
        }

        /// <summary>Report retention: deletes report zips older than keepDays (0 = keep all). Returns how many were deleted.</summary>
        public static int PruneReports(string reportsDir, int keepDays, DateTime nowUtc)
        {
            if (keepDays <= 0 || string.IsNullOrEmpty(reportsDir) || !Directory.Exists(reportsDir)) return 0;
            int n = 0;
            foreach (var f in Directory.GetFiles(reportsDir, "*.zip"))
            {
                try { if ((nowUtc - File.GetLastWriteTimeUtc(f)).TotalDays > keepDays) { File.Delete(f); n++; } }
                catch (Exception) { }
            }
            return n;
        }
    }
}
