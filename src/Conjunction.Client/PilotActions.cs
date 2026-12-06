using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Conjunction.Shared;
using KSP.UI.Screens;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Things a pilot does that are not stick input: staging, and buttons in a part's right-click window (undock, decouple,
    /// deploy...). When the pilot's vessel is simulated on another player's machine (close approach, M4) these must happen
    /// THERE; done on the pilot's local copy they would change only a picture. The pilot's click is caught before stock
    /// acts on it, sent to the simulator as a PilotCommand, and carried out on the real vessel.
    /// Catching the click uses Harmony (000_Harmony, a hard requirement: see Requirements).
    /// </summary>
    public static class PilotActions
    {
        public static ClientSession Session;
        public static BubbleSync Bubble;
        public static bool Hooked { get; private set; }

        private static FieldInfo _evtField;
        private static float _nextNotice;

        public static void Install()
        {
            if (!Requirements.HasHarmony) { Debug.LogError("[Conjunction] Harmony missing: pilot actions not hooked"); return; }
            try { Hook(); }
            catch (Exception e) { Debug.LogError("[Conjunction] Could not hook pilot actions: " + e); }
        }

        // Separate method so 0Harmony is only touched after Requirements has confirmed it is loaded.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook()
        {
            var h = new Harmony("conjunction.pilotactions");
            Patch(h, AccessTools.Method(typeof(UIPartActionButton), "OnClick"), nameof(ButtonPrefix));
            Patch(h, AccessTools.Method(typeof(StageManager), nameof(StageManager.ActivateNextStage)), nameof(StagePrefix));
            Patch(h, AccessTools.Method(typeof(CrewTransfer), nameof(CrewTransfer.MoveCrewTo)), nameof(CrewMovePrefix));
            // Part-window sliders, toggles, cycles: every UIPartActionFieldItem writes through SetFieldValue.
            Patch(h, AccessTools.Method(typeof(UIPartActionFieldItem), "SetFieldValue"), nameof(FieldPrefix));
            // Stock Vessel.CheckKill destroys a landed vessel it finds below the local terrain ("crashed through terrain"). A puppet
            // is placed from another machine's states and is not physical here: that machine decides (seen 2026-12-05: the
            // simulator's rover, placed 300 m on, was killed on the guest's machine right after hand-back, debris of it with custody here).
            Patch(h, AccessTools.Method(typeof(Vessel), "CheckKill"), nameof(CheckKillPrefix));
            // A vessel another machine simulates never becomes physical here (design.md §3a): stock unpacking is refused at the
            // source instead of being undone every physics step. Puppet ranges stay as the first line (KSP does not even try).
            Patch(h, AccessTools.Method(typeof(Vessel), nameof(Vessel.GoOffRails)), nameof(GoOffRailsPrefix));
            _evtField = AccessTools.Field(typeof(UIPartActionEventItem), "evt");
            Hooked = _evtField != null;
            Debug.Log("[Conjunction] Pilot actions hooked (part buttons, staging): " + Hooked + ", patches failed: " + _failedPatches);
        }

        private static int _failedPatches;
        // One patch per call, each on its own: a patch that fails (renamed argument, missing method) is logged and the rest still go in.
        private static void Patch(Harmony h, System.Reflection.MethodBase target, string prefix)
        {
            try
            {
                if (target == null) throw new Exception("target method not found");
                h.Patch(target, prefix: new HarmonyMethod(typeof(PilotActions), prefix));
            }
            catch (Exception e) { _failedPatches++; Debug.LogError("[Conjunction] Could not patch for " + prefix + ": " + e.Message); }
        }

        // Harmony prefixes: return false = stock does not run.
        private static bool ButtonPrefix(UIPartActionButton __instance)
        {
            try { var ev = _evtField != null ? _evtField.GetValue(__instance) as BaseEvent : null; return ev == null || !TryForward(ev); }
            catch (Exception e) { Debug.LogError("[Conjunction] part button hook: " + e); return true; }
        }

        // Crew transfer dialog, destination picked: on a ship simulated elsewhere the move happens there.
        private static bool CrewMovePrefix(CrewTransfer __instance, Part p)
        {
            try
            {
                var active = FlightGlobals.ActiveVessel;
                var src = __instance.srcPart; var crew = __instance.crew;
                if (crew != null && !CrewSync.MayCommand(crew))
                {
                    Permissions.Refuse("You may not move " + crew.name + " (" + CrewSync.OwnerOf(crew) + ")");
                    __instance.Dismiss(PartItemTransfer.DismissAction.Cancelled, p);
                    return false;
                }
                if (Bubble == null || Session == null || active == null || src == null || crew == null || p == null || src.vessel != active || !Bubble.Following) return true;
                var cmd = new PilotCommand { Vessel = active.id, Kind = PilotCommand.CrewMove, Part = src.flightID, Module = unchecked((int)p.flightID), Name = crew.name };
                Session.SendCommand(ref cmd);
                Debug.Log("[Conjunction] Sent to the simulator: move " + crew.name + " from " + src.partInfo.name + " to " + p.partInfo.name);
                __instance.Dismiss(PartItemTransfer.DismissAction.ItemMoved, p);
                return false;
            }
            catch (Exception e) { Debug.LogError("[Conjunction] crew transfer hook: " + e); return true; }
        }

        // Runs locally as well (the window stays responsive); the simulator's copy is the one that counts.
        private static void FieldPrefix(UIPartActionFieldItem __instance, object newValue)
        {
            try { var f = __instance.Field; if (f != null) TryForwardField(__instance.Part, __instance.PartModule, f.name, newValue); }
            catch (Exception e) { Debug.LogError("[Conjunction] part field hook: " + e); }
        }

        private sealed class PendingField { public PilotCommand Cmd; public float Sent; public bool Waiting; }
        private static readonly System.Collections.Generic.Dictionary<string, PendingField> _fields = new System.Collections.Generic.Dictionary<string, PendingField>();

        private static string ToWire(object value)
        {
            if (value == null) return "";
            if (value is float) return ((float)value).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            if (value is double) return ((double)value).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>A part-window field changed on my vessel while it is simulated elsewhere: set it there too (at most 10x/s per field).</summary>
        public static bool TryForwardField(Part part, PartModule module, string field, object value)
        {
            var active = FlightGlobals.ActiveVessel;
            if (Bubble == null || Session == null || active == null || part == null || part.vessel != active || !Bubble.Following) return false;
            var cmd = new PilotCommand { Vessel = active.id, Kind = PilotCommand.FieldSet, Part = part.flightID, Module = module != null ? part.Modules.IndexOf(module) : -1, Name = field + "=" + ToWire(value) };
            string key = part.flightID + "/" + cmd.Module + "/" + field;
            PendingField pf;
            if (!_fields.TryGetValue(key, out pf)) { pf = new PendingField(); _fields[key] = pf; }
            pf.Cmd = cmd;
            if (Time.realtimeSinceStartup - pf.Sent >= 0.1f) { Session.SendCommand(ref pf.Cmd); pf.Sent = Time.realtimeSinceStartup; pf.Waiting = false; }
            else pf.Waiting = true;
            return true;
        }

        /// <summary>Called every physics step: the last value of a dragged slider goes out even if the drag ended between sends.</summary>
        public static void FlushFields()
        {
            if (_fields.Count == 0 || Session == null) return;
            foreach (var pf in _fields.Values)
                if (pf.Waiting && Time.realtimeSinceStartup - pf.Sent >= 0.1f) { Session.SendCommand(ref pf.Cmd); pf.Sent = Time.realtimeSinceStartup; pf.Waiting = false; }
        }

        /// <summary>Set a KSPField from its wire/config text and tell the module, as the part window would.</summary>
        public static bool SetField(Part part, int module, string name, string text)
        {
            object host = module < 0 ? (object)part : (module < part.Modules.Count ? part.Modules[module] : null);
            if (host == null) return false;
            var fields = module < 0 ? part.Fields : part.Modules[module].Fields;
            var f = fields[name];
            if (f == null) return false;
            object old = f.GetValue(host);
            f.Read(text, host);
            if (Equals(old, f.GetValue(host))) return false;
            var ui = f.uiControlFlight;
            if (ui != null && ui.onFieldChanged != null) ui.onFieldChanged(f, old);
            return true;
        }

        public static int RefusedUnpacks { get; private set; }
        private static bool GoOffRailsPrefix(Vessel __instance)
        {
            try
            {
                if (Bubble == null) return true;
                if (!Bubble.SimulatedElsewhere(__instance))
                {
                    if (!Bubble.Anchored(__instance)) return true;
                    if (BubbleSync.AnchorRefusals++ % 500 == 0) Debug.Log("[Conjunction] Anchor: " + __instance.vesselName + " stays parked on rails (" + BubbleSync.AnchorRefusals + ")");
                    return false;
                }
                if (RefusedUnpacks++ % 500 == 0) Debug.Log("[Conjunction] Refused to unpack " + __instance.vesselName + " (simulated on another machine), " + RefusedUnpacks + " so far");
                return false;
            }
            catch (Exception) { return true; }
        }

        private static bool CheckKillPrefix(Vessel __instance)
        {
            try { return Bubble == null || !Bubble.SimulatedElsewhere(__instance); }
            catch (Exception) { return true; }
        }

        private static bool StagePrefix()
        {
            try { return !TryForwardStage(); }
            catch (Exception e) { Debug.LogError("[Conjunction] staging hook: " + e); return true; }
        }

        /// <summary>True when the event was sent to the simulator (or refused) instead of running here.</summary>
        public static bool TryForward(BaseEvent ev)
        {
            var active = FlightGlobals.ActiveVessel;
            var list = ev.listParent;
            if (Bubble == null || Session == null || active == null || list == null || list.part == null || list.part.vessel != active || !Bubble.Following) return false;
            // Guest (I fly it) or passenger (I ride it after a docking): either way the real part is on the simulating machine.
            var cmd = new PilotCommand { Vessel = active.id, Kind = PilotCommand.PartEvent, Part = list.part.flightID, Module = list.module != null ? list.part.Modules.IndexOf(list.module) : -1, Name = ev.name };
            Session.SendCommand(ref cmd);
            Debug.Log("[Conjunction] Sent to the simulator: " + ev.name + " on " + list.part.partInfo.name);
            return true;
        }

        public static bool TryForwardStage()
        {
            var active = FlightGlobals.ActiveVessel;
            if (Bubble == null || Session == null || active == null || !Bubble.Following) return false;
            if (!Bubble.Guest) { Notice("only the pilot can stage this vessel"); return true; }
            var cmd = new PilotCommand { Vessel = active.id, Kind = PilotCommand.Stage, Name = "" };
            Session.SendCommand(ref cmd);
            Debug.Log("[Conjunction] Sent to the simulator: stage");
            return true;
        }

        private static void Notice(string s)
        {
            if (Time.realtimeSinceStartup < _nextNotice) return;
            _nextNotice = Time.realtimeSinceStartup + 3f;
            ScreenMessages.PostScreenMessage("Conjunction: " + s, 3f, ScreenMessageStyle.UPPER_CENTER);
        }

        private static Part FindPart(Vessel v, uint id)
        {
            for (int i = 0; i < v.parts.Count; i++) if (v.parts[i].flightID == id) return v.parts[i];
            return null;
        }

        /// <summary>On the simulator: what CrewTransfer.MoveCrewTo does, for a ship that may not be my active vessel.</summary>
        private static void MoveCrew(Vessel v, PilotCommand c)
        {
            Part src = FindPart(v, c.Part), dst = FindPart(v, unchecked((uint)c.Module));
            ProtoCrewMember pcm = null;
            if (src != null) foreach (var m in src.protoModuleCrew) if (m.name == c.Name) { pcm = m; break; }
            if (src == null || dst == null || pcm == null) { Debug.LogWarning("[Conjunction] Crew move dropped: " + c.Name + " / parts not on " + v.vesselName); return; }
            if (dst.protoModuleCrew.Count >= dst.CrewCapacity) { Debug.LogWarning("[Conjunction] Crew move dropped: " + dst.partInfo.name + " is full"); return; }
            bool ivaHere = v == FlightGlobals.ActiveVessel;
            if (ivaHere) v.DespawnCrew();
            src.RemoveCrewmember(pcm);
            dst.AddCrewmember(pcm);
            GameEvents.onCrewTransferred.Fire(new GameEvents.HostedFromToAction<ProtoCrewMember, Part>(pcm, src, dst));
            Vessel.CrewWasModified(v);
            if (ivaHere) v.SpawnCrew();
            Debug.Log("[Conjunction] " + v.vesselName + ": moved " + c.Name + " from " + src.partInfo.name + " to " + dst.partInfo.name + " for player " + c.From);
        }

        /// <summary>On the simulator: carry out a pilot's command on the real vessel.</summary>
        public static void Apply(Vessel v, PilotCommand c)
        {
            if (v == null || !v.loaded || v.packed) { Debug.LogWarning("[Conjunction] Pilot command dropped: vessel not physical here"); return; }
            if (c.Kind == PilotCommand.Stage)
            {
                if (v == FlightGlobals.ActiveVessel) { StageManager.ActivateNextStage(); Debug.Log("[Conjunction] " + v.vesselName + ": pilot staged (my active vessel)"); return; }
                // Stock staging only knows the active vessel. Same effect for another one: activate the parts of its next stage.
                int stage = v.currentStage - 1;
                if (stage < 0) return;
                var parts = v.parts.FindAll(p => p.inverseStage == stage);
                v.updateResourcesOnEvent = false;
                for (int i = 0; i < parts.Count; i++) parts[i].force_activate();
                v.currentStage = stage;
                v.updateResourcesOnEvent = true;
                v.UpdateResourceSetsIfDirty();
                Debug.Log("[Conjunction] " + v.vesselName + ": pilot staged, stage " + stage + ", " + parts.Count + " parts");
                return;
            }
            if (c.Kind == PilotCommand.CrewMove) { MoveCrew(v, c); return; }
            if (c.Kind == PilotCommand.FieldSet)
            {
                var fp = FindPart(v, c.Part); int eq = c.Name.IndexOf('=');
                if (fp == null || eq <= 0) { Debug.LogWarning("[Conjunction] Field command dropped: " + c.Name); return; }
                // Security: only a field the part window shows in flight (a hostile pilot could otherwise set any KSPField).
                object fh = c.Module < 0 ? (object)fp : (c.Module < fp.Modules.Count ? fp.Modules[c.Module] : null);
                BaseField bf = fh == null ? null : (c.Module < 0 ? fp.Fields : fp.Modules[c.Module].Fields)[c.Name.Substring(0, eq)];
                if (bf == null || !bf.guiActive) { Debug.LogWarning("[Conjunction] Field command refused (not a part-window field): " + c.Name); return; }
                bool done = SetField(fp, c.Module, c.Name.Substring(0, eq), c.Name.Substring(eq + 1));
                Debug.Log("[Conjunction] " + v.vesselName + ": pilot set " + c.Name + " on " + fp.partInfo.name + (done ? "" : " (no change)"));
                return;
            }
            if (c.Kind == PilotCommand.Eva)
            {
                Part hp = null;
                for (int i = 0; i < v.parts.Count; i++) if (v.parts[i].flightID == c.Part) { hp = v.parts[i]; break; }
                if (hp == null) { Debug.LogWarning("[Conjunction] EVA dropped: part " + c.Part + " not on " + v.vesselName); return; }
                EvaSync.Apply(v, hp, c.Name, c.Module);
                return;
            }
            if (c.Kind == PilotCommand.PartEvent)
            {
                Part part = null;
                for (int i = 0; i < v.parts.Count; i++) if (v.parts[i].flightID == c.Part) { part = v.parts[i]; break; }
                if (part == null) { Debug.LogWarning("[Conjunction] Pilot command dropped: part " + c.Part + " not on " + v.vesselName); return; }
                BaseEventList events = c.Module < 0 ? part.Events : (c.Module < part.Modules.Count ? part.Modules[c.Module].Events : null);
                BaseEvent ev = events != null ? events[c.Name] : null;
                if (ev == null) { Debug.LogWarning("[Conjunction] Pilot command dropped: no event " + c.Name + " on " + part.partInfo.name); return; }
                if (!ev.active) { Debug.Log("[Conjunction] Pilot command ignored: " + c.Name + " is not available on " + part.partInfo.name + " right now"); return; }
                Debug.Log("[Conjunction] " + v.vesselName + ": pilot used " + c.Name + " on " + part.partInfo.name);
                ev.Invoke();
            }
        }
    }
}
