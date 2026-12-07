using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Conjunction.Shared
{
    /// <summary>
    /// Mod compatibility (M9 / mod-compat.md H1). Blocked = known incompatible: hard stop, no override.
    /// Unverified or newer than the newest version verified in-game: warning only.
    /// </summary>
    public static class ModCompat
    {
        /// <summary>Shown to a host who adds mods and to a player joining a modded server (2026-12-06: a short disclaimer,
        /// no "verified" claims; known-broken mods are still refused outright).</summary>
        public const string ModdedDisclaimer = "Modded servers aren't guaranteed to work. Expect bugs; continue at your own risk.";
        public sealed class Blocked
        {
            public string Id, Why; public string[] Folders;
            public Blocked(string id, string why, params string[] folders) { Id = id; Why = why; Folders = folders; }
        }

        // Ids are CKAN identifiers; folders are the GameData folder names the mod installs (for installs made without CKAN).
        public static readonly List<Blocked> BlockList = new List<Blocked>
        {
            new Blocked("Principia", "replaces KSP's orbital physics", "Principia"),
            new Blocked("FMRS", "flies stages in a parallel save", "FMRS"),
            new Blocked("KRASH", "simulation saves and reverts", "KRASH"),
            new Blocked("KSP-Recall", "rewrites part state behind KSP's back", "999_KSP-Recall"),
            new Blocked("KSP1Retooled", "changes core game systems", "KSP1Retooled"),
            new Blocked("LunaMultiplayer", "another multiplayer mod", "LunaMultiplayer"),
            new Blocked("DarkMultiPlayer", "another multiplayer mod", "DarkMultiPlayer"),
            new Blocked("PhysicsRangeExtender", "changes load ranges that Conjunction manages", "PhysicsRangeExtender"),
            new Blocked("Kerbalism", "replaces resources, science and crew systems", "Kerbalism"),
            new Blocked("KerbalConstructionTime", "build and revert timing does not fit shared time", "KerbalConstructionTime", "RP-0"),
            new Blocked("RP-1", "career overhaul not supported yet", "RP-1"),
            new Blocked("BDArmory", "air combat needs its own sync (M11)", "BDArmory"),
            new Blocked("BDArmoryContinued", "air combat needs its own sync (M11)"),
            new Blocked("VesselMover", "teleports vessels", "VesselMover"),
            new Blocked("HyperEdit", "teleports vessels and edits orbits", "HyperEdit"),
            new Blocked("KAS", "attachments are not synced yet", "KAS"),
            new Blocked("KIS", "inventories are not synced yet", "KIS"),
        };

        /// <summary>Newest versions verified in-game with this Conjunction release (verified.cfg in the design).</summary>
        public static readonly Dictionary<string, string> Verified = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Conjunction", Protocol.ModVersion },
            { "Harmony2", "2.2.1" },
            { "ModuleManager", "4.2.3" },
            { "KerbalJointReinforcementContinued", "3.9.0.0" },
            { "FreeIva", "0.2.20.2" },
        };

        /// <summary>
        /// Mods that change how every ship in a bubble behaves, wherever it is simulated (one machine simulates everyone's
        /// ships near it). If a server uses one, every player needs it; if it does not, no player may bring it as their own
        /// mod. Id -> why. Settings: Conjunction holds KJR's at its shipped values while connected (client KjrPin).
        /// </summary>
        public static readonly Dictionary<string, string> EveryPlayer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "KerbalJointReinforcementContinued", "changes how parts are joined (joint physics)" },
            { "KerbalJointReinforcementNext", "changes how parts are joined (joint physics)" },
            { "KerbalJointReinforcement", "changes how parts are joined (joint physics)" },
        };
        public static bool IsEveryPlayer(string id) { return id != null && EveryPlayer.ContainsKey(id); }

        /// <summary>
        /// A player's own choice, unless the server also uses the second mod: then the mod changes parts for everyone, so only a
        /// server that lists it may have it (EveryPlayer rules). Id -> { other mod, what it then changes }. FreeIVA alone is
        /// IVA only (walking inside, hatches; Conjunction gates its crew moves and EVA: client FreeIvaCompat); with
        /// B9PartSwitch it gives stock fuel tanks a crew-tube variant (mod-compat.md "FreeIVA").
        /// </summary>
        public static readonly Dictionary<string, string[]> PlayerChoice = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "FreeIva", new[] { "B9PartSwitch", "gives stock fuel tanks a crew-tube variant (less fuel, other mass)" } },
        };
        public static bool IsPlayerChoice(string id) { return id != null && PlayerChoice.ContainsKey(id); }

        /// <summary>The mod a PlayerChoice mod needs the server's agreement with ("B9PartSwitch"), when the pack has it; else null.</summary>
        public static string SharedBecause(string id, ModPack pack)
        {
            string[] w; if (id == null || pack == null || !PlayerChoice.TryGetValue(id, out w)) return null;
            return pack.Find(w[0]) != null ? w[0] : null;
        }

        /// <summary>
        /// Squad's paid expansions. Never downloaded, shared or copied by Conjunction except from the player's own KSP install
        /// (launcher "Import DLC"). A server lists the ones it needs in modpack.ckan with CKAN's own DLC identifiers.
        /// </summary>
        public sealed class Dlc { public string Id, Folder, Name; }
        public static readonly Dlc[] Dlcs =
        {
            new Dlc { Id = "MakingHistory-DLC", Folder = "MakingHistory", Name = "Making History" },
            new Dlc { Id = "BreakingGround-DLC", Folder = "Serenity", Name = "Breaking Ground" },
        };
        public static Dlc FindDlc(string id)
        {
            foreach (var d in Dlcs) if (string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)) return d;
            return null;
        }
        public static bool IsDlc(string id) { return FindDlc(id) != null; }

        /// <summary>
        /// Popular visual or sound mods: suggestions for a player's personal mods, and the web admin's "visual" label. Not an
        /// allowlist: the server decides on join whether any mod changes gameplay. (KER and MechJeb add parts: not here.)
        /// </summary>
        public static readonly HashSet<string> VisualOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Scatterer", "Scatterer-config", "Scatterer-sunflare", "EnvironmentalVisualEnhancements", "EnvironmentalVisualEnhancements-HR", "AstronomersVisualPack", "DistantObject", "Deferred", "TUFX",
            "PlanetShine", "TextureReplacer", "Waterfall", "StockWaterfallEffects", "RocketSoundEnhancement",
            "RocketSoundEnhancement-Config-Default", "Firefly", "Chatterer", "HUDReplacer", "ZTheme",
        };

        // The lists here are the built-in defaults; ModCompatData.Apply replaces them with SpaceODY's signed file (newer copies
        // fetched from the repo need no new build). Readers on other threads take Sync.
        public static readonly object Sync = new object();
        /// <summary>Visual mods tested to need nothing from other players or the server, and the version tested (id -> version).</summary>
        public static readonly Dictionary<string, string> TestedOn = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Waterfall", "0.11.1" }, { "StockWaterfallEffects", "0.8.0" }, { "Firefly", "1.0.6" },
            { "RocketSoundEnhancement", "0.9.13" }, { "RocketSoundEnhancement-Config-Default", "1.3.1" },
        };
        public sealed class Suggestion { public string Id = "", Name = "", Blurb = ""; }
        /// <summary>The personal-mods quick list (suggestions only: any CKAN mod can be added).</summary>
        public static readonly List<Suggestion> Quick = new List<Suggestion>
        {
            new Suggestion { Id = "Scatterer", Name = "Scatterer", Blurb = "Atmospheres, oceans and sunlight." },
            new Suggestion { Id = "EnvironmentalVisualEnhancements", Name = "Environmental Visual Enhancements", Blurb = "Clouds and city lights (pick a config pack with it)." },
            new Suggestion { Id = "DistantObject", Name = "Distant Object Enhancement", Blurb = "See planets and vessels far away." },
            new Suggestion { Id = "Deferred", Name = "Deferred", Blurb = "Deferred rendering: many more lights, better shadows." },
            new Suggestion { Id = "TUFX", Name = "TUFX", Blurb = "Post-processing: bloom, colour grading, ambient occlusion." },
            new Suggestion { Id = "Waterfall", Name = "Waterfall", Blurb = "Engine plume effects (add a plume pack such as Stock Waterfall Effects)." },
            new Suggestion { Id = "StockWaterfallEffects", Name = "Stock Waterfall Effects", Blurb = "Waterfall plumes for the stock engines." },
            new Suggestion { Id = "RocketSoundEnhancement-Config-Default", Name = "Rocket Sound Enhancement", Blurb = "Engine, staging and impact sounds (the plugin with its stock sound pack)." },
            new Suggestion { Id = "Firefly", Name = "Firefly", Blurb = "Re-entry heating effects." },
            new Suggestion { Id = "TextureReplacer", Name = "TextureReplacer", Blurb = "Kerbal suits, skyboxes and reflections." },
            new Suggestion { Id = "Chatterer", Name = "Chatterer", Blurb = "Radio chatter and capsule ambience." },
        };
        /// <summary>Server defaults for gameplay settings left on "auto" (TerrainDetail, ModTerrainColliders).</summary>
        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "TerrainDetail", "High" }, { "ModTerrainColliders", "off" },
        };
        /// <summary>The version a visual mod was tested client-side on, or null.</summary>
        public static string TestedVersion(string id) { lock (Sync) { string v; return id != null && TestedOn.TryGetValue(id, out v) ? v : null; } }

        public static Blocked FindBlocked(string idOrFolder)
        {
            foreach (var b in BlockList.ToArray())
            {
                if (string.Equals(b.Id, idOrFolder, StringComparison.OrdinalIgnoreCase)) return b;
                foreach (var f in b.Folders) if (string.Equals(f, idOrFolder, StringComparison.OrdinalIgnoreCase)) return b;
            }
            return null;
        }

        /// <summary>Compares versions: "v1.2", "1:1.2.0", "1.2.0.0" all equal "1.2". Returns -1, 0, 1.</summary>
        public static int CompareVersions(string a, string b)
        {
            int[] x = Parts(a), y = Parts(b);
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int p = i < x.Length ? x[i] : 0, q = i < y.Length ? y[i] : 0;
                if (p != q) return p < q ? -1 : 1;
            }
            return 0;
        }

        private static int[] Parts(string v)
        {
            v = (v ?? "").Trim();
            int plus = v.IndexOf('+'); if (plus >= 0) v = v.Substring(0, plus); // build metadata (git hash)
            int epoch = v.IndexOf(':'); if (epoch >= 0) v = v.Substring(epoch + 1);  // CKAN epoch
            var m = Regex.Matches(v, "[0-9]+");
            var r = new int[m.Count];
            for (int i = 0; i < m.Count; i++) { int n; int.TryParse(m[i].Value, out n); r[i] = n; }
            return r;
        }

        public enum Level { Block, Warn, Ok }

        public sealed class Finding
        {
            public Level Level; public string Mod, Text;
            public bool Dlc;     // a required Squad expansion is missing or at another version: the player imports it from their own KSP
            public bool Fixable; // a required mod that is missing or at another version: the launcher can install it from CKAN-meta (not Conjunction itself)
            /// <summary>Same words as the web admin: ok, required, untested, newer, visual, block; plus extra (installed, not on the server's list).</summary>
            public string Status = "";
            public override string ToString() { return Level + ": " + Text; }
        }

        /// <summary>Checks a player's install against a server's modpack. Any Block finding stops the launch. deps: installed mods
        /// the server's mods depend on (worked out by the launcher from CKAN-meta); they are not extras (#6).</summary>
        public static List<Finding> Verify(ModPack pack, InstalledMods mine, ICollection<string> deps = null)
        {
            var f = new List<Finding>();
            Action<Level, string, string> add = (l, m, t) => f.Add(new Finding { Level = l, Mod = m, Text = t });

            if (mine.KspVersion.Length == 0) add(Level.Block, "KSP", "No KSP found in this folder (KSP_x64.exe and readme.txt).");
            else if (pack.KspVersion.Length > 0 && CompareVersions(mine.KspVersion, pack.KspVersion) != 0)
                add(Level.Block, "KSP", "The server plays KSP " + pack.KspVersion + "; this install is KSP " + mine.KspVersion + ".");

            foreach (var m in mine.Mods)
            {
                var b = FindBlocked(m.Id) ?? (m.Folder.Length > 0 ? FindBlocked(m.Folder) : null);
                if (b != null) add(Level.Block, m.Id, m.Id + " is known not to work with Conjunction (" + b.Why + "). Remove it from GameData.");
            }
            foreach (var d in pack.Depends)
            {
                var b = FindBlocked(d.Id);
                if (b != null) add(Level.Block, d.Id, "The server requires " + d.Id + ", which is known not to work with Conjunction (" + b.Why + ").");
            }

            foreach (var d in pack.Depends)
            {
                var dlc = FindDlc(d.Id);
                if (dlc == null) continue;
                var have = mine.Find(d.Id);
                if (have == null)
                    add(Level.Block, d.Id, "This server needs the " + dlc.Name + " expansion (paid DLC from Squad). Import it from your own copy of KSP with Import DLC.");
                else if (d.Version != null && have.Version.Length > 0 && CompareVersions(have.Version, d.Version) != 0)
                    add(Level.Block, d.Id, "This server plays " + dlc.Name + " " + d.Version + "; this install has " + have.Version + ". Update it in your own KSP, then Import DLC again.");
                else continue;
                f[f.Count - 1].Dlc = true;
            }

            foreach (var d in pack.Depends)
            {
                if (IsDlc(d.Id)) continue;
                var m = mine.Find(d.Id);
                bool ckan = !string.Equals(d.Id, "Conjunction", StringComparison.OrdinalIgnoreCase) && FindBlocked(d.Id) == null;
                if (m == null) { add(Level.Block, d.Id, "Missing: " + d.Id + (d.Version != null ? " " + d.Version : "") + " (the server requires it)."); f[f.Count - 1].Fixable = ckan; continue; }
                if (d.Version != null && CompareVersions(m.Version, d.Version) != 0)
                {
                    add(Level.Block, d.Id, d.Id + ": the server requires " + d.Version + ", you have " + (m.Version.Length > 0 ? m.Version : "an unknown version") + ".");
                    f[f.Count - 1].Fixable = ckan;
                }
            }

            foreach (var m in mine.Mods)
            {
                if (m.Source == "dlc") continue; // part of KSP, not a mod
                if (string.Equals(m.Id, "Conjunction", StringComparison.OrdinalIgnoreCase)) continue; // every server runs it, listed or not
                if (FindBlocked(m.Id) != null || (m.Folder.Length > 0 && FindBlocked(m.Folder) != null)) continue;
                bool required = pack.Find(m.Id) != null || (deps != null && deps.Contains(m.Id));
                if (!required && IsEveryPlayer(m.Id))
                {   // physics for the whole bubble: a player may not bring it to a server that does not use it
                    add(Level.Block, m.Id, m.Name + " " + EveryPlayer[m.Id] + " for everyone near you, and this server does not use it. Remove it to join (or ask the host to add it for every player).");
                    f[f.Count - 1].Status = "extra";
                    continue;
                }
                string with = required ? null : SharedBecause(m.Id, pack);
                if (with != null)
                {   // e.g. FreeIVA on a server with B9PartSwitch: it would change that server's fuel tanks for this player only
                    add(Level.Block, m.Id, m.Name + " " + PlayerChoice[m.Id][1] + " when " + with + " is installed, and this server uses " + with + " without it. Remove it to join (or ask the host to add it for every player).");
                    f[f.Count - 1].Status = "extra";
                    continue;
                }
                if (!required && m.Personal)
                {   // the player's own mod: the server checks on join whether it changes gameplay
                    add(Level.Ok, m.Id, m.Name + (m.Version.Length > 0 ? " " + m.Version : "") + ": your own mod. The server checks it when you join.");
                    f[f.Count - 1].Status = "personal";
                    continue;
                }
                if (!required)
                {
                    add(Level.Warn, m.Id, m.Id + " is installed but not on the server's list: if it adds parts or changes them, the server will refuse you.");
                    f[f.Count - 1].Status = "extra";
                }
                // Not tested with Conjunction yet: information, not a warning. The host chose the server's mods; the launcher
                // shows a count ("3 mods not yet tested with Conjunction"), never a warning per mod.
                string ver;
                if (!Verified.TryGetValue(m.Id, out ver))
                {
                    add(Level.Ok, m.Id, m.Id + (m.Version.Length > 0 ? " " + m.Version : "") + ": not yet tested with Conjunction.");
                    f[f.Count - 1].Status = "untested";
                }
                else if (m.Version.Length > 0 && CompareVersions(m.Version, ver) > 0)
                {
                    add(Level.Ok, m.Id, m.Id + " " + m.Version + ": newer than the tested " + ver + ".");
                    f[f.Count - 1].Status = "newer";
                }
            }
            return f;
        }

        public static bool Blocks(List<Finding> f) { foreach (var x in f) if (x.Level == Level.Block) return true; return false; }
    }

    /// <summary>What a KSP folder has installed: KSP version and the mods in GameData (CKAN registry first, then folders).</summary>
    public sealed class InstalledMods
    {
        public sealed class Mod
        {
            public string Id = "", Version = "", Folder = "", Source = "";
            public bool Personal;                         // the player's own mod (launcher Personal mods): kept across servers
            public string Name => Id.StartsWith("import:", StringComparison.OrdinalIgnoreCase) || Id.StartsWith("drop:", StringComparison.OrdinalIgnoreCase) ? Id.Substring(Id.IndexOf(':') + 1) : Id;
        }
        public string KspVersion = "";
        public readonly List<Mod> Mods = new List<Mod>();

        public Mod Find(string id)
        {
            foreach (var m in Mods) if (string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) return m;
            return null;
        }

        private static readonly HashSet<string> Stock = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Squad", "SquadExpansion" };

        public static InstalledMods Scan(string kspDir)
        {
            var r = new InstalledMods();
            if (!File.Exists(Path.Combine(kspDir, "KSP_x64.exe"))) return r;
            r.KspVersion = ReadKspVersion(kspDir);
            string gd = Path.Combine(kspDir, "GameData");
            if (!Directory.Exists(gd)) return r;

            var owned = new Dictionary<string, Mod>(StringComparer.OrdinalIgnoreCase);

            // 0. Mods the Conjunction launcher installed (ConjunctionLauncher/installed.json): exact CKAN ids and versions.
            try
            {
                string man = Path.Combine(kspDir, "ConjunctionLauncher", "installed.json");
                if (File.Exists(man))
                {
                    var mods = MiniJson.Obj(MiniJson.Parse(File.ReadAllText(man)), "mods");
                    if (mods != null)
                        foreach (var kv in mods)
                        {
                            var m = new Mod { Id = kv.Key, Source = "launcher", Version = MiniJson.Str(kv.Value, "version") ?? "", Personal = MiniJson.Str(kv.Value, "personal") == "true" };
                            var files = MiniJson.Arr(kv.Value, "files");
                            if (files != null)
                                foreach (var o in files)
                                {
                                    var parts = ((o as string) ?? "").Split('/');
                                    if (parts.Length >= 2 && parts[0].Equals("GameData", StringComparison.OrdinalIgnoreCase))
                                    {
                                        if (m.Folder.Length == 0) m.Folder = parts[1];
                                        owned[parts[1]] = m;
                                    }
                                }
                            r.Mods.Add(m);
                        }
                }
            }
            catch (Exception) { /* unreadable: the launcher refuses to change anything until it is fixed; scan folders */ }

            // 1. CKAN-managed mods: exact identifiers and versions, and which folders they own.
            try
            {
                string reg = Path.Combine(kspDir, "CKAN", "registry.json");
                if (File.Exists(reg))
                {
                    var mods = MiniJson.Obj(MiniJson.Parse(File.ReadAllText(reg)), "installed_modules");
                    if (mods != null)
                        foreach (var kv in mods)
                        {
                            var m = new Mod { Id = kv.Key, Source = "ckan", Version = MiniJson.Str(MiniJson.Obj(kv.Value, "source_module"), "version") ?? "" };
                            var files = MiniJson.Obj(kv.Value, "installed_files");
                            if (files != null)
                                foreach (var path in files.Keys)
                                {
                                    var parts = path.Replace('\\', '/').Split('/');
                                    if (parts.Length >= 2 && parts[0].Equals("GameData", StringComparison.OrdinalIgnoreCase))
                                    {
                                        if (m.Folder.Length == 0) m.Folder = parts.Length > 2 ? parts[1] : "";
                                        owned[parts[1]] = m;
                                    }
                                }
                            var kind = MiniJson.Str(MiniJson.Obj(kv.Value, "source_module"), "kind");
                            if (kind != "metapackage" && kind != "dlc" && r.Find(m.Id) == null) r.Mods.Add(m);
                        }
                }
            }
            catch (Exception) { /* a broken registry: fall back to folders */ }

            // Squad expansions, by folder and the version in their readme.txt
            foreach (var dlc in ModCompat.Dlcs)
            {
                string dir = Path.Combine(gd, "SquadExpansion", dlc.Folder);
                if (!Directory.Exists(dir)) continue;
                r.Mods.RemoveAll(x => string.Equals(x.Id, dlc.Id, StringComparison.OrdinalIgnoreCase));
                r.Mods.Add(new Mod { Id = dlc.Id, Version = ReadKspVersionFile(Path.Combine(dir, "readme.txt")), Folder = "SquadExpansion/" + dlc.Folder, Source = "dlc" });
            }

            // 2. Everything else in GameData, by folder (or loose DLL, like ModuleManager.4.2.3.dll).
            foreach (var dir in Directory.GetDirectories(gd))
            {
                string name = Path.GetFileName(dir);
                if (Stock.Contains(name) || owned.ContainsKey(name) || IsRuntimeCache(dir, name)) continue;
                r.Mods.Add(FromFolder(dir, name));
            }
            foreach (var file in Directory.GetFiles(gd, "*.dll"))
            {
                string name = Path.GetFileName(file);
                if (owned.ContainsKey(name)) continue;
                var mm = Regex.Match(name, @"^ModuleManager\.([0-9.]+)\.dll$", RegexOptions.IgnoreCase);
                if (mm.Success) { if (r.Find("ModuleManager") == null) r.Mods.Add(new Mod { Id = "ModuleManager", Version = mm.Groups[1].Value, Folder = name, Source = "file" }); }
                else r.Mods.Add(new Mod { Id = Path.GetFileNameWithoutExtension(name), Version = FileVer(file), Folder = name, Source = "file" });
            }
            return r;
        }

        // Folders a mod writes into GameData while KSP runs (caches, not mods). Skipped only while they hold no code or config.
        private static readonly HashSet<string> RuntimeCaches = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ScattererAtmosphereCache" };

        // A mod's folder that holds only what the mod writes while KSP runs, left behind when the mod was removed (#10): not the
        // mod. Kopernicus writes Cache/*.bin and Config/Kopernicus_Config.cfg; its plugin lives in Plugins.
        private static readonly Dictionary<string, string[]> RuntimeOnly = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "Kopernicus", new[] { "Cache", "Config" } },
        };

        private static bool IsRuntimeCache(string dir, string name)
        {
            if (RuntimeOnly.TryGetValue(name, out var only))
                try
                {
                    return !Directory.EnumerateFiles(dir).Any() && Directory.EnumerateDirectories(dir).All(d => only.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                           && !Directory.EnumerateFiles(dir, "*.dll", SearchOption.AllDirectories).Any();
                }
                catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
            if (!RuntimeCaches.Contains(name)) return false;
            try { return !Directory.EnumerateFiles(dir, "*.dll", SearchOption.AllDirectories).Any() && !Directory.EnumerateFiles(dir, "*.cfg", SearchOption.AllDirectories).Any(); }
            catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
        }

        // Folders whose CKAN identifier differs from the folder name.
        private static readonly Dictionary<string, string> FolderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "000_Harmony", "Harmony2" }, { "EnvironmentalVisualEnhancements", "EnvironmentalVisualEnhancements" },
            { "KerbalEngineer", "KerbalEngineerRedux" }, { "MechJeb2", "MechJeb2" }, { "BoulderCo", "EnvironmentalVisualEnhancements-Config" },
            { "000_ClickThroughBlocker", "ClickThroughBlocker" }, { "000_Toolbar", "Toolbar" }, { "001_ToolbarControl", "ToolbarController" },
            { "999_KSP-Recall", "KSP-Recall" },
        };

        private static Mod FromFolder(string dir, string name)
        {
            string id; if (!FolderIds.TryGetValue(name, out id)) id = name;
            // KJR Continued and KJR Next install to the same folder; Next's plugin carries its own name.
            if (string.Equals(name, "KerbalJointReinforcement", StringComparison.OrdinalIgnoreCase))
                try { id = Directory.EnumerateFiles(dir, "KerbalJointReinforcementNext.dll", SearchOption.AllDirectories).Any() ? "KerbalJointReinforcementNext" : "KerbalJointReinforcementContinued"; }
                catch (Exception) { id = "KerbalJointReinforcementContinued"; }
            var m = new Mod { Id = id, Folder = name, Source = "folder" };
            try
            {
                if (id == "Harmony2") m.Version = FileVer(Path.Combine(dir, "0Harmony.dll"));
                else if (id == "Conjunction") m.Version = FileVer(Path.Combine(dir, "Plugins", "Conjunction.dll"));
                if (m.Version.Length == 0)
                    foreach (var v in Directory.GetFiles(dir, "*.version", SearchOption.AllDirectories))
                    {
                        m.Version = AvcVersion(File.ReadAllText(v));
                        if (m.Version.Length > 0) break;
                    }
            }
            catch (Exception) { }
            return m;
        }

        /// <summary>KSP-AVC .version file: "VERSION": { MAJOR, MINOR, PATCH, BUILD } or "VERSION": "1.2.3".</summary>
        public static string AvcVersion(string json)
        {
            try
            {
                var root = MiniJson.Parse(json);
                var o = MiniJson.Obj(root, "VERSION");
                if (o == null) return MiniJson.Str(root, "VERSION") ?? "";
                string s = (MiniJson.Str(o, "MAJOR") ?? "0") + "." + (MiniJson.Str(o, "MINOR") ?? "0") + "." + (MiniJson.Str(o, "PATCH") ?? "0");
                string b = MiniJson.Str(o, "BUILD");
                return b != null && b != "0" ? s + "." + b : s;
            }
            catch (Exception) { return ""; }
        }

        private static string FileVer(string path)
        {
            if (!File.Exists(path)) return "";
            var vi = FileVersionInfo.GetVersionInfo(path);
            string v = vi.ProductVersion ?? vi.FileVersion ?? "";
            int plus = v.IndexOf('+'); if (plus >= 0) v = v.Substring(0, plus);
            return v.Trim();
        }

        /// <summary>"1.12.5" from readme.txt ("Version 1.12.5" near the top), else "".</summary>
        public static string ReadKspVersion(string kspDir) { return ReadKspVersionFile(Path.Combine(kspDir, "readme.txt")); }

        /// <summary>First "Version x.y.z" line of a Squad readme.txt (KSP itself, or an expansion's own readme).</summary>
        public static string ReadKspVersionFile(string p)
        {
            try
            {
                if (!File.Exists(p)) return "";
                int n = 0;
                foreach (var line in File.ReadLines(p))
                {
                    var m = Regex.Match(line, @"^\s*Version\s+([0-9]+\.[0-9]+\.[0-9]+)");
                    if (m.Success) return m.Groups[1].Value;
                    if (++n > 60) break;
                }
            }
            catch (Exception) { }
            return "";
        }
    }
}
