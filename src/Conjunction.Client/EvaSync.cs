using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Conjunction.Shared;

namespace Conjunction
{
    /// <summary>
    /// EVA during close approach (M4b). An astronaut on EVA is a vessel like any other (design.md §5a): near another player it is
    /// simulated on the bubble's simulator, and its pilot sends input. KerbalEVA does not take input through OnFlyByWire: it reads
    /// key bindings itself (HandleMovementInput and its FSM events, GameSettings.EVA_*, confirmed in the 1.12.5 assembly), only while
    /// VesselUnderControl (vessel.state ACTIVE and unpacked), and moves relative to the camera (getCoordinateFrame).
    /// So on the simulator, while one of a remote pilot's kerbals runs Update/FixedUpdate/LateUpdate, KeyBinding/AxisBinding answer
    /// from that pilot's forwarded keys, VesselUnderControl is true, and the camera frame is the pilot's.
    /// Going on EVA from a ship simulated elsewhere: spawnEVA is caught on the pilot's machine and done on the simulator.
    /// </summary>
    public static class EvaSync
    {
        public static ClientSession Session;
        public static BubbleSync Bubble;
        public static bool Hooked { get; private set; }

        /// <summary>Bits OR'ed into the forwarded keys (test harness: there is no keyboard in an automated run).</summary>
        public static uint ExtraHeld;

        // Forwarded bindings, in bit order. Read each time: GameSettings replaces its binding objects when settings are applied.
        private static KeyBinding[] Bindings()
        {
            return new[] { GameSettings.EVA_forward, GameSettings.EVA_back, GameSettings.EVA_left, GameSettings.EVA_right,
                GameSettings.EVA_yaw_left, GameSettings.EVA_yaw_right, GameSettings.EVA_Jump, GameSettings.EVA_Run, GameSettings.EVA_Use,
                GameSettings.EVA_Board, GameSettings.EVA_TogglePack, GameSettings.EVA_Orient, GameSettings.EVA_Pack_forward,
                GameSettings.EVA_Pack_back, GameSettings.EVA_Pack_left, GameSettings.EVA_Pack_right, GameSettings.EVA_Pack_up,
                GameSettings.EVA_Pack_down, GameSettings.EVA_ChuteDeploy, GameSettings.EVA_ToggleMovementMode, GameSettings.EVA_Lights,
                GameSettings.EVA_Helmet, GameSettings.TRANSLATE_FWD, GameSettings.TRANSLATE_BACK, GameSettings.TRANSLATE_LEFT,
                GameSettings.TRANSLATE_RIGHT, GameSettings.TRANSLATE_UP, GameSettings.TRANSLATE_DOWN };
        }
        private static readonly string[] Names = { "forward", "back", "left", "right", "yaw_left", "yaw_right", "jump", "run", "use",
            "board", "pack", "orient", "pack_forward", "pack_back", "pack_left", "pack_right", "pack_up", "pack_down", "chute",
            "movemode", "lights", "helmet", "tr_fwd", "tr_back", "tr_left", "tr_right", "tr_up", "tr_down" };

        /// <summary>Bit for a forwarded key by short name (forward, jump, use, board, pack, ...); 0 if unknown.</summary>
        public static uint BitOf(string name) { int i = Array.IndexOf(Names, name); return i < 0 ? 0u : 1u << i; }

        // ---------------------------------------------------------------- pilot side

        /// <summary>Held keys and camera frame (in the kerbal's own axes) of my EVA kerbal, for PilotInput.</summary>
        public static void Capture(Vessel active, ref Shared.PilotInput input)
        {
            if (active == null || !active.isEVA) return;
            var b = Bindings(); uint held = 0;
            for (int i = 0; i < b.Length; i++) if (b[i] != null && b[i].GetKey()) held |= 1u << i;
            input.EvaKeys = held | ExtraHeld;
            var cam = FlightCamera.fetch;
            if (cam == null || cam.mainCamera == null) return;
            Vector3 up = cam.getReferenceFrame() * Vector3.up;
            Vector3 fwd = Vector3.ProjectOnPlane(cam.mainCamera.transform.forward, up).normalized;
            var t = active.vesselTransform;
            Vector3 f = t.InverseTransformDirection(fwd), u = t.InverseTransformDirection(up);
            input.EvaFx = f.x; input.EvaFy = f.y; input.EvaFz = f.z; input.EvaUx = u.x; input.EvaUy = u.y; input.EvaUz = u.z;
        }

        // ---------------------------------------------------------------- simulator side

        private sealed class Remote { public float LastFeed; public int Feeds, Ctx, Downs; public uint Held, Down, Up; public bool SeenU, SeenF, SeenL; public Vector3 Fwd, Upv; public Vessel Vessel; }
        private static readonly Dictionary<Guid, Remote> _remote = new Dictionary<Guid, Remote>();
        [ThreadStatic] private static Remote _ctx;
        [ThreadStatic] private static bool _remoteSpawn;

