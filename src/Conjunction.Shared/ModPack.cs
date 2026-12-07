using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using LiteNetLib.Utils;

namespace Conjunction.Shared
{
    /// <summary>
    /// A server's required mod list (M9): a CKAN metapackage (.ckan JSON, kind "metapackage") whose "depends" name each mod by
    /// its CKAN identifier and exact version. Mods are never hosted by the server: the launcher verifies the player's GameData
    /// against this and (later) drives CKAN, which downloads from each author's own host.
    /// </summary>
    public sealed class ModPack
    {
        public sealed class Dep { public string Id = ""; public string Version; } // Version null = any

        public string Name = "", KspVersion = "", Json = "";
        public readonly List<Dep> Depends = new List<Dep>();

        public Dep Find(string id)
        {
            foreach (var d in Depends) if (string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)) return d;
            return null;
        }

        private static readonly System.Text.RegularExpressions.Regex PinNameFirst = new System.Text.RegularExpressions.Regex(
            @"(\{[^{}]*""name""\s*:\s*""Conjunction""[^{}]*""version""\s*:\s*"")([^""]*)("")", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        private static readonly System.Text.RegularExpressions.Regex PinVersionFirst = new System.Text.RegularExpressions.Regex(
            @"(\{[^{}]*""version""\s*:\s*"")([^""]*)(""[^{}]*""name""\s*:\s*""Conjunction"")", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// The modpack's Conjunction pin moved to <paramref name="version"/>, the rest of the text untouched; null when there is
        /// no pinned Conjunction entry or it already names that version. An upgraded server must not keep asking for the old
        /// version (it would refuse every player on the new one: 0.12.1-b demo, 2026-12-07).
        /// </summary>
        public static string Repin(string json, string version)
        {
            if (json == null) return null;
            foreach (var re in new[] { PinNameFirst, PinVersionFirst })
            {
                var m = re.Match(json);
                if (!m.Success) continue;
                var g = m.Groups[2];
                if (g.Value == version) return null;
                return json.Substring(0, g.Index) + version + json.Substring(g.Index + g.Length);
            }
            return null;
        }

        /// <summary>Reads a .ckan metapackage. Throws FormatException on anything that is not one.</summary>
        public static ModPack Parse(string json)
        {
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) throw new FormatException("modpack: not a JSON object");
            var p = new ModPack { Json = json };
            p.Name = MiniJson.Str(root, "name") ?? MiniJson.Str(root, "identifier") ?? "";
            p.KspVersion = MiniJson.Str(root, "ksp_version") ?? MiniJson.Str(root, "ksp_version_max") ?? "";
            var deps = MiniJson.Arr(root, "depends");
            if (deps != null)
                foreach (var o in deps)
                {
                    // CKAN also allows { "any_of": [...] }: take its first choice (enough for verification).
                    object d = o;
                    var any = MiniJson.Arr(o, "any_of");
                    if (any != null && any.Count > 0) d = any[0];
                    string id = MiniJson.Str(d, "name");
                    if (string.IsNullOrEmpty(id)) continue;
                    string v = MiniJson.Str(d, "version") ?? MiniJson.Str(d, "min_version");
                    p.Depends.Add(new Dep { Id = id, Version = string.IsNullOrEmpty(v) ? null : v });
                }
            return p;
        }

        /// <summary>The pack a server publishes when its admin gave none: stock KSP plus Conjunction and its two requirements.</summary>
        public static string DefaultJson(string serverName)
        {
            var root = new Dictionary<string, object>
            {
                { "spec_version", "v1.18" },
                { "identifier", "conjunction-server-mods" },
                { "name", (string.IsNullOrEmpty(serverName) ? "Conjunction server" : serverName) + " mods" },
                { "abstract", "Mods required by this Conjunction server (stock: Conjunction and its requirements only)" },
                { "kind", "metapackage" },
                { "version", Protocol.ModVersion },
                { "license", "unknown" },
                { "ksp_version", "1.12.5" },
                { "depends", new List<object>
                    {
                        new Dictionary<string, object> { { "name", "Conjunction" }, { "version", Protocol.ModVersion } },
                        new Dictionary<string, object> { { "name", "Harmony2" } },
                        new Dictionary<string, object> { { "name", "ModuleManager" } },
                    } },
            };
            return MiniJson.Write(root);
        }

        public static byte[] Compress(string json)
        {
            using (var ms = new MemoryStream())
            {
                using (var z = new DeflateStream(ms, CompressionMode.Compress, true)) { var b = Encoding.UTF8.GetBytes(json); z.Write(b, 0, b.Length); }
                return ms.ToArray();
            }
        }

        public static string Decompress(byte[] data, int maxBytes = 1 << 20)
        {
            using (var z = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress))
            using (var o = new MemoryStream())
            {
                var buf = new byte[4096]; int n;
                while ((n = z.Read(buf, 0, buf.Length)) > 0) { o.Write(buf, 0, n); if (o.Length > maxBytes) throw new InvalidDataException("modpack too large"); }
                return Encoding.UTF8.GetString(o.ToArray());
            }
        }
    }

    /// <summary>
    /// Fetching a server's modpack before joining, without a connection: LiteNetLib unconnected messages, like ServerPing.
    /// The compressed pack is sent in pages; each request is padded to RequestSize and no reply is larger, so the server
    /// cannot be used to amplify traffic. Adds no connected message: protocol version unchanged.
    /// </summary>
    public static class ModPackQuery
    {
        public const int RequestSize = 1024;
        public const int MaxPages = 64; // 64 x ~1000 bytes compressed is far more than any real pack
        private const int Header = 4 + 8 + 2 + 2 + 4 + 4; // magic, token, page, pages, total length, chunk length prefix
        public const int PageBytes = RequestSize - Header;
        private static readonly byte[] Ask = { (byte)'C', (byte)'J', (byte)'M', (byte)'?' };
        private static readonly byte[] Answer = { (byte)'C', (byte)'J', (byte)'M', (byte)'!' };

        public sealed class Page { public long Token; public int Index, Count, Total; public byte[] Data; }

        public static byte[] Request(long token, int page)
        {
            var b = new byte[RequestSize];
            Array.Copy(Ask, b, 4);
            BitConverter.GetBytes(token).CopyTo(b, 4);
            BitConverter.GetBytes((ushort)page).CopyTo(b, 12);
            return b;
        }

        /// <summary>Server side: (token, page) of a valid request, or false.</summary>
        public static bool ReadRequest(NetDataReader r, out long token, out int page)
        {
            token = 0; page = 0;
            if (r.AvailableBytes != RequestSize) return false;
            var raw = r.RawData; int o = r.Position;
            for (int i = 0; i < 4; i++) if (raw[o + i] != Ask[i]) return false;
            token = BitConverter.ToInt64(raw, o + 4);
            page = BitConverter.ToUInt16(raw, o + 12);
            return true;
        }

        public static int PageCount(byte[] packed) { return Math.Max(1, (packed.Length + PageBytes - 1) / PageBytes); }

        /// <summary>Server side: writes page `page` of `packed` (false if out of range or the pack is too big to serve).</summary>
        public static bool WriteReply(NetDataWriter w, long token, int page, byte[] packed)
        {
            int count = PageCount(packed);
            if (count > MaxPages || page < 0 || page >= count) return false;
            int off = page * PageBytes, len = Math.Min(PageBytes, packed.Length - off);
            w.Reset();
            w.Put(Answer); w.Put(token); w.Put((ushort)page); w.Put((ushort)count); w.Put(packed.Length);
            w.PutBytesWithLength(packed, off, (ushort)len);
            return w.Length <= RequestSize;
        }

        public static Page ReadReply(NetDataReader r)
        {
            try
            {
                if (r.AvailableBytes < Header) return null;
                var raw = r.RawData; int o = r.Position;
                for (int i = 0; i < 4; i++) if (raw[o + i] != Answer[i]) return null;
                r.SkipBytes(4);
                var p = new Page { Token = r.GetLong(), Index = r.GetUShort(), Count = r.GetUShort(), Total = r.GetInt() };
                p.Data = r.GetBytesWithLength();
                if (p.Count < 1 || p.Count > MaxPages || p.Index >= p.Count || p.Total < 0 || p.Total > MaxPages * PageBytes) return null;
                return p;
            }
            catch (Exception) { return null; }
        }
    }
}
