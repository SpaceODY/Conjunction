using System;
using System.Collections.Generic;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Launch bubbles (design.md 5d, 2026-12-06; the default launch mode, forced on public servers): a ship that is on the
    /// launch site or in its first LaunchSeconds of flight is in its own launch bubble. Inside it, other players' ships are
    /// neither drawn nor solid for its pilot, and it is neither drawn nor solid for them, so two players launching from the
    /// same pad (or one launching onto a ship parked there) never spawn into each other. The rule is the same on every
    /// machine (a pure function of the two ships), so both sides agree without a message.
    /// A shaded ship stays shaded while it is still within ClearDistance of the ship it was shaded from (no pop-in collision).
    /// The map and tracking station still show it; only the physical scene hides it.
    /// </summary>
    public static class LaunchBubble
    {
        public const double LaunchSeconds = 60, ClearDistance = 60, Range = 2500;

        /// <summary>On the launch site (PRELAUNCH) or in its first LaunchSeconds since launch.</summary>
        public static bool Launching(Vessel v, double ut)
        {
            if (v == null) return false;
            if (v.situation == Vessel.Situations.PRELAUNCH) return true;
            return v.launchTime > 0 && ut - v.launchTime >= 0 && ut - v.launchTime < LaunchSeconds && v.situation != Vessel.Situations.ORBITING && v.situation != Vessel.Situations.ESCAPING;
        }

        /// <summary>Is other (another player's ship) shaded for the pilot of mine? Either of the two is launching. A ship flown
        /// elsewhere is launching when its pilot's states say so (remote: null = no fresh state, judged from my copy).</summary>
        public static bool Shaded(Vessel mine, Vessel other, double ut, bool? remote = null)
        {
            if (mine == null || other == null || mine == other) return false;
            double d = Distance(mine, other);
            if (d > Range) return false;
            if (Launching(mine, ut) || (remote ?? Launching(other, ut))) return true;
            return _shaded.Contains(other.id) && d < ClearDistance; // still overlapping the ship it was hidden from
        }

        private static double Distance(Vessel a, Vessel b)
        {
            if (a.loaded && b.loaded) return ((Vector3d)a.vesselTransform.position - (Vector3d)b.vesselTransform.position).magnitude;
            return (a.GetWorldPos3D() - b.GetWorldPos3D()).magnitude;
        }

        private static readonly HashSet<Guid> _shaded = new HashSet<Guid>();
        private static readonly Dictionary<Guid, Part> _shadedRoot = new Dictionary<Guid, Part>();
        private static readonly Dictionary<Guid, List<Renderer>> _hidden = new Dictionary<Guid, List<Renderer>>();
        private static readonly Dictionary<Guid, List<Collider>> _off = new Dictionary<Guid, List<Collider>>();

        public static bool IsShaded(Guid id) { return _shaded.Contains(id); }
        public static int Count => _shaded.Count;
        public static int HiddenTotal; // ships hidden so far (status line)

        /// <summary>Each physics step (BubbleSync): shade / unshade other players' loaded ships around my active one.</summary>
        public static void Apply(Vessel active, Func<Vessel, bool> othersShip, double ut, Func<Vessel, bool?> remote)
        {
            var all = FlightGlobals.Vessels;
            for (int i = 0; i < all.Count; i++)
            {
                var v = all[i];
                if (v == null || v == active) continue;
                bool want = v.loaded && othersShip(v) && Shaded(active, v, ut, remote(v));
                if (want)
                {
                    Part root;
                    if (_shaded.Contains(v.id) && _shadedRoot.TryGetValue(v.id, out root) && root == v.rootPart) continue;
                    Hide(v);
                    if (_shaded.Add(v.id)) { HiddenTotal++; Debug.Log("[Conjunction] Launch bubble: " + v.vesselName + " hidden (" + (Launching(active, ut) ? "my launch" : "its launch") + ")"); }
                }
                else if (_shaded.Contains(v.id)) Show(v);
            }
            // ships that left (unloaded, removed): forget them
            if (_shaded.Count > 0)
                foreach (var id in new List<Guid>(_shaded))
                {
                    var v = FlightGlobals.FindVessel(id);
                    if (v == null || !v.loaded) { _shaded.Remove(id); _shadedRoot.Remove(id); _hidden.Remove(id); _off.Remove(id); }
                }
        }

        private static void Hide(Vessel v)
        {
            var r = new List<Renderer>(); var c = new List<Collider>();
            foreach (var p in v.parts)
            {
                if (p == null) continue;
                foreach (var x in p.GetComponentsInChildren<Renderer>(true)) if (x.enabled) { x.enabled = false; r.Add(x); }
                foreach (var x in p.GetComponentsInChildren<Collider>(true)) if (x.enabled) { x.enabled = false; c.Add(x); }
            }
            _hidden[v.id] = r; _off[v.id] = c; _shadedRoot[v.id] = v.rootPart;
        }

        private static void Show(Vessel v)
        {
            List<Renderer> r; List<Collider> c;
            if (_hidden.TryGetValue(v.id, out r)) foreach (var x in r) if (x != null) x.enabled = true;
            if (_off.TryGetValue(v.id, out c)) foreach (var x in c) if (x != null) x.enabled = true;
            _shaded.Remove(v.id); _shadedRoot.Remove(v.id); _hidden.Remove(v.id); _off.Remove(v.id);
            GameEvents.OnCollisionIgnoreUpdate.Fire();
            Debug.Log("[Conjunction] Launch bubble: " + v.vesselName + " shown again");
        }

        public static void Clear() { _shaded.Clear(); _shadedRoot.Clear(); _hidden.Clear(); _off.Clear(); }
    }
}
