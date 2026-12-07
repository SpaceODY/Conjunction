using System.Collections.Generic;

namespace Conjunction.Shared
{
    public enum PauseDecision { RunStock, SkipKeepInputLock }

    /// <summary>
    /// Stock behaviour Conjunction overrides (stock-behaviour.md): the clock never stops for a menu or dialog, and the
    /// first-visit intros and the physics-warp warning never appear. Pure rules; the Harmony hooks are Client/StockBehaviour.cs.
    /// </summary>
    public static class StockRules
    {
        /// <summary>FlightDriver.SetPause(pause): a pause request is dropped (Time.timeScale stays, no onGamePause) but its
        /// input lock is still taken, so keys typed into the menu don't stage or steer. Unpause always runs stock, which
        /// releases that lock and re-applies the current warp rate.</summary>
        public static PauseDecision ForSetPause(bool pause) => pause ? PauseDecision.SkipKeepInputLock : PauseDecision.RunStock;

        /// <summary>Stock methods (type, method) that call SetPause(false) only `if (FlightDriver.Pause)` (IL, 1.12.5). Since Pause
        /// stays false they never released the "gamePause" input lock: Esc to close the flight menu, closing a KSC facility,
        /// closing KSPedia. While they run, Pause reads as PauseSeenByGuard.</summary>
        public static readonly string[][] UnpauseGuards =
        {
            new[] { "PauseMenu", "Update" },
            new[] { "KSP.UI.Screens.UISpaceCenter", "UnPause" },
            new[] { "KSPAssets.KSPedia.KSPediaSpawner", "Hide" },
            new[] { "KSPAssets.KSPedia.KSPedia", "OnClickClose" },
            new[] { "KSPAssets.KSPedia.KSPedia", "OnBtnPauseFalse" },
        };

        /// <summary>What FlightDriver.Pause reads inside an UnpauseGuards method: paused exactly when our pause lock is held.</summary>
        public static bool PauseSeenByGuard(bool pauseLockHeld) => pauseLockHeld;

        /// <summary>Time scale to restore when the in-flight action-group panel closes. Stock saves the rate when the panel
        /// opens and froze time meanwhile; we never freeze, so the rate now (warp may have changed) is the right one, unless
        /// something left it at 0, in which case the saved rate (or 1) wins so time can't stay stopped.</summary>
        public static float ActionPanelRestore(float saved, float now) => now > 0f ? now : (saved > 0f ? saved : 1f);

        /// <summary>ScenarioNewGameIntro fields that mark each first-visit intro (KSC with Gene, VAB/SPH, Tracking Station) as seen.</summary>
        public static readonly string[] IntroFlags = { "kscComplete", "editorComplete", "tsComplete" };

        /// <summary>Part name the 1.8 control-surface craft upgrade (v180_ModuleControlSurface.GetBaseModule) looks up: in a
        /// craft file the node's "part" value up to its first '_' ("elevon1_4290000000" -> "elevon1"), in a save the "name"
        /// value. Stock throws when a craft "part" value has no '_'; here the whole value is used instead.</summary>
        public static string UpgradePartName(string partValue, string nameValue, bool craft)
        {
            if (!craft) return nameValue;
            if (partValue == null) return null;
            int u = partValue.IndexOf('_');
            return u < 0 ? partValue : partValue.Substring(0, u);
        }

        /// <summary>Index of the module the 1.8 control-surface upgrade should use: stock wants a module whose type is named
        /// exactly "ModuleControlSurface", searched from the end. Mods that swap in a subclass (Atmosphere Autopilot's
        /// SyncModuleControlSurface) leave none, and stock then throws, so every pre-1.8 craft with a control surface
        /// (most stock planes) fails to load. Falls back to the last module that is a control surface; -1 if none.</summary>
        public static int ControlSurfaceIndex(IList<string> typeNames, IList<bool> isControlSurface)
        {
            for (int i = typeNames.Count - 1; i >= 0; i--) if (typeNames[i] == "ModuleControlSurface") return i;
            for (int i = isControlSurface.Count - 1; i >= 0; i--) if (isControlSurface[i]) return i;
            return -1;
        }

        /// <summary>The one line logged at load.</summary>
        public static string LoadLine(IList<string> on, IList<string> failed)
        {
            string s = "Stock overrides: " + (on.Count > 0 ? string.Join(", ", on) : "none");
            if (failed.Count > 0) s += "; NOT applied (hook missing): " + string.Join(", ", failed);
            return s;
        }
    }
}
