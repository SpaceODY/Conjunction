using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Conjunction.Shared;

namespace Conjunction.Launcher.Sync
{
    /// <summary>
    /// Version ordering from the public CKAN spec (Spec.md, "Version ordering"): optional "epoch:" first, then the rest
    /// compared as alternating runs of non-digits (letters sort before other characters) and numbers. Written from the
    /// spec text, not from CKAN's code.
    /// </summary>
    public static class CkanVersion
    {
        public static int Compare(string a, string b)
        {
            int ea, eb; string ma = Split(a ?? "", out ea), mb = Split(b ?? "", out eb);
            if (ea != eb) return ea.CompareTo(eb);
            int i = 0, j = 0;
            while (i < ma.Length || j < mb.Length)
            {
                int si = i, sj = j;
                while (i < ma.Length && !char.IsDigit(ma[i])) i++;
                while (j < mb.Length && !char.IsDigit(mb[j])) j++;
                int c = CompareText(ma.Substring(si, i - si), mb.Substring(sj, j - sj));
                if (c != 0) return c;
                si = i; sj = j;
                while (i < ma.Length && char.IsDigit(ma[i])) i++;
                while (j < mb.Length && char.IsDigit(mb[j])) j++;
                c = CompareNumber(ma.Substring(si, i - si), mb.Substring(sj, j - sj));
                if (c != 0) return c;
            }
            return 0;
        }

        private static string Split(string v, out int epoch)
        {
            epoch = 0;
            int k = v.IndexOf(':');
            if (k > 0 && int.TryParse(v.Substring(0, k), out epoch)) return v.Substring(k + 1);
            epoch = 0; return v;
        }

        // letters before non-letters, otherwise by character code
        private static int Weight(char c) { return char.IsLetter(c) ? c : c + 0x10000; }
        private static int CompareText(string x, string y)
        {
            for (int k = 0; k < Math.Min(x.Length, y.Length); k++)
            {
                int c = Weight(x[k]).CompareTo(Weight(y[k]));
                if (c != 0) return c;
            }
            return x.Length.CompareTo(y.Length);
        }
        private static int CompareNumber(string x, string y)
        {
            x = x.TrimStart('0'); y = y.TrimStart('0');
            if (x.Length != y.Length) return x.Length.CompareTo(y.Length);
            return string.CompareOrdinal(x, y);
        }

        /// <summary>A pin from a server's list matches a CKAN version: exactly, or equal when trailing ".0"s and a "v" are ignored.</summary>
        public static bool Matches(string pin, string ckanVersion)
        {
            return Compare(pin, ckanVersion) == 0 || ModCompat.CompareVersions(pin, ckanVersion) == 0;
        }
    }

    /// <summary>One .ckan file (one version of one mod), the fields the launcher uses.</summary>
    public sealed class CkanModule
    {
        public string Id = "", Name = "", Version = "", Kind = "package", License = "";
        public readonly List<string> Urls = new List<string>();
        public string Sha256, Sha1;
        public long Size;
        public List<object> Install, Depends, Conflicts;
        public readonly List<string> Provides = new List<string>();
        public string Ksp, KspMin, KspMax;

        public bool IsPackage => Kind == "package" || Kind == "";
        public override string ToString() { return Id + " " + Version; }

        public static CkanModule Parse(string json)
        {
            var o = MiniJson.Parse(json);
            var m = new CkanModule
            {
                Id = MiniJson.Str(o, "identifier") ?? "",
                Name = MiniJson.Str(o, "name") ?? "",
                Version = MiniJson.Str(o, "version") ?? "",
                Kind = MiniJson.Str(o, "kind") ?? "package",
                Install = MiniJson.Arr(o, "install"),
                Depends = MiniJson.Arr(o, "depends"),
                Conflicts = MiniJson.Arr(o, "conflicts"),
                Ksp = MiniJson.Str(o, "ksp_version"),
                KspMin = MiniJson.Str(o, "ksp_version_min"),
                KspMax = MiniJson.Str(o, "ksp_version_max"),
            };
            var root = o as Dictionary<string, object> ?? new Dictionary<string, object>();
            var lic = root.TryGetValue("license", out var li) ? li : null;
            m.License = lic as string ?? (lic is List<object> l && l.Count > 0 ? string.Join(", ", l) : "");
            var dl = root.TryGetValue("download", out var d) ? d : null;
            if (dl is string s) m.Urls.Add(s);
            else if (dl is List<object> list) foreach (var u in list) if (u is string us) m.Urls.Add(us);
            var hash = MiniJson.Obj(o, "download_hash");
            m.Sha256 = MiniJson.Str(hash, "sha256"); m.Sha1 = MiniJson.Str(hash, "sha1");
            long.TryParse(MiniJson.Str(o, "download_size") ?? "0", out m.Size);
            var prov = MiniJson.Arr(o, "provides");
            if (prov != null) foreach (var p in prov) if (p is string ps) m.Provides.Add(ps);
            return m;
        }

