using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Conjunction.Shared;
using LiteNetLib;

namespace Conjunction.Server
{
    /// <summary>
    /// Opt-in player diagnostics (Shared/Diagnostics.cs, diagnostics.md). Off unless Config.Diagnostics; games send only to
    /// servers on the signed official list. Each upload is unpacked with a size cap, scrubbed again, and kept as
    /// diagnostics/&lt;diagnostics id&gt;/&lt;utc&gt;-&lt;kind&gt;-&lt;bytes&gt;.txt.gz. The id is a hash of the identity key, never a name.
    /// Limits: per connection (UploadEverySeconds, UploadBurst), per player per UTC day (MaxPlayerBytesPerDay), whole store
    /// (DiagnosticsMaxMB). Files older than DiagnosticsDays (at most 30) are deleted hourly. A delete request is always
    /// honoured, also with Diagnostics off. Not in backups or upgrade copies (DataVersion.NotData).
    /// </summary>
    public partial class ServerHost
    {
        public string DiagDir => Path.Combine(_dir, "diagnostics");
        private long _diagStoreBytes = -1, _nextDiagPruneUs;
        private int _diagStored, _diagRefused;
        private readonly HashSet<string> _diagDeleteLater = new HashSet<string>(); // delete requests a held-open file stopped
        public int DiagStored => _diagStored;
        public int DiagRefused => _diagRefused;
        /// <summary>Tests: pretend this many seconds passed for per-connection limits.</summary>
        public static int DiagEverySeconds = Diagnostics.UploadEverySeconds;
        /// <summary>Tests: a smaller per-player daily cap.</summary>
        public static int DiagDailyBytes = Diagnostics.MaxPlayerBytesPerDay;

        private int DiagDays => Math.Max(1, Math.Min(Diagnostics.RetentionDays, Config.DiagnosticsDays));
        private long DiagMaxBytes => Math.Max(1, Config.DiagnosticsMaxMB) * 1024L * 1024L;

