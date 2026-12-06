using System;
using System.Collections.Generic;
using System.IO;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// The player's own files (settings*.cfg, ui*.cfg, reports/) live outside GameData so mod updates keep them (ui.md, data locations).
    /// Windows %APPDATA%\Conjunction\client, Linux ~/.config/conjunction/client, macOS ~/Library/Application Support/Conjunction/client.
    /// The launch ticket stays in PluginData (one-use, launcher's).
    /// </summary>
    public static class ClientPaths
    {
        private static string _root;

        public static UserData.OS Os
        {
            get
            {
                switch (Application.platform)
                {
                    case RuntimePlatform.WindowsPlayer: case RuntimePlatform.WindowsEditor: return UserData.OS.Windows;
                    case RuntimePlatform.OSXPlayer: case RuntimePlatform.OSXEditor: return UserData.OS.Mac;
                    default: return UserData.OS.Linux;
                }
            }
        }

        /// <summary>The folder, created on first use.</summary>
        public static string Root
        {
            get
            {
                if (_root != null) return _root;
                string home = Environment.GetEnvironmentVariable("HOME");
                if (string.IsNullOrEmpty(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
                string over = UserData.Override();
                _root = over != null ? Path.Combine(over, "client")
                    : UserData.RootFor(Os, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), home, Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"));
                try { Directory.CreateDirectory(_root); } catch (Exception e) { Debug.LogError("[Conjunction] Could not create the user data folder " + Display + ": " + e.GetType().Name); }
                return _root;
            }
        }

        /// <summary>Text for screens and logs (the real path holds the OS user name).</summary>
        public static string Display => UserData.DisplayRoot(Os);

        public static string File(string name) { return Path.Combine(Root, name); }

        public static string OldPluginData => Path.Combine(KSPUtil.ApplicationRootPath, "GameData/Conjunction/PluginData");

        /// <summary>Once at load, before settings and ui.cfg are read: copy old PluginData files over (old ones renamed *.migrated).</summary>
        public static void MigrateOnce()
        {
            try
            {
                string old = OldPluginData;
                if (!Directory.Exists(old)) return;
                var names = new List<string>();
                foreach (var pat in new[] { "settings*.cfg", "ui*.cfg" })
                    foreach (var f in Directory.GetFiles(old, pat)) names.Add(Path.GetFileName(f));
                UserData.Migrate(old, Root, names, new[] { "reports" }, line => Debug.Log("[Conjunction] " + line));
            }
            catch (Exception e) { Debug.LogError("[Conjunction] User data migration failed: " + e.GetType().Name); }
        }
    }
}
