using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Conjunction.Server
{
    /// <summary>
    /// Admin/debug helpers that look inside vessel blobs. Normal relaying never does this; these exist so the
    /// server operator can list and remove vessels, and so one player can test "another player's vessel"
    /// behaviour alone (clone / nudge act like a second player would).
    /// Blob format: raw DEFLATE (RFC 1951) of the UTF-8 ConfigNode text, as written by Ionic.Zlib in the plugin.
    /// </summary>
    public static class VesselTools
    {
        /// <summary>Inflates at most Wire.MaxInflatedBytes (or max): a bigger result throws InvalidDataException (a bomb).</summary>
        public static string Decode(byte[] blob, int max = Conjunction.Shared.Wire.MaxInflatedBytes)
        {
            using (var input = new DeflateStream(new MemoryStream(blob), CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                var buf = new byte[81920]; int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    if (output.Length + n > max) throw new InvalidDataException("inflates beyond " + max + " bytes");
                    output.Write(buf, 0, n);
                }
                return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
            }
        }

        /// <summary>A blob the server will store and relay: valid DEFLATE that inflates within the cap.</summary>
        public static bool Inflates(byte[] blob)
        {
            try { Decode(blob); return true; } catch (Exception) { return false; }
        }

        public static byte[] Encode(string text)
        {
            using (var output = new MemoryStream())
            {
                using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, true))
                {
                    var bytes = Encoding.UTF8.GetBytes(text);
                    deflate.Write(bytes, 0, bytes.Length);
                }
                return output.ToArray();
            }
        }

        /// <summary>Visits every "key = value" line with its node path (e.g. "VESSEL/ORBIT"); the callback may return a replacement line or null to drop it.</summary>
        private static string Rewrite(string text, Func<string, string, string, string, string> edit)
        {
            var path = new List<string>();
            var lines = text.Replace("\r", "").Split('\n');
            var sb = new StringBuilder(text.Length + 64);
            string pendingNode = null;
            foreach (var raw in lines)
            {
                string line = raw.Trim();
                if (line == "{") { path.Add(pendingNode ?? ""); pendingNode = null; sb.Append(raw).Append('\n'); continue; }
                if (line == "}") { if (path.Count > 0) path.RemoveAt(path.Count - 1); sb.Append(raw).Append('\n'); continue; }
                int eq = line.IndexOf('=');
                if (eq < 0) { pendingNode = line; sb.Append(raw).Append('\n'); continue; }
                string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                string indent = raw.Substring(0, raw.Length - raw.TrimStart().Length);
                string result = edit(string.Join("/", path), key, value, indent + key + " = " + value);
                if (result != null) sb.Append(result == "" ? raw : result).Append('\n');
            }
            return sb.ToString().TrimEnd('\n') + "\n";
        }

        /// <summary>First value of a vessel-level key (or "VESSEL/ORBIT" etc.), or null.</summary>
        public static string Get(string text, string nodePath, string key)
        {
            string found = null;
            Rewrite(text, (path, k, v, line) => { if (found == null && path == nodePath && k == key) found = v; return ""; });
            return found;
        }

        public static string Describe(string text)
        {
            int parts = 0, crew = 0;
            Rewrite(text, (path, k, v, line) => { if (path == "VESSEL/PART" && k == "name") parts++; if (path == "VESSEL/PART" && k == "crew") crew++; return ""; });
            return (Get(text, "VESSEL", "type") ?? "?") + ", " + (Get(text, "VESSEL", "sit") ?? "?") + ", " + parts + " parts, " + crew + " crew";
        }

        private static string Set(string line, string value) { return line.Substring(0, line.IndexOf('=') + 1) + " " + value; }

        /// <summary>
        /// A copy with a new identity: new vessel id, new part ids, no crew, and (when in orbit) moved ahead
        /// along the orbit so it is outside physics range of the original.
        /// </summary>
        public static string Clone(string text, Guid newId, string newName, Random rng)
        {
            var uidMap = new Dictionary<string, string>();
            Rewrite(text, (path, k, v, line) => { if (path == "VESSEL/PART" && k == "uid" && !uidMap.ContainsKey(v)) uidMap[v] = ((uint)rng.Next(1, int.MaxValue)).ToString(); return ""; });
            return Rewrite(text, (path, k, v, line) =>
            {
                if (path == "VESSEL")
                {
                    if (k == "pid") return Set(line, newId.ToString("N"));
                    if (k == "name") return Set(line, newName);
                    if (k == "persistentId") return Set(line, ((uint)rng.Next(1, int.MaxValue)).ToString());
                    if (k == "ref" && uidMap.ContainsKey(v)) return Set(line, uidMap[v]);
                }
                else if (path == "VESSEL/PART")
                {
                    if (k == "crew") return null;
                    if (k == "uid") return Set(line, uidMap[v]);
                    if (k == "persistentId") return Set(line, ((uint)rng.Next(1, int.MaxValue)).ToString());
                }
                else if (path == "VESSEL/ORBIT" && k == "MNA")
                {
                    double mna;
                    if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out mna))
                        return Set(line, (mna + 0.05).ToString("R", CultureInfo.InvariantCulture));
                }
                else if (k == "dockUId" && uidMap.ContainsKey(v)) return Set(line, uidMap[v]);
                return "";
            });
        }

        /// <summary>Raise the orbit by the given metres: what a remote player's burn looks like to everyone else.</summary>
        public static string Nudge(string text, double deltaSma)
        {
            return Rewrite(text, (path, k, v, line) =>
            {
                double sma;
                if (path == "VESSEL/ORBIT" && k == "SMA" && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out sma))
                    return Set(line, (sma + deltaSma).ToString("R", CultureInfo.InvariantCulture));
                return "";
            });
        }
    }
}
