using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using LiteNetLib.Utils;

namespace Conjunction.Shared
{
    /// <summary>What the server said about a diagnostics upload or delete request (DiagReply).</summary>
    public enum DiagResult : byte
    {
        Stored = 1,     // kept; Value = bytes this player has stored here now
        Off = 2,        // this server does not collect diagnostics (the default for every server)
        Limited = 3,    // too often or over the daily cap; Value = seconds to wait
        Full = 4,       // the server's diagnostics store is full; try again tomorrow
        Bad = 5,        // malformed, too big, or not text
        Deleted = 6,    // everything this player sent was deleted; Value = files deleted
    }

    /// <summary>
    /// Opt-in diagnostics (docs/conjunction/diagnostics.md, PRIVACY.md). A player who says yes sends Conjunction's own KSP.log
    /// lines and the detailed trace, scrubbed on the PC (IssueReport.Scrub) and again on the server, to SpaceODY's official
    /// servers only: the game sends nothing unless the server's verified identity key is on the signed official list
    /// (OfficialServers), and a server keeps nothing unless its host turned Diagnostics on. Off by default on both sides.
    /// Stored under the player's diagnostics id (a hash of their identity key, never their name), deleted after RetentionDays,
    /// and on request (DiagDelete). Protocol 19: older peers never see these messages (both sides check the agreed protocol).
    /// </summary>
    public static class Diagnostics
    {
        public const ushort FirstProtocol = 19;
        public const byte Format = 1;
        /// <summary>Kinds of upload. Anything else is refused.</summary>
        public const string KindLog = "log", KindTrace = "trace";
        public const int MaxCompressed = 96 * 1024;          // one upload on the wire
        public const int MaxText = 768 * 1024;               // one upload unpacked (deflate bomb guard)
        public const int MaxPlayerBytesPerDay = 6 * 1024 * 1024; // stored per player per UTC day (unpacked text)
        public const long DefaultStoreMB = 512;              // whole store; uploads refused (Full) beyond it
        public const int RetentionDays = 30;
        public const int UploadEverySeconds = 20, UploadBurst = 4; // per connection
        public const int ClientSendEverySeconds = 300;       // the game sends at most this often (and once when leaving)
        public const int ClientMaxLinesPerUpload = 6000;

        /// <summary>The id a player's uploads are filed under: 16 hex of SHA-256 over their identity key. Shown to the player
        /// (Options, Privacy) so they can quote it in a bug report; it does not reveal the key or the name.</summary>
        public static string IdFor(string playerKeyB64)
        {
            if (string.IsNullOrEmpty(playerKeyB64)) return "";
            return Hashing.Sha256Hex("conjunction-diag-v1:" + playerKeyB64).Substring(0, 16);
        }
        public static string IdFor(byte[] playerKey) { return playerKey == null || playerKey.Length == 0 ? "" : IdFor(Convert.ToBase64String(playerKey)); }

        public static bool IsId(string s)
        {
            if (s == null || s.Length != 16) return false;
            foreach (char ch in s) if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f'))) return false;
            return true;
        }

        /// <summary>The game may upload only to a server whose identity key (as verified in the key exchange) is on a valid
        /// signed official list. No list (manual install, launcher never fetched it) = never.</summary>
        public static bool MaySendTo(byte[] verifiedServerKey, OfficialServers.List official, long nowUnix)
        {
            return verifiedServerKey != null && verifiedServerKey.Length == 32 && official != null
                && nowUnix <= official.Expires && official.IsOfficial(verifiedServerKey);
        }

        /// <summary>Where the launcher leaves the signed official list for the game (next to the launch ticket).</summary>
        public const string OfficialFileName = "official-servers.txt";
        public static string OfficialFileIn(string kspDir) { return Path.Combine(kspDir, "GameData", "Conjunction", "PluginData", OfficialFileName); }

        /// <summary>The signed list text as the game read it: valid and unexpired, else null.</summary>
        public static OfficialServers.List ReadOfficial(string text, long nowUnix, string[] signers = null)
        {
            if (string.IsNullOrEmpty(text) || text.Length > OfficialServers.MaxBytes) return null;
            string err; return OfficialServers.Parse(text, nowUnix, out err, signers);
        }

        public static bool KnownKind(string k) { return k == KindLog || k == KindTrace; }

