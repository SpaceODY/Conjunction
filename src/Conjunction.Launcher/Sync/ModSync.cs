using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Conjunction.Shared;

namespace Conjunction.Launcher.Sync
{
    /// <summary>
    /// What the launcher installed in this KSP folder: ConjunctionLauncher/installed.json. Only files listed here are ever
    /// replaced or deleted by the launcher; everything else in the folder is the player's.
    /// (InstalledMods.Scan in Shared reads the same file to know these mods' versions.)
    /// </summary>
    public sealed class Manifest
    {
        public sealed class Entry
        {
            public string Id = "", Version = "", Url = "", Sha256 = "";
            public bool Personal;                                          // the player's own mod: server sync never removes it
            public readonly List<string> Files = new List<string>(); // relative to the KSP folder, '/' separators
            /// <summary>SHA-256 of each text config file as installed; a file whose content differs was tweaked by the player and is kept.</summary>
            public readonly Dictionary<string, string> Hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            /// <summary>The player's own files (import:, or drop: from Personal GameData), not a CKAN mod.</summary>
            public bool Imported => Id.StartsWith(ImportPrefix, StringComparison.OrdinalIgnoreCase) || Dropped;
            public bool Dropped => Id.StartsWith(DropPrefix, StringComparison.OrdinalIgnoreCase);
            public string Folder => Id.Substring(Id.IndexOf(':') + 1);
        }
        public const string ImportPrefix = "import:";
        public const string DropPrefix = "drop:";

        public readonly Dictionary<string, Entry> Mods = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        public static string DataDir(string kspDir) { return Path.Combine(kspDir, "ConjunctionLauncher"); }
        public static string PathIn(string kspDir) { return Path.Combine(DataDir(kspDir), "installed.json"); }

        public static Manifest Load(string kspDir)
        {
            var man = new Manifest();
            string p = PathIn(kspDir);
            if (!File.Exists(p)) return man;
            var mods = MiniJson.Obj(MiniJson.Parse(File.ReadAllText(p)), "mods"); // a broken manifest throws: never guess ownership
            if (mods != null)
                foreach (var kv in mods)
                {
                    var e = new Entry { Id = kv.Key, Version = MiniJson.Str(kv.Value, "version") ?? "", Url = MiniJson.Str(kv.Value, "url") ?? "", Sha256 = MiniJson.Str(kv.Value, "sha256") ?? "" };
                    var files = MiniJson.Arr(kv.Value, "files");
                    if (files != null) foreach (var f in files) if (f is string s) e.Files.Add(s);
                    e.Personal = MiniJson.Str(kv.Value, "personal") == "true";
                    var hashes = MiniJson.Obj(kv.Value, "hashes");
                    if (hashes != null) foreach (var h in hashes) if (h.Value is string hv) e.Hashes[h.Key] = hv;
                    man.Mods[e.Id] = e;
                }
            return man;
        }

