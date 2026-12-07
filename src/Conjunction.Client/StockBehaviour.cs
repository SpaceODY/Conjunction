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
    /// - Stock bug fix: pre-1.8 craft (most stock ships) failed to load when a mod swapped ModuleControlSurface for a subclass
    ///   (Atmosphere Autopilot) or removed it (FAR): the 1.8 craft upgrade threw on the missing module.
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
            _pauseField = AccessTools.Field(typeof(FlightDriver), "pause");
            int guarded = 0;
            foreach (var t in StockRules.UnpauseGuards)
            {
                string label = "unpause " + t[0] + "." + t[1];
                try
                {
                    var m = _pauseField == null ? null : AccessTools.Method(AccessTools.TypeByName(t[0]), t[1]);
                    if (m == null) { failed.Add(label); continue; }
                    h.Patch(m, prefix: new HarmonyMethod(typeof(StockBehaviour), nameof(GuardPrefix)), finalizer: new HarmonyMethod(typeof(StockBehaviour), nameof(GuardFinalizer)));
                    guarded++;
                }
                catch (Exception e) { failed.Add(label); Debug.LogError("[Conjunction] Stock hook " + label + " failed: " + e.Message); }
            }
            if (guarded > 0) on.Add("menus release their input lock");
            try
            {
                var att = AccessTools.Method(typeof(Vessel), "AttachPatchedConicsSolver");
                if (att == null) failed.Add("map icons kept on select");
                else { h.Patch(att, prefix: new HarmonyMethod(typeof(StockBehaviour), nameof(AttachPrefix)), postfix: new HarmonyMethod(typeof(StockBehaviour), nameof(AttachPostfix))); on.Add("map icons kept on select"); }
            }
            catch (Exception e) { failed.Add("map icons kept on select"); Debug.LogError("[Conjunction] Stock hook map icons failed: " + e.Message); }
            try
            {
                var t = AccessTools.TypeByName("SaveUpgradePipeline.v180_ModuleControlSurface");
                var gb = t == null ? null : AccessTools.Method(t, "GetBaseModule");
                var ca = t == null ? null : AccessTools.Method(t, "ConvertControlAuthority");
                if (gb == null || ca == null) failed.Add("old craft load with control-surface mods");
                else
                {
                    h.Patch(gb, postfix: new HarmonyMethod(typeof(StockBehaviour), nameof(BaseModulePostfix)));
                    h.Patch(ca, prefix: new HarmonyMethod(typeof(StockBehaviour), nameof(ConvertAuthorityPrefix)));
                    on.Add("old craft load with control-surface mods");
                }
            }
            catch (Exception e) { failed.Add("old craft load with control-surface mods"); Debug.LogError("[Conjunction] Stock hook craft upgrade failed: " + e.Message); }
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

        // 0.12.0-b bug (demo server, 2026-12-07): Esc menu closed with Esc left flight controls locked. Stock code that
        // unpauses only `if (FlightDriver.Pause)` (StockRules.UnpauseGuards) never ran SetPause(false) because we keep Pause
        // false, so our "gamePause" lock stayed. While one of those methods runs, Pause reads true exactly when that lock is held.
        private static FieldInfo _pauseField;
        private static void GuardPrefix()
        {
            if (StockRules.PauseSeenByGuard(InputLockManager.GetControlLock("gamePause") != ControlTypes.None))
                _pauseField.SetValue(null, true);
        }
        private static Exception GuardFinalizer(Exception __exception)
        {
            _pauseField.SetValue(null, false);   // the clock never pauses under Conjunction
            return __exception;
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

        // Stock bug with control-surface mods (IL-confirmed; seen on the demo server with Atmosphere Autopilot, 2026-12-06):
        // loading a pre-1.8 craft runs v180_ModuleControlSurface, whose GetBaseModule wants a prefab module whose type is
        // named exactly "ModuleControlSurface". AA replaces it with SyncModuleControlSurface (a subclass), FAR removes it;
        // GetBaseModule returns null and ConvertControlAuthority throws, so the stock planes never load.
        // Postfix: fall back to a subclass. Prefix: with no control surface at all, skip the conversion (nothing to convert to).
        private static void BaseModulePostfix(ConfigNode __0, SaveUpgradePipeline.LoadContext __1, ref ModuleControlSurface __result)
        {
            if (__result != null || __0 == null) return;
            try
            {
                string name = StockRules.UpgradePartName(__0.GetValue("part"), __0.GetValue("name"), __1 == SaveUpgradePipeline.LoadContext.Craft);
                var info = name == null ? null : PartLoader.getPartInfoByName(name);
                if (info == null || info.partPrefab == null) return;
                var mods = info.partPrefab.Modules;
                var names = new List<string>(); var cs = new List<bool>();
                for (int i = 0; i < mods.Count; i++) { names.Add(mods[i].GetType().Name); cs.Add(mods[i] is ModuleControlSurface); }
                int k = StockRules.ControlSurfaceIndex(names, cs);
                if (k >= 0) __result = (ModuleControlSurface)mods[k];
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Craft upgrade: control surface lookup failed: " + e.Message); }
        }

        private static bool ConvertAuthorityPrefix(ModuleControlSurface __1) => __1 != null;

        private static bool PWarpPrefix(TimeWarp __instance)
        {
            if (_showPhyWarn != null) _showPhyWarn.SetValue(__instance, false);
            return false;
        }
    }
}