        /// <summary>Spec ksp_version / _min / _max against the running KSP ("1.12" covers every 1.12.x; "any" covers all).</summary>
        public bool CompatibleWith(string ksp)
        {
            if (string.IsNullOrEmpty(ksp)) return true;
            if (Ksp != null) return Ksp == "any" || Prefix(ksp, Ksp) == 0;
            if (KspMin != null && KspMin != "any" && Prefix(ksp, KspMin) < 0) return false;
            if (KspMax != null && KspMax != "any" && Prefix(ksp, KspMax) > 0) return false;
            return true;
        }

        // compares only as many components as the spec value has: Prefix("1.12.5", "1.12") == 0
        private static int Prefix(string have, string spec)
        {
            var h = have.Split('.'); var s = spec.Split('.');
            for (int k = 0; k < s.Length; k++)
            {
                int a = k < h.Length && int.TryParse(h[k], out var x) ? x : 0;
                int b = int.TryParse(s[k], out var y) ? y : 0;
                if (a != b) return a.CompareTo(b);
            }
            return 0;
        }
    }

    /// <summary>
    /// CKAN's public metadata repository (github.com/KSP-CKAN/CKAN-meta, CC0): one .ckan file per mod version, in a folder
    /// named after the mod's identifier. The launcher downloads the repository's tar.gz (about 5 MB) into its own folder,
    /// re-fetches it when older than an hour, and reads only the mods it needs.
    /// </summary>
    public sealed class CkanMeta
    {
        public const string ArchiveUrl = "https://github.com/KSP-CKAN/CKAN-meta/archive/master.tar.gz";
        public static readonly TimeSpan MaxAge = TimeSpan.FromHours(1);

        public readonly string ArchivePath;
        public readonly Dictionary<string, List<CkanModule>> Mods = new Dictionary<string, List<CkanModule>>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Virtual identifier ("provides") to the mods that provide it; filled on the first read.</summary>
        public readonly Dictionary<string, HashSet<string>> Providers = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _scanned;

        public CkanMeta(string archivePath) { ArchivePath = archivePath; }

        /// <summary>Fetches the archive unless the cached copy is fresh. Returns null on success, else why not (a stale copy is still used).</summary>
        public static async Task<string> Refresh(HttpClient http, string archivePath, Action<string> log, bool force = false)
        {
            var fi = new FileInfo(archivePath);
            if (!force && fi.Exists && DateTime.UtcNow - fi.LastWriteTimeUtc < MaxAge) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(archivePath));
            string part = archivePath + ".part";
            try
            {
                log("Fetching CKAN's mod list …");
                using (var resp = await http.GetAsync(ArchiveUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var dst = File.Create(part))
                        await Copy(src, dst, 64L << 20).ConfigureAwait(false);
                }
                if (File.Exists(archivePath)) File.Delete(archivePath);
                File.Move(part, archivePath);
                return null;
            }
            catch (Exception e)
            {
                try { File.Delete(part); } catch (Exception) { }
                return fi.Exists ? null : "Could not fetch CKAN's mod list: " + e.Message;
            }
        }

