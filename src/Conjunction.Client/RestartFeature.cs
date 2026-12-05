using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using KSP.Localization;
using UnityEngine;
using UnityEngine.UI;

namespace Conjunction
{
    /// <summary>
    /// "Restart" replaces stock Revert. It deletes the craft of the current launch (and everything it
    /// dropped) and puts a fresh copy on the pad, or returns to the VAB/SPH with it. The clock is NOT
    /// rewound: the universe continues from the current time.
    /// The button is added to the stock pause (Esc) menu, in the slot where "Revert Flight" normally is.
    /// </summary>
    public sealed class RestartFeature
    {
        private sealed class LaunchInfo
        {
            public string CraftPath, Flag, Site;
            public VesselCrewManifest Manifest;
            public EditorFacility Facility;
            public readonly HashSet<Guid> Family = new HashSet<Guid>(); // the launched craft and every piece that came off it
        }

        private static readonly FieldInfo PauseFetch = typeof(PauseMenu).GetField("fetch", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo PauseDialog = typeof(PauseMenu).GetField("dialog", BindingFlags.NonPublic | BindingFlags.Instance);

        private readonly UniverseSync _universe;
        private LaunchInfo _launch;
        private bool _hooked;
        private PopupDialog _confirm;

        public RestartFeature(UniverseSync universe) { _universe = universe; Instance = this; }

        /// <summary>True when the vessel being flown belongs to a launch that can be restarted.</summary>
        public bool Available
        {
            get
            {
                var v = FlightGlobals.ActiveVessel;
                return _universe.Active && HighLogic.LoadedScene == GameScenes.FLIGHT && _launch != null && v != null && _launch.Family.Contains(v.id);
            }
        }

        public void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            GameEvents.onFlightReady.Add(OnFlightReady);
            GameEvents.onPartDeCoupleNewVesselComplete.Add(OnSplit);
            GameEvents.onVesselsUndocking.Add(OnSplit);
            GameEvents.onCrewOnEva.Add(OnEva);
            GameEvents.onPartCouple.Add(OnCouple);
        }

        public void Unhook()
        {
            if (!_hooked) return;
            _hooked = false;
            GameEvents.onFlightReady.Remove(OnFlightReady);
            GameEvents.onPartDeCoupleNewVesselComplete.Remove(OnSplit);
            GameEvents.onVesselsUndocking.Remove(OnSplit);
            GameEvents.onCrewOnEva.Remove(OnEva);
            GameEvents.onPartCouple.Remove(OnCouple);
            _launch = null;
        }

        // A flight that began as a new launch (not by switching to an existing vessel) is restartable.
        private void OnFlightReady()
        {
            _launch = null;
            var v = FlightGlobals.ActiveVessel;
            if (v == null || FlightDriver.StartupBehaviour != FlightDriver.StartupBehaviours.NEW_FROM_FILE) return;
            if (v.situation != Vessel.Situations.PRELAUNCH || string.IsNullOrEmpty(FlightDriver.newShipToLoadPath) || !File.Exists(FlightDriver.newShipToLoadPath)) return;
            _launch = new LaunchInfo
            {
                CraftPath = FlightDriver.newShipToLoadPath,
                Flag = FlightDriver.newShipFlagURL,
                Site = FlightDriver.LaunchSiteName,
                Manifest = FlightDriver.newShipManifest,
                Facility = ShipConstruction.ShipType
            };
            _launch.Family.Add(v.id);
            Debug.Log("[Conjunction] Restart available for '" + v.vesselName + "' from " + _launch.Site);
        }

        private void OnSplit(Vessel a, Vessel b)
        {
            if (_launch == null || a == null || b == null) return;
            if (_launch.Family.Contains(a.id) || _launch.Family.Contains(b.id)) { _launch.Family.Add(a.id); _launch.Family.Add(b.id); }
        }

        private void OnEva(GameEvents.FromToAction<Part, Part> a)
        {
            if (_launch == null || a.from == null || a.to == null || a.from.vessel == null || a.to.vessel == null) return;
            if (_launch.Family.Contains(a.from.vessel.id)) _launch.Family.Add(a.to.vessel.id);
        }

        // Once this craft joins something that was not part of the launch (a station, another player's
        // ship), deleting "the craft" would delete that too. Restart is withdrawn for the rest of the flight.
        private void OnCouple(GameEvents.FromToAction<Part, Part> a)
        {
            if (_launch == null || a.from == null || a.to == null || a.from.vessel == null || a.to.vessel == null) return;
            bool f = _launch.Family.Contains(a.from.vessel.id), t = _launch.Family.Contains(a.to.vessel.id);
            if (f != t)
            {
                _launch = null;
                Debug.Log("[Conjunction] Restart withdrawn: craft joined a vessel from outside this launch");
            }
        }

        // ---------------------------------------------------------------- pause menu

