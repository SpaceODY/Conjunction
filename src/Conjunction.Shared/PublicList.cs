using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Conjunction.Shared
{
    /// <summary>
    /// Public server list (services/serverlist). One record = text lines signed by the server's identity key, so the
    /// list service only relays: it cannot forge or edit a server's entry, and the launcher checks every signature itself.
    /// Everything here treats list data as hostile: hard caps, strict character rules, no URLs anywhere in a record.
    /// The same rules live in services/serverlist/src/core.js; change both together.
    /// </summary>
    public static class PublicList
    {
        public const string Magic = "CJLIST1", DelMagic = "CJLIST1-DEL", ListMagic = "CJLIST1-LIST";
        public const string DefaultUrl = "https://conjunction-list.spaceody.workers.dev"; // set when the Worker is deployed
        public const int MaxListBytes = 512 * 1024, MaxEntries = 1000, MaxName = 48, MaxMods = 24;
        public const int HeartbeatSeconds = 240, FreshSeconds = 900;
        public static readonly string[] Modes = { "career", "science", "sandbox" };

        public sealed class Entry
        {
            public byte[] Key;            // server identity key (Ed25519, 32 bytes): pin this when joining from the list
            public string KeyB64, Host;   // Host = where to connect (the list's address when the server announced "auto")
            public bool AutoAddress;      // true: address came from the list service, not signed by the server
            public int Port, Players, Max, Protocol;
            public string Name, Mode, Version;
            public bool Password;
            public bool Punch;            // reachable through NAT punch-through (NatPunch.cs): connect with a PunchPlan
            public string[] Mods = new string[0];
            public long SignedUnix;
            public int SecondsSinceHeartbeat;
            public string Fingerprint => Crypto.Fingerprint(Key);
        }

        // ------------------------------------------------------------------ validation (mirror of core.js)

        private static readonly Regex HostName = new Regex(@"^(?=.{1,253}$)([A-Za-z0-9]([A-Za-z0-9\-]{0,61}[A-Za-z0-9])?)(\.[A-Za-z0-9]([A-Za-z0-9\-]{0,61}[A-Za-z0-9])?)+$", RegexOptions.CultureInvariant);
        private static readonly Regex ModId = new Regex(@"^[A-Za-z0-9_.\-]{1,40}$", RegexOptions.CultureInvariant);
        private static readonly Regex VersionRx = new Regex(@"^[0-9A-Za-z.\-+]{1,24}$", RegexOptions.CultureInvariant);
        private static readonly Regex Digits = new Regex(@"^\d{1,10}$", RegexOptions.CultureInvariant);
        private static readonly Regex V4 = new Regex(@"^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$", RegexOptions.CultureInvariant);

        /// <summary>Printable names only; control, bidi-override, zero-width, tag and markup characters make the name invalid.</summary>
        public static string CleanName(string s)
        {
            if (s == null) return null;
            try { s = s.Normalize(NormalizationForm.FormC).Trim(); } catch (ArgumentException) { return null; }
            if (s.Length == 0) return null;
            int points = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return null;
                    int cp = char.ConvertToUtf32(c, s[i + 1]); i++;
                    if (cp >= 0xE0000 && cp <= 0xE007F) return null;
                }
                else if (char.IsLowSurrogate(c)) return null;
                else if (c <= 0x1F || (c >= 0x7F && c <= 0x9F) || (c >= 0x200B && c <= 0x200F) || (c >= 0x202A && c <= 0x202E) ||
                         (c >= 0x2060 && c <= 0x206F) || c == 0xFEFF || (c >= 0xFFF9 && c <= 0xFFFB) || c == '<' || c == '>' || c == '{' || c == '}' || c == '\\')
                    return null;
                if (++points > MaxName) return null;
            }
            return s;
        }

        public static bool IsNonPublicIp(string s)
        {
            var m = V4.Match(s ?? "");
            if (m.Success)
            {
                int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value);
                for (int g = 1; g <= 4; g++) if (int.Parse(m.Groups[g].Value) > 255) return true;
                return a == 0 || a == 10 || a == 127 || a >= 224 || (a == 100 && b >= 64 && b <= 127) || (a == 169 && b == 254) ||
                       (a == 172 && b >= 16 && b <= 31) || (a == 192 && b == 168) || (a == 192 && b == 0) || (a == 198 && (b == 18 || b == 19));
            }
            if (s != null && s.Contains(":"))
            {
                string l = s.ToLowerInvariant();
                return l == "::" || l == "::1" || l.StartsWith("fc") || l.StartsWith("fd") || l.StartsWith("fe8") || l.StartsWith("fe9") ||
                       l.StartsWith("fea") || l.StartsWith("feb") || l.StartsWith("ff") || l.StartsWith("::ffff:");
            }
            return false;
        }

        public static bool ValidHost(string s)
        {
            if (s == null || s.Length > 253) return false;
            if (V4.IsMatch(s)) return !IsNonPublicIp(s);
            if (s.Contains(":")) return s.Length <= 39 && Regex.IsMatch(s, "^[0-9a-fA-F:]+$") && !IsNonPublicIp(s);
            if (!HostName.IsMatch(s)) return false;
            string l = s.ToLowerInvariant();
            return !(l == "localhost" || l.EndsWith(".localhost") || l.EndsWith(".local") || l.EndsWith(".internal") || l.EndsWith(".lan") ||
                     l.EndsWith(".home.arpa") || Regex.IsMatch(l, @"^\d+(\.\d+)*$"));
        }

        private static bool Int(string s, long lo, long hi, out long v)
        {
            v = 0;
            return s != null && Digits.IsMatch(s) && long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out v) && v >= lo && v <= hi;
        }

        private static byte[] B64(string s, int len)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 128) return null;
            try { var b = Convert.FromBase64String(s); return b.Length == len ? b : null; } catch (FormatException) { return null; }
        }

        // ------------------------------------------------------------------ server side: build signed messages

        /// <summary>The 14 signed lines of an announcement. host: a public host name / IP, or "auto" = the address the list sees.</summary>
        public static string BuildSigned(byte[] serverPub, string host, int port, string name, int players, int max, string mode,
                                         string version, int protocol, bool password, IList<string> mods, long unix, bool punch = false)
        {
            var ms = new List<string>();
            if (mods != null) foreach (var m in mods) { if (ms.Count >= MaxMods) break; if (m != null && ModId.IsMatch(m)) ms.Add(m); }
            string n = CleanName(name) ?? "Conjunction server";
            return string.Join("\n", Magic, Convert.ToBase64String(serverPub), host, port.ToString(CultureInfo.InvariantCulture), n,
                Math.Min(players, max).ToString(CultureInfo.InvariantCulture), max.ToString(CultureInfo.InvariantCulture), mode, version,
                protocol.ToString(CultureInfo.InvariantCulture), password ? "1" : "0", string.Join(",", ms), punch ? "1" : "0", unix.ToString(CultureInfo.InvariantCulture));
        }

        public static string SignBody(string signed, byte[] seed) { return signed + "\n" + Convert.ToBase64String(Crypto.EdSign(seed, Encoding.UTF8.GetBytes(signed))); }

        public static string BuildRemove(byte[] serverPub, byte[] seed, long unix)
        {
            string s = DelMagic + "\n" + Convert.ToBase64String(serverPub) + "\n" + unix.ToString(CultureInfo.InvariantCulture);
            return SignBody(s, seed);
        }

        /// <summary>Checks a record the way the list service does; null error = would be accepted (used before sending).</summary>
        public static Entry ParseSigned(string signed, out string error)
        {
            error = null;
            if (signed == null || signed.Length > 2048) { error = "too large"; return null; }
            var L = signed.Split('\n');
            if (L.Length != 14 || L[0] != Magic) { error = "bad format"; return null; }
            var e = new Entry { KeyB64 = L[1], Key = B64(L[1], 32) };
            if (e.Key == null) { error = "bad key"; return null; }
            e.AutoAddress = L[2] == "auto";
            if (!e.AutoAddress && !ValidHost(L[2])) { error = "bad address"; return null; }
            e.Host = e.AutoAddress ? null : L[2];
            long port, pl, mx, pr, ts;
            if (!Int(L[3], 1, 65535, out port)) { error = "bad port"; return null; }
            e.Name = CleanName(L[4]);
            if (e.Name == null) { error = "bad name"; return null; }
            if (!Int(L[5], 0, 999, out pl) || !Int(L[6], 1, 999, out mx) || pl > mx) { error = "bad player count"; return null; }
            if (Array.IndexOf(Modes, L[7]) < 0 || !VersionRx.IsMatch(L[8]) || !Int(L[9], 1, 65535, out pr) || (L[10] != "0" && L[10] != "1") ||
                (L[12] != "0" && L[12] != "1") || !Int(L[13], 1, 4102444800, out ts)) { error = "bad field"; return null; }
            var mods = L[11].Length == 0 ? new string[0] : L[11].Split(',');
            if (mods.Length > MaxMods) { error = "bad mod list"; return null; }
            foreach (var m in mods) if (!ModId.IsMatch(m)) { error = "bad mod list"; return null; }
            e.Port = (int)port; e.Players = (int)pl; e.Max = (int)mx; e.Mode = L[7]; e.Version = L[8]; e.Protocol = (int)pr;
            e.Password = L[10] == "1"; e.Punch = L[12] == "1"; e.Mods = mods; e.SignedUnix = ts;
            return e;
        }

        // ------------------------------------------------------------------ launcher side: read the list

        /// <summary>
        /// Parses GET /v1/servers. Rows that fail any check (size, format, signature, staleness, address) are dropped, never
        /// repaired. A row's address is only a claim: confirm it with <see cref="ListingProof"/> before showing it as verified.
        /// </summary>
        public static List<Entry> ParseList(string text, long nowUnix, out int dropped)
        {
            dropped = 0;
            var result = new List<Entry>();
            if (text == null || text.Length > MaxListBytes) return result;
            var lines = text.Split('\n');
            if (lines.Length == 0 || !lines[0].StartsWith(ListMagic + " ", StringComparison.Ordinal)) return result;
            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            var seenAddr = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length && result.Count < MaxEntries; i++)
            {
                if (lines[i].Length == 0) continue;
                var f = lines[i].Split('\t');
                Entry e = null;
                if (f.Length == 4 && f[0].Length <= 3000)
                {
                    string signed = null;
                    try { signed = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(f[0])); } catch (Exception) { }
                    string err; long age;
                    e = signed == null ? null : ParseSigned(signed, out err);
                    var sig = B64(f[1], 64);
                    if (e != null && (sig == null || !Crypto.EdVerify(e.Key, Encoding.UTF8.GetBytes(signed), sig))) e = null;
                    if (e != null && Math.Abs(nowUnix - e.SignedUnix) > FreshSeconds) e = null;
                    if (e != null && !ValidHost(f[2])) e = null;
                    if (e != null && !e.AutoAddress && !string.Equals(e.Host, f[2], StringComparison.OrdinalIgnoreCase)) e = null;
                    if (e != null)
                    {
                        if (Int(f[3], 0, 86400, out age)) { e.Host = f[2]; e.SecondsSinceHeartbeat = (int)age; }
                        else e = null;
                    }
                    if (e != null && (!seenKeys.Add(e.KeyB64) || !seenAddr.Add(e.Host + ":" + e.Port))) e = null;
                }
                if (e == null) dropped++; else result.Add(e);
            }
            return result;
        }
    }

    /// <summary>
    /// Proves a listed address is really run by the listed key: the launcher sends a random nonce over UDP to host:port and
    /// the server signs it. A listing that points at someone else's address never gets a valid answer, so the launcher hides
    /// it. The request is padded to be larger than the answer (no amplification), and the server rate-limits answers.
    /// </summary>
    public static class ListingProof
    {
        public static readonly byte[] AskMagic = { (byte)'C', (byte)'J', (byte)'V', (byte)'?' };
        public static readonly byte[] AnswerMagic = { (byte)'C', (byte)'J', (byte)'V', (byte)'!' };
        public const int NonceSize = 16, AskSize = 128, AnswerSize = 4 + NonceSize + 32 + 64; // 116

        private static byte[] Message(byte[] nonce)
        {
            var m = new byte[14 + NonceSize];
            Encoding.ASCII.GetBytes("CJLIST-VERIFY1").CopyTo(m, 0);
            Buffer.BlockCopy(nonce, 0, m, 14, NonceSize);
            return m;
        }

        public static byte[] Ask(out byte[] nonce)
        {
            nonce = Crypto.RandomBytes(NonceSize);
            var a = new byte[AskSize];
            Buffer.BlockCopy(AskMagic, 0, a, 0, 4);
            Buffer.BlockCopy(nonce, 0, a, 4, NonceSize);
            return a;
        }

        /// <summary>Server: answer to a valid ask, or null.</summary>
        public static byte[] Answer(byte[] ask, byte[] serverSeed, byte[] serverPub)
        {
            if (ask == null || ask.Length != AskSize) return null;
            for (int i = 0; i < 4; i++) if (ask[i] != AskMagic[i]) return null;
            var nonce = new byte[NonceSize]; Buffer.BlockCopy(ask, 4, nonce, 0, NonceSize);
            var r = new byte[AnswerSize];
            Buffer.BlockCopy(AnswerMagic, 0, r, 0, 4);
            Buffer.BlockCopy(nonce, 0, r, 4, NonceSize);
            Buffer.BlockCopy(serverPub, 0, r, 4 + NonceSize, 32);
            Buffer.BlockCopy(Crypto.EdSign(serverSeed, Message(nonce)), 0, r, 4 + NonceSize + 32, 64);
            return r;
        }

        /// <summary>Launcher: true when the answer is for our nonce and signed by the key the list named.</summary>
        public static bool Check(byte[] answer, byte[] nonce, byte[] expectedKey)
        {
            if (answer == null || answer.Length != AnswerSize || nonce == null || expectedKey == null || expectedKey.Length != 32) return false;
            for (int i = 0; i < 4; i++) if (answer[i] != AnswerMagic[i]) return false;
            for (int i = 0; i < NonceSize; i++) if (answer[4 + i] != nonce[i]) return false;
            var key = new byte[32]; Buffer.BlockCopy(answer, 4 + NonceSize, key, 0, 32);
            if (!Crypto.FixedTimeEquals(key, expectedKey)) return false;
            var sig = new byte[64]; Buffer.BlockCopy(answer, 4 + NonceSize + 32, sig, 0, 64);
            return Crypto.EdVerify(expectedKey, Message(nonce), sig);
        }
    }
}
