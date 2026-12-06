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

        /// <summary>Time scale to restore when the in-flight action-group panel closes. Stock saves the rate when the panel
        /// opens and froze time meanwhile; we never freeze, so the rate now (warp may have changed) is the right one, unless
        /// something left it at 0, in which case the saved rate (or 1) wins so time can't stay stopped.</summary>
        public static float ActionPanelRestore(float saved, float now) => now > 0f ? now : (saved > 0f ? saved : 1f);

        /// <summary>ScenarioNewGameIntro fields that mark each first-visit intro (KSC with Gene, VAB/SPH, Tracking Station) as seen.</summary>
        public static readonly string[] IntroFlags = { "kscComplete", "editorComplete", "tsComplete" };

        /// <summary>The one line logged at load.</summary>
        public static string LoadLine(IList<string> on, IList<string> failed)
        {
            string s = "Stock overrides: " + (on.Count > 0 ? string.Join(", ", on) : "none");
            if (failed.Count > 0) s += "; NOT applied (hook missing): " + string.Join(", ", failed);
            return s;
        }
    }
}
