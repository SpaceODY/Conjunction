using System;
using System.Collections.Generic;
using Conjunction.Shared;
using HarmonyLib;
using KSP.UI.Screens;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// M5 (design.md 4.1, time.md): a vessel is a GHOST to me when it was changed in my future (changedUT later than my
    /// universe time) or when it is flown by a player whose time differs from mine by more than the sync window.
    /// A ghost is drawn but cannot be touched: no colliders, never physical here, cannot be switched to, flown from the
    /// tracking station or recovered, and no bubble forms with it. Sync (jump forward) is the way to touch it.
    /// </summary>
    public static class Ghosts
    {
        public static ClientSession Session;
        /// <summary>Players further apart than this are in different time groups (bubble time sync handles less).</summary>
        public const double GroupGapS = 120;

        private static readonly Dictionary<Guid, double> _changed = new Dictionary<Guid, double>();

        public static void Clear() { _changed.Clear(); }

        /// <summary>Record a vessel's changedUT from the server (snapshot or update). Never lowered.</summary>
        public static void Note(VesselBlob blob)
        {
            if (blob == null) return;
            double old;
            if (!_changed.TryGetValue(blob.Id, out old) || blob.ChangedUT > old) _changed[blob.Id] = blob.ChangedUT;
        }

        public static void Forget(Guid id) { _changed.Remove(id); }

        /// <summary>I changed it just now (my own write): it is in my present.</summary>
        public static void Touched(Guid id, double ut)
        {
            double old;
            if (!_changed.TryGetValue(id, out old) || ut > old) _changed[id] = ut;
        }

        /// <summary>The server has told me about this vessel, or I have sent it (M6 digest: only these are compared).</summary>
        public static bool Known(Guid id) { return _changed.ContainsKey(id); }

        public static double ChangedUT(Guid id) { double c; return _changed.TryGetValue(id, out c) ? c : 0; }

        /// <summary>Seconds my time is behind this vessel's last change or its pilot's time (0 = not a ghost).</summary>
        public static double GapOf(Guid id)
        {
            if (Session == null || !Session.InUniverse || HighLogic.CurrentGame == null) return 0;
            double my = Planetarium.GetUniversalTime();
            int pilot = Session.ControllerOf(id);
            if (pilot != 0 && pilot != Session.MyId)
            {
                PlayerInfo p;
                if (Session.Players.TryGetValue(pilot, out p) && p.UT > 0 && Math.Abs(p.UT - my) > GroupGapS) return p.UT - my;
                return 0; // flown by someone in my time group: a normal puppet
            }
            if (pilot == Session.MyId) return 0;
            double c = ChangedUT(id);
            return c > my + Wire.GhostToleranceS ? c - my : 0;
        }

        public static bool IsGhost(Guid id) { return GapOf(id) != 0; }
        public static bool IsGhost(Vessel v) { return v != null && IsGhost(v.id); }

        public static string Describe(double gap)
        {
            return KSPUtil.PrintTime(Math.Abs(gap), 2, false) + (gap > 0 ? " in your future" : " in your past");
        }

        private static void Refuse(Vessel v, string what)
        {
            double gap = GapOf(v.id);
            Debug.Log("[Conjunction] Refused to " + what + " ghost " + v.vesselName + " (" + Describe(gap) + ")");
            // #21: the way forward right on the notice, not only by the time-warp control.
            int ahead = gap > 0 ? AheadPlayer(v.id) : 0;
            if (ahead != 0 && SyncButton.DoSync != null && !LeaveFlight) Offer(v, what, gap, ahead);
            else Say.Show("Cannot " + what + " " + v.GetDisplayName() + ": it is " + Describe(gap) + ". Sync to interact.", 5f);
        }

        /// <summary>The player to sync to for a ship in my future: its pilot, else the player furthest ahead (its last change came from the future).</summary>
        private static int AheadPlayer(Guid id)
        {
            double my = Planetarium.GetUniversalTime();
            int pilot = Session.ControllerOf(id);
            PlayerInfo p;
            if (pilot != 0 && pilot != Session.MyId) return Session.Players.TryGetValue(pilot, out p) && p.UT > my ? pilot : 0;
            int best = 0; double bestUT = Math.Max(my, ChangedUT(id) - Wire.GhostToleranceS);
            foreach (var kv in Session.Players) if (kv.Key != Session.MyId && kv.Value.UT > bestUT) { best = kv.Key; bestUT = kv.Value.UT; }
            return best;
        }

        private static PopupDialog _offer;
        private static void Offer(Vessel v, string what, double gap, int player)
        {
            if (_offer != null) { _offer.Dismiss(); _offer = null; }
            PlayerInfo p; string name = Session.Players.TryGetValue(player, out p) ? p.Name : "player " + player;
            string vessel = v.GetDisplayName();
            _offer = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("ConjunctionGhostSync",
                    vessel + " is " + Describe(gap) + ". To " + what + " it, sync forward to " + name + "'s time (your time only moves forward).",
                    "In your future", HighLogic.UISkin, 380f,
                    new DialogGUIButton("Sync to " + name, () => { _offer = null; var msg = SyncButton.DoSync(player); if (!string.IsNullOrEmpty(msg)) Say.Show(msg, 5f); }, true),
                    new DialogGUIButton("Close", () => { _offer = null; }, true)),
                false, HighLogic.UISkin, true);
        }

        // ---------------------------------------------------------------- Harmony
        private static bool _installed;
        private static System.Reflection.FieldInfo _selected;
        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            var h = new Harmony("conjunction.ghosts");
            Patch(h, AccessTools.Method(typeof(FlightGlobals), nameof(FlightGlobals.SetActiveVessel), new[] { typeof(Vessel) }), nameof(SwitchPrefix));
            Patch(h, AccessTools.Method(typeof(SpaceTracking), "FlyVessel", new[] { typeof(Vessel) }), nameof(FlyPrefix));
            Patch(h, AccessTools.Method(typeof(SpaceTracking), "BtnOnclick_RecoverSelectedVessel"), nameof(RecoverPrefix));
            _selected = AccessTools.Field(typeof(SpaceTracking), "selectedVessel");
        }

        private static void Patch(Harmony h, System.Reflection.MethodBase target, string prefix)
        {
            try
            {
                if (target == null) throw new Exception("target method not found");
                h.Patch(target, prefix: new HarmonyMethod(typeof(Ghosts), prefix));
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Could not patch for " + prefix + ": " + e.Message); }
        }

        // Arguments by position (__0): a parameter renamed in a game update must not silently drop the patch (v0.5.3 lesson).
        private static bool SwitchPrefix(Vessel __0, ref bool __result)
        {
            var v = __0;
            try
            {
                if (!IsGhost(v)) return true;
                Refuse(v, "switch to"); __result = false;
                // The flight scene started on a ship that turned into a ghost between the Fly click and the end of loading:
                // with the switch refused FLIGHT has no active vessel and stock code throws every frame. Go back to the
                // Space Center at once (UniverseSync.Update); the ship never becomes physical here (2026-12-06).
                if (HighLogic.LoadedScene == GameScenes.FLIGHT && FlightGlobals.ActiveVessel == null) { LeaveFlight = true; Debug.Log("[Conjunction] Flight started on a ghost: back to the Space Center"); }
                return false;
            }
            catch (Exception) { return true; }
        }

        /// <summary>Set when the flight scene started on a ghost (SwitchPrefix): UniverseSync leaves FLIGHT for the Space Center.</summary>
        public static bool LeaveFlight;

        private static bool FlyPrefix(Vessel __0)
        {
            var v = __0;
            try { if (!IsGhost(v)) return true; Refuse(v, "fly"); return false; }
            catch (Exception) { return true; }
        }

        private static bool RecoverPrefix(SpaceTracking __instance)
        {
            var v = _selected != null ? _selected.GetValue(__instance) as Vessel : null;
            try { if (!IsGhost(v)) return true; Refuse(v, "recover"); return false; }
            catch (Exception) { return true; }
        }
    }
}