        /// <summary>Copies at most cap bytes (a bad server cannot fill the disk).</summary>
        public static async Task<long> Copy(Stream src, Stream dst, long cap, Action<long> progress = null)
        {
            var buf = new byte[81920]; long total = 0; int n;
            while ((n = await src.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
            {
                total += n;
                if (total > cap) throw new IOException("download larger than expected");
                await dst.WriteAsync(buf, 0, n).ConfigureAwait(false);
                progress?.Invoke(total);
            }
            return total;
        }

        /// <summary>Loads every version of the given mods (and, on the first call, the "provides" index). Unknown ids stay absent.</summary>
        public void Load(IEnumerable<string> ids)
        {
            var want = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in ids) if (!_read.Contains(id)) want.Add(id);
            if (want.Count == 0 && _scanned) return;
            bool indexProvides = !_scanned;
            using (var fs = File.OpenRead(ArchivePath))
            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                Tar.Read(gz, (path, data) =>
                {
                    // CKAN-meta-master/<Identifier>/<Identifier>-<version>.ckan
                    if (!path.EndsWith(".ckan", StringComparison.OrdinalIgnoreCase)) return;
                    var parts = path.Split('/');
                    if (parts.Length != 3) return;
                    bool wanted = want.Contains(parts[1]);
                    string text = null;
                    if (wanted || indexProvides)
                    {
                        text = Encoding.UTF8.GetString(data());
                        if (!wanted && text.IndexOf("\"provides\"", StringComparison.Ordinal) < 0) return;
                    }
                    else return;
                    CkanModule m;
                    try { m = CkanModule.Parse(text); } catch (Exception) { return; }
                    if (m.Id.Length == 0) return;
                    foreach (var p in m.Provides)
                    {
                        if (!Providers.TryGetValue(p, out var set)) Providers[p] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        set.Add(m.Id);
                    }
                    if (!wanted) return;
                    if (!Mods.TryGetValue(m.Id, out var list)) Mods[m.Id] = list = new List<CkanModule>();
                    list.Add(m);
                });
            _scanned = true;
            foreach (var id in want) _read.Add(id);
        }

        public bool Known(string id) { return Mods.ContainsKey(id); }
        /// <summary>This id was looked up in the index already (found or not).</summary>
        public bool Tried(string id) { return _read.Contains(id); }

        /// <summary>The version to install: the pinned one, else the newest that fits this KSP. Null if none.</summary>
        public CkanModule Pick(string id, string pin, string ksp)
        {
            if (!Mods.TryGetValue(id, out var list)) return null;
            CkanModule best = null;
            foreach (var m in list)
            {
                if (pin != null) { if (CkanVersion.Matches(pin, m.Version) && (best == null || CkanVersion.Compare(m.Version, best.Version) > 0)) best = m; continue; }
                if (!m.CompatibleWith(ksp)) continue;
                if (best == null || CkanVersion.Compare(m.Version, best.Version) > 0) best = m;
            }
            return best;
        }
    }

    /// <summary>Minimal ustar/pax reader: calls back with each regular file's path and a lazy reader for its bytes.</summary>
    public static class Tar
    {
        public const int MaxEntryBytes = 8 << 20;   // security: only small text entries are ever read into memory; larger ones are skipped unread

        public static void Read(Stream s, Action<string, Func<byte[]>> onFile)
        {
            var h = new byte[512]; string longName = null;
            while (true)
            {
                if (!Fill(s, h, 512)) return;
                bool empty = true; for (int k = 0; k < 512; k++) if (h[k] != 0) { empty = false; break; }
                if (empty) return;
                string name = Str(h, 0, 100);
                if (Str(h, 257, 5) == "ustar") { string pre = Str(h, 345, 155); if (pre.Length > 0) name = pre + "/" + name; }
                long size = Octal(h, 124, 12);
                if (size < 0 || size > (1L << 31)) throw new InvalidDataException("tar: bad entry size");
                char type = (char)h[156];
                long padded = (size + 511) / 512 * 512;
                byte[] body = null; bool read = false;
                Func<byte[]> data = () =>
                {
                    if (!read) { if (size > MaxEntryBytes) throw new InvalidDataException("tar: entry too large"); body = new byte[size]; if (!Fill(s, body, (int)size)) throw new EndOfStreamException(); read = true; }
                    return body;
                };
                if (type == 'x' || type == 'L')
                {
                    var b = data(); string text = Encoding.UTF8.GetString(b);
                    if (type == 'L') longName = text.TrimEnd('\0');
                    else foreach (var line in text.Split('\n'))
                        {
                            int sp = line.IndexOf(' '); if (sp < 0) continue;
                            string kv = line.Substring(sp + 1);
                            if (kv.StartsWith("path=", StringComparison.Ordinal)) longName = kv.Substring(5);
                        }
                }
                else if (type == '0' || type == '\0')
                {
                    onFile(longName ?? name, data);
                    longName = null;
                }
                else if (type != 'g') longName = null;
                Skip(s, (read ? padded - size : padded));
            }
        }

        private static string Str(byte[] b, int off, int len)
        {
            int end = off; while (end < off + len && b[end] != 0) end++;
            return Encoding.UTF8.GetString(b, off, end - off);
        }
        private static long Octal(byte[] b, int off, int len)
        {
            long v = 0;
            for (int k = off; k < off + len; k++)
            {
                byte c = b[k];
                if (c == 0 || c == ' ') { if (v > 0) break; continue; }
                if (c < '0' || c > '7') return -1;
                v = v * 8 + (c - '0');
            }
            return v;
        }
        private static bool Fill(Stream s, byte[] buf, int n)
        {
            int got = 0;
            while (got < n) { int r = s.Read(buf, got, n - got); if (r <= 0) return got == 0 && n > 0 ? false : throw new EndOfStreamException(); got += r; }
            return true;
        }
        private static void Skip(Stream s, long n)
        {
            var buf = new byte[8192];
            while (n > 0) { int r = s.Read(buf, 0, (int)Math.Min(buf.Length, n)); if (r <= 0) throw new EndOfStreamException(); n -= r; }
        }
    }
}
