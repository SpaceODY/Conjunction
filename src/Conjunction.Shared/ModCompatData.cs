using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Conjunction.Shared
{
    /// <summary>
    /// Mod compatibility data as a SpaceODY-signed file (official/mod-compat.txt on main), so a mod's status can change
    /// without a new launcher or server: the blocklist, mods every player needs, visual mods (with the version each was tested
    /// on), the personal-mods quick list, and server defaults for gameplay settings. A copy is built in (embedded resource
    /// "mod-compat.txt"); launchers and servers fetch the repo's copy at start, keep it in a cache, and use the newest valid
    /// one by issued time (as OfficialServers.Newest). ModCompat's lists start as the code defaults and are replaced by Apply.
    /// Format (UTF-8, \n): CJCOMPAT1 / issued &lt;unix&gt; / &lt;JSON, any number of lines&gt; / &lt;sigB64 over the lines above&gt;.
    /// JSON: { "mods": [ { "id", "kind": blocked|every|visual|player, "why", "folders": [], "name", "blurb", "quick": bool,
    ///   "verified": "&lt;version tested&gt;", "tested": "client", "with": "&lt;mod id&gt;" } ], "defaults": { "TerrainDetail": "High", ... } }.
    /// player = ModCompat.PlayerChoice: a player's own choice unless the server uses "with" (then "why" is what it changes).
    /// </summary>
    public static class ModCompatData
    {
        public const string Magic = "CJCOMPAT1";
        public const int MaxBytes = 256 * 1024, MaxMods = 2000;
        public const string RepoUrl = "https://raw.githubusercontent.com/SpaceODY/Conjunction/main/official/mod-compat.txt";
        public const string CacheName = "mod-compat.txt";

        public sealed class Mod
        {
            public string Id = "", Kind = "", Why = "", Name = "", Blurb = "", Verified = "", Tested = "", With = "";
            public string[] Folders = new string[0];
            public bool Quick;
        }

        public sealed class Data
        {
            public long Issued;
            public readonly List<Mod> Mods = new List<Mod>();
            public readonly Dictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Source = "";
        }

        /// <summary>The data in use (null until a signed copy was applied: the code defaults in ModCompat are then in force).</summary>
        public static Data Current { get; private set; }

        public static Data Newest(params Data[] all)
        {
            Data best = null;
            foreach (var d in all) if (d != null && (best == null || d.Issued > best.Issued)) best = d;
            return best;
        }

        /// <summary>Hostile input: null (and why) unless well formed and signed by a SpaceODY key.</summary>
        public static Data Parse(string text, long nowUnix, out string error, string[] signers = null)
        {
            error = null; signers = signers ?? OfficialServers.SignerKeys;
            if (string.IsNullOrEmpty(text) || text.Length > MaxBytes) { error = "missing or too large"; return null; }
            var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            if (lines.Length < 4 || lines[0] != Magic) { error = "not a mod compatibility file"; return null; }
            string body = string.Join("\n", lines, 0, lines.Length - 1);
            byte[] sig; try { sig = Convert.FromBase64String(lines[lines.Length - 1]); } catch (FormatException) { error = "bad signature"; return null; }
            bool ok = false;
            foreach (var k in signers)
            {
                byte[] pub; try { pub = Convert.FromBase64String(k); } catch (FormatException) { continue; }
                if (pub.Length == 32 && sig.Length == 64 && Crypto.EdVerify(pub, Encoding.UTF8.GetBytes(body), sig)) { ok = true; break; }
            }
            if (!ok) { error = "signature is not SpaceODY's"; return null; }
            long issued;
            if (!lines[1].StartsWith("issued ") || !long.TryParse(lines[1].Substring(7), NumberStyles.None, CultureInfo.InvariantCulture, out issued)) { error = "bad issued time"; return null; }
            if (issued > nowUnix + 86400) { error = "issued in the future"; return null; }
            object root;
            try { root = MiniJson.Parse(string.Join("\n", lines, 2, lines.Length - 3)); } catch (Exception e) { error = "bad JSON: " + e.Message; return null; }
            var d = new Data { Issued = issued };
            var mods = MiniJson.Arr(root, "mods");
            if (mods == null || mods.Count > MaxMods) { error = "no mod list"; return null; }
            foreach (var o in mods)
            {
                var m = new Mod
                {
                    Id = Clean(MiniJson.Str(o, "id"), 80), Kind = Clean(MiniJson.Str(o, "kind"), 16).ToLowerInvariant(), Why = Clean(MiniJson.Str(o, "why"), 200),
                    Name = Clean(MiniJson.Str(o, "name"), 80), Blurb = Clean(MiniJson.Str(o, "blurb"), 200), Verified = Clean(MiniJson.Str(o, "verified"), 40),
                    Tested = Clean(MiniJson.Str(o, "tested"), 16), Quick = MiniJson.Str(o, "quick") == "true", With = Clean(MiniJson.Str(o, "with"), 80),
                };
                var f = MiniJson.Arr(o, "folders");
                if (f != null) m.Folders = f.OfType<string>().Select(x => Clean(x, 80)).Where(x => x.Length > 0).Take(8).ToArray();
                if (m.Id.Length == 0 || (m.Kind != "blocked" && m.Kind != "every" && m.Kind != "visual" && m.Kind != "player")) continue; // unknown kinds: a newer file
                if (m.Kind == "player" && m.With.Length == 0) continue;
                d.Mods.Add(m);
            }
            var defs = MiniJson.Obj(root, "defaults");
            if (defs != null) foreach (var kv in defs) { var v = MiniJson.Str(defs, kv.Key); if (v != null) d.Defaults[Clean(kv.Key, 40)] = Clean(v, 40); }
            return d;
        }

        private static string Clean(string s, int max)
        {
            if (s == null) return "";
            var sb = new StringBuilder(Math.Min(s.Length, max));
            foreach (char c in s) { if (sb.Length >= max) break; if (!char.IsControl(c) && c != (char)0x2028 && c != (char)0x2029) sb.Append(c); }
            return sb.ToString().Trim();
        }

        /// <summary>The built-in copy (embedded resource "mod-compat.txt" of the assembly holding this type), or null.</summary>
        public static string BakedText()
        {
            try
            {
                using (var s = typeof(ModCompatData).Assembly.GetManifestResourceStream(CacheName))
                {
                    if (s == null) return null;
                    using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
                }
            }
            catch (Exception) { return null; }
        }

        public static long Now() => (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

        /// <summary>Start: the newest of the built-in copy and the cached one (cachePath may be null). Returns what was chosen.</summary>
        public static Data LoadLocal(string cachePath, Action<string> log = null)
        {
            string err;
            var baked = Parse(BakedText(), Now(), out err); if (baked != null) baked.Source = "built in";
            Data cached = null;
            try { if (cachePath != null && File.Exists(cachePath)) { cached = Parse(File.ReadAllText(cachePath, Encoding.UTF8), Now(), out err); if (cached != null) cached.Source = "cached"; else log?.Invoke("Mod compatibility cache ignored: " + err); } }
            catch (Exception e) { log?.Invoke("Mod compatibility cache unreadable: " + e.Message); }
            var best = Newest(baked, cached);
            if (best != null) Apply(best);
            return best;
        }

        /// <summary>A fetched copy: used and cached only if valid and newer than the one in use. Returns true when applied.</summary>
        public static bool Offer(string text, string cachePath, Action<string> log = null)
        {
            string err;
            var d = Parse(text, Now(), out err);
            if (d == null) { log?.Invoke("Mod compatibility update ignored: " + err); return false; }
            if (Current != null && d.Issued <= Current.Issued) return false;
            d.Source = "updated";
            Apply(d);
            try { if (cachePath != null) { Directory.CreateDirectory(Path.GetDirectoryName(cachePath)); File.WriteAllText(cachePath, text, Encoding.UTF8); } } catch (Exception) { }
            log?.Invoke("Mod compatibility data updated (issued " + d.Issued + ", " + d.Mods.Count + " mods)");
            return true;
        }

        /// <summary>Replaces ModCompat's lists with this data's.</summary>
        public static void Apply(Data d)
        {
            if (d == null) return;
            lock (ModCompat.Sync)
            {
                ModCompat.BlockList.Clear(); ModCompat.EveryPlayer.Clear(); ModCompat.VisualOnly.Clear(); ModCompat.TestedOn.Clear(); ModCompat.Quick.Clear(); ModCompat.PlayerChoice.Clear();
                foreach (var m in d.Mods)
                {
                    if (m.Kind == "blocked") ModCompat.BlockList.Add(new ModCompat.Blocked(m.Id, m.Why.Length > 0 ? m.Why : "not supported", m.Folders));
                    else if (m.Kind == "every") ModCompat.EveryPlayer[m.Id] = m.Why.Length > 0 ? m.Why : "changes how every ship near it behaves";
                    else if (m.Kind == "player") ModCompat.PlayerChoice[m.Id] = new[] { m.With, m.Why.Length > 0 ? m.Why : "changes parts" };
                    else ModCompat.VisualOnly.Add(m.Id);
                    if (m.Verified.Length > 0) ModCompat.Verified[m.Id] = m.Verified;
                    if (m.Tested == "client" && m.Verified.Length > 0) ModCompat.TestedOn[m.Id] = m.Verified;
                    if (m.Quick) ModCompat.Quick.Add(new ModCompat.Suggestion { Id = m.Id, Name = m.Name.Length > 0 ? m.Name : m.Id, Blurb = m.Blurb });
                }
                ModCompat.Defaults.Clear();
                foreach (var kv in d.Defaults) ModCompat.Defaults[kv.Key] = kv.Value;
                Current = d;
            }
        }

        /// <summary>The JSON line for the current code defaults (tools/compat writes the source file from this once).</summary>
        public static string DefaultsJson()
        {
            var mods = new List<object>();
            foreach (var b in ModCompat.BlockList)
                mods.Add(new Dictionary<string, object> { { "id", b.Id }, { "kind", "blocked" }, { "why", b.Why }, { "folders", b.Folders.Cast<object>().ToList() } });
            foreach (var kv in ModCompat.EveryPlayer)
            {
                var o = new Dictionary<string, object> { { "id", kv.Key }, { "kind", "every" }, { "why", kv.Value } };
                string v; if (ModCompat.Verified.TryGetValue(kv.Key, out v)) o["verified"] = v;
                mods.Add(o);
            }
            foreach (var kv in ModCompat.PlayerChoice)
            {
                var o = new Dictionary<string, object> { { "id", kv.Key }, { "kind", "player" }, { "with", kv.Value[0] }, { "why", kv.Value[1] } };
                string v; if (ModCompat.Verified.TryGetValue(kv.Key, out v)) o["verified"] = v;
                mods.Add(o);
            }
            foreach (var id in ModCompat.VisualOnly)
            {
                var o = new Dictionary<string, object> { { "id", id }, { "kind", "visual" } };
                var q = ModCompat.Quick.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (q != null) { o["quick"] = true; o["name"] = q.Name; o["blurb"] = q.Blurb; }
                string v; if (ModCompat.TestedOn.TryGetValue(id, out v)) { o["verified"] = v; o["tested"] = "client"; }
                mods.Add(o);
            }
            var defs = ModCompat.Defaults.ToDictionary(kv => kv.Key, kv => (object)kv.Value);
            return MiniJson.Write(new Dictionary<string, object> { { "mods", mods }, { "defaults", defs } });
        }
    }
}
