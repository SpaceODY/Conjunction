using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// The founder's controls for their nation (ui.md "Administration building"), a stock popup opened from the Conjunction window's Nation tab or the Administration panel's
    /// "Manage my nation..." button, any time: rename, colour, lock joining with a password or open it to everyone, remove members
    /// (barred until let back in), hand the nation to another member. The server
    /// checks that the sender is the founder (NationManage) and keeps only a hash of the password.
    /// </summary>
    public static class NationManage
    {
        public static ClientSession Session;
        public static Func<string, string> Mask = s => s;
        private static PopupDialog _dlg, _confirm;
        private static string _pw = "", _builtFor = "", _rename = "";
        private static int _membersShown = -1, _removedShown = -1;
        private const string LockId = "ConjunctionNationManage";
        private static GameScenes _openedIn = GameScenes.LOADING;
        public static bool IsOpen { get { return _dlg != null; } }

        private static bool On { get { return Session != null && Session.State == SessionState.Connected; } }

        /// <summary>Am I the founder of the nation I am in?</summary>
        public static bool IsFounder
        {
            get
            {
                if (!On || Session.MyNation.Length == 0) return false;
                NationInfo n; return Session.Nations.TryGetValue(Session.MyNation, out n) && string.Equals(n.Founder, Session.MyName, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static List<string> Members()
        {
            var l = new List<string>();
            foreach (var kv in Session.PlayerNations)
                if (string.Equals(kv.Value, Session.MyNation, StringComparison.OrdinalIgnoreCase) && !string.Equals(kv.Key, Session.MyName, StringComparison.OrdinalIgnoreCase)) l.Add(kv.Key);
            l.Sort(StringComparer.OrdinalIgnoreCase);
            return l;
        }

        /// <summary>Every frame from ConjunctionAddon.Update.</summary>
        public static void Update()
        {
            if (_dlg == null) return;
            if (!IsFounder || HighLogic.LoadedScene != _openedIn) { Close(); return; }   // opened from the window in any scene; closes on a scene change
            if (_builtFor != Session.MyNation || _membersShown != Members().Count || _removedShown != Removed().Count) { Close(); Open(); }   // renamed, joined, removed
        }

        public static void Open()
        {
            if (_dlg != null || !IsFounder) return;
            const float W = 400;
            string nation = Session.MyNation;
            var members = Members();
            var removed = Removed();
            _builtFor = nation; _membersShown = members.Count; _removedShown = removed.Count; _pw = ""; _rename = nation;
            var items = new List<DialogGUIBase>();
            // name and colour
            items.Add(new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                new DialogGUITextInput(nation, false, Protocol.MaxNameLength, t => { _rename = t ?? ""; return _rename; }, W - 130, 28),
                new DialogGUIButton("Rename", () => Session.SendNationManage(NationOp.Rename, _rename.Trim()),
                    () => Hashing.IsValidName(_rename.Trim()) && _rename.Trim() != nation, 120, 28, false)));
            var row = new List<DialogGUIBase> { new DialogGUILabel("Colour", 60, 26) };
            foreach (var pc in NationChoice.Presets) { string c = pc; row.Add(new DialogGUIButton(NationChoice.PresetSprite(c), () => Session.SendNationManage(NationOp.Color, c), 26, 26, false)); }
            items.Add(new DialogGUIHorizontalLayout(false, false, 3, new RectOffset(), TextAnchor.MiddleLeft, row.ToArray()));
            items.Add(new DialogGUISpace(8));
            items.Add(new DialogGUILabel("<b>Who can join</b>", W, 22));
            items.Add(new DialogGUILabel(() => Locked
                ? "<b>Locked.</b> <color=#9aa4ad>Only players you give the password to can join.</color>"
                : "<b>Open.</b> <color=#9aa4ad>Anyone on this server can join.</color>", W, 40));
            var pwIn = new DialogGUITextInput("", false, NationInfo.MaxPasswordLength, t => { _pw = t ?? ""; return _pw; }, W - 130, 28);
            items.Add(new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                pwIn,
                new DialogGUIButton(() => Locked ? "New password" : "Lock", () => { Session.SendNationManage(NationOp.SetPassword, _pw); }, () => _pw.Length >= 4, 120, 28, false)));
            items.Add(new DialogGUILabel("<color=#9aa4ad><size=11>At least 4 characters. The server keeps only a scrambled copy (a hash): nobody, the server owner included, can read it. Members already in stay in.</size></color>", W, 30));
            items.Add(new DialogGUIButton("Open to everyone", () => Session.SendNationManage(NationOp.SetPassword, ""), () => Locked, W, 28, false));
            items.Add(new DialogGUISpace(8));
            items.Add(new DialogGUILabel("<b>Members</b>", W, 22));
            if (members.Count == 0) items.Add(new DialogGUILabel("<color=#9aa4ad>Nobody else yet.</color>", W, 22));
            foreach (var m in members)
            {
                string who = m;
                items.Add(new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                    new DialogGUILabel(Mask(who), W - 200, 28),
                    new DialogGUIButton("Make founder", () => ConfirmHandOver(who, nation), 100, 28, false),
                    new DialogGUIButton("Remove", () => Confirm(who, nation), 90, 28, false)));
            }
            if (removed.Count > 0)
            {
                items.Add(new DialogGUISpace(8));
                items.Add(new DialogGUILabel("<b>Removed players</b> <color=#9aa4ad>(cannot join again until you let them)</color>", W, 22));
                foreach (var r in removed)
                {
                    string who = r;
                    items.Add(new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                        new DialogGUILabel(Mask(who), W - 130, 28),
                        new DialogGUIButton("Let back in", () => Session.SendNationManage(NationOp.LetBack, who), 120, 28, false)));
                }
            }
            items.Add(new DialogGUISpace(6));
            items.Add(new DialogGUIButton("Close", () => { }, W, 28, true));
            var dlg = new MultiOptionDialog("ConjNationManage", "", "Manage " + nation, HighLogic.UISkin, W + 20, items.ToArray());
            _dlg = SolidPopup.Apply(PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, false));
            if (_dlg == null) return;
            InputLockManager.SetControlLock(NationChoice.Locks, LockId); _openedIn = HighLogic.LoadedScene;
            var me = _dlg;
            _dlg.onDestroy.AddListener(() => { if (_dlg == me) _dlg = null; if (_dlg != null) return; _pw = ""; InputLockManager.RemoveControlLock(LockId); });   // a rebuilt window is already open: keep its lock
            NationChoice.Mask(pwIn);
            Debug.Log("[Conjunction] Nation management opened (" + members.Count + " other members)");
        }

        public static void Close() { if (_confirm != null) _confirm.Dismiss(); if (_dlg != null) { var d = _dlg; _dlg = null; d.Dismiss(); } }

        private static List<string> Removed()
        {
            NationInfo n; return On && Session.Nations.TryGetValue(Session.MyNation, out n) ? new List<string>(n.Barred) : new List<string>();
        }

        private static void ConfirmHandOver(string who, string nation)
        {
            if (_confirm != null) _confirm.Dismiss();
            var dlg = new MultiOptionDialog("ConjNationHandOver", "Make " + Mask(who) + " the founder of " + nation + "? They get these controls and you become an ordinary member. Only they can give it back.",
                "Hand over your nation", HighLogic.UISkin, 360,
                new DialogGUIButton("Hand over", () => Session.SendNationManage(NationOp.Transfer, who), true),
                new DialogGUIButton("Cancel", () => { }, true));
            _confirm = SolidPopup.Apply(PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, true));
            if (_confirm != null) _confirm.onDestroy.AddListener(() => _confirm = null);
        }

        private static bool Locked { get { NationInfo n; return On && Session.Nations.TryGetValue(Session.MyNation, out n) && n.Locked; } }

        private static void Confirm(string who, string nation)
        {
            if (_confirm != null) _confirm.Dismiss();
            var dlg = new MultiOptionDialog("ConjNationKick", "Remove " + Mask(who) + " from " + nation + "? They keep their ships and astronauts and can found or join another nation. They cannot join yours again unless you let them back in.", "Remove a member", HighLogic.UISkin, 360,
                new DialogGUIButton("Remove", () => Session.SendNationManage(NationOp.Kick, who), true),
                new DialogGUIButton("Cancel", () => { }, true));
            _confirm = SolidPopup.Apply(PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, true));
            if (_confirm != null) _confirm.onDestroy.AddListener(() => _confirm = null);
        }
    }
}
