using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Conjunction.Shared
{
    /// <summary>
    /// One-use ticket from the launcher to the game (M9). The launcher writes GameData/Conjunction/PluginData/launch.cfg and
    /// starts KSP_x64.exe with "-conj-server host:port -conj-launch &lt;token&gt;". The plugin accepts the launch only when the
    /// token and server on the command line match the file and it has not expired, then deletes the file.
    /// The password never goes on the command line (other programs can read process arguments).
    /// This is a "start from the launcher" gate, not security: anyone can write the file.
    /// </summary>
    public sealed class LaunchTicket
    {
        public const string FileName = "launch.cfg";
        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30); // KSP can take minutes to load on a busy PC

        public string Token = "", Server = "", Name = "", Password = "";
        public long ExpiresUnix;
        /// <summary>The server's identity key (base64), when the launcher knows it (public list, or saved from it): the game pins it
        /// before the first connect, so a different server at that address is refused. Empty: trust on first use.</summary>
        public string Key = "";
        /// <summary>The server is listed with NAT punch-through: the game asks the public list to open the path first (needs Key).</summary>
        public bool Punch;

        /// <summary>Key as 32 bytes, or null when absent or malformed.</summary>
        public byte[] KeyBytes()
        {
            try { var b = Convert.FromBase64String(Key ?? ""); return b.Length == 32 ? b : null; } catch (Exception) { return null; }
        }

        public static string PathIn(string kspDir) { return Path.Combine(kspDir, "GameData", "Conjunction", "PluginData", FileName); }

        public static string NewToken()
        {
            var b = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            var s = new StringBuilder(32);
            foreach (var x in b) s.Append(x.ToString("x2"));
            return s.ToString();
        }

        public static long NowUnix() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        private static string Clean(string s) { return (s ?? "").Replace("\r", "").Replace("\n", ""); }

        public string Write()
        {
            return "token=" + Clean(Token) + "\nserver=" + Clean(Server) + "\nname=" + Clean(Name) + "\npassword=" + Clean(Password)
                 + "\nexpires=" + ExpiresUnix + "\n"
                 + (Clean(Key).Length > 0 ? "key=" + Clean(Key) + "\n" : "") + (Punch ? "punch=1\n" : "");
        }

        public static LaunchTicket Read(string text)
        {
            var t = new LaunchTicket();
            foreach (var raw in (text ?? "").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1);
                switch (k)
                {
                    case "token": t.Token = v.Trim(); break;
                    case "server": t.Server = v.Trim(); break;
                    case "name": t.Name = v.Trim(); break;
                    case "password": t.Password = v; break;
                    case "expires": long.TryParse(v.Trim(), out t.ExpiresUnix); break;
                    case "key": t.Key = v.Trim(); break;
                    case "punch": t.Punch = v.Trim() == "1"; break;
                }
            }
            return t;
        }

        /// <summary>Null when the launch is good, else why not (shown to the player).</summary>
        public static string Validate(LaunchTicket t, string argToken, string argServer, long nowUnix)
        {
            if (string.IsNullOrEmpty(argToken) || string.IsNullOrEmpty(argServer)) return "KSP was not started by the Conjunction launcher.";
            if (t == null) return "The launch ticket is missing (was KSP started twice from one launch?).";
            if (t.Token.Length < 32 || !FixedEquals(t.Token, argToken)) return "The launch ticket does not match this start.";
            if (!string.Equals(t.Server, argServer, StringComparison.OrdinalIgnoreCase)) return "The launch ticket is for another server.";
            if (nowUnix > t.ExpiresUnix) return "The launch ticket has expired.";
            return null;
        }

        private static bool FixedEquals(string a, string b)
        {
            if (a.Length != b.Length) return false;
            int d = 0; for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }

        /// <summary>Splits "host:port" / "[v6]:port" / "host" (default port).</summary>
        public static bool ParseAddress(string text, out string host, out int port)
        {
            host = ""; port = Protocol.DefaultPort;
            string t = (text ?? "").Trim();
            if (t.Length == 0) return false;
            // security: the address ends up on KSP's command line, so nothing that could end or split an argument
            foreach (char ch in t) if (ch <= ' ' || ch == '"' || ch == '\'' || ch == '\\' || ch == '/' || ch == 0x7f || char.IsWhiteSpace(ch) || char.IsControl(ch)) return false;
            int c = t.LastIndexOf(':');
            if (t.StartsWith("[") && t.Contains("]"))
            {
                int e = t.IndexOf(']');
                if (e + 1 < t.Length)
                {
                    if (t[e + 1] != ':' || !int.TryParse(t.Substring(e + 2), out port) || port < 1 || port > 65535) return false;
                }
                t = t.Substring(1, e - 1);
            }
            else if (c > 0 && t.IndexOf(':') == c) // one colon: host:port (IPv6 without brackets is taken as a bare host)
            {
                if (!int.TryParse(t.Substring(c + 1), out port) || port < 1 || port > 65535) return false;
                t = t.Substring(0, c);
            }
            host = t;
            return host.Length > 0 && host.Length <= 253;
        }

        public static string FormatAddress(string host, int port)
        {
            string h = host.IndexOf(':') >= 0 ? "[" + host + "]" : host;
            return h + ":" + port;
        }
    }
}
