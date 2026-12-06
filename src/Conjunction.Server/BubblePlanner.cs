using System;
using System.Collections.Generic;
using System.Linq;

namespace Conjunction.Server
{
    /// <summary>
    /// Server-decided contact bubbles (2026-12-06). Each pilot's client reports the distances from its ship to the other
    /// pilots' ships within 1 km; the server groups pilots whose ships are within JoinDistance of each other, one simulating
    /// PC (host) per group, and tells every pilot whose PC should simulate its ship. Before this each PC chose on its own and
    /// a line of ships split by luck, with "seams": two ships 100 m apart simulated on two machines.
    /// Rules (design.md §3-4):
    ///  - an edge counts only when BOTH pilots report it (a lying client cannot pull others into or out of a bubble);
    ///  - a group's host never changes while the group exists (roles never switch during contact);
    ///  - a guest stays while its ship is within Span of the host's ship, even when the chain between them broke, unless it
    ///    is calm (nothing within CalmDistance): a ship in contact is never moved to another simulator;
    ///  - a group is at most Max ships, and every member's ship stays within JoinSpan of the host's ship when it joins
    ///    (the host's machine packs ships beyond 1.6 km);
    ///  - two groups merge only when every ship of the smaller one is calm (or not yet in a real bubble); it then moves to
    ///    the larger group's host.
    /// Pure function of its inputs: unit-tested with 50 fake pilots (Tests.cs, BubbleChecks).
    /// </summary>
    public sealed class BubblePlanner
    {
        public const double JoinDistance = 150, LeaveDistance = 220, Span = 1000, JoinSpan = 800, CalmDistance = 60;
        public int Max = 8;

        public sealed class Pilot
        {
            public int Id;
            public int Rank;              // simulator preference: lower = faster PC (ServerHost._simOrder)
            public int DelegateTo;        // actual: whose PC simulates this pilot's ship now (0 = its own)
            public Guid Vessel;           // the ship it flies (two pilots aboard one ship are 0 m apart)
            public Dictionary<int, double> Near = new Dictionary<int, double>(); // its report: other pilot -> metres
        }

        public readonly Dictionary<int, int> Target = new Dictionary<int, int>();   // pilot -> wanted simulator (0 = own)
        public readonly List<KeyValuePair<int, int>> Seams = new List<KeyValuePair<int, int>>(); // in contact range, apart
        public readonly List<int> Released = new List<int>();

        private Dictionary<int, Pilot> _p;

        /// <summary>Distance both pilots agree on (the larger report), or +inf when either does not report the other.</summary>
        public double D(int a, int b)
        {
            Pilot pa, pb; double da, db;
            if (!_p.TryGetValue(a, out pa) || !_p.TryGetValue(b, out pb)) return double.PositiveInfinity;
            if (pa.Vessel != Guid.Empty && pa.Vessel == pb.Vessel) return 0;
            if (!pa.Near.TryGetValue(b, out da) || !pb.Near.TryGetValue(a, out db)) return double.PositiveInfinity;
            return Math.Max(da, db);
        }

        private bool Calm(int a) { foreach (var b in _p.Keys) if (b != a && D(a, b) < CalmDistance) return false; return true; }
        private bool Before(int a, int b) { int ra = _p[a].Rank, rb = _p[b].Rank; return ra != rb ? ra < rb : a < b; }

        // Pilots told to move to a host that they have not reached yet (a merge or a join under way): kept for PinUs so the
        // plan does not change under them while their PCs hand over one by one.
        public long PinUs = 20000000;
        private readonly Dictionary<int, KeyValuePair<int, long>> _pins = new Dictionary<int, KeyValuePair<int, long>>();

