using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Conjunction.Shared;

namespace Conjunction.Server
{
    /// <summary>
    /// M10: release check and self-upgrade (webadmin.md). The check asks GitHub's public releases API on a worker thread, at
    /// most every 6 hours (UpdateCheck = false turns it off). The upgrade is opt-in (AllowUpgrade), needs the admin password,
    /// and only works for the single-file release builds: download the platform's binary and SHA256SUMS from the release,
    /// verify the hash, run the new binary's --selftest against this data folder, back up the data, keep the old binary as
    /// .prev, swap, restart. "Roll back" swaps .prev back the same way.
    /// </summary>
    public sealed class Updater
    {
        public static string ApiBase = Environment.GetEnvironmentVariable("CONJ_UPDATE_API") ?? "https://api.github.com"; // override = tests only
        private static readonly HashSet<string> DownloadHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com", "api.github.com" };
        public const long MaxBinaryBytes = 200L * 1024 * 1024;
        public const string RepoUrl = "https://github.com/" + IssueReport.Repo;

        public sealed class Release { public string tag { get; set; } public string name { get; set; } public bool prerelease { get; set; } public string url { get; set; } public string published { get; set; } public bool installable { get; set; } }

        private readonly object _lock = new object();
        private Release _stable, _pre;
        private DateTime _checked = DateTime.MinValue;
        private string _checkError = "";
        private bool _checking;
        private readonly Dictionary<string, (string bin, string sums)> _assets = new Dictionary<string, (string, string)>();
        public string State = "idle", Message = "";

        public static string Current => Protocol.ModVersion;
#pragma warning disable IL3000 // empty Location is exactly how a single-file publish is detected
        public static bool SingleFile => string.IsNullOrEmpty(typeof(Updater).Assembly.Location);
#pragma warning restore IL3000
        public static string ExePath => Environment.ProcessPath ?? "";
        public static string PrevPath => ExePath + ".prev";
        public static string Rid => (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "win" : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "osx" : "linux")
            + "-" + RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();

        private static HttpClient Http()
        {
            var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Conjunction-Server/" + Current);
            h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return h;
        }

        // -------------------------------------------------------------- versions

        /// <summary>Compare "v0.10.1", "0.11.0-pre.2" ... : numbers first, then a release beats its pre-releases.</summary>
        public static int Compare(string a, string b)
        {
            Split(a, out var na, out var pa); Split(b, out var nb, out var pb);
            for (int i = 0; i < Math.Max(na.Length, nb.Length); i++)
            {
                int x = i < na.Length ? na[i] : 0, y = i < nb.Length ? nb[i] : 0;
                if (x != y) return x.CompareTo(y);
            }
            if (pa == pb) return 0;
            if (pa == "") return 1;
            if (pb == "") return -1;
            return ComparePre(pa, pb);
        }

        private static int ComparePre(string a, string b)
        {
            var x = a.Split('.'); var y = b.Split('.');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                if (i >= x.Length) return -1; if (i >= y.Length) return 1;
                int c = int.TryParse(x[i], out int xi) && int.TryParse(y[i], out int yi) ? xi.CompareTo(yi) : string.CompareOrdinal(x[i], y[i]);
                if (c != 0) return c;
            }
            return 0;
        }

