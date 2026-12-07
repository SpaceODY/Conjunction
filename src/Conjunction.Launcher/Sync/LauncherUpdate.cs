using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Conjunction.Shared;

namespace Conjunction.Launcher.Sync
{
    /// <summary>
    /// The launcher's own update (docs/compatibility.md): asks GitHub's public releases list once per start, offers a newer release
    /// on this build's channel (ReleaseVersion.Offers), downloads ConjunctionLauncher-&lt;v&gt;.exe, checks it against the
    /// release's SHA256SUMS (which must carry SpaceODY's signature, ReleaseSignature), and swaps it in for the running file (the running exe is renamed, which Windows allows). The new
    /// launcher carries the new Conjunction.dll and installs it into KSP on its first start. Nothing is sent but the request.
    /// </summary>
    public static class LauncherUpdate
    {
        public static string ApiBase = Environment.GetEnvironmentVariable("CONJ_UPDATE_API") ?? "https://api.github.com"; // override = tests only
        public const long MaxExeBytes = 150L * 1024 * 1024;
        private static readonly HashSet<string> Hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "github.com", "api.github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com" };

        public sealed class Offer
        {
            public string Tag = "", Version = "", PageUrl = "", ExeUrl = "", SumsUrl = "", SigUrl = "", ExeName = ""; public bool Pre;
            /// <summary>Release notes of every release between this launcher and the offered one (newest first): what the player gets.</summary>
            public readonly List<KeyValuePair<string, string>> Notes = new List<KeyValuePair<string, string>>();
        }
        public const int MaxNotesChars = 20000, MaxNotesReleases = 10;

