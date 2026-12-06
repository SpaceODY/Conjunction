using System;
using System.Collections.Generic;
using LiteNetLib;
using Conjunction.Shared;

namespace Conjunction.Server
{
    public sealed partial class ServerHost
    {
        // Server-decided bubbles (BubblePlanner): twice a second, from the pilots' distance reports.
        public static long BubbleIntervalUs = 500000;
        public static long NearStaleUs = 3000000;
        private long _nextBubbleUs;
        public readonly BubblePlanner Bubbles = new BubblePlanner();
        private readonly Dictionary<long, long> _seamLogged = new Dictionary<long, long>();
        public int BubblePlans, BubbleSeams;

        private void PlanBubbles(long now)
        {
            var pilots = new List<BubblePlanner.Pilot>(); var byId = new Dictionary<int, Conn>();
            foreach (var c in _conns.Values)
            {
                if (!c.InUniverse || c.Controlling == Guid.Empty) { c.BubbleSent = -1; continue; }
                int rank = _simOrder.IndexOf(c.Id);
                var p = new BubblePlanner.Pilot { Id = c.Id, Rank = rank < 0 ? int.MaxValue : rank, DelegateTo = c.DelegateTo, Vessel = c.Controlling };
                if (now - c.NearUs < NearStaleUs) foreach (var kv in c.Near) p.Near[kv.Key] = kv.Value;
                pilots.Add(p); byId[c.Id] = c;
            }
            Bubbles.Max = Math.Max(2, Config.BubbleMax);
            Bubbles.Plan(pilots, now);
            BubblePlans++; BubbleSeams = Bubbles.Seams.Count;
            foreach (var kv in Bubbles.Target)
            {
                var c = byId[kv.Key]; int t = kv.Value;
                if (t == c.BubbleSent) continue;
                if (c.BubbleSent >= 0 || t != 0)
                    Log("Bubble: " + c.Name + (t == 0 ? " simulates on its own PC" : " joins " + byId[t].Name + "'s simulation"));
                c.BubbleSent = t;
                _writer.Reset(); _writer.Put((byte)MsgType.BubbleTarget); _writer.Put(t);
                c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
            }
            foreach (var s in Bubbles.Seams)
            {
                long key = ((long)s.Key << 32) | (uint)s.Value, last;
                if (_seamLogged.TryGetValue(key, out last) && now - last < 60000000) continue;
                _seamLogged[key] = now;
                Log("Bubble seam: " + byId[s.Key].Name + " and " + byId[s.Value].Name + " are within " + BubblePlanner.JoinDistance + " m but in different bubbles (full, or not calm enough to merge)");
            }
        }
    }
}