        private static void Split(string v, out int[] nums, out string pre)
        {
            v = (v ?? "").Trim().TrimStart('v', 'V');
            int dash = v.IndexOf('-'); pre = dash < 0 ? "" : v.Substring(dash + 1); if (dash >= 0) v = v.Substring(0, dash);
            int plus = pre.IndexOf('+'); if (plus >= 0) pre = pre.Substring(0, plus);
            var parts = v.Split('.'); nums = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++) int.TryParse(parts[i], out nums[i]);
        }

        // -------------------------------------------------------------- check

        public void CheckSoon(bool force, Action<string> log)
        {
            lock (_lock)
            {
                if (_checking || (!force && DateTime.UtcNow - _checked < TimeSpan.FromHours(6))) return;
                _checking = true;
            }
            new Thread(() => Check(log)) { IsBackground = true, Name = "release check" }.Start();
        }

        private void Check(Action<string> log)
        {
            string error = "";
            Release stable = null, pre = null;
            var assets = new Dictionary<string, (string, string)>();
            try
            {
                using (var http = Http())
                {
                    string json = http.GetStringAsync(ApiBase.TrimEnd('/') + "/repos/" + IssueReport.Repo + "/releases?per_page=30").GetAwaiter().GetResult();
                    using (var doc = JsonDocument.Parse(json))
                        foreach (var r in doc.RootElement.EnumerateArray())
                        {
                            if (r.TryGetProperty("draft", out var d) && d.GetBoolean()) continue;
                            string tag = S(r, "tag_name");
                            if (tag.Length == 0 || tag.Length > 40) continue;
                            bool isPre = r.TryGetProperty("prerelease", out var p) && p.GetBoolean();
                            string bin = null, sums = null;
                            if (r.TryGetProperty("assets", out var list))
                                foreach (var a in list.EnumerateArray())
                                {
                                    string n = S(a, "name"), u = S(a, "browser_download_url");
                                    if (n.StartsWith("ConjunctionServer", StringComparison.OrdinalIgnoreCase) && n.IndexOf(Rid, StringComparison.OrdinalIgnoreCase) >= 0
                                        && !n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !n.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) bin = u;
                                    if (n.StartsWith("SHA256SUMS", StringComparison.OrdinalIgnoreCase)) sums = u;
                                }
                            var rel = new Release { tag = tag, name = S(r, "name"), prerelease = isPre, url = S(r, "html_url"), published = S(r, "published_at"), installable = bin != null && sums != null };
                            if (!rel.url.StartsWith(RepoUrl + "/", StringComparison.Ordinal) && !ApiBase.StartsWith("http://127.0.0.1")) rel.url = RepoUrl + "/releases";
                            if (rel.installable) assets[tag] = (bin, sums);
                            if (isPre) { if (pre == null || Compare(tag, pre.tag) > 0) pre = rel; }
                            else if (stable == null || Compare(tag, stable.tag) > 0) stable = rel;
                        }
                }
            }
            catch (Exception e) { error = e is HttpRequestException || e is System.Threading.Tasks.TaskCanceledException ? "GitHub did not answer" : e.Message; }
            lock (_lock)
            {
                _checking = false; _checked = DateTime.UtcNow; _checkError = error;
                if (error.Length == 0) { _stable = stable; _pre = pre; _assets.Clear(); foreach (var kv in assets) _assets[kv.Key] = kv.Value; }
            }
            if (error.Length > 0) log?.Invoke("Release check failed: " + error);
            else if (stable != null && Compare(stable.tag, Current) > 0) log?.Invoke("A new Conjunction release is out: " + stable.tag);
        }

        private static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        /// <summary>What the admin page shows.</summary>
        public object View(ServerConfig c)
        {
            lock (_lock)
            {
                Release newer = _stable != null && Compare(_stable.tag, Current) > 0 ? _stable : null;
                Release preview = _pre != null && Compare(_pre.tag, Current) > 0 && (_stable == null || Compare(_pre.tag, _stable.tag) > 0) ? _pre : null;
                return new
                {
                    current = Current, platform = Rid, checking = _checking, checkEnabled = c.UpdateCheck,
                    checkedUtc = _checked == DateTime.MinValue ? "" : _checked.ToString("o"), checkError = _checkError,
                    latest = _stable, newer, preview,
                    canUpgrade = c.AllowUpgrade && SingleFile, allowUpgrade = c.AllowUpgrade, singleFile = SingleFile,
                    canRollback = SingleFile && File.Exists(PrevPath),
                    state = State, message = Message, releasesUrl = RepoUrl + "/releases",
                };
            }
        }

        // -------------------------------------------------------------- install

        /// <summary>Worker thread. Returns null when the new binary is in place and a restart is due, else why not.</summary>
        public string Install(string tag, ServerHost host, Func<Func<object>, object> onMain)
        {
            (string bin, string sums) a;
            lock (_lock) { if (!_assets.TryGetValue(tag ?? "", out a)) return "That release has no " + Rid + " server build with a SHA256SUMS file."; }
            if (!SingleFile) return "Only the release builds (one ConjunctionServer file) can upgrade themselves. Replace the files by hand.";
            string exe = ExePath, dir = Path.GetDirectoryName(exe), fresh = exe + ".new";
            try
            {
                Step("Downloading " + tag);
                byte[] sumsFile = Download(a.sums, 1024 * 1024);
                byte[] data = Download(a.bin, MaxBinaryBytes);
                Step("Checking the SHA-256 hash");
                string name = Uri.UnescapeDataString(new Uri(a.bin).Segments[^1]);
                string want = null;
                foreach (var line in System.Text.Encoding.UTF8.GetString(sumsFile).Split('\n'))
                {
                    var parts = line.Trim().Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2 && parts[1].Trim().TrimStart('*') == name) want = parts[0].Trim().ToLowerInvariant();
                }
                if (want == null) return "SHA256SUMS does not list " + name;
                string got = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
                if (got != want) return "The download does not match its SHA-256 hash: nothing was changed.";
                File.WriteAllBytes(fresh, data);
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    File.SetUnixFileMode(fresh, File.GetUnixFileMode(exe));

                Step("Testing the new build against this data folder");
                string why = SelfTest(fresh, host.DataDir, tag);
                if (why != null) { TryDelete(fresh); return why; }

                Step("Backing up the data folder");
                if (onMain(() => host.Backup()) == null) { TryDelete(fresh); return "The backup failed (see the log): nothing was changed."; }
                string copy = onMain(() => { try { return Snapshot(host.DataDir, Current, tag); } catch (Exception e) { host.Log("ERROR copying the data folder: " + e.Message); return null; } }) as string;
                if (copy == null) { TryDelete(fresh); return "The data folder could not be copied (see the log): nothing was changed."; }
                host.Log("Data folder copied to " + copy + " before the upgrade");

                Step("Swapping the server file");
                Swap(exe, fresh);
                MarkPending(host.DataDir, Current, tag);
                host.Log("Upgraded the server file to " + tag + " (old one kept as " + Path.GetFileName(PrevPath) + "). Restarting.");
                Step("Restarting");
                return null;
            }
            catch (Exception e) { TryDelete(fresh); return "Upgrade stopped: " + e.Message; }
        }

        /// <summary>Put .prev back. Returns null when a restart is due.</summary>
        public string Rollback(ServerHost host)
        {
            if (!SingleFile || !File.Exists(PrevPath)) return "There is no earlier server file to go back to.";
            string exe = ExePath, back = exe + ".rollback";
            try
            {
                File.Copy(PrevPath, back, true);
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) File.SetUnixFileMode(back, File.GetUnixFileMode(exe));
                Swap(exe, back);
                host.Log("Rolled the server file back to the previous build. Restarting.");
                return null;
            }
            catch (Exception e) { TryDelete(back); return "Rollback failed: " + e.Message; }
        }

        private void Step(string s) { State = "working"; Message = s; }

        // -------------------------------------------------------------- data safety (an update never loses data)

        public const string PendingFile = "upgrade-pending.txt";
        public const int UpgradeCopiesKept = 3;
        public static string UpgradeBackupDir(string dataDir) => Path.Combine(dataDir, "upgrade-backups");

        /// <summary>Main thread, after Backup() flushed the vessels. Copies the whole data folder (config, admin password hash,
        /// bans, identities, universe, vessels, modpack) except backups, caches and older upgrade copies; keeps the newest few.</summary>
        public static string Snapshot(string dataDir, string from, string to)
        {
            string root = UpgradeBackupDir(dataDir);
            string dest = Path.Combine(root, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + from.TrimStart('v', 'V') + "-to-" + (to ?? "").TrimStart('v', 'V'));
            DataFolder.CopyTree(dataDir, dest, n => n == "backups" || n == "cache" || n == "upgrade-backups");
            var all = Directory.GetDirectories(root); Array.Sort(all, StringComparer.Ordinal);
            for (int i = 0; i < all.Length - UpgradeCopiesKept; i++) try { Directory.Delete(all[i], true); } catch (Exception) { }
            return dest;
        }

        /// <summary>After the swap: the next start runs the new build "on trial" until it has run a while (ConfirmTrial).</summary>
        public static void MarkPending(string dataDir, string from, string to) =>
            File.WriteAllLines(Path.Combine(dataDir, PendingFile), new[] { from, to ?? "", "0" });

        /// <summary>At start. A pending upgrade that already had a start which never confirmed (it crashed or hung) is undone:
        /// the previous program file goes back. Returns true when it rolled back (the caller restarts into the old build).</summary>
        public static bool BeginTrial(string dataDir, string exe, Action<string> log)
        {
            string p = Path.Combine(dataDir, PendingFile);
            if (!File.Exists(p)) return false;
            var l = File.ReadAllLines(p);
            int attempts = 0; if (l.Length > 2) int.TryParse(l[2], out attempts);
            attempts++;
            string to = l.Length > 1 ? l[1] : "?";
            if (attempts >= 2) return FailTrial(dataDir, exe, log, "the upgrade to " + to + " did not keep running");
            File.WriteAllLines(p, new[] { l.Length > 0 ? l[0] : "?", to, attempts.ToString() });
            log?.Invoke("Running the upgrade to " + to + " on trial: it is kept once the server has run for a minute.");
            return false;
        }

        /// <summary>The new build could not start: put the previous program file back. True when it did.</summary>
        public static bool FailTrial(string dataDir, string exe, Action<string> log, string why)
        {
            string p = Path.Combine(dataDir, PendingFile);
            if (!File.Exists(p)) return false;
            TryDelete(p);
            string prev = exe + ".prev", failed = exe + ".failed";
            if (!File.Exists(prev)) { log?.Invoke("Upgrade failed (" + why + ") and there is no previous program file to go back to."); return false; }
            try
            {
                TryDelete(failed);
                File.Move(exe, failed);
                try { File.Move(prev, exe); } catch (Exception) { File.Move(failed, exe); throw; }
            }
            catch (Exception e) { log?.Invoke("Upgrade failed (" + why + ") and going back failed too: " + e.Message); return false; }
            log?.Invoke("Upgrade undone: " + why + ". The previous program file is back; the failed one is kept as " + Path.GetFileName(failed) + ". Data was not touched.");
            return true;
        }

        /// <summary>The new build has run long enough: the upgrade stays.</summary>
        public static void ConfirmTrial(string dataDir, Action<string> log)
        {
            string p = Path.Combine(dataDir, PendingFile);
            if (!File.Exists(p)) return;
            TryDelete(p);
            log?.Invoke("Upgrade to " + Current + " confirmed.");
        }

        /// <summary>exe -> .prev, fresh -> exe. A running file can be renamed on Windows and Linux.</summary>
        private static void Swap(string exe, string fresh)
        {
            string prev = PrevPath, old = exe + ".old";
            TryDelete(old);
            File.Move(exe, old);
            try { File.Move(fresh, exe); }
            catch (Exception) { File.Move(old, exe); throw; }
            try { if (File.Exists(prev)) File.Delete(prev); File.Move(old, prev); } catch (Exception) { /* .old stays; harmless */ }
        }

        private static string SelfTest(string file, string dataDir, string tag)
        {
            var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("--selftest"); psi.ArgumentList.Add("--data"); psi.ArgumentList.Add(dataDir);
            using (var p = Process.Start(psi))
            {
                var output = p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(30000)) { try { p.Kill(); } catch (Exception) { } return "The new build did not finish its self-test: nothing was changed."; }
                if (p.ExitCode != 0) return "The new build failed its self-test (exit " + p.ExitCode + "): nothing was changed.";
                string text = output.Wait(5000) ? output.Result : "";
                if (text.IndexOf("selftest ok " + tag.TrimStart('v', 'V'), StringComparison.Ordinal) < 0) return "The new build reports a different version than " + tag + ": nothing was changed.";
                return null;
            }
        }

        private static byte[] Download(string url, long max)
        {
            using (var http = Http())
            {
                for (int hop = 0; hop < 5; hop++)
                {
                    var u = new Uri(url);
                    bool testHost = ApiBase.StartsWith("http://127.0.0.1") && u.Host == "127.0.0.1";
                    if (!testHost && (u.Scheme != "https" || !DownloadHosts.Contains(u.Host))) throw new Exception("refusing to download from " + u.Host);
                    using (var res = http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                    {
                        if ((int)res.StatusCode >= 300 && (int)res.StatusCode < 400 && res.Headers.Location != null) { url = new Uri(u, res.Headers.Location).ToString(); continue; }
                        res.EnsureSuccessStatusCode();
                        if (res.Content.Headers.ContentLength > max) throw new Exception("the file is too large");
                        using (var s = res.Content.ReadAsStream())
                        {
                            var ms = new MemoryStream(); var buf = new byte[81920]; int n;
                            while ((n = s.Read(buf, 0, buf.Length)) > 0) { ms.Write(buf, 0, n); if (ms.Length > max) throw new Exception("the file is too large"); }
                            return ms.ToArray();
                        }
                    }
                }
                throw new Exception("too many redirects");
            }
        }

        private static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch (Exception) { } }

        // -------------------------------------------------------------- restart

        /// <summary>After a swap: under systemd (INVOCATION_ID set) exit with 75 and let Restart= start the new file; otherwise
        /// start the new file ourselves, told to wait for this process to end before it opens the ports.</summary>
        public static int Restart()
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("INVOCATION_ID"))) return 75;
            var psi = new ProcessStartInfo(ExePath) { UseShellExecute = false };
            var args = Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--wait-pid") { i++; continue; }
                psi.ArgumentList.Add(args[i]);
            }
            psi.ArgumentList.Add("--wait-pid"); psi.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(psi);
            return 0;
        }
    }
}
