using System;
using Conjunction.Shared;

namespace Conjunction.Server
{
    /// <summary>
    /// Repair cap for the desync digest and the server's NaN / Infinity guard (persistence.md "Repair cap", limits.md).
    /// Seen 2026-12-06: after a runway collision 9 wrecks stayed on the server at FLYING; stock destroyed them in every game
    /// that loaded them and nobody reported it, so every digest re-sent them, forever.
    /// </summary>
    public sealed partial class ServerHost
    {
        /// <summary>Digests in a row that may lack a vessel before the server stops re-sending it to that player.</summary>
        public static int MissingRepairLimit = 3;
        private long _repairGiveUps, _nonFinite;
        public long RepairGiveUps => _repairGiveUps;
        public long NonFiniteRefusals => _nonFinite;
        private readonly System.Collections.Generic.Dictionary<string, long> _nonFiniteLogUs = new System.Collections.Generic.Dictionary<string, long>(StringComparer.Ordinal);

        /// <summary>
        /// Player c's game lost vessel v again after MissingRepairLimit repairs. Nobody flies it, no crew, and no other player in
        /// the universe who can see it holds it either: it is gone everywhere, so it is removed (as the debris cleanup does).
        /// Otherwise it is only no longer re-sent to c until it changes.
        /// </summary>
        private void GiveUpRepair(Conn c, VesselRecord v)
        {
            var id = v.Blob.Id; var f = FactsOf(v);
            bool heldElsewhere = false;
            foreach (var o in _conns.Values)
                if (o != c && o.InUniverse && Visible(o, v) && !o.Missing.ContainsKey(id)) { heldElsewhere = true; break; }
            _repairGiveUps++;
            if (ControllerOf(id) == null && f.Crew == 0 && !f.Exempt && !heldElsewhere)
            {
                Log("Repair cap: '" + v.Blob.Name + "' " + id.ToString("N").Substring(0, 8) + " (" + (f.Type.Length > 0 ? f.Type : "?") + ", " + f.Sit + ", no crew) kept vanishing in "
                    + c.Name + "'s game (" + (c.Missing.TryGetValue(id, out int n) ? n : 0) + " digests) and nobody holds it: removed");
                bool counted = !f.IsDebris;
                RemoveDebris(v);
                if (counted) UsageChanged(v.Owner);
                foreach (var o in _conns.Values) { o.Missing.Remove(id); o.GaveUp.Remove(id); }
                _limitCounts.TryGetValue("repair-removed", out int k); _limitCounts["repair-removed"] = k + 1;
                return;
            }
            c.GaveUp[id] = v.Blob.ChangedUT;
            Log("Repair cap: '" + v.Blob.Name + "' " + id.ToString("N").Substring(0, 8) + " kept vanishing in " + c.Name + "'s game: no longer re-sent to them until it changes ("
                + (ControllerOf(id) != null ? "flown" : f.Crew > 0 ? f.Crew + " crew" : f.Exempt ? f.Type : "held by another player") + ")");
        }

        /// <summary>NaN / Infinity from a client: refused by the caller; logged at most once a minute per player and kind.</summary>
        private void NonFinite(Conn c, string what)
        {
            _nonFinite++;
            string key = c.Name + "|" + what; long now = MonoClock.NowUs;
            if (_nonFiniteLogUs.TryGetValue(key, out long last) && now - last < 60000000) return;
            if (_nonFiniteLogUs.Count > 1000) _nonFiniteLogUs.Clear();
            _nonFiniteLogUs[key] = now;
            Log(c.Name + " sent NaN / Infinity: " + what + "; refused");
        }

        /// <summary>A crewless vessel nobody flies at FLYING is doomed in any game that loads it (stock destroys vessels on rails
        /// in thick air): the debris cleanup takes it like debris.</summary>
        private static bool CleanedLikeDebris(VesselFacts f) => f.IsDebris || (!f.Exempt && f.Crew == 0 && f.Sit == "FLYING");
    }
}
