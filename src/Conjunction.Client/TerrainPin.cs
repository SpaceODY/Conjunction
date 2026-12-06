using System;
using Conjunction.Shared;
using HarmonyLib;
using KSP.UI.Screens.Settings.Controls;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// The server's terrain detail (LimitSet.TerrainDetail) while connected. KSP's terrain detail preset decides how finely the
    /// ground collider is built near a vessel; players on different presets see a landed vessel at slightly different heights
    /// (measured 1-3 cm at the KSC, High vs Low, harness groundprobe 2026-12-06). The player's own preset comes back on leaving.
    /// The settings slider is locked while the server pins it.
    /// </summary>
    public static class TerrainPin
    {
        public static ClientSession Session;
        private static string _own, _pinned;
        private static bool _installed;

        public static string Pinned => _pinned;

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            var h = new Harmony("conjunction.terrain");
            var start = AccessTools.Method(typeof(SettingsTerrainDetail), "Start");
            var apply = AccessTools.Method(typeof(SettingsTerrainDetail), "OnApply");
            if (start != null) h.Patch(start, postfix: new HarmonyMethod(typeof(TerrainPin), nameof(StartPostfix)));
            if (apply != null) h.Patch(apply, prefix: new HarmonyMethod(typeof(TerrainPin), nameof(ApplyPrefix)));
            if (start == null || apply == null) Debug.LogWarning("[Conjunction] Terrain detail: settings control not found, slider stays unlocked");
        }

        /// <summary>Every frame: apply the server's preset once it is known, restore the player's own after leaving.</summary>
        public static void Update()
        {
            var list = PQSCache.PresetList;
            if (list == null) return;
            var s = Session;
            string want = s != null && s.State == SessionState.Connected && s.Limits != null ? s.Limits.TerrainPreset : "";
            if (want.Length > 0)
            {
                if (_own == null) _own = list.preset;
                if (list.preset != want && list.presets != null && list.presets.Count > 0)
                {
                    try { list.SetPreset(want); Debug.Log("[Conjunction] Terrain detail set by the server: " + want + " (yours: " + _own + ")"); }
                    catch (Exception e) { Debug.LogWarning("[Conjunction] Terrain detail " + want + " not applied: " + e.Message); }
                }
                _pinned = want;
            }
            else if (_pinned != null)
            {
                if (_own != null && list.preset != _own)
                {
                    try { list.SetPreset(_own); Debug.Log("[Conjunction] Terrain detail back to yours: " + _own); } catch (Exception) { }
                }
                _pinned = null; _own = null;
            }
        }

        private static void StartPostfix(SettingsTerrainDetail __instance)
        {
            if (_pinned == null) return;
            if (__instance.slider != null) __instance.slider.interactable = false;
            if (__instance.valueText != null) __instance.valueText.text = _pinned + " (set by the server)";
        }

        /// <summary>The settings screen's Apply writes the slider's preset: not while the server pins it.</summary>
        private static bool ApplyPrefix() => _pinned == null;
    }
}