        private void DiagReply(Conn c, DiagResult res, long value)
        {
            _writer.Reset(); Diagnostics.WriteReply(_writer, res, value);
            c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        private void HandleDiagUpload(Conn c, LiteNetLib.Utils.NetDataReader r)
        {
            if (c.Protocol < Diagnostics.FirstProtocol) return;
            string kind; var packed = Diagnostics.ReadUpload(r, out kind);
            if (!Config.Diagnostics) { DiagReply(c, DiagResult.Off, 0); return; }
            string id = Diagnostics.IdFor(c.Key);
            if (packed == null || id.Length == 0) { _diagRefused++; DiagReply(c, DiagResult.Bad, 0); return; }

            // per connection: a token every DiagEverySeconds, at most UploadBurst saved up
            long now = MonoClock.NowUs;
            double perUs = 1.0 / (Math.Max(1, DiagEverySeconds) * 1e6);
            c.DiagTokens = Math.Min(Diagnostics.UploadBurst, c.DiagTokens + (c.DiagUs == 0 ? 0 : (now - c.DiagUs) * perUs)); c.DiagUs = now;
            if (c.DiagTokens < 1) { _diagRefused++; DiagReply(c, DiagResult.Limited, (long)Math.Ceiling((1 - c.DiagTokens) / perUs / 1e6)); return; }
            c.DiagTokens -= 1;

            string text = Diagnostics.Unpack(packed);
            if (text == null) { _diagRefused++; DiagReply(c, DiagResult.Bad, 0); return; }
            text = Diagnostics.ServerScrub(text);
            byte[] utf8 = Encoding.UTF8.GetBytes(text);

            try
            {
                string dir = Path.Combine(DiagDir, id);
                DateTime utc = DateTime.UtcNow;
                long today = TodayBytes(dir, utc);
                if (today + utf8.Length > DiagDailyBytes)
                { _diagRefused++; DiagReply(c, DiagResult.Limited, (long)(utc.Date.AddDays(1) - utc).TotalSeconds + 1); return; }
                if (_diagStoreBytes < 0) _diagStoreBytes = FolderBytes(DiagDir);
                byte[] gz = Gzip(utf8);
                if (_diagStoreBytes + gz.Length > DiagMaxBytes)
                {
                    _diagRefused++;
                    if (_diagRefused == 1 || _diagRefused % 100 == 0) Log("Diagnostics store full (" + Config.DiagnosticsMaxMB + " MB): upload refused");
                    DiagReply(c, DiagResult.Full, 0); return;
                }
                Directory.CreateDirectory(dir);
                string name = utc.ToString("yyyyMMdd-HHmmss-fff") + "-" + kind + "-" + utf8.Length + ".txt.gz";
                string path = Path.Combine(dir, name), tmp = path + ".tmp";
                File.WriteAllBytes(tmp, gz); File.Move(tmp, path, true);
                _diagStoreBytes += gz.Length; _diagStored++;
                DiagReply(c, DiagResult.Stored, FolderBytes(dir));
            }
            catch (Exception e) { Log("ERROR storing diagnostics: " + e.Message); DiagReply(c, DiagResult.Bad, 0); }
        }

        private void HandleDiagDelete(Conn c)
        {
            if (c.Protocol < Diagnostics.FirstProtocol) return;
            int n = DeleteDiagnostics(c.Key);
            Log("A player deleted their diagnostics (" + n + " file(s))");
            DiagReply(c, DiagResult.Deleted, n);
        }

        /// <summary>Deletes everything filed under this identity key. Returns the files deleted. Also from Forget player.</summary>
        public int DeleteDiagnostics(string playerKeyB64)
        {
            string id = Diagnostics.IdFor(playerKeyB64);
            if (!Diagnostics.IsId(id)) return 0;
            string dir = Path.Combine(DiagDir, id);
            if (!Directory.Exists(dir)) return 0;
            // file by file, so the count is what was really deleted; a folder that cannot go yet (held open) is removed by the prune
            int n = 0, left = 0;
            foreach (var f in Directory.GetFiles(dir)) { try { File.Delete(f); n++; } catch (Exception) { left++; } }
            try { Directory.Delete(dir, false); } catch (Exception) { }
            if (left > 0) _diagDeleteLater.Add(id);
            if (left > 0) Log("ERROR deleting diagnostics: " + left + " file(s) could not be deleted yet; the hourly prune retries");
            _diagStoreBytes = -1;
            return n;
        }

        /// <summary>Hourly from Tick: deletes files older than DiagnosticsDays and empty folders. Returns files deleted.</summary>
        public int PruneDiagnostics(DateTime utcNow)
        {
            if (!Directory.Exists(DiagDir)) return 0;
            int n = 0;
            foreach (var id in new List<string>(_diagDeleteLater))
            {
                string d = Path.Combine(DiagDir, id);
                try { if (Directory.Exists(d)) Directory.Delete(d, true); _diagDeleteLater.Remove(id); } catch (Exception) { }
            }
            DateTime cut = utcNow.AddDays(-DiagDays);
            foreach (var dir in Directory.GetDirectories(DiagDir))
            {
                try
                {
                    foreach (var f in Directory.GetFiles(dir))
                    {
                        DateTime when;
                        bool dated = TryFileTime(Path.GetFileName(f), out when);
                        if (!dated) when = File.GetLastWriteTimeUtc(f);
                        if (when < cut || f.EndsWith(".tmp", StringComparison.Ordinal)) { File.Delete(f); n++; }
                    }
                    if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
                }
                catch (Exception e) { Log("ERROR pruning diagnostics: " + e.Message); }
            }
            if (n > 0) { _diagStoreBytes = -1; Log("Diagnostics older than " + DiagDays + " days deleted: " + n + " file(s)"); }
            return n;
        }

        private void DiagTick(long now)
        {
            if (now < _nextDiagPruneUs) return;
            _nextDiagPruneUs = now + 3600L * 1000000L;
            try { PruneDiagnostics(DateTime.UtcNow); } catch (Exception e) { Log("ERROR pruning diagnostics: " + e.Message); }
        }

        internal static bool TryFileTime(string name, out DateTime utc)
        {
            utc = default(DateTime);
            return name.Length >= 19 && DateTime.TryParseExact(name.Substring(0, 19), "yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out utc);
        }

        // Unpacked bytes stored today (UTC), from the byte counts in the file names.
        private static long TodayBytes(string dir, DateTime utc)
        {
            if (!Directory.Exists(dir)) return 0;
            string day = utc.ToString("yyyyMMdd");
            long sum = 0;
            foreach (var f in Directory.GetFiles(dir, day + "-*.txt.gz"))
            {
                string n = Path.GetFileName(f); n = n.Substring(0, n.Length - ".txt.gz".Length);
                long b; if (long.TryParse(n.Substring(n.LastIndexOf('-') + 1), out b)) sum += b;
            }
            return sum;
        }

        private static long FolderBytes(string dir)
        {
            if (!Directory.Exists(dir)) return 0;
            long sum = 0;
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) { try { sum += new FileInfo(f).Length; } catch (Exception) { } }
            return sum;
        }

        private static byte[] Gzip(byte[] data)
        {
            using (var ms = new MemoryStream())
            {
                using (var z = new GZipStream(ms, CompressionLevel.Optimal, true)) z.Write(data, 0, data.Length);
                return ms.ToArray();
            }
        }
    }
}
