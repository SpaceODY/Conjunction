using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Conjunction.Shared;
using LiteNetLib;

namespace Conjunction.Server
{
    /// <summary>
    /// Anti-spam limits and the quick anti-exploit checks (limits.md). Everything is decided where a vessel FIRST appears on the
    /// server (a VesselUpdate for an id it does not hold), whatever made it: VAB / SPH launch, the KSC launch-site dialog, a
    /// split, a cheat spawn. A refused new vessel is removed from the sender's game (VesselRemove + RemoveKind.Refused) with
    /// the reason in their notices. Existing vessels: growth only with a docking to explain it, unknown parts never.
    /// Debris nobody has loaded is removed after DebrisMinutes.
    /// </summary>
    public sealed partial class ServerHost
    {
        public sealed class LimitEvent { public DateTime Utc; public string Player = "", Kind = "", Text = ""; }
        private readonly List<LimitEvent> _limitEvents = new List<LimitEvent>();
        private readonly Dictionary<string, long> _limitLogUs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _limitCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<long>> _launches = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<Guid> _refused = new HashSet<Guid>();
        private readonly HashSet<Guid> _purge = new HashSet<Guid>(); // debris removals: file deleted, only an empty marker kept
        private HashSet<string> _partSet; private int _partSetCount = -1;
        private long _nextDebrisUs;
        public const int RecentLimitEvents = 200;

        /// <summary>The limits in force: config values, -1 = this server's auto default (public: strict, private: generous).</summary>
        public LimitSet Limits
        {
            get
            {
                var c = Config; var a = c.Public ? LimitSet.PublicDefaults() : LimitSet.PrivateDefaults();
                int P(int v, int auto) => v < 0 ? auto : v;
                return new LimitSet
                {
                    PartsPerVessel = P(c.MaxPartsPerVessel, a.PartsPerVessel), VesselsPerPlayer = P(c.MaxVesselsPerPlayer, a.VesselsPerPlayer),
                    PartsPerPlayer = P(c.MaxPartsPerPlayer, a.PartsPerPlayer), PartsTotal = P(c.MaxPartsTotal, a.PartsTotal),
                    Launches = P(c.MaxLaunches, a.Launches), LaunchWindowSeconds = Math.Max(1, P(c.LaunchWindowSeconds, a.LaunchWindowSeconds)),
                    DebrisMinutes = P(c.DebrisMinutes, a.DebrisMinutes),
                    AntiExploit = c.AntiExploit == "on" || (c.AntiExploit != "off" && c.Public),
                    TerrainDetail = c.TerrainDetail == "any" ? 0 : LimitSet.TerrainIndex(c.TerrainDetail) > 0 ? LimitSet.TerrainIndex(c.TerrainDetail) : AutoTerrain(a.TerrainDetail),
                    ModTerrainColliders = c.ModTerrainColliders == "on" || (c.ModTerrainColliders != "off" && AutoDefault("ModTerrainColliders") == "on"),
                    VesselCollisions = c.VesselCollisions,
                };
            }
        }

        public IReadOnlyList<LimitEvent> LimitEvents => _limitEvents;

        /// <summary>For ownership transfer (planned, not built yet): null = the receiver has room for this vessel; otherwise the reason,
        /// for both players. Debris and exempt kinds always fit. Call this before changing an owner.</summary>
        public string TransferRefusal(string toPlayer, Guid vessel)
        {
            VesselRecord v; if (!_vessels.TryGetValue(vessel, out v)) return "No such vessel";
            var f = FactsOf(v); var l = Limits; var u = UsageOf(toPlayer);
            if (f.IsDebris || f.Exempt) return null;
            if (l.VesselsPerPlayer > 0 && u.Vessels >= l.VesselsPerPlayer) return toPlayer + " has " + u.Vessels + " of " + l.VesselsPerPlayer + " vessels: " + v.Blob.Name + " cannot be given to them";
            if (l.PartsPerPlayer > 0 && u.Parts + f.Parts > l.PartsPerPlayer) return toPlayer + " has " + u.Parts + " of " + l.PartsPerPlayer + " parts: " + v.Blob.Name + " (" + f.Parts + ") does not fit";
            return null;
        }

