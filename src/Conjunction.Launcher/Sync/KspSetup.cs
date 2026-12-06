using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Conjunction.Shared;

namespace Conjunction.Launcher.Sync
{
    /// <summary>
    /// First-run checks of the KSP folder the player points the launcher at. Conjunction wants its own copy of KSP 1.12.5:
    /// a folder with single-player saves, or Steam's own install folder, is accepted only after the player confirms that
    /// this copy is for Conjunction.
    /// </summary>
    public static class KspCheck
    {
        public sealed class Report
        {
            public string Version = "";
            public readonly List<string> Problems = new List<string>();  // cannot be used
            public readonly List<string> Warnings = new List<string>();  // usable after the player confirms
            public readonly List<string> Saves = new List<string>();     // single-player save names
            public readonly List<string> Expansions = new List<string>();
            public bool Ok => Problems.Count == 0;
            public bool NeedsConfirm => Warnings.Count > 0;
        }

        /// <summary>Save folders every KSP has: not the player's own games.</summary>
        private static readonly string[] StockSaves = { "training", "scenarios", "missions" };

        public static Report Inspect(string dir)
        {
            var r = new Report();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { r.Problems.Add("That folder does not exist."); return r; }
            if (!File.Exists(Path.Combine(dir, "KSP_x64.exe"))) { r.Problems.Add("No KSP_x64.exe here: choose the folder KSP is installed in."); return r; }
            r.Version = InstalledMods.ReadKspVersion(dir);
            if (r.Version != "1.12.5")
                r.Problems.Add("This KSP is version " + (r.Version.Length > 0 ? r.Version : "unknown") + ". Conjunction needs KSP 1.12.5, the final version.");
            // Rebuilt games (KSP Retooled: Unity 6) are refused by the mod and the server: say so before anything is installed
            string up = Path.Combine(dir, "UnityPlayer.dll"), uv = "";
            try { if (File.Exists(up)) uv = System.Diagnostics.FileVersionInfo.GetVersionInfo(up).FileVersion ?? ""; } catch (Exception) { }
            if (uv.Length > 0 && !uv.StartsWith("2019.4.", StringComparison.Ordinal))
                r.Problems.Add(Protocol.StockKspOnly + ". This KSP runs on Unity " + uv + ", stock KSP 1.12.5 runs on Unity 2019.4.");
            if (!Directory.Exists(Path.Combine(dir, "GameData", "Squad"))) r.Problems.Add("GameData/Squad is missing: this KSP install is incomplete.");

            string saves = Path.Combine(dir, "saves");
            if (Directory.Exists(saves))
                foreach (var d in Directory.GetDirectories(saves))
                {
                    string n = Path.GetFileName(d);
                    if (StockSaves.Contains(n, StringComparer.OrdinalIgnoreCase)) continue;
                    if (File.Exists(Path.Combine(d, "persistent.sfs")) || Directory.GetFiles(d, "*.sfs").Length > 0) r.Saves.Add(n);
                }
            if (r.Saves.Count > 0)
                r.Warnings.Add("This KSP has single-player saves (" + string.Join(", ", r.Saves.Take(3)) + (r.Saves.Count > 3 ? " and " + (r.Saves.Count - 3) + " more" : "")
                               + "). It looks like the KSP you play on your own. Conjunction should have its own copy: the launcher installs mods into it and removes mods other servers used.");
            if (dir.Replace('/', '\\').IndexOf("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase) >= 0)
                r.Warnings.Add("This is Steam's own KSP folder. Steam can update or verify it and undo Conjunction's changes. Copy the folder somewhere else and choose the copy.");

            foreach (var d in ModCompat.Dlcs) if (Directory.Exists(Path.Combine(dir, "GameData", "SquadExpansion", d.Folder))) r.Expansions.Add(d.Name);
            return r;
        }

        /// <summary>Steam's KSP folder on this PC, if there is one (the usual library only): offered as the copy's source.</summary>
        public static string FindSteamKsp()
        {
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            {
                if (string.IsNullOrEmpty(root)) continue;
                string p = Path.Combine(root, "Steam", "steamapps", "common", "Kerbal Space Program");
                if (File.Exists(Path.Combine(p, "KSP_x64.exe"))) return p;
            }
            return null;
        }
    }

    /// <summary>
    /// Conjunction itself, shipped inside the launcher (it is not in CKAN): an embedded ConjunctionPayload.zip holding the
    /// contents of GameData/Conjunction, or, in a dev build, a Conjunction folder beside the exe. Installed into
    /// GameData/Conjunction and kept current on every start; PluginData (the player's files) is never touched.
    /// </summary>
    public static class ConjunctionPayload
    {
        public const string ResourceName = "ConjunctionPayload.zip";

        /// <summary>Relative path ('/') -> bytes of every file the launcher carries, or null when it carries none.</summary>
        public static Dictionary<string, byte[]> Read(string exeDir)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            using (var s = Assembly.GetEntryAssembly()?.GetManifestResourceStream(ResourceName))
                if (s != null)
                {
                    using (var z = new ZipArchive(s, ZipArchiveMode.Read))
                        foreach (var e in z.Entries)
                        {
                            if (e.FullName.EndsWith("/")) continue;
                            using (var es = e.Open()) using (var ms = new MemoryStream()) { es.CopyTo(ms); files[Clean(e.FullName)] = ms.ToArray(); }
                        }
                    return files.Count > 0 ? files : null;
                }
            string dir = Path.Combine(exeDir ?? "", "Conjunction");
            if (!File.Exists(Path.Combine(dir, "Plugins", "Conjunction.dll"))) return null;
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                files[Clean(f.Substring(dir.Length + 1))] = File.ReadAllBytes(f);
            return files;
        }

        private static string Clean(string p)
        {
            p = p.Replace('\\', '/').TrimStart('/');
            if (p.Split('/').Any(s => s.Length == 0 || s == "." || s == "..")) throw new InvalidDataException("bad path in the Conjunction payload: " + p);
            return p;
        }

        /// <summary>GameData/Conjunction/install.json: which release put which files there (docs/compatibility.md). KSP ignores it.</summary>
        public const string ManifestName = "install.json";

        public sealed class Installed { public string Version = ""; public readonly List<string> Files = new List<string>(); }

        /// <summary>What is in the KSP folder now: from install.json, else from Conjunction.dll's version (an install from before
        /// install.json, or a manual zip). Null when Conjunction is not installed.</summary>
        public static Installed ReadInstalled(string kspDir)
        {
            string root = Path.Combine(kspDir, "GameData", "Conjunction");
            var r = new Installed();
            try
            {
                string m = Path.Combine(root, ManifestName);
                if (File.Exists(m))
                {
                    var o = MiniJson.Parse(File.ReadAllText(m));
                    r.Version = MiniJson.Str(o, "version") ?? "";
                    var fl = MiniJson.Arr(o, "files"); if (fl != null) foreach (var f in fl) if (f is string fs) r.Files.Add(fs);
                    if (r.Version.Length > 0) return r;
                }
            }
            catch (Exception) { /* unreadable: fall back to the dll */ }
            string dll = Path.Combine(root, "Plugins", "Conjunction.dll");
            if (!File.Exists(dll)) return null;
            r.Version = DllVersion(dll) ?? "";
            return r;
        }

        /// <summary>"0.12.0-b" from a Conjunction.dll's informational version (without any "+commit" tail).</summary>
        public static string DllVersion(string file)
        {
            try
            {
                var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(file);
                string pv = v.ProductVersion ?? v.FileVersion ?? ""; int plus = pv.IndexOf('+');
                return plus > 0 ? pv.Substring(0, plus) : pv;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Why the payload was not installed (a newer Conjunction is already there), or null.</summary>
        public static string Refused;

        /// <summary>
        /// Writes every file that differs into GameData/Conjunction (never PluginData) and returns the number written.
        /// With the payload's version given: never replaces a NEWER Conjunction (an old launcher must not downgrade it), and
        /// removes the files an earlier install put there that this release no longer has. Records install.json.
        /// </summary>
        public static int Install(Dictionary<string, byte[]> files, string kspDir, Action<string> log = null, string version = null)
        {
            Refused = null;
            if (files == null) return 0;
            string root = Path.Combine(kspDir, "GameData", "Conjunction");
            var before = version != null ? ReadInstalled(kspDir) : null;
            if (before != null && before.Version.Length > 0 && ReleaseVersion.Compare(before.Version, version) > 0)
            {
                Refused = "Your KSP has Conjunction " + before.Version + ", newer than this launcher's " + version + ". It was left as it is: get the newest launcher from the Conjunction releases page.";
                log?.Invoke(Refused);
                return 0;
            }
            int n = 0;
            using (var sha = SHA256.Create())
                foreach (var kv in files)
                {
                    if (kv.Key.StartsWith("PluginData/", StringComparison.OrdinalIgnoreCase) || kv.Key.Equals(ManifestName, StringComparison.OrdinalIgnoreCase)) continue;
                    string to = Path.Combine(root, kv.Key.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(to) && sha.ComputeHash(File.ReadAllBytes(to)).SequenceEqual(sha.ComputeHash(kv.Value))) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    string tmp = to + ".new";
                    File.WriteAllBytes(tmp, kv.Value);
                    if (File.Exists(to)) File.Replace(tmp, to, null); else File.Move(tmp, to);
                    n++;
                }
            if (version != null)
            {
                var keep = new HashSet<string>(files.Keys.Where(k => !k.StartsWith("PluginData/", StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
                if (before != null)
                    foreach (var old in before.Files)
                    {
                        string rel;
                        try { rel = Clean(old); } catch (InvalidDataException) { continue; }
                        if (keep.Contains(rel) || rel.StartsWith("PluginData/", StringComparison.OrdinalIgnoreCase) || rel.Equals(ManifestName, StringComparison.OrdinalIgnoreCase)) continue;
                        string f = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                        try { if (File.Exists(f)) { File.Delete(f); n++; log?.Invoke("Removed " + rel + " (not part of Conjunction " + version + ")."); } } catch (Exception) { }
                    }
                bool changed = before == null || before.Version != version || !before.Files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).SequenceEqual(keep.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
                if (changed)
                {
                    Directory.CreateDirectory(root);
                    File.WriteAllText(Path.Combine(root, ManifestName), MiniJson.Write(new Dictionary<string, object>
                        { { "version", version }, { "files", keep.OrderBy(x => x, StringComparer.Ordinal).Cast<object>().ToList() },
                          { "note", "Written by the Conjunction launcher: the release installed here and its files. KSP ignores this file." } }));
                }
            }
            if (n > 0) log?.Invoke("Installed Conjunction " + (version ?? "") + " (" + n + " file" + (n == 1 ? "" : "s") + " changed).");
            return n;
        }

        /// <summary>The mods Conjunction always needs, installed from CKAN on first setup.</summary>
        public static ModPack Requirements()
        {
            var p = new ModPack { Name = "Conjunction requirements" };
            p.Depends.Add(new ModPack.Dep { Id = "Harmony2" });
            p.Depends.Add(new ModPack.Dep { Id = "ModuleManager" });
            return p;
        }
    }
}

namespace Conjunction.Launcher.Sync
{
    public sealed partial class ModInstaller
    {
        /// <summary>Conjunction's own requirements (Harmony, ModuleManager) from CKAN. Never removes a mod. Null on success.</summary>
        public async System.Threading.Tasks.Task<string> InstallRequirements(InstalledMods mine)
        {
            Manifest man;
            try { man = Manifest.Load(_ksp); }
            catch (Exception e) { return "The launcher's install record (" + Manifest.PathIn(_ksp) + ") is unreadable: " + e.Message; }
            string archive = Path.Combine(Manifest.DataDir(_ksp), "ckan-meta.tar.gz");
            string err = await CkanMeta.Refresh(_http, archive, _log).ConfigureAwait(false);
            if (err != null) return err;
            var meta = new CkanMeta(archive);
            SyncPlan plan;
            try { plan = await System.Threading.Tasks.Task.Run(() => Resolver.Plan(ConjunctionPayload.Requirements(), mine, man, meta)).ConfigureAwait(false); }
            catch (Exception e) { return "Could not read CKAN's mod list: " + e.Message; }
            foreach (var e in plan.Unneeded) plan.Remove.Remove(e);
            plan.Unneeded.Clear();
            if (!plan.Ok) return string.Join("\n", plan.Errors);
            if (plan.Install.Count == 0) { _log("Harmony and ModuleManager are already installed."); return null; }
            if (Confirm != null && !await Confirm(plan).ConfigureAwait(false)) return "Cancelled. Nothing was installed.";
            return await Apply(plan, man).ConfigureAwait(false);
        }
    }
}