        /// <summary>Called by the simulator for each new input of a kerbal it simulates for its pilot.</summary>
        public static void Feed(Vessel v, ref Shared.PilotInput input)
        {
            if (v == null || !v.isEVA) return;
            Remote r;
            if (!_remote.TryGetValue(v.id, out r)) { r = new Remote(); _remote[v.id] = r; }
            r.Vessel = v;
            uint held = input.EvaKeys;
            r.Feeds++; r.LastFeed = Time.realtimeSinceStartup; if ((held & ~r.Held) != 0) r.Downs++;
            if ((held ^ r.Held) != 0) r.SeenU = r.SeenF = r.SeenL = false; // a new edge is kept until all three updates saw it
            r.Down |= held & ~r.Held; r.Up |= ~held & r.Held; r.Held = held;
            var f = new Vector3(input.EvaFx, input.EvaFy, input.EvaFz);
            if (f.sqrMagnitude > 0.5f) { r.Fwd = f; r.Upv = new Vector3(input.EvaUx, input.EvaUy, input.EvaUz); }
        }

        /// <summary>The simulator stopped simulating this vessel for someone (hand-back, gone).</summary>
        public static void Forget(Guid id) { _remote.Remove(id); }
        public static void Clear() { _remote.Clear(); }

        public static void Install()
        {
            if (!Requirements.HasHarmony) return;
            try { Hook(); }
            catch (Exception e) { Debug.LogError("[Conjunction] Could not hook EVA: " + e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook()
        {
            var h = new Harmony("conjunction.eva");
            var t = typeof(EvaSync);
            var fin = new HarmonyMethod(t, nameof(Finalizer));
            h.Patch(AccessTools.Method(typeof(KerbalEVA), "Update"), prefix: new HarmonyMethod(t, nameof(Enter)), postfix: new HarmonyMethod(t, nameof(LeaveU)), finalizer: fin);
            h.Patch(AccessTools.Method(typeof(KerbalEVA), "FixedUpdate"), prefix: new HarmonyMethod(t, nameof(Enter)), postfix: new HarmonyMethod(t, nameof(LeaveF)), finalizer: fin);
            h.Patch(AccessTools.Method(typeof(KerbalEVA), "LateUpdate"), prefix: new HarmonyMethod(t, nameof(Enter)), postfix: new HarmonyMethod(t, nameof(LeaveL)), finalizer: fin);
            h.Patch(AccessTools.PropertyGetter(typeof(KerbalEVA), "VesselUnderControl"), postfix: new HarmonyMethod(t, nameof(UnderControl)));
            h.Patch(AccessTools.Method(typeof(KerbalEVA), "getCoordinateFrame"), postfix: new HarmonyMethod(t, nameof(Frame)));
            h.Patch(AccessTools.Method(typeof(KeyBinding), "GetKey"), prefix: new HarmonyMethod(t, nameof(KeyHeld)));
            h.Patch(AccessTools.Method(typeof(KeyBinding), "GetKeyDown"), prefix: new HarmonyMethod(t, nameof(KeyDown)));
            h.Patch(AccessTools.Method(typeof(KeyBinding), "GetKeyUp"), prefix: new HarmonyMethod(t, nameof(KeyUp)));
            h.Patch(AccessTools.Method(typeof(AxisBinding), "GetAxis"), prefix: new HarmonyMethod(t, nameof(Axis)));
            h.Patch(AccessTools.Method(typeof(FlightEVA), "spawnEVA", new[] { typeof(ProtoCrewMember), typeof(Part), typeof(Transform), typeof(bool) }), prefix: new HarmonyMethod(t, nameof(SpawnPrefix)));
            h.Patch(AccessTools.Method(typeof(FlightEVA), "SwitchToEVAVesselWhenReady"), prefix: new HarmonyMethod(t, nameof(SwitchPrefix)));
            // Boarding ends in ForceSetActiveVessel(boarded ship) + ResumeVesselCtrlState: for a remote kerbal neither may touch this machine.
            h.Patch(AccessTools.Method(typeof(KerbalEVA), "proceedAndBoard"), prefix: new HarmonyMethod(t, nameof(BoardPrefix)), finalizer: new HarmonyMethod(t, nameof(BoardFinalizer)));
            h.Patch(AccessTools.Method(typeof(FlightGlobals), nameof(FlightGlobals.ForceSetActiveVessel)), prefix: new HarmonyMethod(t, nameof(NotWhileRemoteBoard)));
            h.Patch(AccessTools.Method(typeof(FlightInputHandler), nameof(FlightInputHandler.ResumeVesselCtrlState)), prefix: new HarmonyMethod(t, nameof(NotWhileRemoteBoard)));
            KerbalPose.Hook(h);
            Hooked = true;
            Debug.Log("[Conjunction] EVA hooks installed");
        }

        private static void Enter(KerbalEVA __instance)
        {
            Remote r = null;
            var v = __instance.vessel;
            if (v != null && _remote.TryGetValue(v.id, out r) && r.Vessel != v) r = null;
            _ctx = r;
            if (r == null) return;
            r.Ctx++;
            // Pilot's inputs stopped (lag, alt-tab with input lost): release every key after 1 s, as the ship controls do.
            if (r.Held != 0 && Time.realtimeSinceStartup - r.LastFeed > 1f) { r.Up |= r.Held; r.Held = 0; r.SeenU = r.SeenF = r.SeenL = false; }
        }

        /// <summary>Diagnostics for one EVA vessel (test harness): FSM state, jetpack, forwarded keys seen here.</summary>
        public static string Describe(Vessel v)
        {
            if (v == null || !v.isEVA || !v.loaded || v.rootPart == null) return "";
            var k = v.rootPart.FindModuleImplementing<KerbalEVA>();
            if (k == null) return " eva=none";
            Remote r; _remote.TryGetValue(v.id, out r);
            return " eva=" + (k.fsm != null && k.fsm.CurrentState != null ? k.fsm.CurrentState.name : "-") + " jetpack=" + k.JetpackDeployed
                 + (r != null ? " held=" + r.Held.ToString("X") + " feeds=" + r.Feeds + " downs=" + r.Downs + " ctx=" + r.Ctx : " remote=no") + KerbalPose.Describe(v);
        }
        private static void LeaveU() { var r = _ctx; _ctx = null; if (r != null) { r.SeenU = true; Consume(r); } }
        private static void LeaveL() { var r = _ctx; _ctx = null; if (r != null) { r.SeenL = true; Consume(r); } }
        private static void LeaveF() { var r = _ctx; _ctx = null; if (r != null) { r.SeenF = true; Consume(r); } }
        // A press is an edge between two inputs: it must be seen by one Update, one FixedUpdate and one LateUpdate (KFSM events
        // are checked in any of the three; 2026-12-05: a toggle consumed before LateUpdate never fired).
        private static void Consume(Remote r) { if (r.SeenU && r.SeenF && r.SeenL) { r.Down = 0; r.Up = 0; r.SeenU = r.SeenF = r.SeenL = false; } }
        private static Exception Finalizer(Exception __exception) { _ctx = null; return __exception; }

        private static void UnderControl(KerbalEVA __instance, ref bool __result)
        {
            if (_ctx != null && !__instance.vessel.packed) __result = true;
        }

        private static void Frame(KerbalEVA __instance)
        {
            var r = _ctx;
            if (r == null || r.Fwd.sqrMagnitude < 0.5f) return;
            var t = __instance.vessel.vesselTransform;
            __instance.fUp = t.TransformDirection(r.Upv).normalized;
            __instance.fFwd = Vector3.ProjectOnPlane(t.TransformDirection(r.Fwd), __instance.fUp).normalized;
            __instance.fRgt = Vector3.Cross(__instance.fUp, __instance.fFwd);
        }

        private static int Index(KeyBinding k)
        {
            var b = Bindings();
            for (int i = 0; i < b.Length; i++) if (ReferenceEquals(b[i], k)) return i;
            return -1;
        }
        // While a remote kerbal runs, every binding answers from its pilot's keys (others: not pressed): this machine's own
        // keyboard never drives someone else's kerbal.
        private static bool KeyHeld(KeyBinding __instance, ref bool __result) { var r = _ctx; if (r == null) return true; int i = Index(__instance); __result = i >= 0 && ((r.Held >> i) & 1) != 0; return false; }
        private static bool KeyDown(KeyBinding __instance, ref bool __result) { var r = _ctx; if (r == null) return true; int i = Index(__instance); __result = i >= 0 && ((r.Down >> i) & 1) != 0; return false; }
        private static bool KeyUp(KeyBinding __instance, ref bool __result) { var r = _ctx; if (r == null) return true; int i = Index(__instance); __result = i >= 0 && ((r.Up >> i) & 1) != 0; return false; }
        private static bool Axis(ref float __result) { if (_ctx == null) return true; __result = 0f; return false; }

        // Pilot side: going on EVA from a ship that another machine simulates happens there.
        private static bool SpawnPrefix(ProtoCrewMember pCrew, Part fromPart, Transform fromAirlock, ref KerbalEVA __result)
        {
            try
            {
                if (!_remoteSpawn && pCrew != null && !CrewSync.MayCommand(pCrew))
                {
                    Permissions.Refuse("You may not send " + pCrew.name + " (" + CrewSync.OwnerOf(pCrew) + ") on EVA");
                    __result = null; return false;
                }
                if (_remoteSpawn || !TryForward(pCrew, fromPart, fromAirlock)) return true;
                __result = null;
                return false;
            }
            catch (Exception e) { Debug.LogError("[Conjunction] EVA hook: " + e); return true; }
        }

        /// <summary>
        /// Pilot side: an EVA from my active vessel while another machine simulates it is sent there (true) and does not happen
        /// here. Also used for FreeIVA's hatches, which call FlightEVA.onGoForEVA directly and so never reach spawnEVA.
        /// </summary>
        public static bool TryForward(ProtoCrewMember pCrew, Part fromPart, Transform fromAirlock)
        {
            if (_remoteSpawn || Bubble == null || Session == null || pCrew == null || fromPart == null) return false;
            var active = FlightGlobals.ActiveVessel;
            if (active == null || fromPart.vessel != active || !Bubble.Following) return false;
            int hatch = -1;
            if (fromAirlock != null)
            {
                var airlocks = Airlocks(fromPart);
                hatch = airlocks.IndexOf(fromAirlock);
            }
            var cmd = new Shared.PilotCommand { Vessel = active.id, Kind = Shared.PilotCommand.Eva, Part = fromPart.flightID, Module = hatch, Name = pCrew.name };
            Session.SendCommand(ref cmd);
            Bubble.ExpectEva(pCrew.name);
            Debug.Log("[Conjunction] Sent to the simulator: EVA of " + pCrew.name + " from " + fromPart.partInfo.name + " (hatch " + hatch + ")");
            return true;
        }

        private static List<Transform> Airlocks(Part p)
        {
            var list = new List<Transform>();
            foreach (var c in p.GetComponentsInChildren<Transform>()) if (c.gameObject.CompareTag("Airlock")) list.Add(c);
            return list;
        }

        [ThreadStatic] private static bool _remoteBoard;
        private static void BoardPrefix(KerbalEVA __instance) { var v = __instance.vessel; _remoteBoard = v != null && _remote.ContainsKey(v.id); if (_remoteBoard) Debug.Log("[Conjunction] " + v.vesselName + " boards for its pilot"); }
        private static Exception BoardFinalizer(Exception __exception) { _remoteBoard = false; return __exception; }
        private static bool NotWhileRemoteBoard() { return !_remoteBoard; }

        // Simulator side: the kerbal of a remote pilot must not take this machine's camera.
        private static bool SwitchPrefix(ref IEnumerator __result)
        {
            if (!_remoteSpawn) return true;
            __result = Empty();
            return false;
        }
        private static IEnumerator Empty() { yield break; }

        /// <summary>On the simulator: a pilot (or rider) asked for an EVA from a ship simulated here.</summary>
        public static void Apply(Vessel v, Part part, string crew, int hatch)
        {
            ProtoCrewMember pcm = null; Part movedFrom = null;
            foreach (var c in part.protoModuleCrew) if (c.name == crew) { pcm = c; break; }
            if (pcm == null)
            {   // FreeIVA: EVA from a hatch in another part (a docking port, a tube) than the kerbal's seat. The pilot's FreeIVA moved
                // the kerbal into the hatch's part first; do the same here (as FreeIVA does: one seat over capacity for a moment).
                Part from = null;
                foreach (var p in v.parts) { foreach (var c in p.protoModuleCrew) if (c.name == crew) { pcm = c; from = p; break; } if (pcm != null) break; }
                if (pcm == null) { Debug.LogWarning("[Conjunction] EVA dropped: " + crew + " is not on " + v.vesselName); return; }
                from.RemoveCrewmember(pcm);
                part.CrewCapacity++; part.AddCrewmember(pcm); part.CrewCapacity--;
                if (pcm.KerbalRef != null) pcm.KerbalRef.InPart = part;
                Debug.Log("[Conjunction] " + v.vesselName + ": " + crew + " goes to the hatch in " + part.partInfo.name + " from " + from.partInfo.name);
                movedFrom = from;
            }
            Transform airlock = part.airlock;
            if (hatch >= 0) { var a = Airlocks(part); if (hatch < a.Count) airlock = a[hatch]; }
            Debug.Log("[Conjunction] " + v.vesselName + ": EVA of " + crew + " for its pilot");
            _remoteSpawn = true;
            KerbalEVA k = null;
            try { k = FlightEVA.fetch.spawnEVA(pcm, part, airlock, true); }
            finally { _remoteSpawn = false; }
            if (k == null && movedFrom != null && part.protoModuleCrew.Contains(pcm))
            {   // hatch blocked: back to the seat it came from
                part.RemoveCrewmember(pcm); movedFrom.AddCrewmember(pcm);
                Debug.Log("[Conjunction] " + v.vesselName + ": EVA of " + crew + " did not happen; back in " + movedFrom.partInfo.name);
            }
        }
    }
}