        // ---- wire (protocol 19) ----
        /// <summary>C->S DiagUpload: format, kind, int length + deflated UTF-8 text.</summary>
        public static void WriteUpload(NetDataWriter w, string kind, byte[] deflated)
        {
            w.Put((byte)MsgType.DiagUpload); w.Put(Format); w.Put(kind); w.Put(deflated.Length); w.Put(deflated);
        }

        /// <summary>Null when malformed or over the limits.</summary>
        public static byte[] ReadUpload(NetDataReader r, out string kind)
        {
            kind = null;
            try
            {
                if (r.GetByte() != Format) return null;
                kind = r.GetString(16);
                int n = r.GetInt();
                if (!KnownKind(kind) || n <= 0 || n > MaxCompressed || n > r.AvailableBytes) return null;
                var b = new byte[n]; r.GetBytes(b, n);
                return b;
            }
            catch (Exception) { return null; }
        }

        public static void WriteReply(NetDataWriter w, DiagResult res, long value)
        {
            w.Put((byte)MsgType.DiagReply); w.Put((byte)res); w.Put(value);
        }

        public static byte[] Pack(string text)
        {
            using (var ms = new MemoryStream())
            {
                using (var z = new DeflateStream(ms, CompressionMode.Compress, true)) { var b = Encoding.UTF8.GetBytes(text ?? ""); z.Write(b, 0, b.Length); }
                return ms.ToArray();
            }
        }

        /// <summary>Unpacked text, or null when it is not deflate, unpacks past maxBytes, or is not plain UTF-8 text.</summary>
        public static string Unpack(byte[] data, int maxBytes = MaxText)
        {
            try
            {
                using (var z = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress))
                using (var o = new MemoryStream())
                {
                    var buf = new byte[8192]; int n;
                    while ((n = z.Read(buf, 0, buf.Length)) > 0) { o.Write(buf, 0, n); if (o.Length > maxBytes) return null; }
                    string s = new UTF8Encoding(false, true).GetString(o.ToArray());
                    foreach (char ch in s) if (ch < 32 && ch != '\n' && ch != '\r' && ch != '\t') return null;
                    return s;
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// Conjunction's own lines from KSP.log text: lines tagged "[Conjunction]", and an exception with its stack only when
        /// the exception or its stack names Conjunction (other mods' errors stay on the PC). At most maxLines, newest kept.
        /// </summary>
        public static List<string> OwnLines(IList<string> lines, int maxLines)
        {
            var keep = new List<string>();
            for (int i = 0; i < lines.Count; i++)
            {
                string l = lines[i];
                if (l.IndexOf("[Conjunction]", StringComparison.Ordinal) >= 0) { keep.Add(l); continue; }
                if (l.IndexOf("Exception", StringComparison.Ordinal) < 0) continue;
                int end = i + 1; // the stack: following lines up to 8, until the next log entry ("[LOG ...", "[EXC ...")
                while (end < lines.Count && end < i + 9 && !lines[end].StartsWith("[", StringComparison.Ordinal)) end++;
                bool ours = false;
                for (int j = i; j < end; j++) if (lines[j].IndexOf("Conjunction", StringComparison.Ordinal) >= 0) { ours = true; break; }
                if (!ours) continue;
                for (int j = i; j < end; j++) keep.Add(lines[j]);
                i = end - 1;
            }
            if (keep.Count > maxLines) keep.RemoveRange(0, keep.Count - maxLines);
            return keep;
        }

        /// <summary>Server side, second pass: the scrubber again with no names known (addresses, e-mails, user folders, tokens).</summary>
        public static string ServerScrub(string text) { return IssueReport.Scrub(text, null); }

        public static string ResultText(DiagResult r, long value)
        {
            switch (r)
            {
                case DiagResult.Stored: return "Diagnostics sent.";
                case DiagResult.Off: return "This server does not collect diagnostics.";
                case DiagResult.Limited: return "Diagnostics: sending too often, waiting " + value + " s.";
                case DiagResult.Full: return "Diagnostics: the server's store is full today; nothing was kept.";
                case DiagResult.Bad: return "Diagnostics: the server refused an upload.";
                case DiagResult.Deleted: return "Your diagnostics on this server were deleted (" + value + " file(s)).";
                default: return "";
            }
        }
    }
}