        // Harmony postfix on PauseMenu.draw(): the stock menu is rebuilt from this list each time it opens, so the button is
        // added to the list (after "Resume Flight") instead of cloned into the live UI. Shown only while Available.
        internal static RestartFeature Instance;
        private bool _injectFailed, _loggedInject;
        /// <summary>If the pause-menu button could not be added, the Conjunction window shows a fallback button.</summary>
        public bool NeedsFallbackButton => (_injectFailed || _patchMissing) && Available;
        private static bool _patchMissing, _patched;

        public static void InstallPatch(HarmonyLib.Harmony h)
        {
            if (_patched) return;
            _patched = true;
            var m = HarmonyLib.AccessTools.Method(typeof(PauseMenu), "draw");
            if (m == null) { _patchMissing = true; Debug.LogError("[Conjunction] PauseMenu.draw not found; Restart uses the fallback button"); return; }
            h.Patch(m, postfix: new HarmonyLib.HarmonyMethod(typeof(RestartFeature), nameof(DrawPostfix)));
        }

        private static void DrawPostfix(ref DialogGUIBase[] __result)
        {
            var self = Instance;
            if (self == null || !self._hooked || HighLogic.LoadedScene != GameScenes.FLIGHT || __result == null) return;
            try
            {
                var button = new DialogGUIButton("Restart Flight", self.ShowConfirm, () => true, false);
                button.OptionEnabledCondition = () => self.Available;
                var list = new List<DialogGUIBase>(__result);
                if (!Insert(list, button, Localizer.Format("#autoLOC_360539"))) { self._injectFailed = true; return; }
                __result = list.ToArray();
                self._injectFailed = false;
                if (!self._loggedInject) { self._loggedInject = true; Debug.Log("[Conjunction] Restart button added to the pause menu"); }
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Could not add Restart to the pause menu: " + e); self._injectFailed = true; }
        }

        // Puts b right after the button labelled `after`, at whatever depth the layout groups put it.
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

        private static PopupDialog GetPauseDialog()
        {
            if (PauseFetch == null || PauseDialog == null) return null;
            var menu = PauseFetch.GetValue(null) as PauseMenu;
            return menu != null ? PauseDialog.GetValue(menu) as PopupDialog : null;
        }

        public void ShowConfirm()
        {
            if (!Available || _confirm != null) return;
            // Same as stock Revert: the pause menu steps aside while the confirmation is up, and returns on Cancel.
            var pauseDialog = GetPauseDialog();
            if (pauseDialog != null) pauseDialog.gameObject.SetActive(false);
            string building = _launch.Facility == EditorFacility.SPH ? "Spaceplane Hangar" : "Vehicle Assembly Building";
            _confirm = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("ConjunctionRestart",
                    "This deletes the craft from this launch, including dropped stages, and starts again.\nThe clock is not rewound: time already passed stays passed.",
                    "Restart Flight", HighLogic.UISkin, 420f,
                    new DialogGUIButton("Restart at " + _launch.Site, () => Restart(false), true),
                    new DialogGUIButton("Back to the " + building, () => Restart(true), true),
                    new DialogGUIButton("Cancel", () => { }, true)),
                false, HighLogic.UISkin);
            // PopupDialog.Dismiss() never calls OnDismiss (IL, 1.12.5); onDestroy fires for every way the dialog closes.
            _confirm.onDestroy.AddListener(() =>
            {
                _confirm = null;
                var d = GetPauseDialog();
                if (d != null && PauseMenu.exists && PauseMenu.isOpen) d.gameObject.SetActive(true);
            });
        }

        // ---------------------------------------------------------------- the restart itself

        private void Restart(bool toEditor)
        {
            _confirm = null;
            var info = _launch;
            if (info == null) return;
            _launch = null;
            try
            {
                int removed = 0;
                foreach (var id in info.Family)
                {
                    var v = FlightGlobals.FindVessel(id);
                    if (v == null) continue;
                    // The crew go back to the roster alive; the craft is deleted, not destroyed.
                    foreach (var kerbal in v.GetVesselCrew())
                        if (kerbal.rosterStatus == ProtoCrewMember.RosterStatus.Assigned) kerbal.rosterStatus = ProtoCrewMember.RosterStatus.Available;
                    _universe.RemoveOnServer(id);
                    FlightGlobals.RemoveVessel(v); // so the save written below no longer contains it
                    removed++;
                }
                Debug.Log("[Conjunction] Restart: deleted " + removed + " vessel(s), " + (toEditor ? "returning to the editor" : "relaunching at " + info.Site) + " at UT " + Planetarium.GetUniversalTime().ToString("F1"));

                if (PauseMenu.exists && PauseMenu.isOpen) PauseMenu.Close();
                FlightDriver.SetPause(false, false);

                if (toEditor)
                {
                    GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                    EditorDriver.StartAndLoadVessel(info.CraftPath, info.Facility == EditorFacility.SPH ? EditorFacility.SPH : EditorFacility.VAB);
                }
                else
                {
                    // Stock launch path: saves the current game (current time, craft already removed) and loads the craft file.
                    FlightDriver.StartWithNewLaunch(info.CraftPath, info.Flag, info.Site, info.Manifest);
                }
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Restart failed: " + e); }
        }
    }
}
