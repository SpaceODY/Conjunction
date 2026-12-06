using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Conjunction.Launcher.Sync;
using Conjunction.Shared;

namespace Conjunction.Server
{
    /// <summary>
    /// M9/M10: a searchable index of CKAN's public metadata (CKAN-meta, CC0), for the web admin's Mods tab. Uses the
    /// launcher's CkanMeta (linked source) to fetch the same archive; keeps, per mod, only what the page shows and the
    /// versions that fit the server's KSP. Built on a background thread; readers get an immutable snapshot.
    /// </summary>
    public sealed class ModCatalog
    {
        public sealed class Entry
        {
            public string Id = "", Name = "", Abstract = "", License = "";
            /// <summary>Versions that fit the KSP version, newest first.</summary>
            public List<string> Versions = new List<string>();
            public List<string> Depends = new List<string>();
        }

        public readonly string ArchivePath;
        public string Ksp = "1.12.5";
        public volatile string State = "idle"; // idle | fetching | indexing | ready | failed
        public volatile string Message = "";
        public DateTime UpdatedUtc;
        private volatile Dictionary<string, Entry> _index;
        private int _busy;

        public ModCatalog(string dataDir) { ArchivePath = Path.Combine(dataDir, "cache", "ckan-meta.tar.gz"); }

        public int Count => _index?.Count ?? 0;
        public bool Ready => _index != null;

        public Entry Get(string id) { Entry e; var i = _index; return i != null && i.TryGetValue(id ?? "", out e) ? e : null; }

        /// <summary>Starts a fetch (unless the cached archive is under an hour old, or force) and a re-index, in the background.</summary>
        public void RefreshSoon(bool force, Action<string> log)
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) return;
            new Thread(() =>
            {
                try
                {
                    State = "fetching";
                    using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
                    {
                        http.DefaultRequestHeaders.UserAgent.ParseAdd("Conjunction-Server/" + Protocol.ModVersion);
                        string err = CkanMeta.Refresh(http, ArchivePath, l => { }, force).GetAwaiter().GetResult();
                        if (err != null) { State = "failed"; Message = err; log?.Invoke("Mods: " + err); return; }
                    }
                    State = "indexing";
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    _index = Build(ArchivePath, Ksp);
                    UpdatedUtc = File.GetLastWriteTimeUtc(ArchivePath);
                    State = "ready"; Message = "";
                    log?.Invoke("Mods: CKAN list indexed, " + _index.Count + " mods for KSP " + Ksp + " (" + sw.ElapsedMilliseconds + " ms)");
                }
                catch (Exception e) { State = "failed"; Message = "Could not read CKAN's mod list: " + e.Message; log?.Invoke("Mods: " + Message); }
                finally { Interlocked.Exchange(ref _busy, 0); }
            }) { IsBackground = true, Name = "mod catalog" }.Start();
        }

        /// <summary>Indexes the archive already on disk, on this thread (tests, or a server with no internet).</summary>
        public void LoadNow()
        {
            _index = Build(ArchivePath, Ksp);
            UpdatedUtc = File.GetLastWriteTimeUtc(ArchivePath);
            State = "ready"; Message = "";
        }

        public static Dictionary<string, Entry> Build(string archive, string ksp)
        {
            var all = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            var newest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var fs = File.OpenRead(archive))
            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                Tar.Read(gz, (path, data) =>
                {
                    // CKAN-meta-master/<Identifier>/<Identifier>-<version>.ckan
                    if (!path.EndsWith(".ckan", StringComparison.OrdinalIgnoreCase)) return;
                    if (path.Split('/').Length != 3) return;
                    object o;
                    try { o = MiniJson.Parse(Encoding.UTF8.GetString(data())); } catch (Exception) { return; }
                    string kind = MiniJson.Str(o, "kind") ?? "package";
                    if (kind != "package") return;
                    var m = new CkanModule { Ksp = MiniJson.Str(o, "ksp_version"), KspMin = MiniJson.Str(o, "ksp_version_min"), KspMax = MiniJson.Str(o, "ksp_version_max") };
                    if (!m.CompatibleWith(ksp)) return;
                    string id = MiniJson.Str(o, "identifier") ?? "", ver = MiniJson.Str(o, "version") ?? "";
                    if (id.Length == 0 || ver.Length == 0) return;
                    Entry e;
                    if (!all.TryGetValue(id, out e)) all[id] = e = new Entry { Id = id };
                    e.Versions.Add(ver);
                    string nv;
                    if (!newest.TryGetValue(id, out nv) || CkanVersion.Compare(ver, nv) > 0)
                    {
                        newest[id] = ver;
                        e.Name = MiniJson.Str(o, "name") ?? id;
                        e.Abstract = MiniJson.Str(o, "abstract") ?? "";
                        var lic = (o as Dictionary<string, object>)?.TryGetValue("license", out var li) == true ? li : null;
                        e.License = lic as string ?? (lic is List<object> l && l.Count > 0 ? string.Join(", ", l) : "");
                        e.Depends.Clear();
                        var deps = MiniJson.Arr(o, "depends");
                        if (deps != null) foreach (var d in deps) { var n = MiniJson.Str(d, "name"); if (!string.IsNullOrEmpty(n)) e.Depends.Add(n); }
                    }
                });
            foreach (var e in all.Values) e.Versions.Sort((a, b) => CkanVersion.Compare(b, a));
            return all;
        }

        /// <summary>Name/id/abstract search: exact id first, then id or name starting with the text, then containing it.</summary>
        public List<Entry> Search(string q, int max)
        {
            var i = _index;
            if (i == null) return new List<Entry>();
            q = (q ?? "").Trim();
            if (q.Length == 0) return new List<Entry>();
            int Rank(Entry e)
            {
                if (e.Id.Equals(q, StringComparison.OrdinalIgnoreCase)) return 0;
                if (e.Id.StartsWith(q, StringComparison.OrdinalIgnoreCase) || e.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return 1;
                if (e.Id.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || e.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return 2;
                if (e.Abstract.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return 3;
                return 9;
            }
            return i.Values.Select(e => new { e, r = Rank(e) }).Where(x => x.r < 9).OrderBy(x => x.r).ThenBy(x => x.e.Name, StringComparer.OrdinalIgnoreCase)
                .Take(max).Select(x => x.e).ToList();
        }
    }
}
