using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Conjunction.Shared;

namespace Conjunction.Launcher
{
    /// <summary>
    /// Brings a KSP folder in line with a server's modpack by running CKAN's command line (M9). CKAN downloads every mod
    /// from its author's own host; the server and the launcher never host mod files.
    /// Steps: "ckan update" (repository metadata), "ckan remove" for required mods at another version,
    /// "ckan install -c pack.ckan" with only the mods CKAN knows (Conjunction itself is not in CKAN).
    /// CKAN options used (CKAN v1.36 Cmdline source): --gamedir, --headless, install -c/--ckanfiles, --no-recommends.
    /// </summary>
    internal static class CkanRunner
    {
        /// <summary>ckan-windows.exe (self-contained Windows build) or ckan.exe, beside the launcher or in the KSP folder.</summary>
        public static string Find(string launcherDir, string kspDir)
        {
            foreach (var dir in new[] { launcherDir, kspDir })
                foreach (var n in new[] { "ckan-windows.exe", "ckan.exe" })
                {
                    if (string.IsNullOrEmpty(dir)) continue;
                    string p = Path.Combine(dir, n);
                    if (File.Exists(p)) return p;
                }
            return null;
        }

        /// <summary>The pack CKAN is asked to install: only the fixable dependencies, exact versions.</summary>
        public static string PackFor(ModPack pack, IEnumerable<ModCompat.Finding> fixable)
        {
            var ids = new HashSet<string>(fixable.Select(f => f.Mod), StringComparer.OrdinalIgnoreCase);
            var deps = new List<object>();
            foreach (var d in pack.Depends.Where(d => ids.Contains(d.Id)))
            {
                var o = new Dictionary<string, object> { { "name", d.Id } };
                if (d.Version != null) o["version"] = d.Version;
                deps.Add(o);
            }
            return MiniJson.Write(new Dictionary<string, object>
            {
                { "spec_version", "v1.18" }, { "identifier", "conjunction-launcher-sync" }, { "name", "Conjunction server mods" },
                { "abstract", "Mods a Conjunction server requires" }, { "kind", "metapackage" }, { "version", "1" }, { "license", "unknown" },
                { "depends", deps },
            });
        }

        /// <summary>Runs the steps; each output line goes to log (from a worker thread). Returns null on success, else why not.</summary>
        private static string _kspDir = "";
        public static string ConfigFor(string kspDir) { return Path.Combine(kspDir, "CKAN", "conjunction-ckan-config.json"); }

        public static async Task<string> Sync(string ckan, string kspDir, ModPack pack, List<ModCompat.Finding> fixable, InstalledMods mine, Action<string> log)
        {
            _kspDir = kspDir;
            Directory.CreateDirectory(Path.Combine(kspDir, "CKAN"));
            string gd = "--gamedir \"" + kspDir.TrimEnd('\\', '/') + "\" --headless";
            string packFile = Path.Combine(Path.GetTempPath(), "conjunction-sync-" + Guid.NewGuid().ToString("N") + ".ckan");
            File.WriteAllText(packFile, PackFor(pack, fixable));
            try
            {
                log("Updating CKAN's mod list …");
                int rc = await Run(ckan, "update " + gd, log);
                if (rc != 0) return "CKAN could not update its mod list (exit " + rc + ").";

                // Wrong version installed by CKAN: remove it so the exact version can go in. Installed by hand: CKAN cannot
                // replace it; the player has to delete that folder.
                foreach (var f in fixable)
                {
                    var m = mine.Find(f.Mod);
                    if (m == null) continue;
                    if (m.Source != "ckan") return f.Mod + " was installed by hand (GameData/" + m.Folder + "). Delete that folder, then press Install again.";
                    log("Removing " + f.Mod + " " + m.Version + " …");
                    rc = await Run(ckan, "remove " + gd + " " + f.Mod, log);
                    if (rc != 0) return "CKAN could not remove " + f.Mod + " (exit " + rc + ").";
                }
                log("Installing " + string.Join(", ", fixable.Select(f => f.Mod)) + " …");
                rc = await Run(ckan, "install " + gd + " --no-recommends -c \"" + packFile + "\"", log);
                return rc == 0 ? null : "CKAN could not install the server's mods (exit " + rc + "). See the lines above.";
            }
            finally { try { File.Delete(packFile); } catch (Exception) { } }
        }

        private static Task<int> Run(string exe, string args, Action<string> log)
        {
            var tcs = new TaskCompletionSource<int>();
            var p = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe, Arguments = args, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                },
                EnableRaisingEvents = true,
            };
            // CKAN's own config (registered game instances) is kept private to this KSP folder, so CKAN never sees or touches
            // the player's other KSP installs (it creates CKAN/ folders in every registered instance on start). CKAN v1.36
            // reads CKAN_CONFIG_FILE (Core/Configuration/JsonConfiguration.cs). The download cache stays CKAN's default.
            p.StartInfo.EnvironmentVariables["CKAN_CONFIG_FILE"] = ConfigFor(_kspDir);
            p.OutputDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
            p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
            p.Exited += (s, e) => { p.WaitForExit(); tcs.TrySetResult(p.ExitCode); p.Dispose(); };
            try { p.Start(); } catch (Exception e) { log("Could not run CKAN: " + e.Message); return Task.FromResult(-1); }
            p.StandardInput.Close(); // headless: nothing to answer
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            return tcs.Task;
        }
    }
}
