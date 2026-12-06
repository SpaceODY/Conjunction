using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// The nation choice as a stock popup (ui.md "Administration building"): pops up by itself once per connection when a player with
    /// no nation reaches the Space Center, and from the Administration panel's "Choose your nation..." button. Join an existing nation
    /// or found one (name + colour); each asks for confirmation because the choice is permanent.
    /// </summary>
    public static class NationChoice
    {
        public static ClientSession Session;
        private static PopupDialog _dlg, _confirm;
        private static string _name = "";
        private static int _color, _nationsShown = -1;
        private static bool _autoShown;
        private static float _sceneAt = -1;
        private static GameScenes _scene = GameScenes.LOADING;
        // The game does not pause under Conjunction: typing a nation name must not move the camera or fire hotkeys.
        private const string LockId = "ConjunctionNationChoice";
        public static bool IsOpen { get { return _dlg != null; } }

        private static bool On { get { return Session != null && Session.State == SessionState.Connected; } }

        /// <summary>Every frame from ConjunctionAddon.Update.</summary>
        public static void Update()
        {
            if (!On) { _autoShown = false; if (_dlg != null) Close(); if (_confirm != null) _confirm.Dismiss(); return; }
            if (_dlg != null && Session.MyNation.Length > 0) Close();
            if (_dlg != null && _nationsShown != Session.Nations.Count) { Close(); Open(); }   // someone founded one meanwhile
            if (HighLogic.LoadedScene != _scene) { _scene = HighLogic.LoadedScene; _sceneAt = Time.realtimeSinceStartup; }
            if (!_autoShown && Session.InUniverse && Session.MyNation.Length == 0 && _scene == GameScenes.SPACECENTER && Time.realtimeSinceStartup - _sceneAt > 2f)
            {
                _autoShown = true;
                Open();
            }
        }

        public static void Open()
        {
            if (_dlg != null || !On || Session.MyNation.Length > 0) return;
            const float W = 440;
            var items = new List<DialogGUIBase>();
            items.Add(new DialogGUILabel("<color=#9aa4ad>Your nation shares one career: funds, science, reputation and the tech tree. Players in other nations race you for the firsts. You cannot change nation later.</color>", W, 52));
            var list = new List<NationInfo>(Session.Nations.Values);
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _nationsShown = Session.Nations.Count;
            if (list.Count > 0)
            {
                items.Add(new DialogGUILabel("<b>Join a nation</b>", W, 22));
                foreach (var n in list)
                {
                    int members = 0; foreach (var kv in Session.PlayerNations) if (string.Equals(kv.Value, n.Name, StringComparison.OrdinalIgnoreCase)) members++;
                    string nm = n.Name;
                    items.Add(new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                        new DialogGUILabel(NationView.Tag(nm) + "<color=#9aa4ad>  " + members + (members == 1 ? " member" : " members") + "</color>", W - 90, 28),
                        new DialogGUIButton("Join", () => Confirm("Join " + nm, "Join " + nm + "? You share its career, funds and science, and you cannot change nation later.", "Join", () => Session.SendNationJoin(nm, "", "")), 80, 28, false)));
                }
            }
            items.Add(new DialogGUILabel("<b>Found a new nation</b>", W, 22));
            items.Add(new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                new DialogGUILabel("Name", 50, 28),
                new DialogGUITextInput(_name, false, Protocol.MaxNameLength, s => { _name = s ?? ""; return _name; }, 220, 28),
                new DialogGUIButton(() => "Colour: " + Swatch(), () => { _color = (_color + 1) % NationInfo.Palette.Length; }, () => true, W - 280, 28, false)));
            items.Add(new DialogGUIButton(() => "Found " + (Name.Length > 0 ? "<color=" + UiLayout.TextColor(Col) + ">" + ClientSession.Plain(Name) + "</color>" : "nation"),
                () => { string n = Name, c = Col; Confirm("Found " + n, "Found the nation " + n + "? You join it, and you cannot change nation later.", "Found", () => Session.SendNationJoin(n, c, "")); },
                () => Hashing.IsValidName(Name) && !Session.Nations.ContainsKey(Name), W, 30, false));
            items.Add(new DialogGUISpace(6));
            items.Add(new DialogGUIButton("Later (choose in the Administration building)", () => { }, W, 26, true));
            var dlg = new MultiOptionDialog("ConjNationChoice", "", "Choose your nation", HighLogic.UISkin, W + 20, items.ToArray());
            _dlg = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, false);
            if (_dlg == null) return;
            InputLockManager.SetControlLock(ControlTypes.KEYBOARDINPUT | ControlTypes.KSC_FACILITIES | ControlTypes.TIMEWARP | ControlTypes.PAUSE | ControlTypes.QUICKSAVE | ControlTypes.QUICKLOAD | ControlTypes.MISC, LockId);
            _dlg.onDestroy.AddListener(() => { _dlg = null; InputLockManager.RemoveControlLock(LockId); });
            Debug.Log("[Conjunction] Nation choice opened (" + list.Count + " nations)");
        }

        public static void Close() { if (_dlg != null) { var d = _dlg; _dlg = null; d.Dismiss(); } }

        private static string Name { get { return (_name ?? "").Trim(); } }
        private static string Col { get { var p = NationInfo.Palette; return p[_color % p.Length]; } }
        // names for NationInfo.Palette, in order (the ■ glyph is too faint in the stock font to show a colour)
        private static readonly string[] ColorNames = { "Red", "Green", "Yellow", "Blue", "Orange", "Purple", "Cyan", "Magenta" };
        private static string Swatch() { return "<color=" + UiLayout.TextColor(Col) + ">" + (_color % NationInfo.Palette.Length < ColorNames.Length ? ColorNames[_color % NationInfo.Palette.Length] : "■") + "</color>"; }

        private static void Confirm(string title, string text, string yes, Action act)
        {
            if (_confirm != null) _confirm.Dismiss();
            var dlg = new MultiOptionDialog("ConjNationConfirm", text, title, HighLogic.UISkin, 360,
                new DialogGUIButton(yes, () => { act(); Close(); }, true),
                new DialogGUIButton("Cancel", () => { }, true));
            _confirm = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, true);
            if (_confirm != null) _confirm.onDestroy.AddListener(() => _confirm = null);
        }
    }
}
