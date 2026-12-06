using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Conjunction.Shared;

namespace Conjunction.Server
{
    /// <summary>
    /// M9/M10 web admin Mods tab: the owner picks the mods the server requires and publishes them as modpack.ckan, the
    /// CKAN metapackage the launcher reads through "CJM?" (ModPack / ModPackQuery). Ids and versions only; URLs and install
    /// rules come from CKAN-meta on each player's PC. Known-incompatible mods are refused with no override; mods on the visual list
    /// mods are never listed (each player chooses those); any other mod gets the modded-server disclaimer.
    /// Once a list is published it replaces the first-joiner reference install for the part and KSP version checks.
    /// </summary>
    public sealed partial class ServerHost
    {
        public static readonly string[] RequiredMods = { "Conjunction", "Harmony2", "ModuleManager" };
        public const int MaxListedMods = 300;
        /// <summary>Squad's expansions: the shared table in ModCompat (CKAN id, game folder id, title).</summary>
        public static bool IsDlc(string id) => ModCompat.IsDlc(id);

        /// <summary>The expansions the published list requires (game ids), or null when no list is published.</summary>
        public List<(string game, string title)> RequiredDlc()
        {
            if (!ModPackPublished || ModPack == null) return null;
            return ModCompat.Dlcs.Where(d => ModPack.Find(d.Id) != null).Select(d => (d.Folder, d.Name)).ToList();
        }
        private static readonly Regex ModId = new Regex(@"^[A-Za-z0-9][A-Za-z0-9_.\-]{0,99}$");
        private static readonly Regex ModVersionText = new Regex(@"^[A-Za-z0-9][A-Za-z0-9_.:+~\-]{0,63}$");

        private ModCatalog _catalog;
        public ModCatalog Catalog => _catalog ?? (_catalog = new ModCatalog(_dir));

        /// <summary>True once the owner has published a list (modpack.ckan exists).</summary>
        public bool ModPackPublished => File.Exists(ModPackPath);

        /// <summary>What the page says about one mod: mod / required / visual / every / player / block, with a sentence.</summary>
        public static (string level, string text) ModStatus(string id, string version)
        {
            var b = ModCompat.FindBlocked(id);
            if (b != null) return ("block", "Does not work with Conjunction: " + b.Why + ".");
            if (ModCompat.VisualOnly.Contains(id))
            {
                // SpaceODY's compatibility data (ModCompatData): the version a look-only mod was tested client-side on.
                string t = ModCompat.TestedVersion(id), v = System.Text.RegularExpressions.Regex.Replace(version ?? "", "^[0-9]+:", "");
                if (t != null && (v.Length == 0 || ModCompat.CompareVersions(v, t) <= 0))
                    return ("visual", "Tested on " + t + ": works client-side; not every player needs it. Players can add it themselves in Personal mods. You can still list it, and the launcher then installs it for everyone, but it is not required.");
                if (t != null)
                    return ("visual", "Untested with " + v + "; " + t + " was tested to work client-side, so not every player needs it. You can still list it; the launcher then installs it for everyone.");
                return ("visual", "Usually a look-only mod each player adds for themselves in Personal mods. Listing it makes the launcher install it for everyone; not every player needs it.");
            }
            if (RequiredMods.Contains(id, StringComparer.OrdinalIgnoreCase)) return ("required", "Always required by Conjunction.");
            if (ModCompat.IsEveryPlayer(id))
                return ("every", "Needed by every player: it " + ModCompat.EveryPlayer[id] + " for all ships near a player. The launcher installs it for everyone; players cannot bring it to a server that does not list it. Conjunction keeps its settings at the mod's defaults while connected.");
            if (ModCompat.IsPlayerChoice(id))
            {
                var w = ModCompat.PlayerChoice[id];
                return ("player", "Each player may add it for themselves: on its own it only changes the view inside their own ships. If this server uses " + w[0] + ", list it here so every player has it: with " + w[0] + " it " + w[1] + ". Players who have it cannot join a server with " + w[0] + " that does not list it.");
            }
            // No "tested" / "verified" labels: every other mod is simply a mod, under one disclaimer (ModCompat.ModdedDisclaimer).
            return ("mod", "");
        }

        /// <summary>ModStatus, plus: a mod that needs a blocked mod is blocked too (the launcher would install that mod).</summary>
        public (string level, string text) ModStatusWithDeps(string id, string version)
        {
            var st = ModStatus(id, version);
            if (st.level == "block") return st;
            var e = Catalog.Get(id);
            if (e != null)
                foreach (var d in e.Depends)
                {
                    var b = ModCompat.FindBlocked(d);
                    if (b != null) return ("block", "Needs " + d + ", which does not work with Conjunction: " + b.Why + ".");
                }
            return st;
        }

