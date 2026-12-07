using System;
using System.Collections.Generic;
using Conjunction.Shared;
using HarmonyLib;
using KSP.UI.Screens;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// M7 step 4 (design.md 5a): the cooperative acts a vessel's rules gate, refused here before they happen (the server
    /// enforces control and removal too). Switch to / fly from the tracking station: Fly. Dock, board: Interact (for docking:
    /// one side's owner has Interact on the other). Recover / Terminate: the vessel's setting (Perm.MayRemove). Physical acts (ramming, the claw) are never
    /// gated. A vessel the server has not described yet (just launched here) counts as mine.
    /// </summary>
    public static class Permissions
    {
        public static ClientSession Session;
        private static bool _installed;
        private static System.Reflection.FieldInfo _selected;
        private static float _lastMsg;
        private static string _lastText = "";

        public static Access Mine(Vessel v) { return Session == null || v == null ? Access.Manage : Session.MyAccess(v.id); }

        /// <summary>
        /// Docking between a and b: one owner granted the other Interact (the host invites the visitor; the visitor consents by
        /// docking). Seen in-game 2026-12-05: requiring both directions blocked the pass-mark case (A grants B Interact, B docks)
        /// because A's own owner only had the default Track on B's ship.
        /// </summary>
        public static bool MayDock(Vessel a, Vessel b)
        {
            if (Session == null || a == null || b == null || a == b) return true;
            return Side(a, b) || Side(b, a);
        }

        private static bool Side(Vessel from, Vessel to)
        {
            string owner = Session.OwnerNameOf(from.id);
            if (owner.Length == 0) owner = Session.MyName; // not yet on the server: launched here
            return Session.AccessOf(owner, to.id) >= Access.Interact;
        }

        public static string Describe(Vessel v) { return Session == null ? "" : " access=" + Mine(v); }

        // A one-off refusal is always logged; a per-frame one (docking) is logged with its screen message, at most every 5 s.
        private static void Say(string text, bool everyTime = true)
        {
            if (everyTime) { Refused++; Debug.Log("[Conjunction] Permission: " + text); }
            if (text == _lastText && Time.realtimeSinceStartup - _lastMsg < 5f) return;
            if (!everyTime) Debug.Log("[Conjunction] Permission: " + text);
            _lastText = text; _lastMsg = Time.realtimeSinceStartup;
            Conjunction.Say.Show(text, 5f);
        }

        /// <summary>M8: crew refusals (EvaSync, PilotActions) go through the same message and log line.</summary>
        public static void Refuse(string text) { Say(text); }
        /// <summary>One-off refusals so far (tests read this: KSP.log is written in batches).</summary>
        public static int Refused;

        private static string Who(Vessel v) { string o = Session.OwnerNameOf(v.id); return v.GetDisplayName() + (o.Length > 0 ? " (" + o + ")" : ""); }

        // ---------------------------------------------------------------- Harmony
        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            var h = new Harmony("conjunction.permissions");
            Patch(h, AccessTools.Method(typeof(FlightGlobals), nameof(FlightGlobals.SetActiveVessel), new[] { typeof(Vessel) }), nameof(SwitchPrefix), null);
            Patch(h, AccessTools.Method(typeof(SpaceTracking), "FlyVessel", new[] { typeof(Vessel) }), nameof(FlyPrefix), null);
            Patch(h, AccessTools.Method(typeof(SpaceTracking), "BtnOnclick_RecoverSelectedVessel"), nameof(RecoverPrefix), null);
            Patch(h, AccessTools.Method(typeof(SpaceTracking), "BtnOnClick_DeleteSelectedVessel"), nameof(TerminatePrefix), null);
            // every other recovery (in flight, the KSC "launch site not clear" dialog) goes through here
            Patch(h, AccessTools.Method(typeof(ShipConstruction), nameof(ShipConstruction.RecoverVesselFromFlight), new[] { typeof(ProtoVessel), typeof(FlightState), typeof(bool) }), nameof(RecoverFromFlightPrefix), null);
            Patch(h, AccessTools.Method(typeof(ModuleDockingNode), nameof(ModuleDockingNode.FindNodeApproaches)), null, nameof(ApproachPostfix));
            Patch(h, AccessTools.Method(typeof(ModuleDockingNode), nameof(ModuleDockingNode.CheckDockContact)), null, nameof(ContactPostfix));
            Patch(h, AccessTools.Method(typeof(KerbalEVA), nameof(KerbalEVA.BoardPart), new[] { typeof(Part) }), nameof(BoardPrefix), null);
            Patch(h, AccessTools.Method(typeof(Expansions.Serenity.DeployedScience.Runtime.DeployedScience), "RegisterCluster"), nameof(ClusterPrefix), null);
            _selected = AccessTools.Field(typeof(SpaceTracking), "selectedVessel");
            foreach (var m in AccessTools.GetDeclaredMethods(typeof(FlightDriver)))
                if (m.Name == "StartWithNewLaunch") Patch(h, m, nameof(LaunchCrewPrefix), null);
            GameEvents.onPartUndock.Add(p => { if (p != null) _undockedAt[p.flightID] = Time.realtimeSinceStartup; });
        }

        // Undocked ports do not dock again for a few seconds. When the simulator took the guest's half back into its physics
        // (bubble re-formed) its port was in stock's "ready" state again, and the halves re-docked 7 s after an Undock
        // (dock20 2026-12-07; also seen in the KJR playtest).
        private static readonly Dictionary<uint, float> _undockedAt = new Dictionary<uint, float>();
        private const float UndockHold = 12f;
        private static bool JustUndocked(ModuleDockingNode a, ModuleDockingNode b)
        {
            float t, now = Time.realtimeSinceStartup;
            return (a != null && a.part != null && _undockedAt.TryGetValue(a.part.flightID, out t) && now - t < UndockHold)
                || (b != null && b.part != null && _undockedAt.TryGetValue(b.part.flightID, out t) && now - t < UndockHold);
        }

        private static void Patch(Harmony h, System.Reflection.MethodBase target, string prefix, string postfix)
        {
            try
            {
                if (target == null) throw new Exception("target method not found");
                h.Patch(target, prefix: prefix == null ? null : new HarmonyMethod(typeof(Permissions), prefix), postfix: postfix == null ? null : new HarmonyMethod(typeof(Permissions), postfix));
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Could not patch for " + (prefix ?? postfix) + ": " + e.Message); }
        }

        /// <summary>
        /// M8 (R7): a deployed-science station reports for its owner only. Another player's station loaded here (it is a
        /// vessel like any other) would otherwise register as a cluster in my game and earn science for my nation too.
        /// </summary>
        private static bool ClusterPrefix(ModuleGroundExpControl __0)
        {
            try
            {
                if (Session == null || __0 == null || __0.vessel == null) return true;
                string owner = Session.OwnerNameOf(__0.vessel.id);
                if (owner.Length == 0 || string.Equals(owner, Session.MyName, StringComparison.OrdinalIgnoreCase)) return true;
                ForeignClusters++;
                return false;
            }
            catch (Exception e) { Debug.LogError("[Conjunction] cluster hook: " + e); return true; }
        }
        public static int ForeignClusters;

        // Arguments by position (__0), as in Ghosts.
        private static bool SwitchPrefix(Vessel __0, ref bool __result)
        {
            try
            {
                if (__0 == null || Mine(__0) >= Access.Fly) return true;
                Say("You may not fly " + Who(__0) + ": ask its owner for Fly access");
                __result = false; return false;
            }
            catch (Exception) { return true; }
        }

        private static bool FlyPrefix(Vessel __0)
        {
            try { if (__0 == null || Mine(__0) >= Access.Fly) return true; Say("You may not fly " + Who(__0)); return false; }
            catch (Exception) { return true; }
        }

        private static bool RecoverPrefix(SpaceTracking __instance)
        {
            var v = _selected != null ? _selected.GetValue(__instance) as Vessel : null;
            try { return v == null || MayRemove(v.id, v.GetDisplayName(), RemoveKind.Recover); }
            catch (Exception e) { Debug.LogError("[Conjunction] Recover check: " + e); return true; }
        }
        private static bool TerminatePrefix(SpaceTracking __instance)
        {
            var v = _selected != null ? _selected.GetValue(__instance) as Vessel : null;
            try { return v == null || MayRemove(v.id, v.GetDisplayName(), RemoveKind.Terminate); }
            catch (Exception e) { Debug.LogError("[Conjunction] Terminate check: " + e); return true; }
        }
        private static bool RecoverFromFlightPrefix(ProtoVessel __0)
        {
            try { return __0 == null || MayRemove(__0.vesselID, KSP.Localization.Localizer.Format(__0.vesselName), RemoveKind.Recover); }
            catch (Exception e) { Debug.LogError("[Conjunction] Recover check: " + e); return true; }
        }
        /// <summary>The vessel's Recover / Terminate setting (Only me / My nation / Anyone); refused: says why.</summary>
        private static bool MayRemove(Guid id, string name, RemoveKind kind)
        {
            bool ok = Session == null || Session.MayIRemove(id, kind);
            if (Session != null) Debug.Log("[Conjunction] " + kind + " " + name + ": " + (ok ? "allowed" : "refused") + " (access " + Session.MyAccess(id) + ", setting " + Session.ScopeOf(id, kind)
                + ", my nation '" + Session.MyNation + "', owner " + Session.OwnerNameOf(id) + " of '" + Session.NationOfPlayer(Session.OwnerNameOf(id)) + "')");
            if (ok) return true;
            string o = Session.OwnerNameOf(id), what = kind == RemoveKind.Recover ? "recover" : "terminate";
            var scope = Session.ScopeOf(id, kind);
            Say(scope == RemoveScope.MyNation ? "Only " + o + "'s nation may " + what + " " + name : "Only " + o + " may " + what + " " + name);
            return false;
        }

        private static void ApproachPostfix(ModuleDockingNode __instance, ref ModuleDockingNode __result)
        {
            try
            {
                if (__result == null || __instance.vessel == null || __result.vessel == null) return;
                if (JustUndocked(__instance, __result)) { __result = null; return; }
                if (MayDock(__instance.vessel, __result.vessel)) return;
                if (__instance.vessel == FlightGlobals.ActiveVessel || __result.vessel == FlightGlobals.ActiveVessel)
                    Say("Docking refused: " + Who(__instance.vessel == FlightGlobals.ActiveVessel ? __result.vessel : __instance.vessel) + " does not allow it", false);
                __result = null;
            }
            catch (Exception) { }
        }

        private static void ContactPostfix(ModuleDockingNode __0, ModuleDockingNode __1, ref bool __result)
        {
            try { if (__result && __0 != null && __1 != null && (JustUndocked(__0, __1) || !MayDock(__0.vessel, __1.vessel))) __result = false; }
            catch (Exception) { }
        }

        // Last line against one kerbal in two ships: another player's kerbal never gets a seat in a ship I launch (their seat
        // stays empty). The roster normally holds none of theirs as Available (CrewSync), this covers the moment between.
        private static void LaunchCrewPrefix(object[] __args)
        {
            try
            {
                if (Session == null || !Session.InUniverse || !Session.KerbalsReceived) return;
                foreach (var a in __args)
                {
                    var m = a as VesselCrewManifest; if (m == null) continue;
                    foreach (var pm in m.PartManifests)
                    {
                        var crew = pm.GetPartCrew();
                        for (int i = 0; i < crew.Length; i++)
                        {
                            KerbalInfo k;
                            if (crew[i] == null || !Session.Kerbals.TryGetValue(crew[i].name, out k)) continue;
                            if (string.Equals(k.Owner, Session.MyName, StringComparison.OrdinalIgnoreCase)) continue;
                            Debug.LogWarning("[Conjunction] Launch: " + crew[i].name + " belongs to " + k.Owner + "; seat left empty");
                            pm.RemoveCrewFromSeat(i);
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Launch crew check: " + e); }
        }

        private static bool BoardPrefix(KerbalEVA __instance, Part __0)
        {
            try
            {
                if (__0 == null || __0.vessel == null || __instance.vessel == null) return true;
                string owner = Session.OwnerNameOf(__instance.vessel.id); if (owner.Length == 0) owner = Session.MyName;
                if (Session.AccessOf(owner, __0.vessel.id) >= Access.Interact) return true;
                Say("Boarding refused: " + Who(__0.vessel) + " does not allow it");
                return false;
            }
            catch (Exception) { return true; }
        }
    }
}