        /// <summary>The newest release this build should offer, from GitHub's /releases JSON, or null.</summary>
        public static Offer Pick(string json, string current)
        {
            Offer best = null;
            if (!(MiniJson.Parse(json) is List<object> list)) return null;
            foreach (var r in list)
            {
                if (MiniJson.Str(r, "draft") == "true") continue;
                string tag = MiniJson.Str(r, "tag_name") ?? "", v = tag.TrimStart('v', 'V');
                if (!ReleaseVersion.IsPublishable(v)) continue;
                bool pre = MiniJson.Str(r, "prerelease") == "true" || ReleaseVersion.IsPre(v);
                if (!ReleaseVersion.Offers(current, v, pre)) continue;
                var o = new Offer { Tag = tag, Version = v, Pre = pre, PageUrl = MiniJson.Str(r, "html_url") ?? "" };
                var assets = MiniJson.Arr(r, "assets");
                if (assets != null)
                    foreach (var a in assets)
                    {
                        string n = MiniJson.Str(a, "name") ?? "", u = MiniJson.Str(a, "browser_download_url") ?? "";
                        if (n.Equals("ConjunctionLauncher-" + v + ".exe", StringComparison.OrdinalIgnoreCase)) { o.ExeUrl = u; o.ExeName = n; }
                        if (n.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) || n.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase)) o.SumsUrl = u;
                        if (n.Equals("SHA256SUMS.txt" + ReleaseSignature.Suffix, StringComparison.OrdinalIgnoreCase) || n.Equals("SHA256SUMS" + ReleaseSignature.Suffix, StringComparison.OrdinalIgnoreCase)) o.SigUrl = u;
                    }
                if (o.ExeUrl.Length == 0 || o.SumsUrl.Length == 0 || o.SigUrl.Length == 0) continue; // unsigned: never offered
                if (best == null || ReleaseVersion.Compare(v, best.Version) > 0) best = o;
            }
            if (best == null) return null;
            // the notes of every release this update skips over, up to the one offered (playtest feedback 2026-12-07)
            var notes = new List<KeyValuePair<string, string>>();
            foreach (var r in list)
            {
                if (MiniJson.Str(r, "draft") == "true") continue;
                string v = (MiniJson.Str(r, "tag_name") ?? "").TrimStart('v', 'V');
                if (!ReleaseVersion.IsPublishable(v) || ReleaseVersion.Compare(v, current) <= 0 || ReleaseVersion.Compare(v, best.Version) > 0) continue;
                bool pre = MiniJson.Str(r, "prerelease") == "true" || ReleaseVersion.IsPre(v);
                if (!ReleaseVersion.Offers(current, v, pre) && v != best.Version) continue;
                string body = MiniJson.Str(r, "body") ?? "";
                if (body.Length > MaxNotesChars) body = body.Substring(0, MaxNotesChars) + "\n…";
                if (!notes.Any(n => n.Key == v)) notes.Add(new KeyValuePair<string, string>(v, body));
            }
            notes.Sort((a, b) => ReleaseVersion.Compare(b.Key, a.Key));
            best.Notes.AddRange(notes.Take(MaxNotesReleases));
            return best;
        }

        public static async Task<Offer> Check(HttpClient http, string current)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, ApiBase.TrimEnd('/') + "/repos/" + IssueReport.Repo + "/releases?per_page=30");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using (var res = await http.SendAsync(req).ConfigureAwait(false))
            {
                if (!res.IsSuccessStatusCode) return null; // private repo, rate limit: no offer
                return Pick(await res.Content.ReadAsStringAsync().ConfigureAwait(false), current);
            }
        }

        public enum NoteKind { Heading, Bullet, Text }

        /// <summary>A release body (GitHub markdown) as plain lines to show: headings, bullets, text. Links keep their text,
        /// emphasis and HTML comments go; nothing is rendered as HTML.</summary>
        public static List<KeyValuePair<NoteKind, string>> NoteLines(string md)
        {
            var r = new List<KeyValuePair<NoteKind, string>>();
            md = Regex.Replace(md ?? "", "<!--.*?-->", "", RegexOptions.Singleline).Replace(((char)13).ToString(), "");
            foreach (var raw in md.Split((char)10))
            {
                string t = raw.TrimEnd();
                if (t.Trim().Length == 0) continue;
                string plain(string s) => Regex.Replace(Regex.Replace(s, @"\[([^\]]*)\]\([^)]*\)", "$1"), @"\*\*|__|`|<[^>]+>", "").Trim();
                var h = Regex.Match(t, @"^\s*#{1,6}\s+(.*)$");
                if (h.Success) { r.Add(new KeyValuePair<NoteKind, string>(NoteKind.Heading, plain(h.Groups[1].Value))); continue; }
                var b = Regex.Match(t, @"^\s*[-*+]\s+(.*)$");
                if (b.Success) { r.Add(new KeyValuePair<NoteKind, string>(NoteKind.Bullet, plain(b.Groups[1].Value))); continue; }
                string p = plain(t);
                // a wrapped line continues the line above it
                if (r.Count > 0 && r[r.Count - 1].Key != NoteKind.Heading && raw.StartsWith("  ")) r[r.Count - 1] = new KeyValuePair<NoteKind, string>(r[r.Count - 1].Key, r[r.Count - 1].Value + " " + p);
                else if (r.Count > 0 && r[r.Count - 1].Key == NoteKind.Text) r[r.Count - 1] = new KeyValuePair<NoteKind, string>(NoteKind.Text, r[r.Count - 1].Value + " " + p);
                else r.Add(new KeyValuePair<NoteKind, string>(NoteKind.Text, p));
            }
            return r;
        }

        /// <summary>The SHA-256 line for one file in a SHA256SUMS text, or null.</summary>
        public static string SumFor(string sums, string name)
        {
            foreach (var line in (sums ?? "").Split('\n'))
            {
                var parts = line.Trim().Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && parts[1].Trim().TrimStart('*') == name) return parts[0].Trim().ToLowerInvariant();
            }
            return null;
        }

        /// <summary>Downloads and checks the new launcher into a file beside <paramref name="exe"/>. Returns that file; throws with a reason.</summary>
        public static async Task<string> Download(HttpClient http, Offer o, string exe)
        {
            // security: the hashes are only trusted once SpaceODY's signature over the file checks out (ReleaseSignature)
            byte[] sumsBytes = await Get(http, o.SumsUrl, 1024 * 1024).ConfigureAwait(false);
            string bad = ReleaseSignature.Verify(sumsBytes, System.Text.Encoding.ASCII.GetString(await Get(http, o.SigUrl, 4096).ConfigureAwait(false)));
            if (bad != null) throw new Exception(bad);
            string sums = System.Text.Encoding.UTF8.GetString(sumsBytes);
            string want = SumFor(sums, o.ExeName);
            if (want == null) throw new Exception("the release's SHA256SUMS does not list " + o.ExeName);
            byte[] data = await Get(http, o.ExeUrl, MaxExeBytes).ConfigureAwait(false);
            string got; using (var sha = SHA256.Create()) got = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
            if (got != want) throw new Exception("the download does not match its SHA-256 hash");
            string fresh = exe + ".new";
            File.WriteAllBytes(fresh, data);
            return fresh;
        }

        private static async Task<byte[]> Get(HttpClient http, string url, long max)
        {
            var u = new Uri(url);
            bool test = ApiBase.StartsWith("http://127.0.0.1", StringComparison.Ordinal) && u.Host == "127.0.0.1";
            if (!test && (u.Scheme != "https" || !Hosts.Contains(u.Host))) throw new Exception("refusing to download from " + u.Host);
            using (var res = await http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                res.EnsureSuccessStatusCode();
                if (res.RequestMessage?.RequestUri != null && !test && !Hosts.Contains(res.RequestMessage.RequestUri.Host)) throw new Exception("redirected to " + res.RequestMessage.RequestUri.Host);
                if (res.Content.Headers.ContentLength > max) throw new Exception("the file is too large");
                using (var s = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    var ms = new MemoryStream(); var buf = new byte[81920]; int n;
                    while ((n = await s.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0) { ms.Write(buf, 0, n); if (ms.Length > max) throw new Exception("the file is too large"); }
                    return ms.ToArray();
                }
            }
        }

        /// <summary>exe -> exe.old, fresh -> exe. The running exe can be renamed (not deleted) on Windows; .old goes at the next start.</summary>
        public static void Swap(string exe, string fresh)
        {
            string old = exe + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old);
            try { File.Move(fresh, exe); }
            catch (Exception) { File.Move(old, exe); throw; }
        }

        /// <summary>At start: remove what an earlier swap left behind (exe.old from the update, exe.new from a stopped download).</summary>
        public static void CleanUp(string exe)
        {
            foreach (var f in new[] { exe + ".old", exe + ".new" }) try { if (File.Exists(f)) File.Delete(f); } catch (Exception) { }
        }

        /// <summary>The installed copy should be replaced by this one (both known, this one newer).</summary>
        public static bool ShouldReplaceInstalled(string installedVersion, string mine) =>
            !string.IsNullOrEmpty(installedVersion) && !string.IsNullOrEmpty(mine) && ReleaseVersion.Compare(mine, installedVersion) > 0;
    }
}