        /// <summary>A player's vessel went (recovered, terminated, removed by the admin): their launch check gets fresh counts.</summary>
        private void UsageChanged(string owner)
        {
            var c = string.IsNullOrEmpty(owner) ? null : OnlineByName(owner);
            if (c != null && c.InUniverse) SendProgress(c);
        }

        private string _limitsShown;
        /// <summary>After a settings change: players get the new limits (Progress carries them); the log says what is in force.</summary>
        public void LimitsChanged()
        {
            string now = Limits.ToString();
            if (now == _limitsShown) return;
            _limitsShown = now; Log("Limits: " + now);
            foreach (var c in _conns.Values) if (c.InUniverse) SendProgress(c);
        }
        public IReadOnlyDictionary<string, int> LimitCounts => _limitCounts;

        /// <summary>One line per limit hit or flag; the log gets at most one line per player and kind every 30 s.</summary>
        private void LimitHit(string player, string kind, string text)
        {
            int n; _limitCounts.TryGetValue(kind, out n); _limitCounts[kind] = n + 1;
            _limitEvents.Add(new LimitEvent { Utc = DateTime.UtcNow, Player = player ?? "", Kind = kind, Text = text });
            if (_limitEvents.Count > RecentLimitEvents) _limitEvents.RemoveAt(0);
            string key = player + "|" + kind; long now = MonoClock.NowUs, last;
            if (_limitLogUs.TryGetValue(key, out last) && now - last < 30000000) return;
            _limitLogUs[key] = now;
            Log("Limit [" + kind + "] " + player + ": " + text);
        }

        // ---------------------------------------------------------------- vessel facts

        private sealed class FactsCache { public VesselBlob Of; public VesselFacts Facts; }
        private readonly Dictionary<Guid, FactsCache> _facts = new Dictionary<Guid, FactsCache>();

        private VesselFacts FactsOf(VesselRecord rec)
        {
            if (rec.Blob == null) return new VesselFacts();
            FactsCache fc;
            if (_facts.TryGetValue(rec.Blob.Id, out fc) && fc.Of == rec.Blob) return fc.Facts;
            VesselFacts f;
            try { f = VesselFacts.Scan(VesselTools.Decode(rec.Blob.Data)); } catch (Exception) { f = new VesselFacts(); }
            _facts[rec.Blob.Id] = new FactsCache { Of = rec.Blob, Facts = f };
            return f;
        }
        private void RememberFacts(VesselBlob blob, VesselFacts f) { _facts[blob.Id] = new FactsCache { Of = blob, Facts = f }; }

        public LimitRules.Usage UsageOf(string player) => UsageOf(player, null);
        private LimitRules.Usage UsageOf(string player, Conn sender)
        {
            var u = new LimitRules.Usage();
            foreach (var v in _vessels.Values)
            {
                var f = FactsOf(v);
                u.TotalParts += f.Parts;
                if (f.IsDebris || !string.Equals(v.Owner, player, StringComparison.OrdinalIgnoreCase)) continue;
                u.Parts += f.Parts;
                if (!f.Exempt) u.Vessels++;
            }
            var l = Limits; long now = MonoClock.NowUs, window = l.LaunchWindowSeconds * 1000000L;
            List<long> times;
            if (_launches.TryGetValue(player, out times))
            {
                times.RemoveAll(t => now - t >= window);
                u.LaunchesInWindow = times.Count;
                if (times.Count > 0) u.WaitSeconds = (int)Math.Ceiling((times[0] + window - now) / 1e6);
            }
            VesselRecord flown;
            if (sender != null && sender.Controlling != Guid.Empty && _vessels.TryGetValue(sender.Controlling, out flown)) u.SplitSlack = FactsOf(flown).Parts;
            return u;
        }

        private HashSet<string> PartSet
        {
            get
            {
                if (Universe.PartNames.Count == 0) return null;
                if (_partSet == null || _partSetCount != Universe.PartNames.Count) { _partSet = new HashSet<string>(Universe.PartNames, StringComparer.Ordinal); _partSetCount = Universe.PartNames.Count; }
                return _partSet;
            }
        }