        public void Plan(IEnumerable<Pilot> pilots, long nowUs)
        {
            _p = pilots.ToDictionary(x => x.Id); Target.Clear(); Seams.Clear(); Released.Clear();
            var pinned = new Dictionary<int, int>();
            foreach (var kv in _pins.ToList()) if (nowUs > kv.Value.Value || !_p.ContainsKey(kv.Key)) _pins.Remove(kv.Key); else pinned[kv.Key] = kv.Value.Key;
            var host = new Dictionary<int, int>();          // pilot -> its group's host (itself for a host or a solo)
            var members = new Dictionary<int, List<int>>();  // host -> everyone in the group, host first
            foreach (var p in _p.Values) { host[p.Id] = p.Id; members[p.Id] = new List<int> { p.Id }; }
            // 1. The groups as they are. A guest of a pilot who is itself a guest or gone is released.
            foreach (var p in _p.Values)
            {
                if (p.DelegateTo == 0) continue;
                Pilot h;
                if (!_p.TryGetValue(p.DelegateTo, out h) || h.DelegateTo != 0) { Released.Add(p.Id); continue; }
                Move(p.Id, h.Id, host, members);
            }
            // 2. Keep or release each guest.
            foreach (var h in members.Keys.ToList())
            {
                var m = members[h]; if (m.Count < 2 || host[h] != h) continue;
                var linked = new HashSet<int> { h }; var todo = new Queue<int>(); todo.Enqueue(h);
                while (todo.Count > 0) { int x = todo.Dequeue(); foreach (var y in m) if (!linked.Contains(y) && D(x, y) <= LeaveDistance) { linked.Add(y); todo.Enqueue(y); } }
                foreach (var g in m.ToList())
                {
                    if (g == h || linked.Contains(g)) continue;
                    if (D(g, h) > Span || Calm(g)) { Unjoin(g, host, members); Released.Add(g); }
                }
            }
            var released = new HashSet<int>(Released);
            // Ships in a bubble that really exists now (not one planned in this pass): only these can be "in contact" under
            // a simulator, so only these must be calm to move to another one.
            var real = new HashSet<int>();
            foreach (var h in members.Keys) if (host[h] == h && members[h].Count > 1) foreach (var x in members[h]) real.Add(x);
            // 3. Merges already under way: the pilot keeps its new host while it is still possible.
            foreach (var kv in pinned)
                {
                    int a = kv.Key, h = kv.Value;
                    if (!_p.ContainsKey(a) || !_p.ContainsKey(h) || host[h] != h || host[a] == h || released.Contains(a)) continue;
                    if (members[h].Count >= Max || D(a, h) > JoinSpan) continue;
                    if (host[a] == a && members[a].Count > 1) continue; // still a host: its guests move first
                    if (host[a] != a) Unjoin(a, host, members);
                    Move(a, h, host, members);
                }
            // 4. Joins, closest pairs first.
            var edges = new List<Tuple<double, int, int>>();
            var ids = _p.Keys.OrderBy(x => x).ToList();
            for (int i = 0; i < ids.Count; i++) for (int j = i + 1; j < ids.Count; j++) { double d = D(ids[i], ids[j]); if (d <= JoinDistance) edges.Add(Tuple.Create(d, ids[i], ids[j])); }
            edges.Sort((x, y) => x.Item1 != y.Item1 ? x.Item1.CompareTo(y.Item1) : x.Item2 != y.Item2 ? x.Item2.CompareTo(y.Item2) : x.Item3.CompareTo(y.Item3));
            foreach (var e in edges)
            {
                int a = e.Item2, b = e.Item3, ha = host[a], hb = host[b];
                if (ha == hb || released.Contains(a) || released.Contains(b)) continue;
                int sa = members[ha].Count, sb = members[hb].Count;
                if (sa == 1 && sb == 1) { if (Max >= 2) { if (Before(a, b)) Move(b, a, host, members); else Move(a, b, host, members); } continue; }
                if (sa == 1 || sb == 1)
                {
                    int solo = sa == 1 ? a : b, h = sa == 1 ? hb : ha;
                    if (members[h].Count < Max && D(solo, h) <= JoinSpan) Move(solo, h, host, members);
                    continue;
                }
                // two groups: the smaller moves to the larger's host (equal: to the faster host), only when all of it is calm
                bool aBig = sa != sb ? sa > sb : Before(ha, hb);
                int big = aBig ? ha : hb, small = aBig ? hb : ha;
                var moving = members[small];
                if (members[big].Count + moving.Count <= Max && moving.All(x => D(x, big) <= JoinSpan && (!real.Contains(x) || Calm(x))))
                    foreach (var x in moving.ToList()) { Unjoin(x, host, members); Move(x, big, host, members); }
            }
            foreach (var e in edges) if (host[e.Item2] != host[e.Item3]) Seams.Add(new KeyValuePair<int, int>(e.Item2, e.Item3));
            foreach (var p in _p.Values) Target[p.Id] = host[p.Id] == p.Id ? 0 : host[p.Id];
            foreach (var p in _p.Values)
            {
                int t = Target[p.Id];
                if (t != 0 && p.DelegateTo != t) { KeyValuePair<int, long> old; if (!_pins.TryGetValue(p.Id, out old) || old.Key != t) _pins[p.Id] = new KeyValuePair<int, long>(t, nowUs + PinUs); }
                else _pins.Remove(p.Id);
            }
        }

        private static void Move(int who, int h, Dictionary<int, int> host, Dictionary<int, List<int>> members)
        {
            members[host[who]].Remove(who); host[who] = h; if (!members[h].Contains(who)) members[h].Add(who);
        }
        private static void Unjoin(int who, Dictionary<int, int> host, Dictionary<int, List<int>> members)
        {
            members[host[who]].Remove(who); host[who] = who; members[who] = new List<int> { who };
        }
    }
}
