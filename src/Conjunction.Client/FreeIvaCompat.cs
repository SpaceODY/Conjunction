using System;
using System.Reflection;
using Conjunction.Shared;
using HarmonyLib;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// FreeIVA (mod-compat.md "FreeIVA"): walking around inside a ship, opening hatches and going EVA from a hatch. Its IVA
    /// stays on this machine (hatch state and the floating kerbal are never saved), but two of its paths change the vessel
    /// without the stock dialogs Conjunction gates: taking a seat in another part (moves the kerbal between parts) and EVA
    /// from a hatch (may first move the kerbal into the hatch's part). Hooks, by reflection (no reference to FreeIVA):
    /// - Unbuckle / seat move / hatch EVA: refused for another player's kerbal without Fly (CrewSync.MayCommand, as the stock
    ///   transfer dialog) and on a vessel I may only look at (view only: Track or less; Interact is enough for my own kerbal,
    ///   as after docking into another player's ship).
    /// - On a ship another machine simulates, a seat move into another part is also sent to the simulator (PilotCommand.CrewMove),
    ///   so its copy, the one that counts, moves the kerbal too. Hatch EVA is sent there the same way (EvaSync.TryForward).
    /// </summary>
    public static class FreeIvaCompat
    {
        public static int Refused, Forwarded;
        private static FieldInfo _originalSeat;
        private static bool _installed;

        public static void Install()
        {
            if (_installed) return;
            Type addon = null, hatch = null;
            foreach (var a in AssemblyLoader.loadedAssemblies)
            {
                if (a == null || a.assembly == null || !string.Equals(a.name, "FreeIva", StringComparison.OrdinalIgnoreCase)) continue;
                addon = a.assembly.GetType("FreeIva.KerbalIvaAddon", false);
                hatch = a.assembly.GetType("FreeIva.FreeIvaHatch", false);
                break;
            }
            if (addon == null) return; // not installed
            _installed = true;
            _originalSeat = AccessTools.Field(addon, "OriginalSeat");
            var h = new Harmony("conjunction.freeiva");
            int ok = 0;
            ok += Patch(h, AccessTools.Method(addon, "Unbuckle"), nameof(UnbucklePrefix), null);
            ok += Patch(h, AccessTools.Method(addon, "MoveKerbalToSeat"), nameof(SeatPrefix), nameof(SeatPostfix));
            ok += Patch(h, hatch == null ? null : AccessTools.Method(hatch, "SpawnEVA"), nameof(EvaPrefix), null);
            Debug.Log("[Conjunction] FreeIVA found: " + ok + "/3 hooks (crew moves and hatch EVA follow vessel permissions)");
        }

        private static int Patch(Harmony h, MethodBase target, string prefix, string postfix)
        {
            try
            {
                if (target == null) throw new Exception("method not found (another FreeIVA version?)");
                h.Patch(target, prefix: prefix == null ? null : new HarmonyMethod(typeof(FreeIvaCompat), prefix), postfix: postfix == null ? null : new HarmonyMethod(typeof(FreeIvaCompat), postfix));
                return 1;
            }
            catch (Exception e) { Debug.LogError("[Conjunction] FreeIVA hook " + prefix + ": " + e.Message); return 0; }
        }

        /// <summary>Why I may not move this kerbal in my active vessel, or null.</summary>
        private static string Refusal(ProtoCrewMember pcm, string doing)
        {
            var v = FlightGlobals.ActiveVessel;
            if (v != null && Permissions.Mine(v) < Access.Interact) return "View only: you may not " + doing + " in " + v.GetDisplayName();
            if (pcm != null && !CrewSync.MayCommand(pcm)) return "You may not " + doing + " " + pcm.name + " (" + CrewSync.OwnerOf(pcm) + ")";
            return null;
        }

        private static void Refuse(string why) { Refused++; Debug.Log("[Conjunction] FreeIVA refused: " + why); Permissions.Refuse(why); }

        // Unbuckle(bool feedbackEnabled): nothing changes yet, but once free the kerbal can take seats in other parts.
        private static bool UnbucklePrefix()
        {
            try
            {
                var k = CameraManager.Instance != null ? CameraManager.Instance.IVACameraActiveKerbal : null;
                var why = Refusal(k != null ? k.protoCrewMember : null, "move");
                if (why == null) return true;
                Refuse(why); return false;
            }
            catch (Exception e) { Debug.LogError("[Conjunction] FreeIVA unbuckle hook: " + e); return true; }
        }

        // MoveKerbalToSeat(ProtoCrewMember crewMember, InternalSeat newSeat). Refused: back to the seat it left (FreeIVA has
        // already marked the kerbal buckled, so skipping the call would leave it in no seat).
        private static void SeatPrefix(object __instance, ProtoCrewMember crewMember, ref InternalSeat newSeat, out Part __state)
        {
            __state = null;
            try
            {
                if (crewMember == null || newSeat == null) return;
                __state = PartOf(crewMember);
                var dst = newSeat.internalModel != null ? newSeat.internalModel.part : null;
                if (dst == null || dst == __state) return;
                var why = Refusal(crewMember, "move");
                if (why == null) return;
                var back = _originalSeat != null ? _originalSeat.GetValue(__instance) as InternalSeat : null;
                if (back != null && (back.crew == null || back.crew == crewMember)) { newSeat = back; Refuse(why); }
                else Debug.LogWarning("[Conjunction] FreeIVA: " + why + ", but its old seat is gone: move allowed");
            }
            catch (Exception e) { Debug.LogError("[Conjunction] FreeIVA seat hook: " + e); }
        }

        private static void SeatPostfix(ProtoCrewMember crewMember, Part __state)
        {
            try
            {
                if (crewMember == null || __state == null) return;
                var now = PartOf(crewMember);
                if (now == null || now == __state) return;
                Debug.Log("[Conjunction] FreeIVA: " + crewMember.name + " moved from " + __state.partInfo.name + " to " + now.partInfo.name);
                var b = PilotActions.Bubble; var s = PilotActions.Session; var active = FlightGlobals.ActiveVessel;
                if (b == null || s == null || active == null || now.vessel != active || !b.Following) return;
                var cmd = new PilotCommand { Vessel = active.id, Kind = PilotCommand.CrewMove, Part = __state.flightID, Module = unchecked((int)now.flightID), Name = crewMember.name };
                s.SendCommand(ref cmd);
                Forwarded++;
                Debug.Log("[Conjunction] Sent to the simulator: move " + crewMember.name + " from " + __state.partInfo.name + " to " + now.partInfo.name + " (FreeIVA seat)");
            }
            catch (Exception e) { Debug.LogError("[Conjunction] FreeIVA seat forward: " + e); }
        }

        // KerbalEVA SpawnEVA(ProtoCrewMember pCrew, Part airlockPart, Transform fromAirlock): before FreeIVA moves the kerbal
        // into the hatch's part.
        // It ends in FlightEVA.onGoForEVA, not spawnEVA, so EvaSync's hook never sees it: on a ship another machine simulates the
        // EVA is sent from here (the simulator moves the kerbal to the hatch's part itself, EvaSync.Apply).
        private static bool EvaPrefix(ProtoCrewMember pCrew, Part airlockPart, Transform fromAirlock, ref KerbalEVA __result)
        {
            try
            {
                var why = Refusal(pCrew, "send on EVA");
                if (why != null) { Refuse(why); __result = null; return false; }
                if (!EvaSync.TryForward(pCrew, airlockPart, fromAirlock)) return true;
                Forwarded++; __result = null; return false;
            }
            catch (Exception e) { Debug.LogError("[Conjunction] FreeIVA EVA hook: " + e); return true; }
        }

        private static Part PartOf(ProtoCrewMember pcm)
        {
            var v = FlightGlobals.ActiveVessel; if (v == null) return null;
            foreach (var p in v.parts) if (p.protoModuleCrew.Contains(pcm)) return p;
            return null;
        }
    }
}