        public void Save(string kspDir)
        {
            var mods = new Dictionary<string, object>();
            foreach (var e in Mods.Values.OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase))
            {
                var o = new Dictionary<string, object>
                {
                    { "version", e.Version }, { "url", e.Url }, { "sha256", e.Sha256 }, { "files", e.Files.Cast<object>().ToList() },
                };
                if (e.Personal) o["personal"] = true;
                if (e.Hashes.Count > 0) o["hashes"] = e.Hashes.OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(h => h.Key, h => (object)h.Value);
                mods[e.Id] = o;
            }
            string p = PathIn(kspDir), tmp = p + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(tmp, MiniJson.Write(new Dictionary<string, object>
            {
                { "comment", "Mods installed by the Conjunction launcher. It only ever changes or removes the files listed here." },
                { "mods", mods },
            }));
            if (File.Exists(p)) File.Replace(tmp, p, null); else File.Move(tmp, p);
        }
    }

    /// <summary>The result of resolving a server's list against CKAN-meta and this install.</summary>
    public sealed class SyncPlan
    {
        public readonly List<CkanModule> Install = new List<CkanModule>();
        public readonly List<Manifest.Entry> Remove = new List<Manifest.Entry>(); // everything to take out: old versions + Unneeded
        public readonly List<Manifest.Entry> Unneeded = new List<Manifest.Entry>(); // launcher-installed mods this server does not use
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Notes = new List<string>();
        public readonly HashSet<string> Personal = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // mods the player chose for themselves
        public readonly HashSet<string> Kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);     // installed mods the set relies on (dependencies included)
        public bool Ok => Errors.Count == 0;
    }

    /// <summary>
    /// Works out which mod versions to install: the server's pins first, then each mod's "depends" (spec relationships:
    /// name with version / min_version / max_version, or any_of), with "provides" for virtual names and "conflicts" checked.
    /// Original code written from the public CKAN spec.
    /// </summary>
    public static class Resolver
    {
        public static SyncPlan Plan(ModPack pack, InstalledMods mine, Manifest man, CkanMeta meta)
        {
            var ids = pack.Depends.Select(d => d.Id).ToList();
            meta.Load(ids);
            SyncPlan plan = null;
            var asked = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            for (int pass = 0; pass < 8; pass++)
            {
                var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                plan = TryPlan(pack, mine, man, meta, missing);
                missing.ExceptWith(asked);
                if (missing.Count == 0) break;
                asked.UnionWith(missing);
                meta.Load(missing);
            }
            return plan;
        }

        private sealed class Want { public string Id, Pin, Min, Max, From; }

        private static SyncPlan TryPlan(ModPack pack, InstalledMods mine, Manifest man, CkanMeta meta, HashSet<string> missing)
        {
            var plan = new SyncPlan();
            var chosen = new Dictionary<string, CkanModule>(StringComparer.OrdinalIgnoreCase);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // installed mods this server's set relies on
            Action<string> keep = null;
            var queue = new Queue<Want>();
            string ksp = mine.KspVersion;

            // a mod already in the folder satisfies a relationship unless the launcher is about to replace it
            Func<string, InstalledMods.Mod> have = id => chosen.ContainsKey(id) ? null : mine.Find(id);
            Func<string, bool> providedByChosen = id => chosen.Values.Any(c => c.Provides.Contains(id, StringComparer.OrdinalIgnoreCase));
            Func<Want, string, bool> fits = (w, v) =>
                string.IsNullOrEmpty(v) ||
                ((w.Pin == null || CkanVersion.Matches(w.Pin, v)) && (w.Min == null || CkanVersion.Compare(v, w.Min) >= 0 || CkanVersion.Matches(w.Min, v))
                 && (w.Max == null || CkanVersion.Compare(v, w.Max) <= 0 || CkanVersion.Matches(w.Max, v)));

            // a launcher-installed mod that stays: its own dependencies stay too (looked up in CKAN-meta by its version)
            keep = id =>
            {
                if (!used.Add(id) || !man.Mods.TryGetValue(id, out var e)) return;
                if (!meta.Known(id)) { missing.Add(id); return; }
                var mod = meta.Mods[id].FirstOrDefault(x => x.Version == e.Version);
                if (mod?.Depends == null) return;
                foreach (var rel in mod.Depends)
                {
                    var anyOf = MiniJson.Arr(rel, "any_of");
                    var names = anyOf != null ? anyOf.Select(o => MiniJson.Str(o, "name")).Where(n => n != null).ToList() : new List<string> { MiniJson.Str(rel, "name") };
                    bool met = false;
                    foreach (var n in names) if (n != null) { if (mine.Find(n) != null) { keep(n); met = true; } else if (meta.Providers.TryGetValue(n, out var ps)) foreach (var pv in ps) if (mine.Find(pv) != null) { keep(pv); met = true; } }
                    // adding own mods repairs them: a dependency that has gone missing is installed again (#10). A server sync leaves it.
                    if (!met && pack.Name == "personal" && names.Count > 0 && names[0] != null) queue.Enqueue(ToWant(anyOf != null ? anyOf[0] : rel, mod));
                }
            };

            // the player's own mods stay whatever the server uses, and so does what they depend on
            foreach (var e in man.Mods.Values) if (e.Personal) { if (e.Imported) used.Add(e.Id); else keep(e.Id); }

            foreach (var d in pack.Depends)
            {
                if (string.Equals(d.Id, "Conjunction", StringComparison.OrdinalIgnoreCase)) continue; // ships with the launcher
                if (ModCompat.FindBlocked(d.Id) != null) continue;                                 // Verify reports it
                if (ModCompat.IsDlc(d.Id)) continue;                                               // paid expansion: Verify reports it, never downloaded
                queue.Enqueue(new Want { Id = d.Id, Pin = d.Version, From = pack.Name == "personal" ? "your list" : "the server" });
            }

            while (queue.Count > 0)
            {
                var w = queue.Dequeue();
                if (ModCompat.IsDlc(w.Id))
                {   // a mod that needs an expansion: the player imports it from their own KSP; it is never downloaded
                    if (mine.Find(w.Id) == null) plan.Errors.Add(w.From + " needs the " + ModCompat.FindDlc(w.Id).Name + " expansion. Import it from your own copy of KSP with Import DLC.");
                    continue;
                }
                if (chosen.TryGetValue(w.Id, out var already))
                {
                    if (!fits(w, already.Version)) plan.Errors.Add(w.From + " needs " + Describe(w) + ", but " + already + " is being installed.");
                    continue;
                }
                // a dependency (not something the server lists itself) that the player's Personal GameData supplies, e.g. the paid
                // build of EVE: counts as met, so a config pack never pulls the public build over it
                if (w.From != "the server")
                {
                    var drop = man.Mods.Values.FirstOrDefault(e => e.Dropped && ModInstaller.Supplies(e.Folder).Contains(w.Id, StringComparer.OrdinalIgnoreCase));
                    if (drop != null) { plan.Notes.Add(w.Id + " comes from your Personal GameData (" + drop.Folder + ")."); continue; }
                }
                var inst = mine.Find(w.Id);
                if (inst != null && inst.Version.Length > 0 && fits(w, inst.Version)) { keep(w.Id); continue; }  // already right
                if (inst != null && inst.Version.Length == 0 && w.Pin == null && w.Min == null && w.Max == null) { keep(w.Id); continue; }
                if (inst != null && !man.Mods.ContainsKey(w.Id))
                {
                    plan.Errors.Add(w.Id + " " + (inst.Version.Length > 0 ? inst.Version : "(unknown version)") + " is installed, but " + w.From + " needs " + Describe(w) +
                        ". The launcher did not install it, so it will not change it: delete " + Where(inst) + ", then press Install again.");
                    continue;
                }
                if (providedByChosen(w.Id)) continue;

                if (!meta.Known(w.Id))
                {
                    // Not read from the index yet (it is read lazily): ask for it first, so a real mod of that name wins over
                    // mods that only "provide" it (ParallaxContinued-Planet-Textures, seen 2026-12-06).
                    if (!meta.Tried(w.Id)) { missing.Add(w.Id); continue; }
                    if (meta.Providers.TryGetValue(w.Id, out var provs) && provs.Count > 0)
                    {
                        var have1 = provs.FirstOrDefault(p => chosen.ContainsKey(p) || mine.Find(p) != null);
                        if (have1 != null) { if (!chosen.ContainsKey(have1)) keep(have1); continue; }
                        if (provs.Count == 1) { queue.Enqueue(new Want { Id = provs.First(), From = w.From }); continue; }
                        // a config any of several packs provide, one of them the mod's own default (DistantObject-default): take that
                        var def = provs.Where(x => x.EndsWith("-default", StringComparison.OrdinalIgnoreCase)).ToList();
                        if (def.Count == 1) { plan.Notes.Add(w.Id + ": using " + def[0] + "."); queue.Enqueue(new Want { Id = def[0], From = w.From }); continue; }
                        plan.Errors.Add(w.Id + " can come from several mods (" + string.Join(", ", provs.OrderBy(x => x)) + "). Pick one: the server's mod list names it, or add it yourself in Personal mods.");
                        continue;
                    }
                    missing.Add(w.Id);
                    plan.Errors.Add(w.Id + " is not in CKAN's mod list, so the launcher cannot install it. Install it by hand, or ask the server host.");
                    continue;
                }

                var m = meta.Pick(w.Id, w.Pin, ksp);
                if (m != null && !fits(w, m.Version)) m = meta.Mods[w.Id].Where(x => fits(w, x.Version) && x.CompatibleWith(ksp)).OrderByDescending(x => x.Version, Comparer<string>.Create(CkanVersion.Compare)).FirstOrDefault();
                if (m == null) { plan.Errors.Add("CKAN has no " + Describe(w) + " for KSP " + ksp + "."); continue; }
                if (!m.CompatibleWith(ksp)) plan.Notes.Add(m + " is not marked for KSP " + ksp + "; installing it because the server asks for this version.");
                if (m.Kind == "dlc") { plan.Notes.Add(m.Id + " is a Squad expansion: it cannot be downloaded."); continue; }
                chosen[m.Id] = m;

                if (m.Depends == null) continue;
                foreach (var rel in m.Depends)
                {
                    var anyOf = MiniJson.Arr(rel, "any_of");
                    if (anyOf != null)
                    {
                        var names = anyOf.Select(o => MiniJson.Str(o, "name")).Where(n => n != null).ToList();
                        var hit = names.FirstOrDefault(n => chosen.ContainsKey(n) || have(n) != null || providedByChosen(n));
                        if (hit != null) { if (have(hit) != null) keep(hit); continue; }
                        if (names.Count > 0) queue.Enqueue(ToWant(anyOf[0], m));
                        continue;
                    }
                    if (MiniJson.Str(rel, "name") == null) continue;
                    queue.Enqueue(ToWant(rel, m));
                }
            }

            // conflicts, both ways, against what is chosen and what stays installed
            foreach (var m in chosen.Values)
                if (m.Conflicts != null)
                    foreach (var c in m.Conflicts)
                    {
                        string n = MiniJson.Str(c, "name"); if (n == null) continue;
                        foreach (var o in chosen.Values)
                            if (o != m && (o.Id.Equals(n, StringComparison.OrdinalIgnoreCase) || o.Provides.Contains(n, StringComparer.OrdinalIgnoreCase)))
                                plan.Errors.Add(m + " conflicts with " + o + ".");
                        var i = have(n);
                        if (i != null && !chosen.ContainsKey(n)) plan.Errors.Add(m + " conflicts with " + n + ", which is installed (" + Where(i) + ").");
                    }

            foreach (var m in chosen.Values.Where(x => x.IsPackage).OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase))
            {
                plan.Install.Add(m);
                if (man.Mods.TryGetValue(m.Id, out var old)) plan.Remove.Add(old);
            }
            plan.Kept.UnionWith(used);
            // switching servers: mods the launcher installed for another server, and nothing here needs, come out
            foreach (var e in man.Mods.Values.OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase))
                if (!used.Contains(e.Id) && !chosen.ContainsKey(e.Id) && !chosen.Values.Any(c => c.Provides.Contains(e.Id, StringComparer.OrdinalIgnoreCase)))
                { plan.Unneeded.Add(e); plan.Remove.Add(e); }
            return plan;
        }

        private static Want ToWant(object rel, CkanModule from)
        {
            return new Want
            {
                Id = MiniJson.Str(rel, "name"), Pin = MiniJson.Str(rel, "version"),
                Min = MiniJson.Str(rel, "min_version"), Max = MiniJson.Str(rel, "max_version"), From = from.ToString(),
            };
        }
        private static string Describe(Want w)
        {
            if (w.Pin != null) return w.Id + " " + w.Pin;
            if (w.Min != null && w.Max != null) return w.Id + " " + w.Min + " to " + w.Max;
            if (w.Min != null) return w.Id + " " + w.Min + " or newer";
            if (w.Max != null) return w.Id + " " + w.Max + " or older";
            return w.Id;
        }
        private static string Where(InstalledMods.Mod m) { return m.Folder.Length > 0 ? "GameData/" + m.Folder : "its folder in GameData"; }
    }

    /// <summary>
    /// Installs a plan: downloads each mod from the URL in its .ckan file (the author's own host; nothing is re-hosted),
    /// checks size and the published SHA-256 (or SHA-1), maps the zip through the .ckan "install" directives, refuses to
    /// overwrite any file it did not install, then writes everything or nothing (removed files are kept aside until the
    /// install has succeeded) and records what it wrote in the manifest.
    /// </summary>
    public sealed partial class ModInstaller
    {
        private readonly string _ksp, _kspFull;
        private readonly HttpClient _http;
        private readonly Action<string> _log;
        public readonly LocalCache Cache;

        public ModInstaller(string kspDir, HttpClient http, Action<string> log, LocalCache cache = null)
        {
            _ksp = kspDir; _kspFull = Path.GetFullPath(kspDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar; _http = http; _log = log;
            Cache = cache ?? new LocalCache();
        }

        public static HttpClient NewHttp(string version)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var h = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("ConjunctionLauncher/" + version);
            return h;
        }

        /// <summary>Everything from the server's list to an installed folder. Returns null on success, else why not.</summary>
        public async Task<string> Sync(ModPack pack, InstalledMods mine)
        {
            Manifest man;
            try { man = Manifest.Load(_ksp); }
            catch (Exception e) { return "The launcher's install record (" + Manifest.PathIn(_ksp) + ") is unreadable: " + e.Message; }

            string archive = Path.Combine(Manifest.DataDir(_ksp), "ckan-meta.tar.gz");
            string err = await CkanMeta.Refresh(_http, archive, _log).ConfigureAwait(false);
            if (err != null) return err;
            var meta = new CkanMeta(archive);
            _log("Reading CKAN's mod list …");
            SyncPlan plan;
            try { plan = await Task.Run(() => Resolver.Plan(pack, mine, man, meta)).ConfigureAwait(false); }
            catch (Exception e) { return "Could not read CKAN's mod list: " + e.Message; }
            foreach (var n in plan.Notes) _log(n);
            if (!plan.Ok) return string.Join("\n", plan.Errors);
            if (plan.Install.Count > MaxMods) return "The server's list needs " + plan.Install.Count + " mods; the launcher installs at most " + MaxMods + ".";
            if (plan.Install.Count == 0 && plan.Unneeded.Count == 0) { _log("Nothing to install."); return null; }
            if (plan.Install.Count > 0) _log("To install: " + string.Join(", ", plan.Install.Select(m => m.ToString())));
            if (plan.Unneeded.Count > 0) _log("To remove (not used by this server): " + string.Join(", ", plan.Unneeded.Select(e => e.Id + " " + e.Version)));
            if (Confirm != null && !await Confirm(plan).ConfigureAwait(false)) return "Cancelled. Nothing was installed.";
            return await Apply(plan, man).ConfigureAwait(false);
        }

        /// <summary>Asked with the full plan (every mod, version and host) before anything is downloaded; false cancels.</summary>
        public Func<SyncPlan, Task<bool>> Confirm;

        public async Task<string> Apply(SyncPlan plan, Manifest man)
        {
            var files = new List<KeyValuePair<CkanModule, string>>();
            foreach (var m in plan.Install)
            {
                string zip, err;
                (zip, err) = await Download(m).ConfigureAwait(false);
                if (err != null) return err;
                files.Add(new KeyValuePair<CkanModule, string>(m, zip));
            }
            return await Task.Run(() => Write(files, plan.Remove, man, plan.Personal)).ConfigureAwait(false);
        }

        // ---- download + verify ----

        public async Task<(string, string)> Download(CkanModule m)
        {
            if (m.Urls.Count == 0) return (null, m + " has no download link in CKAN's list.");
            if (m.Size > MaxDownload) return (null, m + " is larger than " + Mb(MaxDownload) + "; install it by hand.");
            if (string.IsNullOrEmpty(m.Sha256) && string.IsNullOrEmpty(m.Sha1)) return (null, m + " has no published checksum, so the launcher will not install it.");
            string path;
            try { path = Cache.DownloadPath(m); } catch (InvalidDataException e) { return (null, e.Message); }
            if (File.Exists(path) && Verify(m, path) == null) { LocalCache.Touch(path); _log(m + ": already downloaded."); return (path, null); }

            string last = null;
            foreach (var url in m.Urls)
            {
                Uri u;
                if (!Uri.TryCreate(url, UriKind.Absolute, out u) || (u.Scheme != "https" && u.Scheme != "http")) { last = "bad link " + url; continue; }
                string part = path + ".part";
                try
                {
                    _log("Downloading " + m + " from " + u.Host + (m.Size > 0 ? " (" + Mb(m.Size) + ")" : "") + " …");
                    using (var resp = await _http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        long cap = m.Size > 0 ? Math.Min(m.Size, MaxDownload) : MaxDownload;
                        using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var dst = File.Create(part))
                            await CkanMeta.Copy(src, dst, cap).ConfigureAwait(false);
                    }
                    string bad = Verify(m, part);
                    if (bad != null) { File.Delete(part); last = bad; _log(bad); continue; }
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(part, path);
                    Cache.Trim();
                    return (path, null);
                }
                catch (Exception e)
                {
                    try { File.Delete(part); } catch (Exception) { }
                    last = e.Message;
                }
            }
            return (null, "Could not download " + m + ": " + last);
        }

        /// <summary>Null if the file matches the .ckan's size and hash, else what is wrong.</summary>
        public static string Verify(CkanModule m, string path)
        {
            long len = new FileInfo(path).Length;
            if (m.Size > 0 && len != m.Size) return m + ": the download is " + len + " bytes, CKAN's list says " + m.Size + ".";
            string want = !string.IsNullOrEmpty(m.Sha256) ? m.Sha256 : m.Sha1;
            string got;
            using (var fs = File.OpenRead(path))
            using (HashAlgorithm h = !string.IsNullOrEmpty(m.Sha256) ? (HashAlgorithm)SHA256.Create() : SHA1.Create())
                got = BitConverter.ToString(h.ComputeHash(fs)).Replace("-", "");
            return string.Equals(got, want, StringComparison.OrdinalIgnoreCase) ? null
                : m + ": the download does not match CKAN's published checksum (" + (string.IsNullOrEmpty(m.Sha256) ? "SHA-1" : "SHA-256") + "). Not installed.";
        }

        private static string Mb(long b) { return (b / 1048576.0).ToString(b < 1048576 ? "0.00" : "0.0") + " MB"; }

        // ---- install directives (Spec.md "install") ----

        // Safety (server lists are untrusted): the launcher only ever writes inside GameData. Mods whose .ckan installs
        // elsewhere (GameRoot, Ships, Missions, …) are refused; the player can install those by hand.
        public const long MaxDownload = 2L << 30, MaxModBytes = 4L << 30, MaxMods = 200; // texture packs (Parallax scatters) pass 512 MB; size is shown and the hash checked

        /// <summary>Zip entry name to target path (relative to the KSP folder) for every file the module installs.</summary>
        public static List<KeyValuePair<string, string>> Map(CkanModule m, IEnumerable<string> zipEntries)
        {
            var files = new List<string>(); var dirs = new HashSet<string>(StringComparer.Ordinal);
            var original = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var raw in zipEntries)
            {
                string p = raw.Replace('\\', '/').TrimStart('/');
                bool isDir = p.EndsWith("/", StringComparison.Ordinal);
                p = p.TrimEnd('/');
                if (p.Length == 0) continue;
                if (isDir) dirs.Add(p); else { files.Add(p); original[p] = raw; }
                for (int k = p.LastIndexOf('/'); k > 0; k = p.LastIndexOf('/', k - 1)) dirs.Add(p.Substring(0, k));
            }

            var stanzas = m.Install != null && m.Install.Count > 0 ? m.Install
                : new List<object> { new Dictionary<string, object> { { "find", m.Id }, { "install_to", "GameData" } } };
            var result = new List<KeyValuePair<string, string>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var st in stanzas)
            {
                string file = MiniJson.Str(st, "file"), find = MiniJson.Str(st, "find"), findRe = MiniJson.Str(st, "find_regexp");
                if ((file != null ? 1 : 0) + (find != null ? 1 : 0) + (findRe != null ? 1 : 0) != 1)
                    throw new InvalidDataException(m + ": an install directive needs exactly one of file, find, find_regexp.");
                string dest = Dest(MiniJson.Str(st, "install_to"), m);
                bool matchFiles = MiniJson.Str(st, "find_matches_files") == "true";

                string root;
                if (file != null)
                {
                    root = file.Replace('\\', '/').Trim('/');
                    if (!dirs.Contains(root) && !files.Contains(root)) throw new InvalidDataException(m + ": the download has no " + file + ".");
                }
                else
                {
                    Regex re = findRe != null ? SafeRegex(findRe) : null;
                    // CKAN: "find" names the path's last segments, so "Scatterer/config" matches .../Scatterer/config (Scatterer-config)
                    string fn = find?.Replace('\\', '/').Trim('/');
                    Func<string, bool> hit = p => re != null ? re.IsMatch(p) : p == fn || p.EndsWith("/" + fn, StringComparison.Ordinal);
                    root = dirs.Where(hit).Concat(matchFiles ? files.Where(hit) : Enumerable.Empty<string>())
                        .OrderBy(p => p.Count(c => c == '/')).ThenBy(p => p, StringComparer.Ordinal).FirstOrDefault();
                    if (root == null) throw new InvalidDataException(m + ": the download has no " + (find ?? findRe) + ".");
                }

                string asName = MiniJson.Str(st, "as");
                if (asName != null && (asName.Contains("/") || asName.Contains("\\") || asName == ".." || asName == "." || asName.Length == 0))
                    throw new InvalidDataException(m + ": bad \"as\" name.");
                var filter = List(st, "filter"); var filterRe = List(st, "filter_regexp").Select(SafeRegex).ToList();
                var only = List(st, "include_only"); var onlyRe = List(st, "include_only_regexp").Select(SafeRegex).ToList();

                string name = asName ?? Last(root);
                foreach (var f in files)
                {
                    string rel;
                    if (f == root) rel = "";
                    else if (f.StartsWith(root + "/", StringComparison.Ordinal)) rel = f.Substring(root.Length + 1);
                    else continue;
                    string outRel = rel.Length == 0 ? name : name + "/" + rel;
                    var parts = outRel.Split('/');
                    if (filter.Count > 0 && parts.Any(s => filter.Contains(s, StringComparer.OrdinalIgnoreCase))) continue;
                    if (filterRe.Any(r => r.IsMatch(f))) continue;
                    if ((only.Count > 0 || onlyRe.Count > 0) &&
                        !(parts.Any(s => only.Contains(s, StringComparer.OrdinalIgnoreCase)) || onlyRe.Any(r => r.IsMatch(f)))) continue;
                    string target = dest.Length == 0 ? outRel : dest + "/" + outRel;
                    CheckTarget(target, m);
                    if (seen.Add(target)) result.Add(new KeyValuePair<string, string>(original[f], target));
                }
            }
            if (result.Count == 0) throw new InvalidDataException(m + ": its install directives match no files.");
            return result;
        }

        private static List<string> List(object st, string key)
        {
            var d = st as Dictionary<string, object>;
            if (d == null || !d.TryGetValue(key, out var v) || v == null) return new List<string>();
            if (v is string s) return new List<string> { s };
            return (v as List<object> ?? new List<object>()).OfType<string>().ToList();
        }
        private static string Last(string p) { int k = p.LastIndexOf('/'); return k < 0 ? p : p.Substring(k + 1); }

        private static string Dest(string installTo, CkanModule m)
        {
            string t = (installTo ?? "").Replace('\\', '/').Trim('/');
            if (t == "GameData") return t;
            if (t.StartsWith("GameData/", StringComparison.Ordinal) && t.Split('/').All(s => s.Length > 0 && s != "." && s != "..")) return t;
            throw new InvalidDataException(m + " installs to \"" + installTo + "\", outside GameData. The launcher only installs into GameData; install this one by hand.");
        }

        // security: install directives come from the CKAN index; a pattern that backtracks without end must not hang the launcher.
        private static Regex SafeRegex(string pattern) => new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(2));

        private static void CheckTarget(string target, CkanModule m)
        {
            var parts = target.Split('/');
            if (parts.Length < 2 || !parts[0].Equals("GameData", StringComparison.Ordinal)) throw new InvalidDataException(m + ": would write outside GameData (" + target + ").");
            // security: Windows drops trailing dots and spaces from a name, so "Squad." or "Conjunction " would land in the real folder.
            if (parts.Any(s => s.Length == 0 || s == "." || s == ".." || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || s.EndsWith(".") || s.EndsWith(" ")))
                throw new InvalidDataException(m + ": unsafe path " + target + ".");
            if (parts.Length >= 2 && parts[0].Equals("GameData", StringComparison.OrdinalIgnoreCase)
                && (parts[1].Equals("Squad", StringComparison.OrdinalIgnoreCase) || parts[1].Equals("SquadExpansion", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(m + " would write into KSP's own files (" + target + "). Not installed.");
            if (parts[1].Equals("Conjunction", StringComparison.OrdinalIgnoreCase))   // Conjunction's own folder (plugin, its PluginData): never touched by a sync
                throw new InvalidDataException(m + " would write into Conjunction's own folder (" + target + "). Not installed.");
            if (parts[0].Equals("ConjunctionLauncher", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(m + ": unsafe path " + target + ".");
        }

        private string Full(string rel)
        {
            string full = Path.GetFullPath(Path.Combine(_ksp, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(_kspFull, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("unsafe path " + rel);
            return full;
        }

        // ---- write ----

        private string Write(List<KeyValuePair<CkanModule, string>> installs, List<Manifest.Entry> removes, Manifest man, ICollection<string> personal = null)
        {
            // 1. plan every file before touching anything
            var plans = new List<(CkanModule mod, string zip, List<KeyValuePair<string, string>> map)>();
            var removing = new HashSet<string>(removes.SelectMany(r => r.Files), StringComparer.OrdinalIgnoreCase);
            // files the player tweaked: left in place when the mod is replaced, kept under ConjunctionLauncher/tweaks when it goes
            var replacing = new HashSet<string>(installs.Select(kv => kv.Key.Id), StringComparer.OrdinalIgnoreCase);
            var keepInPlace = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tweakAside = new List<KeyValuePair<string, string>>(); // file -> tweaks copy
            foreach (var r in removes)
                foreach (var rel in r.Files)
                    if (Tweaked(r, rel))
                    {
                        if (replacing.Contains(r.Id)) keepInPlace.Add(rel);
                        else tweakAside.Add(new KeyValuePair<string, string>(rel, TweakPath(r.Id, rel)));
                    }
            removing.ExceptWith(keepInPlace);
            removing.ExceptWith(tweakAside.Select(kv => kv.Key));
            var targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var kv in installs)
                {
                    List<KeyValuePair<string, string>> map;
                    using (var z = ZipFile.OpenRead(kv.Value))
                    {
                        map = Map(kv.Key, z.Entries.Select(e => e.FullName));
                        long bytes = map.Sum(t => z.GetEntry(t.Key).Length); // zip bomb guard: declared sizes, and the copy below is capped too
                        if (bytes > MaxModBytes) return kv.Key + " would unpack to " + Mb(bytes) + "; refused.";
                    }
                    foreach (var t in map)
                    {
                        if (targets.TryGetValue(t.Value, out var other)) return kv.Key.Id + " and " + other + " both install " + t.Value + ".";
                        targets[t.Value] = kv.Key.Id;
                        if (!removing.Contains(t.Value) && !keepInPlace.Contains(t.Value) && (File.Exists(Full(t.Value)) || Directory.Exists(Full(t.Value))))
                            return kv.Key + " would overwrite " + t.Value + ", which the launcher did not install. Delete it (or the mod it belongs to), then press Install again.";
                    }
                    plans.Add((kv.Key, kv.Value, map));
                }
            }
            catch (InvalidDataException e) { return e.Message; }
            catch (Exception e) { return "Could not read a download: " + e.Message; }

            // ModuleManager's cache belongs to the mod set it was built for: keep it before the set changes
            if (Cache.SaveMm(_ksp)) _log("Kept ModuleManager's cache for the previous mod set.");

            // 2. old versions aside, new files in; any failure puts everything back
            string aside = Path.Combine(Manifest.DataDir(_ksp), "rollback", DateTime.UtcNow.Ticks.ToString());
            var moved = new List<KeyValuePair<string, string>>(); var written = new List<string>();
            var restored = new List<string>(); // saved tweaks put back into a reinstalled mod
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var kv in tweakAside)
                {
                    string full = Full(kv.Key);
                    if (!File.Exists(full)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(kv.Value));
                    if (File.Exists(kv.Value)) File.Delete(kv.Value);
                    File.Move(full, kv.Value);
                    moved.Add(new KeyValuePair<string, string>(full, kv.Value));
                    _log("Kept your changes to " + kv.Key + " (in " + Path.Combine(Manifest.DataDir(_ksp), "tweaks") + ").");
                }
                foreach (var rel in removing)
                {
                    string full = Full(rel);
                    if (!File.Exists(full)) continue;
                    string to = Path.Combine(aside, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    File.Move(full, to);
                    moved.Add(new KeyValuePair<string, string>(full, to));
                }
                foreach (var p in plans)
                {
                    _log("Installing " + p.mod + " (" + p.map.Count + " files) …");
                    using (var z = ZipFile.OpenRead(p.zip))
                        foreach (var t in p.map)
                        {
                            if (keepInPlace.Contains(t.Value)) { hashes[t.Value] = ""; _log("Kept your changes to " + t.Value + "."); continue; }
                            string full = Full(t.Value);
                            Directory.CreateDirectory(Path.GetDirectoryName(full));
                            string saved = TweakPath(p.mod.Id, t.Value);
                            if (File.Exists(saved))
                            {   // the player's tweaked copy from an earlier install of this mod
                                File.Copy(saved, full, false); written.Add(full); restored.Add(saved); hashes[t.Value] = "";
                                _log("Put back your changes to " + t.Value + ".");
                                continue;
                            }
                            var entry = z.GetEntry(t.Key);
                            using (var src = entry.Open())
                            using (var dst = new FileStream(full, FileMode.CreateNew))
                            {
                                written.Add(full);
                                CkanMeta.Copy(src, dst, entry.Length).Wait(); // never more than the zip declared
                            }
                            if (IsConfig(t.Value, entry.Length)) hashes[t.Value] = Sha256(full);
                        }
                    // what the mod wrote while KSP ran (settings, caches), kept when it was removed: back in place (#10)
                    var mapped = new HashSet<string>(p.map.Select(t => t.Value), StringComparer.OrdinalIgnoreCase);
                    string kept = TweakPath(p.mod.Id, "GameData");
                    if (Directory.Exists(kept))
                        foreach (var saved in Directory.GetFiles(kept, "*", SearchOption.AllDirectories))
                        {
                            string rel = "GameData/" + saved.Substring(kept.Length).TrimStart(Path.DirectorySeparatorChar).Replace(Path.DirectorySeparatorChar, '/');
                            if (mapped.Contains(rel) || !Leftover(rel)) continue;
                            string full = Full(rel);
                            if (File.Exists(full) || Directory.Exists(full)) continue;
                            Directory.CreateDirectory(Path.GetDirectoryName(full));
                            File.Copy(saved, full, false); written.Add(full); restored.Add(saved);
                        }
                }
            }
            catch (Exception e)
            {
                foreach (var f in written) try { File.Delete(f); } catch (Exception) { }
                PruneDirs(written);
                foreach (var kv in moved) try { if (File.Exists(kv.Key)) continue; Directory.CreateDirectory(Path.GetDirectoryName(kv.Key)); File.Move(kv.Value, kv.Key); } catch (Exception) { }
                return "Install failed, nothing was changed: " + e.Message;
            }

            // 3. record, then tidy up
            var wasPersonal = new HashSet<string>(removes.Where(r => r.Personal).Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var r in removes) man.Mods.Remove(r.Id);
            foreach (var p in plans)
            {
                var e = new Manifest.Entry { Id = p.mod.Id, Version = p.mod.Version, Url = p.mod.Urls.FirstOrDefault() ?? "", Sha256 = p.mod.Sha256 ?? "" };
                e.Personal = (personal != null && personal.Contains(e.Id)) || wasPersonal.Contains(e.Id);
                e.Files.AddRange(p.map.Select(t => t.Value));
                foreach (var t in p.map) if (hashes.TryGetValue(t.Value, out var h)) e.Hashes[t.Value] = h;
                man.Mods[e.Id] = e;
            }
            man.Save(_ksp);
            PruneDirs(moved.Select(kv => kv.Key));
            KeepLeftovers(man, removes.Where(r => !plans.Any(p => p.mod.Id.Equals(r.Id, StringComparison.OrdinalIgnoreCase))));
            try { Directory.Delete(aside, true); } catch (Exception) { }
            foreach (var f in restored) try { File.Delete(f); } catch (Exception) { }
            foreach (var r in removes.Where(r => !plans.Any(p => p.mod.Id.Equals(r.Id, StringComparison.OrdinalIgnoreCase)))) _log("Removed " + r.Id + " " + r.Version + ".");
            foreach (var p in plans) _log("Installed " + p.mod + ".");
            if (Cache.RestoreMm(_ksp)) _log("Restored ModuleManager's cache for this mod set: KSP will start faster.");
            return null;
        }

        /// <summary>Removes mods the launcher installed (only their recorded files). Null on success.</summary>
        public string Uninstall(IEnumerable<string> ids)
        {
            var man = Manifest.Load(_ksp);
            var gone = new List<string>();
            var removedEntries = new List<Manifest.Entry>();
            foreach (var id in ids.ToList())
            {
                if (!man.Mods.TryGetValue(id, out var e)) continue;
                removedEntries.Add(e);
                foreach (var rel in e.Files)
                {
                    string f = Full(rel);
                    if (!File.Exists(f)) continue;
                    if (Tweaked(e, rel))
                    {
                        string to = TweakPath(id, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(to));
                        if (File.Exists(to)) File.Delete(to);
                        File.Move(f, to);
                        _log("Kept your changes to " + rel + " (in " + Path.Combine(Manifest.DataDir(_ksp), "tweaks") + ").");
                    }
                    else File.Delete(f);
                    gone.Add(f);
                }
                man.Mods.Remove(id);
                _log("Removed " + id + " " + e.Version + ".");
            }
            man.Save(_ksp);
            PruneDirs(gone);
            KeepLeftovers(man, removedEntries);
            return null;
        }

        /// <summary>A path a kept leftover may be put back to: inside a mod's own GameData folder, never KSP's or Conjunction's.</summary>
        private static bool Leftover(string rel)
        {
            var parts = rel.Split('/');
            return parts.Length >= 3 && parts[0] == "GameData" && !parts.Any(x => x == ".." || x.Length == 0)
                   && !parts[1].Equals("Squad", StringComparison.OrdinalIgnoreCase) && !parts[1].Equals("SquadExpansion", StringComparison.OrdinalIgnoreCase)
                   && !parts[1].Equals("Conjunction", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// A removed mod's own GameData folder can still hold files the mod wrote while KSP ran (Kopernicus: Cache/*.bin,
        /// Config/Kopernicus_Config.cfg). Left there, the folder looks like the mod itself, so it would never be installed again
        /// (#10). They are kept under ConjunctionLauncher/tweaks/&lt;mod&gt; and put back if the mod is installed again. A folder
        /// another mod still uses, or one with code in it the player put there, is left alone.
        /// </summary>
        private void KeepLeftovers(Manifest man, IEnumerable<Manifest.Entry> removed)
        {
            foreach (var r in removed)
                foreach (var top in r.Files.Where(Leftover).Select(f => "GameData/" + f.Split('/')[1]).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
                {
                    try
                    {
                        string dir = Full(top), prefix = top + "/";
                        if (!Directory.Exists(dir) || man.Mods.Values.Any(e => e.Files.Any(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))) continue;
                        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
                        if (files.Any(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) continue;
                        foreach (var f in files)
                        {
                            string to = TweakPath(r.Id, prefix + f.Substring(dir.Length + 1).Replace(Path.DirectorySeparatorChar, '/'));
                            Directory.CreateDirectory(Path.GetDirectoryName(to));
                            if (File.Exists(to)) File.Delete(to);
                            File.Move(f, to);
                        }
                        if (!Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any()) Directory.Delete(dir, true);
                        if (files.Length > 0) _log("Kept the files " + r.Id + " made in " + top + " (in " + Path.Combine(Manifest.DataDir(_ksp), "tweaks") + ").");
                    }
                    catch (Exception e) { _log("Could not tidy " + top + ": " + e.Message); }
                }
        }

        // ---- the player's tweaks ----

        private static readonly string[] ConfigExt = { ".cfg", ".json", ".xml", ".ini", ".txt", ".settings" };
        public const long MaxConfigBytes = 4L << 20;
        /// <summary>A text config file a player might edit (quality settings, profiles): its hash is recorded at install.</summary>
        public static bool IsConfig(string rel, long size)
        {
            return size <= MaxConfigBytes && ConfigExt.Any(x => rel.EndsWith(x, StringComparison.OrdinalIgnoreCase));
        }
        public static string Sha256(string path)
        {
            using (var fs = File.OpenRead(path)) using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(fs)).Replace("-", "");
        }
        /// <summary>True when the player changed this file since the launcher installed it (or it was already theirs).</summary>
        public bool Tweaked(Manifest.Entry e, string rel)
        {
            if (!e.Hashes.TryGetValue(rel, out var h)) return false;   // not a config, or recorded before hashes existed
            string full = Full(rel);
            if (!File.Exists(full)) return false;
            try { return h.Length == 0 || !string.Equals(Sha256(full), h, StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return true; }
        }
        /// <summary>Where a tweaked file of a removed mod is kept: ConjunctionLauncher/tweaks/&lt;mod&gt;/&lt;path&gt;.</summary>
        public string TweakPath(string id, string rel)
        {
            string safe = new string(id.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_').ToArray());
            return Path.Combine(Manifest.DataDir(_ksp), "tweaks", safe, rel.Replace('/', Path.DirectorySeparatorChar));
        }

        /// <summary>Deletes folders left empty, walking up from each file but never above the KSP folder or its top folders.</summary>
        private void PruneDirs(IEnumerable<string> files)
        {
            var dirs = new HashSet<string>(files.Select(Path.GetDirectoryName), StringComparer.OrdinalIgnoreCase);
            foreach (var start in dirs.OrderByDescending(d => d.Length))
                for (var d = start; d != null; d = Path.GetDirectoryName(d))
                {
                    string rel = d.Length > _kspFull.Length ? d.Substring(_kspFull.Length) : "";
                    if (rel.Length == 0 || rel.IndexOf(Path.DirectorySeparatorChar) < 0) break; // keep GameData, Ships, …
                    try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); else break; }
                    catch (Exception) { break; }
                }
        }
    }
}
