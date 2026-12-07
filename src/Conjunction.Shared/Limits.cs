using System;
using System.Collections.Generic;
using LiteNetLib.Utils;

namespace Conjunction.Shared
{
    /// <summary>
    /// Server anti-spam limits (docs: limits.md). The server decides them from its config ("auto" = strict on a public
    /// server, generous on a private one) and enforces them where a vessel first appears on the server; clients get them
    /// (trailing block of MsgType.Progress) only to refuse a launch before it spawns, with the same wording. 0 = no limit.
    /// </summary>
    public sealed class LimitSet
    {
        public int PartsPerVessel, VesselsPerPlayer, PartsPerPlayer, PartsTotal, Launches, LaunchWindowSeconds, DebrisMinutes;
        public bool AntiExploit;
        /// <summary>KSP terrain detail every player uses while connected: 0 = each player's own choice, else TerrainPresets[n].
        /// Lower detail builds a coarser ground collider (a few cm at the KSC, more on hills), so a landed vessel sits at a
        /// different height for the physics owner than for its pilot.</summary>
        public int TerrainDetail;
        public static readonly string[] TerrainPresets = { "", "Low", "Default", "High" };
        public string TerrainPreset => TerrainDetail > 0 && TerrainDetail < TerrainPresets.Length ? TerrainPresets[TerrainDetail] : "";
        /// <summary>Colliders that mods add to the ground (scatter rocks, trees: Parallax and the like) stay on while connected.
        /// Off (the default) turns them off for every player, since a player without the mod would fly through a rock the
        /// physics owner hits. On only when every player runs the same mod with the same collision settings.</summary>
        public bool ModTerrainColliders;
        /// <summary>Ships that other players are flying are solid (true, the default). Off: you pass through them (no bumps,
        /// no hand-over lag from a bump); empty and base-anchored ships stay solid, docking ports still capture.
        /// Absent from older servers: on.</summary>
        public bool VesselCollisions = true;
        public static int TerrainIndex(string name)
        {
            for (int i = 1; i < TerrainPresets.Length; i++) if (string.Equals(TerrainPresets[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            return 0;
        }

        /// <summary>Public-server defaults (auto). Reasons in limits.md "Chosen numbers".</summary>
        public static LimitSet PublicDefaults() => new LimitSet { PartsPerVessel = 300, VesselsPerPlayer = 25, PartsPerPlayer = 1500, PartsTotal = 8000,
            Launches = 3, LaunchWindowSeconds = 120, DebrisMinutes = 5, AntiExploit = true, TerrainDetail = 3 };
        /// <summary>Private-server defaults (auto): only the old safety cap on vessels per player.</summary>
        public static LimitSet PrivateDefaults() => new LimitSet { VesselsPerPlayer = 500, LaunchWindowSeconds = 120, TerrainDetail = 3 };

        private const ushort Fields = 11;
        public void Write(NetDataWriter w)
        {
            w.Put(Fields);
            w.Put(PartsPerVessel); w.Put(VesselsPerPlayer); w.Put(PartsPerPlayer); w.Put(PartsTotal);
            w.Put(Launches); w.Put(LaunchWindowSeconds); w.Put(DebrisMinutes); w.Put(AntiExploit ? 1 : 0); w.Put(TerrainDetail); w.Put(ModTerrainColliders ? 1 : 0); w.Put(VesselCollisions ? 1 : 0);
        }

        /// <summary>Reads the block if present (an older server sends none: null). Unknown later fields are skipped.</summary>
        public static LimitSet Read(NetDataReader r)
        {
            if (r.AvailableBytes < 2) return null;
            int n = r.GetUShort(); if (n > 64 || r.AvailableBytes < n * 4) return null;
            var v = new int[n]; for (int i = 0; i < n; i++) v[i] = r.GetInt();
            int at(int i) => i < n ? Math.Max(0, v[i]) : 0;
            return new LimitSet { PartsPerVessel = at(0), VesselsPerPlayer = at(1), PartsPerPlayer = at(2), PartsTotal = at(3), Launches = at(4),
                LaunchWindowSeconds = at(5), DebrisMinutes = at(6), AntiExploit = at(7) != 0, TerrainDetail = Math.Min(at(8), TerrainPresets.Length - 1),
                ModTerrainColliders = at(9) != 0, VesselCollisions = n <= 10 || v[10] != 0 };
        }

        public override string ToString() =>
            "parts/vessel " + Show(PartsPerVessel) + ", vessels/player " + Show(VesselsPerPlayer) + ", parts/player " + Show(PartsPerPlayer) +
            ", parts in all " + Show(PartsTotal) + ", launches " + (Launches > 0 ? Launches + " per " + LaunchWindowSeconds + " s" : "no limit") +
            ", debris " + (DebrisMinutes > 0 ? "removed " + DebrisMinutes + " min after nobody has it loaded" : "kept") + ", anti-exploit " + (AntiExploit ? "on" : "off")
            + ", terrain detail " + (TerrainDetail > 0 ? TerrainPreset : "player's choice") + ", mod ground colliders " + (ModTerrainColliders ? "on" : "off") + ", collisions with players' ships " + (VesselCollisions ? "on" : "off");
        private static string Show(int n) => n > 0 ? n.ToString() : "no limit";
    }

    /// <summary>What the limits need to know about one vessel, read from its ConfigNode text (one pass, no allocation per line).</summary>
    public sealed class VesselFacts
    {
        public int Parts, Crew;
        public string Type = "", Sit = "";
        /// <summary>NaN / Infinity in the ORBIT node or the vessel's position (lat, lon, alt): a broken vessel (a wreck's NaN orbit
        /// crashed another game and credited escape milestones, 2026-12-06). Never stored nor relayed.</summary>
        public bool NonFinite;
        public HashSet<string> PartNames = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>Each part's persistentId (stable through docking and undocking): who a split-off piece came from.</summary>
        public List<uint> PartIds = new List<uint>();

        public bool IsDebris => Type == "Debris";
        /// <summary>A kerbal on EVA, a flag, an asteroid / comet: never counted as one of a player's vessels.</summary>
        public bool Exempt => Type == "EVA" || Type == "Flag" || Type == "SpaceObject" || Type == "DeployedScienceController" || Type == "DeployedSciencePart" || Type == "DeployedGroundPart";
        /// <summary>Fresh from the VAB / SPH / launch-site dialog: on the pad or runway, not yet moved.</summary>
        public bool IsLaunch => Sit == "PRELAUNCH";

        /// <summary>Scans "VESSEL { type = .., sit = .., PART { name = .. } .. }". Robust to a missing root name.</summary>
        public static VesselFacts Scan(string text)
        {
            var f = new VesselFacts(); var uids = new List<uint>();
            if (string.IsNullOrEmpty(text)) return f;
            int depth = 0, i = 0, n = text.Length; string pending = null; bool inPart = false, inOrbit = false; int partDepth = -1;
            while (i < n)
            {
                int end = text.IndexOf('\n', i); if (end < 0) end = n;
                int a = i, b = end; while (a < b && char.IsWhiteSpace(text[a])) a++; while (b > a && char.IsWhiteSpace(text[b - 1])) b--;
                i = end + 1;
                if (a == b) continue;
                char c0 = text[a];
                if (c0 == '{') { depth++; if (pending == "PART" && depth == 2) { inPart = true; partDepth = depth; f.Parts++; } else if (pending == "ORBIT" && depth == 2) inOrbit = true; pending = null; continue; }
                if (c0 == '}') { if (inPart && depth == partDepth) inPart = false; if (depth == 2) inOrbit = false; depth--; pending = null; continue; }
                int eq = text.IndexOf('=', a, b - a);
                if (eq < 0) { pending = text.Substring(a, b - a); continue; }
                pending = null;
                int ke = eq; while (ke > a && char.IsWhiteSpace(text[ke - 1])) ke--;
                int vs = eq + 1; while (vs < b && char.IsWhiteSpace(text[vs])) vs++;
                int klen = ke - a;
                if (depth == 1 && klen == 4 && string.CompareOrdinal(text, a, "type", 0, 4) == 0) f.Type = text.Substring(vs, b - vs);
                else if (depth == 1 && klen == 3 && string.CompareOrdinal(text, a, "sit", 0, 3) == 0) f.Sit = text.Substring(vs, b - vs);
                else if (inPart && depth == partDepth && klen == 4 && string.CompareOrdinal(text, a, "name", 0, 4) == 0) f.PartNames.Add(text.Substring(vs, b - vs));
                else if (inPart && depth == partDepth && klen == 4 && string.CompareOrdinal(text, a, "crew", 0, 4) == 0 && vs < b) f.Crew++;
                else if (inPart && depth == partDepth && klen == 12 && string.CompareOrdinal(text, a, "persistentId", 0, 12) == 0) { uint pid; if (uint.TryParse(text.Substring(vs, b - vs), out pid)) f.PartIds.Add(pid); }
                else if (inPart && depth == partDepth && klen == 3 && string.CompareOrdinal(text, a, "uid", 0, 3) == 0) { uint fid; if (uint.TryParse(text.Substring(vs, b - vs), out fid)) uids.Add(fid); }
                else if ((inOrbit && depth == 2 || depth == 1 && klen == 3 && (string.CompareOrdinal(text, a, "lat", 0, 3) == 0 || string.CompareOrdinal(text, a, "lon", 0, 3) == 0 || string.CompareOrdinal(text, a, "alt", 0, 3) == 0))
                         && NotFinite(text, vs, b)) f.NonFinite = true;
            }
            // Part identity for undock ownership: the flight id (uid), random per launch and kept through docking. persistentId
            // comes from the craft file and is made unique per game only: two players launching the same craft share them
            // (2026-12-07, dock20), and a game loading a copy may renumber them.
            if (uids.Count == f.Parts && uids.Count > 0) f.PartIds = uids;
            return f;
        }

        /// <summary>"NaN", "Infinity", "-Infinity" (invariant culture output) or the infinity sign.</summary>
        private static bool NotFinite(string t, int a, int b)
        {
            if (a < b && (t[a] == '-' || t[a] == '+')) a++;
            int len = b - a;
            return len == 3 && string.Compare(t, a, "NaN", 0, 3, StringComparison.OrdinalIgnoreCase) == 0
                || len == 8 && string.Compare(t, a, "Infinity", 0, 8, StringComparison.OrdinalIgnoreCase) == 0
                || len >= 1 && t[a] == (char)0x221E;
        }
    }

    /// <summary>The limit rules themselves: pure, so the server, the client's launch check and the tests agree word for word.</summary>
    public static class LimitRules
    {
        /// <summary>What the server knows about the owner when a vessel first appears.</summary>
        public struct Usage
        {
            public int Vessels;          // counted vessels the owner has (no debris, EVA, flags, asteroids)
            public int Parts;            // parts in all the owner's vessels (debris not counted)
            public int TotalParts;       // parts on the whole server, debris included
            public int LaunchesInWindow; // launches by the owner in the last LaunchWindowSeconds
            public int WaitSeconds;      // until the oldest of those leaves the window
            public int SplitSlack;       // parts of the vessel the sender flies: a piece that separates from it was already counted
        }

        /// <summary>null = allowed; otherwise the sentence the player sees. launch = it starts on the pad / runway.</summary>
        public static string CheckNew(LimitSet l, int parts, bool debris, bool exempt, bool launch, Usage u, string name)
        {
            if (l == null) return null;
            if (l.PartsTotal > 0 && u.TotalParts + parts > l.PartsTotal)
                return debris ? "The server is at its part limit (" + l.PartsTotal + "): the debris was not kept"
                              : "The server is at its part limit (" + u.TotalParts + " of " + l.PartsTotal + " parts in all): " + Thing(launch, name) + " was not " + (launch ? "launched" : "kept");
            if (debris || exempt) return null;
            if (launch && l.PartsPerVessel > 0 && parts > l.PartsPerVessel)
                return name + " has " + parts + " parts; this server allows " + l.PartsPerVessel + " per vessel at launch";
            if (l.VesselsPerPlayer > 0 && u.Vessels >= l.VesselsPerPlayer)
                return "You have " + u.Vessels + " of " + l.VesselsPerPlayer + " vessels: recover or terminate one to " + (launch ? "launch" : "keep " + name);
            int budget = l.PartsPerPlayer + (launch ? 0 : u.SplitSlack);
            if (l.PartsPerPlayer > 0 && u.Parts + parts > budget)
                return "You have " + u.Parts + " of " + l.PartsPerPlayer + " parts in your vessels: " + Thing(launch, name) + " (" + parts + ") does not fit; recover or terminate something first";
            if (launch && l.Launches > 0 && u.LaunchesInWindow >= l.Launches)
                return "Launch limit: " + l.Launches + " launches per " + Duration(l.LaunchWindowSeconds) + " on this server; launch again in " + Duration(Math.Max(1, u.WaitSeconds));
            return null;
        }

        /// <summary>A vessel already on the server got bigger. Docking explains it (credit = parts of vessels the writer just
        /// merged away); a few parts (EVA construction) are always fine. null = allowed.</summary>
        public static string CheckGrowth(LimitSet l, int oldParts, int newParts, int ownerPartsAfter, int dockCredit)
        {
            if (l == null || newParts <= oldParts) return null;
            int growth = newParts - oldParts;
            if (growth <= GrowthSlack || growth <= dockCredit + GrowthSlack) return null;
            bool overVessel = l.PartsPerVessel > 0 && newParts > l.PartsPerVessel;
            bool overPlayer = l.PartsPerPlayer > 0 && ownerPartsAfter > l.PartsPerPlayer;
            if (!overVessel && !overPlayer) return null;
            return "grew by " + growth + " parts (" + oldParts + " -> " + newParts + ") with no docking to explain it";
        }
        public const int GrowthSlack = 8;

        private static string Thing(bool launch, string name) => launch ? name : name;

        public static string Duration(int s) => s < 120 ? s + " s" : (s % 60 == 0 ? s / 60 + " min" : (s / 60) + " min " + (s % 60) + " s");
    }

    /// <summary>
    /// Quick anti-exploit (design.md 5d): a vessel state that moves further than its own speed allows in the elapsed universe
    /// time. Only flagged to the admin, never acted on. Positions are body-centred (orbital) or lat/lon/alt (surface), so the
    /// floating origin and Krakensbane never show up here; a body change, a surface/orbital switch or time going backwards
    /// resets the baseline instead of flagging.
    /// </summary>
    public static class TeleportCheck
    {
        /// <summary>Stock body radii by flightGlobalsIndex (m). Others (planet packs): surface states are not checked.</summary>
        public static readonly double[] StockRadius = { 261600000, 600000, 200000, 60000, 250000, 700000, 320000, 130000, 6000000, 500000, 300000, 65000, 600000, 13000, 44000, 138000, 210000 };
        public const double SlackMetres = 2000, SpeedFactor = 2.0, MinSpeed = 50;

        /// <summary>Metres moved beyond what is possible, or 0. dt = universe seconds between the two states.</summary>
        public static double Excess(VesselState a, VesselState b)
        {
            if (a.Body != b.Body || a.Surface != b.Surface) return 0;
            double dt = b.UT - a.UT;
            if (!(dt > 0) || dt > 86400 * 30) return 0;
            double dist, va, vb;
            if (!a.Surface)
            {
                dist = Len(b.Px - a.Px, b.Py - a.Py, b.Pz - a.Pz);
                va = Len(a.Vx, a.Vy, a.Vz); vb = Len(b.Vx, b.Vy, b.Vz);
            }
            else
            {
                if (a.Body < 0 || a.Body >= StockRadius.Length) return 0;
                double r = StockRadius[a.Body] + Math.Max(0, Math.Min(a.Pz, b.Pz));
                double la1 = a.Px * Math.PI / 180, la2 = b.Px * Math.PI / 180, dlo = (b.Py - a.Py) * Math.PI / 180;
                double cos = Math.Sin(la1) * Math.Sin(la2) + Math.Cos(la1) * Math.Cos(la2) * Math.Cos(dlo);
                double ang = Math.Acos(Math.Max(-1, Math.Min(1, cos)));
                double dh = b.Pz - a.Pz;
                dist = Math.Sqrt(ang * r * ang * r + dh * dh);
                va = Len(a.Vx, a.Vy, a.Vz); vb = Len(b.Vx, b.Vy, b.Vz);
            }
            double allowed = Math.Max(MinSpeed, Math.Max(va, vb)) * SpeedFactor * dt + SlackMetres;
            return dist > allowed ? dist - allowed : 0;
        }

        private static double Len(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);
    }

    /// <summary>MsgType.Reference payload (before deflate): {"parts": [names], "techs": {id: science cost}}. The client compresses
    /// with Ionic (raw DEFLATE), the server inflates with a cap.</summary>
    public sealed class ReferenceData
    {
        public const int MaxBytes = 512 * 1024, MaxInflated = 4 * 1024 * 1024;
        public List<string> Parts = new List<string>();
        public Dictionary<string, int> Techs = new Dictionary<string, int>(StringComparer.Ordinal);

        public string ToJson()
        {
            var t = new Dictionary<string, object>(); foreach (var kv in Techs) t[kv.Key] = kv.Value;
            return MiniJson.Write(new Dictionary<string, object> { { "parts", new List<object>(Parts) }, { "techs", t } });
        }

        public static ReferenceData FromJson(string json)
        {
            var o = MiniJson.Parse(json); var rd = new ReferenceData();
            var p = MiniJson.Arr(o, "parts"); if (p != null) foreach (var x in p) if (x is string s && s.Length > 0 && s.Length <= 128) rd.Parts.Add(s);
            var t = MiniJson.Obj(o, "techs");
            if (t != null) foreach (var kv in t) { try { int c = Convert.ToInt32(kv.Value, System.Globalization.CultureInfo.InvariantCulture); if (c >= 0 && kv.Key.Length <= 64) rd.Techs[kv.Key] = c; } catch (Exception) { } }
            return rd;
        }
    }
}
