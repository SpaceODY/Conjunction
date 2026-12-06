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
    /// rules come from CKAN-meta on each player's PC. Known-incompatible mods are refused with no override; visual-only
    /// mods are never listed (each player chooses those); unverified or newer-than-verified mods only warn.
    /// Once a list is published it replaces the first-joiner reference install for the part and KSP version checks.
    /// </summary>
    public sealed partial class ServerHost
    {
        public static readonly string[] RequiredMods = { "Conjunction", "Harmony2", "ModuleManager" };
        public const int MaxListedMods = 300;
        /// <summary>Squad's expansions as CKAN names them (kind "dlc": sold by the publisher, never downloadable), and the id
        /// the game reports in HelloInfo.Dlc. A published list names the ones it requires in "depends" like any mod.</summary>
        public static readonly (string ckan, string game, string title)[] Dlcs =
        {
            ("MakingHistory-DLC", "MakingHistory", "Making History"),
            ("BreakingGround-DLC", "Serenity", "Breaking Ground"),
        };
        public static bool IsDlc(string id) => Dlcs.Any(d => string.Equals(d.ckan, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>The expansions the published list requires (game ids), or null when no list is published.</summary>
        public List<(string game, string title)> RequiredDlc()
        {
            if (!ModPackPublished || ModPack == null) return null;
            return Dlcs.Where(d => ModPack.Find(d.ckan) != null).Select(d => (d.game, d.title)).ToList();
        }
        private static readonly Regex ModId = new Regex(@"^[A-Za-z0-9][A-Za-z0-9_.\-]{0,99}$");
        private static readonly Regex ModVersionText = new Regex(@"^[A-Za-z0-9][A-Za-z0-9_.:+~\-]{0,63}$");

        private ModCatalog _catalog;
        public ModCatalog Catalog => _catalog ?? (_catalog = new ModCatalog(_dir));

        /// <summary>True once the owner has published a list (modpack.ckan exists).</summary>
        public bool ModPackPublished => File.Exists(ModPackPath);

        /// <summary>What the page says about one mod: ok / required / untested / newer / visual / block, with a sentence.</summary>
        public static (string level, string text) ModStatus(string id, string version)
        {
            var b = ModCompat.FindBlocked(id);
            if (b != null) return ("block", "Does not work with Conjunction: " + b.Why + ".");
            if (ModCompat.VisualOnly.Contains(id)) return ("visual", "Visual or interface only: each player chooses it, it is never required.");
            if (RequiredMods.Contains(id, StringComparer.OrdinalIgnoreCase)) return ("required", "Always required by Conjunction.");
            string ver;
            if (!ModCompat.Verified.TryGetValue(id, out ver)) return ("untested", "Not tested with Conjunction yet. Most mods work; if this one misbehaves, report it.");
            if (!string.IsNullOrEmpty(version) && ModCompat.CompareVersions(version, ver) > 0) return ("newer", "Newer than " + ver + ", the version tested with Conjunction.");
            return ("ok", "Verified with Conjunction.");
        }

        /// <summary>ModStatus, plus: a mod that needs a blocked mod is blocked too (the launcher would install that mod).</summary>
        public (string level, string text) ModStatusWithDeps(string id, string version)
        {
            var st = ModStatus(id, version);
            if (st.level == "block" || st.level == "visual") return st;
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
                dlc = Dlcs.Select(d => (object)new { id = d.ckan, title = d.title, required = ModPackPublished && ModPack?.Find(d.ckan) != null }).ToList(),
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
                if (st.level == "visual") return id + " is visual or interface only: players add it themselves, so it cannot be required";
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
                var d = Dlcs.FirstOrDefault(t => string.Equals(t.ckan, x, StringComparison.OrdinalIgnoreCase));
                if (d.ckan == null) return "\"" + Clip(x ?? "") + "\" is not a KSP expansion";
                if (seen.Add(d.ckan)) deps.Add(new Dictionary<string, object> { { "name", d.ckan } });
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
