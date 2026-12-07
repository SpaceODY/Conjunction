using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// The founder's controls for their nation (ui.md "Administration building"), a stock popup opened from the Administration panel's
    /// "Manage my nation..." button: lock joining with a password or open it to everyone (any time), and remove members. The server
    /// checks that the sender is the founder (NationManage) and keeps only a hash of the password.
    /// </summary>
    public static class NationManage
    {
        public static ClientSession Session;
        public static Func<string, string> Mask = s => s;
        private static PopupDialog _dlg, _confirm;
        private static string _pw = "", _builtFor = "";
        private static int _membersShown = -1;
        private const string LockId = "ConjunctionNationManage";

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
            if (!IsFounder || HighLogic.LoadedScene != GameScenes.SPACECENTER) { Close(); return; }
            if (_builtFor != Session.MyNation || _membersShown != Members().Count) { Close(); Open(); }   // renamed, joined, removed
        }

        public static void Open()
        {
            if (_dlg != null || !IsFounder) return;
            const float W = 400;
            string nation = Session.MyNation;
            var members = Members();
            _builtFor = nation; _membersShown = members.Count; _pw = "";
            var items = new List<DialogGUIBase>();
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
                    new DialogGUILabel(Mask(who), W - 100, 28),
                    new DialogGUIButton("Remove", () => Confirm(who, nation), 90, 28, false)));
            }
            items.Add(new DialogGUISpace(6));
            items.Add(new DialogGUIButton("Close", () => { }, W, 28, true));
            var dlg = new MultiOptionDialog("ConjNationManage", "", "Manage " + nation, HighLogic.UISkin, W + 20, items.ToArray());
            _dlg = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, false);
            if (_dlg == null) return;
            InputLockManager.SetControlLock(ControlTypes.KEYBOARDINPUT | ControlTypes.KSC_FACILITIES | ControlTypes.TIMEWARP | ControlTypes.PAUSE | ControlTypes.QUICKSAVE | ControlTypes.QUICKLOAD | ControlTypes.MISC, LockId);
            var me = _dlg;
            _dlg.onDestroy.AddListener(() => { if (_dlg == me) _dlg = null; _pw = ""; InputLockManager.RemoveControlLock(LockId); });
            NationChoice.Mask(pwIn);
            Debug.Log("[Conjunction] Nation management opened (" + members.Count + " other members)");
        }

        public static void Close() { if (_confirm != null) _confirm.Dismiss(); if (_dlg != null) { var d = _dlg; _dlg = null; d.Dismiss(); } }

        private static bool Locked { get { NationInfo n; return On && Session.Nations.TryGetValue(Session.MyNation, out n) && n.Locked; } }

        private static void Confirm(string who, string nation)
        {
            if (_confirm != null) _confirm.Dismiss();
            var dlg = new MultiOptionDialog("ConjNationKick", "Remove " + Mask(who) + " from " + nation + "? They keep their ships and astronauts and can found or join another nation" +
                (Locked ? "." : ". Lock your nation first if they should not be able to join it again."), "Remove a member", HighLogic.UISkin, 360,
                new DialogGUIButton("Remove", () => Session.SendNationManage(NationOp.Kick, who), true),
                new DialogGUIButton("Cancel", () => { }, true));
            _confirm = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, true);
            if (_confirm != null) _confirm.onDestroy.AddListener(() => _confirm = null);
        }
    }
}