        /// <summary>Part names not in the reference part list (anti-exploit on, list known, PartsCheck refuse), else none.</summary>
        private List<string> UnknownParts(VesselFacts f)
        {
            var set = PartSet;
            if (set == null || Config.PartsCheck != "refuse" || !Limits.AntiExploit) return null;
            List<string> bad = null;
            foreach (var p in f.PartNames) if (!set.Contains(p)) (bad = bad ?? new List<string>()).Add(p);
            return bad;
        }

        // ---------------------------------------------------------------- the checks (called from VesselUpdate)

        /// <summary>A vessel the server does not hold yet. False = refused (already told the sender and removed it there).</summary>
        private bool AdmitNewVessel(Conn c, VesselBlob blob, VesselFacts f, string owner)
        {
            var l = Limits;
            var bad = UnknownParts(f);
            if (bad != null)
            {
                RefuseNew(c, blob, "unknown-part", blob.Name + " has parts this server does not have (" + string.Join(", ", bad.Take(3)) + "): not kept", true);
                return false;
            }
            if (_vessels.Count >= MaxVessels) { RefuseNew(c, blob, "server-vessels", "The server holds " + MaxVessels + " vessels, its most: " + blob.Name + " was not kept", !f.IsDebris); return false; }
            var u = UsageOf(owner, c);
            string why = LimitRules.CheckNew(l, f.Parts, f.IsDebris, f.Exempt, f.IsLaunch, u, blob.Name);
            if (why != null)
            {
                string kind = why.StartsWith("Launch limit") ? "launch-rate" : why.Contains("per vessel") ? "parts-per-vessel" : why.Contains(" vessels: ") ? "vessels"
                    : why.StartsWith("The server is at") ? (f.IsDebris ? "debris-budget" : "server-parts") : "player-parts";
                RefuseNew(c, blob, kind, why, !f.IsDebris);
                return false;
            }
            if (f.IsLaunch && !f.IsDebris && !f.Exempt)
            {
                List<long> times; if (!_launches.TryGetValue(owner, out times)) _launches[owner] = times = new List<long>();
                times.Add(MonoClock.NowUs);
            }
            return true;
        }

        private void RefuseNew(Conn c, VesselBlob blob, string kind, string why, bool tell)
        {
            if (_refused.Count > 20000) _refused.Clear();
            _refused.Add(blob.Id);
            SendRefusedRemove(c, blob.Id);
            LimitHit(c.Name, kind, why + " [" + blob.Id.ToString("N").Substring(0, 8) + "]");
            // Debris refusals are silent (staging would print one per piece); everything else says why, once per 3 s per kind.
            string key = c.Name + "|tell|" + kind; long now = MonoClock.NowUs, last;
            if (tell && (!_limitLogUs.TryGetValue(key, out last) || now - last > 3000000)) { _limitLogUs[key] = now; SendFeedTo(c, why, FeedKind.Alert); }
            if (c.InUniverse) SendProgress(c); // fresh counts and limits for the launch check
        }

