using System;
using System.Collections.Generic;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Launch bubbles (design.md 5d, 2026-12-06; the default launch mode, forced on public servers): a ship that is on the
    /// launch site or in its first LaunchSeconds of flight is in its own launch bubble. Inside it, other players' ships are
    /// neither drawn nor solid for its pilot, and it is neither drawn nor solid for them (nobody sees two rockets clipping), so two players launching from the
    /// same pad (or one launching onto a ship parked there) never spawn into each other. The rule is the same on every
    /// machine (a pure function of the two ships), so both sides agree without a message.
    /// A shaded ship stays shaded while it is still within ClearDistance of the ship it was shaded from (no pop-in collision).
    /// The map and tracking station still show it. A parked ship I have no Interact on is not solid either but stays drawn.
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
            // still overlapping the ship it was hidden from. Only a ship hidden by a launch: one made not solid by protection or
            // "collisions off" is drawn, and counting it here hid it at 30 m in orbit and blocked the bubble (2026-12-07).
            return _invisible.Contains(other.id) && d < ClearDistance;
        }

        private static double Distance(Vessel a, Vessel b)
        {
            if (a.loaded && b.loaded) return ((Vector3d)a.vesselTransform.position - (Vector3d)b.vesselTransform.position).magnitude;
            // An unloaded ship of another player: where its pilot says it is, not where my copy last stood (#11).
            var f = RemotePosition; Vector3d? at = !b.loaded && f != null ? f(b) : null;
            return ((a.loaded ? (Vector3d)a.vesselTransform.position : a.GetWorldPos3D()) - (at ?? b.GetWorldPos3D())).magnitude;
        }

        /// <summary>Set by BubbleSync while hooked: another player's ship's position from its pilot's latest state, if fresh.</summary>
        public static Func<Vessel, Vector3d?> RemotePosition;

        private static readonly HashSet<Guid> _shaded = new HashSet<Guid>(), _invisible = new HashSet<Guid>();
        private static readonly Dictionary<Guid, Part> _shadedRoot = new Dictionary<Guid, Part>();
        private static readonly Dictionary<Guid, List<Renderer>> _hidden = new Dictionary<Guid, List<Renderer>>();
        private static readonly Dictionary<Guid, List<Collider>> _off = new Dictionary<Guid, List<Collider>>();

        public static bool IsShaded(Guid id) { return _shaded.Contains(id); }
        /// <summary>Hidden by a launch bubble (not drawn). A ship only made "not solid" (parked protection, collisions off) is drawn.</summary>
        public static bool IsHidden(Guid id) { return _invisible.Contains(id); }
        public static int Count => _shaded.Count;
        public static int HiddenTotal; // ships hidden so far (status line)

        /// <summary>Each physics step (BubbleSync): shade / unshade other players' loaded ships around my active one.</summary>
        public static void Apply(Vessel active, Func<Vessel, bool> othersShip, double ut, Func<Vessel, bool?> remote, Func<Vessel, bool> guarded = null)
        {
            var all = FlightGlobals.Vessels;
            for (int i = 0; i < all.Count; i++)
            {
                var v = all[i];
                if (v == null || v == active) continue;
                bool launch = v.loaded && othersShip(v) && Shaded(active, v, ut, remote(v)); // hidden AND not solid (no clipping seen)
                bool guard = !launch && v.loaded && guarded != null && guarded(v); // parked, no Interact: drawn, not solid (BubbleSync.Guarded)
                if (launch || guard)
                {
                    Part root; bool drawn = !_invisible.Contains(v.id);
                    if (_shaded.Contains(v.id) && _shadedRoot.TryGetValue(v.id, out root) && root == v.rootPart && drawn == guard) continue;
                    if (_shaded.Contains(v.id)) Restore(v);
                    Hide(v, launch);
                    if (_shaded.Add(v.id)) HiddenTotal++;
                    Debug.Log("[Conjunction] " + (guard ? "Protected: " + v.vesselName + " not solid (parked without permission, or vessel collisions off)" : "Launch bubble: " + v.vesselName + " hidden (" + (Launching(active, ut) ? "my launch" : "its launch") + ")"));
                }
                else if (_shaded.Contains(v.id)) Show(v);
            }
            // ships that left (unloaded, removed): forget them
            if (_shaded.Count > 0)
                foreach (var id in new List<Guid>(_shaded))
                {
                    var v = FlightGlobals.FindVessel(id);
                    if (v == null || !v.loaded) { _shaded.Remove(id); _shadedRoot.Remove(id); _hidden.Remove(id); _off.Remove(id); _invisible.Remove(id); }
                }
        }

        private static void Hide(Vessel v, bool invisible)
        {
            var r = new List<Renderer>(); var c = new List<Collider>();
            foreach (var p in v.parts)
            {
                if (p == null) continue;
                if (invisible) foreach (var x in p.GetComponentsInChildren<Renderer>(true)) if (x.enabled) { x.enabled = false; r.Add(x); }
                foreach (var x in p.GetComponentsInChildren<Collider>(true)) if (x.enabled) { x.enabled = false; c.Add(x); }
            }
            _hidden[v.id] = r; _off[v.id] = c; _shadedRoot[v.id] = v.rootPart; if (invisible) _invisible.Add(v.id);
        }

        private static void Restore(Vessel v)
        {
            List<Renderer> r; List<Collider> c;
            if (_hidden.TryGetValue(v.id, out r)) foreach (var x in r) if (x != null) x.enabled = true;
            if (_off.TryGetValue(v.id, out c)) foreach (var x in c) if (x != null) x.enabled = true;
            _hidden.Remove(v.id); _off.Remove(v.id); _invisible.Remove(v.id);
        }

        private static void Show(Vessel v)
        {
            Restore(v);
            _shaded.Remove(v.id); _shadedRoot.Remove(v.id); _hidden.Remove(v.id); _off.Remove(v.id);
            GameEvents.OnCollisionIgnoreUpdate.Fire();
            Debug.Log("[Conjunction] Launch bubble: " + v.vesselName + " shown and solid again");
        }

        /// <summary>Set by BubbleSync while hooked: must this other player's ship stay unloaded (inside a launch bubble)?</summary>
        public static Func<Vessel, bool> KeepUnloaded;
        private static readonly HashSet<Guid> _held = new HashSet<Guid>();

        public static void InstallPatch(HarmonyLib.Harmony h)
        {
            h.Patch(HarmonyLib.AccessTools.Method(typeof(Vessel), "Load"), prefix: new HarmonyLib.HarmonyMethod(typeof(LaunchBubble), nameof(LoadPrefix)));
        }

        // A ship hidden in a launch bubble is not loaded at all: nothing to draw, collide or register crew for.
        private static bool LoadPrefix(Vessel __instance)
        {
            try
            {
                var f = KeepUnloaded; var v = __instance;
                if (f == null || v == null || v == FlightGlobals.ActiveVessel) { CrewSync.RepairCrew(v); return true; }
                if (!f(v)) { if (_held.Remove(v.id)) Debug.Log("[Conjunction] Launch bubble: " + v.vesselName + " may load again"); CrewSync.RepairCrew(v); return true; }
                if (_held.Add(v.id)) { HiddenTotal++; Debug.Log("[Conjunction] Launch bubble: " + v.vesselName + " hidden (kept unloaded)"); }
                return false;
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Launch bubble load check: " + e); return true; }
        }

        public static void Clear() { _held.Clear(); _invisible.Clear(); _shaded.Clear(); _shadedRoot.Clear(); _hidden.Clear(); _off.Clear(); }
    }
}
