using System;
using System.Collections.Generic;
using Conjunction.Shared;

namespace Conjunction.Server
{
    /// <summary>
    /// Who each part came from (2026-12-06, undock custody): docking merges two players' ships into one vessel under one id;
    /// undocking makes a NEW vessel id for one half, written first by whoever simulates the pair. Without this the writer
    /// became that half's owner and custodian, and the other player could not fly their own ship back ("You may not fly").
    /// A part's persistentId survives docking and undocking, so the server remembers the first owner of every part and gives
    /// a split-off piece to the player most of its parts came from, with custody back to them when they are online.
    /// Kept in memory; rebuilt from the stored vessels at start (a pair docked across a restart counts as its owner's).
    /// </summary>
    public sealed partial class ServerHost
    {
        private struct PartHome { public string Owner; public Guid In; }
        private readonly Dictionary<uint, PartHome> _partHome = new Dictionary<uint, PartHome>();
        private bool _partHomeBuilt;

        private void BuildPartHomes()
        {
            if (_partHomeBuilt) return;
            _partHomeBuilt = true;
            foreach (var kv in _vessels)
                if (kv.Value.Blob != null) NoteParts(kv.Key, FactsOf(kv.Value), kv.Value.Owner);
        }

        /// <summary>After a write: parts seen for the first time belong to the vessel's owner; every part is now in this vessel.</summary>
        private void NoteParts(Guid vessel, VesselFacts f, string owner)
        {
            BuildPartHomes();
            if (f == null || string.IsNullOrEmpty(owner)) return;
            foreach (var id in f.PartIds)
            {
                PartHome h;
                if (_partHome.TryGetValue(id, out h)) { h.In = vessel; _partHome[id] = h; }
                else _partHome[id] = new PartHome { Owner = owner, In = vessel };
            }
        }

        /// <summary>A new vessel written by c: the owner most of its parts came from, when those parts were last in a vessel c
        /// flies, simulates or holds custody of (a split). Null when it is c's own or nothing is known.</summary>
        private string SplitOwner(Conn c, VesselFacts f)
        {
            BuildPartHomes();
            if (f == null || f.PartIds.Count == 0) return null;
            var votes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); int known = 0;
            foreach (var id in f.PartIds)
            {
                PartHome h;
                if (!_partHome.TryGetValue(id, out h)) continue;
                VesselRecord from;
                // Security: only parts of a vessel this writer really had in hand; else anyone could hand a junk vessel to another player.
                if (!_vessels.TryGetValue(h.In, out from) || !(FliesOrSimulates(c, h.In) || from.Custodian == c.Id || string.Equals(from.Owner, c.Name, StringComparison.OrdinalIgnoreCase))) continue;
                known++; int n; votes.TryGetValue(h.Owner, out n); votes[h.Owner] = n + 1;
            }
            string best = null; int most = 0;
            foreach (var kv in votes) if (kv.Value > most) { best = kv.Key; most = kv.Value; }
            if (best == null || most * 2 <= known || string.Equals(best, c.Name, StringComparison.OrdinalIgnoreCase)) return null;
            return best;
        }
    }
}