        private void SendRefusedRemove(Conn c, Guid id)
        {
            _writer.Reset(); _writer.Put((byte)MsgType.VesselRemove); Wire.PutGuid(_writer, id); _writer.Put((byte)RemoveKind.Refused);
            c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>A write to a vessel the server holds. False = not stored (flagged); the next write after a docking passes.</summary>
        private bool AdmitWrite(Conn c, VesselRecord rec, VesselBlob blob, VesselFacts f)
        {
            var bad = UnknownParts(f);
            if (bad != null)
            {
                LimitHit(c.Name, "unknown-part", rec.Blob.Name + ": a write with parts this server does not have (" + string.Join(", ", bad.Take(3)) + ") refused");
                string key = c.Name + "|tell|unknown-part"; long t = MonoClock.NowUs, last;
                if (!_limitLogUs.TryGetValue(key, out last) || t - last > 30000000) { _limitLogUs[key] = t; SendFeedTo(c, rec.Blob.Name + " has parts this server does not have; your changes to it are not kept", FeedKind.Alert); }
                return false;
            }
            var old = FactsOf(rec);
            if (f.Parts <= old.Parts) return true;
            var l = Limits; long now = MonoClock.NowUs;
            if (now - c.DockCreditUs > 60000000) c.DockCredit = 0;
            int ownerAfter = UsageOf(rec.Owner).Parts - old.Parts + f.Parts;
            string why = LimitRules.CheckGrowth(l, old.Parts, f.Parts, ownerAfter, c.DockCredit);
            if (why != null) { LimitHit(c.Name, "growth", rec.Blob.Name + " " + why + ": write refused"); return false; }
            c.DockCredit = Math.Max(0, c.DockCredit - (f.Parts - old.Parts));
            return true;
        }

        /// <summary>The writer merged a vessel away (docking): its parts may turn up in the vessel it joined.</summary>
        private void DockCreditFor(Conn c, VesselRecord removed)
        {
            long now = MonoClock.NowUs;
            if (now - c.DockCreditUs > 60000000) c.DockCredit = 0;
            c.DockCredit = Math.Min(100000, c.DockCredit + FactsOf(removed).Parts); c.DockCreditUs = now;
        }

        // ---------------------------------------------------------------- debris

        /// <summary>Every 5 s: debris that nobody flies and nobody has written (has loaded) for DebrisMinutes goes.</summary>
        private void DebrisTick(long now)
        {
            if (now < _nextDebrisUs) return;
            _nextDebrisUs = now + 5000000;
            int minutes = Limits.DebrisMinutes;
            if (minutes <= 0) return;
            long life = minutes * 60000000L;
            List<VesselRecord> gone = null;
            foreach (var v in _vessels.Values)
            {
                if (!CleanedLikeDebris(FactsOf(v))) continue; // debris, or a crewless wreck left at FLYING (ServerHost.Repair.cs)
                if (v.LastWriteUs == 0) { v.LastWriteUs = now; continue; } // loaded from disk: its lifetime starts with this run
                if (now - v.LastWriteUs < life || ControllerOf(v.Blob.Id) != null) continue;
                (gone = gone ?? new List<VesselRecord>()).Add(v);
            }
            if (gone == null) return;
            foreach (var v in gone) { bool counted = !FactsOf(v).IsDebris; RemoveDebris(v); if (counted) UsageChanged(v.Owner); }
            Log("Debris cleanup: removed " + gone.Count + " piece(s) nobody had loaded for " + minutes + " min");
            _limitCounts.TryGetValue("debris-removed", out int n); _limitCounts["debris-removed"] = n + gone.Count;
        }

        private void RemoveDebris(VesselRecord v)
        {
            var id = v.Blob.Id;
            _vessels.Remove(id); _deletedVessels.Add(id); _purge.Add(id); _gone.Add(id); _facts.Remove(id);
            _writer.Reset(); _writer.Put((byte)MsgType.VesselRemove); Wire.PutGuid(_writer, id);
            RelayToUniverse(null);
        }

        /// <summary>Tests: write pending vessel files now.</summary>
        public void FlushNow() { FlushVessels(); }
        public int AdminLimitsReferenceParts() => Universe.PartNames.Count;

        /// <summary>Test / admin: run the debris sweep now.</summary>
        public void DebrisSweepNow() { _nextDebrisUs = 0; DebrisTick(MonoClock.NowUs); }
        /// <summary>Tests: pretend every vessel was last written this long ago.</summary>
        public void AgeVesselsForTest(long us) { foreach (var v in _vessels.Values) v.LastWriteUs = MonoClock.NowUs - us; }

        // ---------------------------------------------------------------- anti-exploit: reference data, research, teleports

        /// <summary>MsgType.Reference: the part names (must hash to the reference install's PartsHash) and tech costs of a player's
        /// game. The first matching report becomes the server's reference; later ones are ignored.</summary>
        private void OnReference(Conn c, byte[] data)
        {
            if (Universe.PartNames.Count > 0 || !Universe.HasReference) return;
            ReferenceData rd;
            try { rd = ReferenceData.FromJson(ModPack.Decompress(data, ReferenceData.MaxInflated)); } catch (Exception e) { Log("Reference data from " + c.Name + " unreadable: " + e.Message); return; }
            if (rd.Parts.Count == 0 || rd.Parts.Count > 50000) return;
            if (Hashing.PartsHash(rd.Parts) != Universe.PartsHash) { Log("Reference data from " + c.Name + " does not match the reference part list: ignored"); return; }
            Universe.PartNames = rd.Parts.Distinct(StringComparer.Ordinal).ToList();
            Universe.TechCosts = new Dictionary<string, int>(rd.Techs, StringComparer.Ordinal);
            _partSet = null; _universeDirty = true;
            Log("Reference part list (" + Universe.PartNames.Count + " parts) and tech tree (" + Universe.TechCosts.Count + " nodes) taken from " + c.Name + "'s game");
        }

        /// <summary>Anti-exploit: a Tech message is honoured only when that player paid the node's science just before
        /// (a Currency science spend for research). False = refused; the caller sends the nation's state back.</summary>
        private bool ResearchPaid(Conn c, string tech, int cost, out string why)
        {
            why = null;
            if (!Limits.AntiExploit) return true;
            int refCost; bool known = Universe.TechCosts.TryGetValue(tech, out refCost);
            if (Universe.TechCosts.Count > 0 && !known) { why = "unknown tech node " + tech; return false; }
            int need = known ? refCost : cost;
            if (need <= 0) return true; // the start node
            if (MonoClock.NowUs - c.ResearchCreditUs > 120000000) c.ResearchCredit = 0;
            if (c.ResearchCredit + 0.5 < need) { why = tech + " needs " + need + " science; " + c.ResearchCredit.ToString("F0") + " was paid"; return false; }
            c.ResearchCredit = Math.Max(0, c.ResearchCredit - need);
            return true;
        }

        /// <summary>Anti-exploit: the science a research spend just took (Currency kind 1, reason RnDTechResearch).</summary>
        public const int ReasonTechResearch = 16384; // TransactionReasons.RnDTechResearch (Assembly-CSharp 1.12.5)
        private void ResearchSpent(Conn c, double delta)
        {
            if (MonoClock.NowUs - c.ResearchCreditUs > 120000000) c.ResearchCredit = 0;
            c.ResearchCredit = Math.Min(1e7, c.ResearchCredit - delta); c.ResearchCreditUs = MonoClock.NowUs;
        }

        /// <summary>Anti-exploit: impossible jumps between two states of the same vessel are flagged (never acted on).</summary>
        private void CheckTeleport(Conn c, VesselState s)
        {
            if (!Limits.AntiExploit) return;
            VesselState prev;
            if (c.LastStates.TryGetValue(s.Vessel, out prev))
            {
                double ex = TeleportCheck.Excess(prev, s);
                if (ex > 0) LimitHit(c.Name, "teleport", NameOf(s.Vessel) + " moved " + (ex / 1000).ToString("F1") + " km further than its speed allows in " + (s.UT - prev.UT).ToString("F1") + " s");
            }
            if (c.LastStates.Count > 64 && !c.LastStates.ContainsKey(s.Vessel)) c.LastStates.Clear();
            c.LastStates[s.Vessel] = s;
        }

        public object AdminLimits()
        {
            var l = Limits; var per = new List<object>();
            foreach (var name in _vessels.Values.Select(v => v.Owner).Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(o => o, StringComparer.OrdinalIgnoreCase))
            {
                var u = UsageOf(name);
                per.Add(new { player = name, vessels = u.Vessels, parts = u.Parts, launches = u.LaunchesInWindow });
            }
            int total = 0, debris = 0, debrisParts = 0;
            foreach (var v in _vessels.Values) { var f = FactsOf(v); total += f.Parts; if (f.IsDebris) { debris++; debrisParts += f.Parts; } }
            return new
            {
                limits = l.ToString(), isPublic = Config.Public, totalParts = total, debris, debrisParts, referenceParts = Universe.PartNames.Count, referenceTechs = Universe.TechCosts.Count,
                counts = _limitCounts, players = per,
                recent = _limitEvents.AsEnumerable().Reverse().Take(50).Select(e => new { utc = e.Utc, player = e.Player, kind = e.Kind, text = e.Text }).ToList(),
            };
        }
    
        /// <summary>"auto" settings follow SpaceODY's mod compatibility data (ModCompat.Defaults), else the built-in value.</summary>
        private static string AutoDefault(string key) { lock (ModCompat.Sync) { string v; return ModCompat.Defaults.TryGetValue(key, out v) ? v : null; } }
        private static int AutoTerrain(int builtIn) { int i = LimitSet.TerrainIndex(AutoDefault("TerrainDetail") ?? ""); return i > 0 ? i : builtIn; }
    }
}
