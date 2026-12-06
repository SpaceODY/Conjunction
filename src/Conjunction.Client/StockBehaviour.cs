using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Conjunction.Shared;
using HarmonyLib;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Stock behaviour Conjunction replaces (docs/conjunction/stock-behaviour.md):
    /// - Nothing pauses the clock: every stock pause funnels into FlightDriver.SetPause(true) (Esc menu in flight/editor,
    ///   KSC menu, F3 flight results, quicksave/load dialogs, alarms, KSPedia, facility pause, Making History dialogs).
    ///   A prefix drops the pause but keeps its "gamePause" input lock; the paired SetPause(false) runs stock.
    /// - The in-flight action-group panel sets Time.timeScale = 0 itself (PauseTime coroutine): replaced with one that only
    ///   fires the "shown" events; on close the live rate is kept.
    /// - First-visit intros (ScenarioNewGameIntro: KSC, VAB/SPH, Tracking Station) are marked seen and never set up.
    /// - The physics-warp warning dialog never shows.
    /// - Stock bug fix: selecting (TS) or targeting a vessel while patched conics are locked hid its map icon for good.
    /// - The game keeps simulating while unfocused (Application.runInBackground), set at runtime only; settings.cfg is not written.
    /// </summary>
    public static class StockBehaviour
    {
        private static bool _installed;
        private static FieldInfo _prevScale, _showPhyWarn;

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            var h = new Harmony("conjunction.stock");
            var on = new List<string>(); var failed = new List<string>();
            Hook(h, AccessTools.Method(typeof(FlightDriver), "SetPause", new[] { typeof(bool), typeof(bool) }), nameof(SetPausePrefix), "no pause", on, failed);
            Hook(h, AccessTools.Method(typeof(ActionGroupsFlightController), "PauseTime"), nameof(PauseTimePrefix), "action groups keep time", on, failed);
            Hook(h, AccessTools.Method(typeof(ActionGroupsFlightController), "ExitPanelActions"), nameof(ExitPanelPrefix), null, on, failed);
            Hook(h, AccessTools.Method(typeof(ScenarioNewGameIntro), "OnTutorialSetup"), nameof(IntroPrefix), "no first-visit intros", on, failed);
            Hook(h, AccessTools.Method(typeof(TimeWarp), "ShowPWarpWarning"), nameof(PWarpPrefix), "no physics-warp warning", on, failed);
            try
            {
                var att = AccessTools.Method(typeof(Vessel), "AttachPatchedConicsSolver");
                if (att == null) failed.Add("map icons kept on select");
                else { h.Patch(att, prefix: new HarmonyMethod(typeof(StockBehaviour), nameof(AttachPrefix)), postfix: new HarmonyMethod(typeof(StockBehaviour), nameof(AttachPostfix))); on.Add("map icons kept on select"); }
            }
            catch (Exception e) { failed.Add("map icons kept on select"); Debug.LogError("[Conjunction] Stock hook map icons failed: " + e.Message); }
            _prevScale = AccessTools.Field(typeof(ActionGroupsFlightController), "previousTimeScale");
            _showPhyWarn = AccessTools.Field(typeof(TimeWarp), "showPhyWarpWarning");
            on.Add("run in background");
            Debug.Log("[Conjunction] " + StockRules.LoadLine(on, failed));
        }

        private static void Hook(Harmony h, MethodBase m, string prefix, string label, List<string> on, List<string> failed)
        {
            string name = label ?? prefix;
            try
            {
                if (m == null) { failed.Add(name); return; }
                h.Patch(m, prefix: new HarmonyMethod(typeof(StockBehaviour), prefix));
                if (label != null) on.Add(label);
            }
            catch (Exception e) { failed.Add(name); Debug.LogError("[Conjunction] Stock hook " + name + " failed: " + e.Message); }
        }

        /// <summary>Called every frame from the addon: keeps simulating when alt-tabbed and keeps the warp warning off
        /// (TimeWarp's own flag, so the first warp key press isn't swallowed by a skipped dialog).</summary>
        public static void Update()
        {
            if (!Application.runInBackground) Application.runInBackground = true;
            var tw = TimeWarp.fetch;
            if (tw != null && _showPhyWarn != null && (bool)_showPhyWarn.GetValue(tw)) _showPhyWarn.SetValue(tw, false);
        }

        private static bool SetPausePrefix(bool __0)
        {
            if (StockRules.ForSetPause(__0) == PauseDecision.RunStock) return true;
            InputLockManager.SetControlLock(ControlTypes.ALL_SHIP_CONTROLS | ControlTypes.TIMEWARP, "gamePause");
            return false;
        }

        private static bool PauseTimePrefix(ActionGroupsFlightController __instance, ref IEnumerator __result)
        {
            __result = Shown(__instance);
            return false;
        }

        private static IEnumerator Shown(ActionGroupsFlightController c)
        {
            yield return null;
            if (c != null && _prevScale != null) _prevScale.SetValue(c, Time.timeScale);
            GameEvents.onGUIActionGroupFlightShown.Fire();
            GameEvents.onGUIActionGroupShown.Fire();
        }

        private static void ExitPanelPrefix(ActionGroupsFlightController __instance)
        {
            if (_prevScale == null || __instance == null) return;
            _prevScale.SetValue(__instance, StockRules.ActionPanelRestore((float)_prevScale.GetValue(__instance), Time.timeScale));
        }

        private static bool IntroPrefix(ScenarioNewGameIntro __instance)
        {
            foreach (var f in StockRules.IntroFlags) { var fi = AccessTools.Field(typeof(ScenarioNewGameIntro), f); if (fi != null) fi.SetValue(__instance, true); }
            return false;
        }

        // Stock bug (IL-confirmed, seen in the Tracking Station on slot 3): with patched conics still locked (Tracking Station /
        // Mission Control not upgraded), Vessel.AttachPatchedConicsSolver attaches nothing but still switches the orbit
        // renderer's icon off (drawNodes = false). DetachPatchedConicsSolver returns early when nothing is attached, so the icon
        // never comes back: every vessel selected in the Tracking Station (or targeted in flight) loses its map icon for good.
        // When the call attached nothing, put the renderer back as it was.
        private static void AttachPrefix(Vessel __instance, out IconState __state)
        {
            var r = __instance != null ? __instance.orbitRenderer : null;
            __state = r == null ? default(IconState) : new IconState { Valid = true, Nodes = r.drawNodes, Icons = r.drawIcons };
        }

        private static void AttachPostfix(Vessel __instance, IconState __state)
        {
            if (!__state.Valid || __instance == null || __instance.PatchedConicsAttached || __instance.orbitRenderer == null) return;
            __instance.orbitRenderer.drawNodes = __state.Nodes;
            __instance.orbitRenderer.drawIcons = __state.Icons;
        }

        public struct IconState { public bool Valid, Nodes; public OrbitRendererBase.DrawIcons Icons; }

        private static bool PWarpPrefix(TimeWarp __instance)
        {
            if (_showPhyWarn != null) _showPhyWarn.SetValue(__instance, false);
            return false;
        }
    }
}
