using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KSP.Localization;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// "Report an Issue..." in KSP's own Esc menu, flight (PauseMenu) and Space Center (KSCPauseMenu), after Settings
    /// (ui.md "Report an issue in the Esc menu"). Harmony postfix on each menu's draw(): the stock menu is rebuilt from that list
    /// every time it opens (as RestartFeature does for Restart). The button opens a stock dialog with an optional one-line
    /// description; Continue runs the same reporter as before (IssueReporter.cs: scrubbed zip, folder, prefilled GitHub form).
    /// </summary>
    public static class EscReport
    {
        /// <summary>Writes the report with this description (ConjunctionAddon.ReportFromMenu).</summary>
        public static Action<string> Report;
        public const string Label = "Report an Issue...";
        private static bool _installed;
        private static readonly FieldInfo FlightFetch = AccessTools.Field(typeof(PauseMenu), "fetch");
        private static readonly FieldInfo FlightDialog = AccessTools.Field(typeof(PauseMenu), "dialog");
        private static readonly FieldInfo KscDialog = AccessTools.Field(typeof(KSCPauseMenu), "dialog");
        private static PopupDialog _open;
        // The game does not pause under Conjunction (stock-behaviour.md): keys typed into the description must not fly the ship.
        private const string LockId = "ConjunctionReportIssue";
        private const ControlTypes Locks = ControlTypes.KEYBOARDINPUT | ControlTypes.ALL_SHIP_CONTROLS | ControlTypes.STAGING | ControlTypes.ACTIONS_ALL
            | ControlTypes.TIMEWARP | ControlTypes.MAP_TOGGLE | ControlTypes.CAMERAMODES | ControlTypes.PAUSE | ControlTypes.QUICKSAVE | ControlTypes.QUICKLOAD
            | ControlTypes.VESSEL_SWITCHING | ControlTypes.EVA_INPUT | ControlTypes.THROTTLE | ControlTypes.MISC;
        private static string _what = "";

        public static void Install(Harmony h)
        {
            if (_installed) return;
            _installed = true;
            Patch(h, AccessTools.Method(typeof(PauseMenu), "draw"), nameof(FlightPostfix));
            Patch(h, AccessTools.Method(typeof(KSCPauseMenu), "draw"), nameof(KscPostfix));
        }

        private static void Patch(Harmony h, MethodBase m, string postfix)
        {
            try
            {
                if (m == null) throw new Exception("method not found");
                h.Patch(m, postfix: new HarmonyMethod(typeof(EscReport), postfix));
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Esc menu report button not added (" + postfix + "): " + e.Message); }
        }

        private static void FlightPostfix(ref DialogGUIBase[] __result) { Add(ref __result, "#autoLOC_360624", true); }   // Settings (flight)
        private static void KscPostfix(ref DialogGUIBase[] __result) { Add(ref __result, "#autoLOC_417154", false); }     // Settings (KSC)

        private static void Add(ref DialogGUIBase[] result, string afterLoc, bool flight)
        {
            if (result == null || Report == null) return;
            try
            {
                var list = new List<DialogGUIBase>(result);
                var b = new DialogGUIButton(Label, () => Open(flight), false);
                if (!Insert(list, b, Localizer.Format(afterLoc))) { Debug.LogWarning("[Conjunction] Esc menu: Settings button not found; Report an Issue not added"); return; }
                result = list.ToArray();
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Esc menu report button: " + e); }
        }

        // Right after the button labelled `after`, same size, at whatever depth the stock layout groups put it.
        private static bool Insert(List<DialogGUIBase> items, DialogGUIBase b, string after)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it is DialogGUIButton && it.OptionText == after) { b.width = it.width; b.height = it.height; b.size = it.size; items.Insert(i + 1, b); return true; }
                if (it != null && it.children != null && it.children.Count > 0 && Insert(it.children, b, after)) return true;
            }
            return false;
        }

        private static PopupDialog MenuDialog(bool flight)
        {
            try
            {
                if (flight) { var m = FlightFetch != null ? FlightFetch.GetValue(null) as PauseMenu : null; return m != null && FlightDialog != null ? FlightDialog.GetValue(m) as PopupDialog : null; }
                var k = KSCPauseMenu.Instance; return k != null && KscDialog != null ? KscDialog.GetValue(k) as PopupDialog : null;
            }
            catch (Exception) { return null; }
        }

        public static void Open(bool flight)
        {
            if (_open != null) return;
            // as stock Revert / Save: the menu steps aside while this is up and comes back when it closes
            var menu = MenuDialog(flight);
            if (menu != null) menu.gameObject.SetActive(false);
            _what = "";
            var dlg = new MultiOptionDialog("ConjReportIssue",
                "Conjunction saves a diagnostics file (its lines from KSP.log, this session's events, versions, mod list, OS) with names, addresses, paths and passwords removed, then opens GitHub's bug form in your browser.\n\nNothing is sent by itself: you attach the file there and press Submit.",
                "Report an Issue", HighLogic.UISkin, 440f,
                new DialogGUILabel("What went wrong (optional, one line):"),
                new DialogGUITextInput("", false, 200, s => { _what = s ?? ""; return _what; }, 28f),
                new DialogGUIButton("Save report and open GitHub", () => { var w = _what; Report?.Invoke(w); }, true),
                new DialogGUIButton("Cancel", () => { }, true));
            _open = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin);
            if (_open == null) { if (menu != null) menu.gameObject.SetActive(true); return; }
            InputLockManager.SetControlLock(Locks, LockId);
            // PopupDialog.Dismiss() never calls OnDismiss (IL, 1.12.5); onDestroy fires for every way the dialog closes.
            _open.onDestroy.AddListener(() =>
            {
                _open = null;
                InputLockManager.RemoveControlLock(LockId);
                var d = MenuDialog(flight);
                bool menuOpen = flight ? PauseMenu.exists && PauseMenu.isOpen : KSCPauseMenu.Instance != null;
                if (d != null && menuOpen) d.gameObject.SetActive(true);
            });
        }
    }
}