        public object AdminMods()
        {
            var c = Catalog;
            if (c.State == "idle") c.RefreshSoon(false, Log);
            var list = new List<object>();
            if (ModPack != null)
                foreach (var d in ModPack.Depends)
                {
                    if (IsDlc(d.Id)) continue;
                    var st = ModStatusWithDeps(d.Id, d.Version);
                    var e = c.Get(d.Id);
                    list.Add(new
                    {
                        id = d.Id, version = d.Version ?? "", name = e?.Name ?? d.Id, level = st.level, text = st.text,
                        inCkan = !c.Ready || e != null || RequiredMods.Contains(d.Id, StringComparer.OrdinalIgnoreCase), latest = e != null && e.Versions.Count > 0 ? e.Versions[0] : "",
                        versions = e != null ? e.Versions.Take(25).ToList() : new List<string>()
                    });
                }
            return new
            {
                published = ModPackPublished, ksp = ModPack?.KspVersion ?? "", mods = list,
                dlc = ModCompat.Dlcs.Select(d => (object)new { id = d.Id, title = d.Name, required = ModPackPublished && ModPack?.Find(d.Id) != null }).ToList(),
                catalog = new { state = c.State, message = c.Message, count = c.Count, updated = c.Ready ? (DateTime?)c.UpdatedUtc : null },
                reference = Universe.HasReference ? "KSP " + Universe.KspVersion + ", " + Universe.PartCount + " parts" : ""
            };
        }

        /// <summary>Main thread. Writes modpack.ckan from the owner's picks and serves it at once. Returns null or why not.</summary>
        public string PublishMods(IList<KeyValuePair<string, string>> picks, string by, IEnumerable<string> dlc = null)
        {
            if (picks == null) return "No list";
            if (picks.Count > MaxListedMods) return "At most " + MaxListedMods + " mods";
            var c = Catalog;
            var deps = new List<object>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Conjunction and its two requirements always lead the list; Conjunction is pinned to this server's version.
            deps.Add(new Dictionary<string, object> { { "name", "Conjunction" }, { "version", Protocol.ModVersion } }); seen.Add("Conjunction");
            foreach (var p in picks)
            {
                string id = (p.Key ?? "").Trim(), v = (p.Value ?? "").Trim();
                if (!ModId.IsMatch(id)) return "\"" + Clip(id) + "\" is not a CKAN identifier";
                if (v.Length > 0 && !ModVersionText.IsMatch(v)) return "\"" + Clip(v) + "\" is not a version";
                if (IsDlc(id)) return "Expansions are set with the DLC switches, not as mods";
                if (string.Equals(id, "Conjunction", StringComparison.OrdinalIgnoreCase) || !seen.Add(id)) continue;
                var st = ModStatusWithDeps(id, v);
                if (st.level == "block") return id + ": " + st.text;
                if (c.Ready)
                {
                    var e = c.Get(id);
                    if (e == null) return id + " is not in CKAN's list for KSP " + c.Ksp + ": the launcher could not install it";
                    if (v.Length > 0 && !e.Versions.Contains(v)) return id + " " + v + " is not a version CKAN lists for KSP " + c.Ksp;
                }
                var dep = new Dictionary<string, object> { { "name", id } };
                if (v.Length > 0) dep["version"] = v;
                deps.Add(dep);
            }
            foreach (var r in RequiredMods)
                if (seen.Add(r)) deps.Insert(1, new Dictionary<string, object> { { "name", r } });
            foreach (var x in dlc ?? Enumerable.Empty<string>())
            {
                var d = ModCompat.FindDlc(x ?? "");
                if (d == null) return "\"" + Clip(x ?? "") + "\" is not a KSP expansion";
                if (seen.Add(d.Id)) deps.Add(new Dictionary<string, object> { { "name", d.Id } });
            }

            var root = new Dictionary<string, object>
            {
                { "spec_version", "v1.18" },
                { "identifier", "conjunction-server-mods" },
                { "name", (string.IsNullOrEmpty(Config.ServerName) ? "Conjunction server" : Config.ServerName) + " mods" },
                { "abstract", "Mods required by this Conjunction server" },
                { "kind", "metapackage" },
                { "version", DateTime.UtcNow.ToString("yyyy.MM.dd.HHmm") },
                { "license", "unknown" },
                { "ksp_version", "1.12.5" },
                { "depends", deps },
            };
            string json = MiniJson.Write(root);
            string old = File.Exists(ModPackPath) ? File.ReadAllText(ModPackPath) : null;
            File.WriteAllText(ModPackPath + ".tmp", json);
            File.Copy(ModPackPath + ".tmp", ModPackPath, true);
            File.Delete(ModPackPath + ".tmp");
            if (!LoadModPack())
            {
                if (old != null) File.WriteAllText(ModPackPath, old); else File.Delete(ModPackPath);
                LoadModPack();
                return "The list could not be published (see the log)";
            }
            Log("Mods: published " + (deps.Count) + " required mods (" + Clean(by) + ")");
            return null;
        }

        /// <summary>Main thread. Back to the stock list (Conjunction and its requirements); the old file is kept as modpack.ckan.old.</summary>
        public string UnpublishMods(string by)
        {
            if (!ModPackPublished) return null;
            File.Copy(ModPackPath, ModPackPath + ".old", true);
            File.Delete(ModPackPath);
            LoadModPack();
            Log("Mods: back to the stock list (" + Clean(by) + ")");
            return null;
        }

        private static string Clip(string s) => s.Length > 40 ? s.Substring(0, 40) + "…" : s;
    }
}
