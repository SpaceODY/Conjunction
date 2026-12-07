using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Conjunction.Shared
{
    /// <summary>
    /// "Official" badge: a short list of SpaceODY-run server identity keys, signed with a SpaceODY key pinned below.
    /// Served by the list service (GET /v1/official) so servers can be added or retired without a new build.
    /// A server counts as official only if its identity key (not its name) is on a list with a valid signature, and
    /// joining it still checks that key (ListingProof / the encrypted session), so a copied name or address gets no badge.
    /// Format (UTF-8, \n): CJOFFICIAL1 / issued &lt;unix&gt; / expires &lt;unix&gt; / server &lt;keyB64&gt; &lt;label&gt; ... / &lt;sigB64 over the lines above&gt;.
    /// The same rules live in services/serverlist/src/core.js (parseOfficial); change both together.
    /// </summary>
    public static class OfficialServers
    {
        public const string Magic = "CJOFFICIAL1";
        public const int MaxBytes = 16 * 1024, MaxServers = 32, MaxLabel = 48;

        /// <summary>
        /// Where launchers read the list, first to last. The file in the repo on main is the switch: listing no servers there
        /// (a signed list with no server lines) retires the demo, and launchers then show no demo card at all. The list service
        /// keeps a copy (used while the repo is private, or when GitHub is unreachable). Use the newest valid copy (Newest).
        /// </summary>
        public static readonly string[] Sources =
        {
            "https://raw.githubusercontent.com/SpaceODY/Conjunction/main/official/official-servers.txt",
            PublicList.DefaultUrl + "/v1/official",
        };

        /// <summary>The valid list with the latest issued time (so an old copy on one source can't bring a retired server back).</summary>
        public static List Newest(params List[] lists)
        {
            List best = null;
            foreach (var l in lists) if (l != null && (best == null || l.Issued > best.Issued)) best = l;
            return best;
        }

        /// <summary>Each source's text (null when it could not be fetched) parsed, and the newest valid one kept; null when none is valid.</summary>
        public static List ParseNewest(IEnumerable<string> texts, long nowUnix, string[] signers = null)
        {
            List best = null;
            foreach (var t in texts) { string err; var l = t == null ? null : Parse(t, nowUnix, out err, signers); best = Newest(best, l); }
            return best;
        }

        /// <summary>SpaceODY signing keys (Ed25519 public, base64). Primary + an offline spare, so losing one key never needs a client update.</summary>
        public static readonly string[] SignerKeys =
        {
            "aYg1IpKDOPgpZDKNLDN8YI6OkIjUbl+8p6UY4U/zkac=",
            "yWnbwySp5LnNvgO7pDG9nWYN3ZvS7YDw4+E7p+us9x4=",
        };

        public sealed class List
        {
            public long Issued, Expires;
            /// <summary>server identity key (base64) -> label shown with the badge.</summary>
            public readonly Dictionary<string, string> Servers = new Dictionary<string, string>(StringComparer.Ordinal);
            public bool IsOfficial(string keyB64) => keyB64 != null && Servers.ContainsKey(keyB64);
            public bool IsOfficial(byte[] key) => key != null && key.Length == 32 && Servers.ContainsKey(Convert.ToBase64String(key));
        }

        private static readonly Regex Num = new Regex(@"^\d{1,10}$", RegexOptions.CultureInvariant);

        /// <summary>Body to sign (no trailing newline). Labels are cleaned like server names.</summary>
        public static string Build(long issued, long expires, IEnumerable<KeyValuePair<string, string>> servers)
        {
            var sb = new StringBuilder(Magic).Append("\nissued ").Append(issued.ToString(CultureInfo.InvariantCulture))
                .Append("\nexpires ").Append(expires.ToString(CultureInfo.InvariantCulture));
            foreach (var s in servers)
            {
                string label = PublicList.CleanName(s.Value) ?? "Official server";
                if (label.Length > MaxLabel) label = label.Substring(0, MaxLabel);
                sb.Append("\nserver ").Append(s.Key).Append(' ').Append(label);
            }
            return sb.ToString();
        }

        public static string Sign(string body, byte[] seed) => body + "\n" + Convert.ToBase64String(Crypto.EdSign(seed, Encoding.UTF8.GetBytes(body)));

        /// <summary>Hostile input: returns null (and why) unless the text is well formed, signed by a pinned key and not expired.</summary>
        public static List Parse(string text, long nowUnix, out string error, string[] signers = null)
        {
            error = null; signers = signers ?? SignerKeys;
            if (string.IsNullOrEmpty(text) || text.Length > MaxBytes) { error = "missing or too large"; return null; }
            // 4 lines = a signed list with no servers (demo retired): valid, and official to nobody.
            var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            if (lines.Length < 4 || lines.Length > MaxServers + 4 || lines[0] != Magic) { error = "not an official-server list"; return null; }
            string body = string.Join("\n", lines, 0, lines.Length - 1);
            byte[] sig; try { sig = Convert.FromBase64String(lines[lines.Length - 1]); } catch (FormatException) { error = "bad signature"; return null; }
            bool ok = false;
            foreach (var k in signers)
            {
                byte[] pub; try { pub = Convert.FromBase64String(k); } catch (FormatException) { continue; }
                if (pub.Length == 32 && sig.Length == 64 && Crypto.EdVerify(pub, Encoding.UTF8.GetBytes(body), sig)) { ok = true; break; }
            }
            if (!ok) { error = "signature is not SpaceODY's"; return null; }
            var l = new List();
            if (!lines[1].StartsWith("issued ") || !Num.IsMatch(lines[1].Substring(7)) || !lines[2].StartsWith("expires ") || !Num.IsMatch(lines[2].Substring(8)))
            { error = "bad dates"; return null; }
            l.Issued = long.Parse(lines[1].Substring(7), CultureInfo.InvariantCulture);
            l.Expires = long.Parse(lines[2].Substring(8), CultureInfo.InvariantCulture);
            if (nowUnix > l.Expires) { error = "expired"; return null; }
            if (l.Issued > nowUnix + 86400) { error = "issued in the future"; return null; }
            for (int i = 3; i < lines.Length - 1; i++)
            {
                var p = lines[i].Split(new[] { ' ' }, 3);
                if (p.Length < 2 || p[0] != "server") { error = "bad line " + (i + 1); return null; }
                byte[] key; try { key = Convert.FromBase64String(p[1]); } catch (FormatException) { error = "bad key"; return null; }
                if (key.Length != 32) { error = "bad key"; return null; }
                string label = p.Length > 2 ? PublicList.CleanName(p[2]) : null;
                l.Servers[p[1]] = label == null ? "Official server" : (label.Length > MaxLabel ? label.Substring(0, MaxLabel) : label);
            }
            return l;
        }

        /// <summary>
        /// Names only official servers may carry on the public list: "official" or "spaceody", ignoring case, spaces and
        /// punctuation. Kept minimal on purpose; the badge, not the name, is what players should trust.
        /// </summary>
        public static bool ReservedName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            var sb = new StringBuilder(name.Length);
            // Fullwidth forms (U+FF01-FF5E) folded by hand: the server runs with invariant globalization, where Normalize
            // leaves them as they are (found by the test suite on Windows, 2026-12-06).
            var folded = new StringBuilder(name.Length);
            foreach (char c in name) folded.Append(c >= (char)0xFF01 && c <= (char)0xFF5E ? (char)(c - 0xFEE0) : c);
            string n; try { n = folded.ToString().Normalize(NormalizationForm.FormKD).ToLowerInvariant(); } catch (ArgumentException) { return true; }
            foreach (char c in n)
                if (c >= 'a' && c <= 'z' || c >= '0' && c <= '9') sb.Append(c == '0' ? 'o' : c);
            string s = sb.ToString();
            return s.Contains("official") || s.Contains("spaceody");
        }
    }
}
