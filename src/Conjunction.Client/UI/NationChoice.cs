using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// The nation choice as a stock popup (ui.md "Administration building"): pops up by itself once per connection when a player with
    /// no nation reaches the Space Center, and from the Administration panel's "Choose your nation..." button. Found a nation
    /// (listed first: name, colour picker with hue / saturation / brightness sliders, live swatch, hex field, preset row, required "who can join" choice: anyone or a password) or join one (a locked one asks for its password); each asks for
    /// confirmation because the choice is permanent. The server checks a new name against the word filter and the host's blocklist
    /// and normalises the colour (NationInfo.NormalizeColor); a refusal comes back as FeedKind.NationRefused and this popup stays open.
    /// </summary>
    public static class NationChoice
    {
        public static ClientSession Session;
        private static PopupDialog _dlg, _confirm;
        private static string _name = "", _pw = "", _joinPw = "";
        private static int _access = -1;
        private static bool _rebuild;
        private static string _lastNation = ""; // founding: -1 not chosen yet, 0 anyone may join, 1 password
        private static int _nationsShown = -1;
        private static float _h = 0.98f, _s = 0.75f, _v = 0.9f;   // picker state (HSV); starts on the first preset's red
        private static string _hex = "";
        private static bool _hexTyping;
        private static UnityEngine.UI.Graphic _swatch;
        private static TMPro.TMP_InputField _hexField;
        private static readonly Dictionary<string, Sprite> _presetSprites = new Dictionary<string, Sprite>();
        private static bool _hooked;
        private static bool _autoShown;
        private static float _sceneAt = -1;
        private static GameScenes _scene = GameScenes.LOADING;
        // The game does not pause under Conjunction: typing a nation name must not move the camera or fire hotkeys.
        private const string LockId = "ConjunctionNationChoice";
        // Opened from the Conjunction window it may be over the KSC, the Tracking Station, an editor or flight: one lock set covers
        // them all (flags for other scenes do nothing). Typing a name must not stage, throttle, switch vessels or warp.
        internal const ControlTypes Locks = ControlTypes.KEYBOARDINPUT | ControlTypes.KSC_FACILITIES | ControlTypes.TIMEWARP | ControlTypes.PAUSE
            | ControlTypes.QUICKSAVE | ControlTypes.QUICKLOAD | ControlTypes.MISC | ControlTypes.ALL_SHIP_CONTROLS | ControlTypes.STAGING
            | ControlTypes.ACTIONS_ALL | ControlTypes.MAP_TOGGLE | ControlTypes.CAMERAMODES | ControlTypes.VESSEL_SWITCHING | ControlTypes.EVA_INPUT
            | ControlTypes.THROTTLE | ControlTypes.TRACKINGSTATION_UI | ControlTypes.EDITOR_UI;
        private static GameScenes _openedIn = GameScenes.LOADING;
        public static bool IsOpen { get { return _dlg != null; } }

        /// <summary>What a nation shares, in this game mode (sandbox and science have no funds, reputation or Administration building).</summary>
        public static string Shares()
        {
            var mode = HighLogic.CurrentGame != null ? HighLogic.CurrentGame.Mode : Game.Modes.CAREER;
            if (mode == Game.Modes.SANDBOX) return "Your nation is your team: nation chat, shared vessel access and the space race.";
            if (mode == Game.Modes.SCIENCE_SANDBOX) return "Your nation shares its science and the tech tree.";
            return "Your nation shares one career: funds, science, reputation and the tech tree.";
        }

        private static bool On { get { return Session != null && Session.State == SessionState.Connected; } }

        /// <summary>Every frame from ConjunctionAddon.Update.</summary>
        public static void Update()
        {
            if (Session != null && !_hooked) { _hooked = true; Session.FeedAdded += OnFeed; }
            if (!On) { _autoShown = false; if (_dlg != null) Close(); if (_confirm != null) _confirm.Dismiss(); return; }
            if (_dlg != null && (Session.MyNation.Length > 0 || HighLogic.LoadedScene != _openedIn)) Close();   // closes cleanly on a scene change
            if (_dlg != null && _nationsShown != Session.Nations.Count) { Close(); Open(); }   // someone founded one meanwhile
            if (_dlg != null && _rebuild) { _rebuild = false; Close(); Open(); }   // "who can join" changed: show or hide the password row
            if (_dlg != null) UpdatePicker();
            CheckRemoved();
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
            items.Add(new DialogGUILabel("<color=#9aa4ad>Found your own nation or join one: both are equal ways to play. " + Shares() + " Other nations race you for the firsts. You cannot change nation later.</color>", W, 68));
            items.Add(new DialogGUILabel("<b>Found your own nation</b>", W, 22));
            items.Add(new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                new DialogGUILabel("Name", 70, 28),
                new DialogGUITextInput(_name, false, Protocol.MaxNameLength, s => { _name = s ?? ""; return _name; }, W - 80, 28)));
            // colour: swatch on the left, sliders on the right, then hex + presets
            var swatch = new DialogGUIImage(new Vector2(78, 78), Vector2.zero, ColorOf(Col), Texture2D.whiteTexture);
            items.Add(new DialogGUIHorizontalLayout(false, false, 8, new RectOffset(), TextAnchor.MiddleLeft,
                swatch,
                new DialogGUIVerticalLayout(false, false, 2, new RectOffset(), TextAnchor.UpperLeft,
                    SliderRow("Hue", () => _h, f => { _h = f; _hexTyping = false; }),
                    SliderRow("Saturation", () => _s, f => { _s = f; _hexTyping = false; }),
                    SliderRow("Brightness", () => _v, f => { _v = f; _hexTyping = false; }))));
            var hex = new DialogGUITextInput(Col, false, 7, OnHex, 90, 28);
            var row = new List<DialogGUIBase> { new DialogGUILabel("Hex", 36, 28), hex, new DialogGUISpace(6) };
            foreach (var pc in Presets) { string c = pc; row.Add(new DialogGUIButton(PresetSprite(c), () => SetHex(c), 26, 26, false)); }
            items.Add(new DialogGUIHorizontalLayout(false, false, 3, new RectOffset(), TextAnchor.MiddleLeft, row.ToArray()));
            items.Add(new DialogGUILabel("<color=#9aa4ad><size=11>Dark colours are lightened a little so the name stays readable on the dark screens.</size></color>", W, 18));
            // who may join: a required choice when founding (changeable later in Manage my nation...)
            items.Add(new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                new DialogGUILabel("Who can join", 90, 28),
                new DialogGUIToggleButton(() => _access == 0, "Anyone", on => { if (on && _access != 0) { _access = 0; _rebuild = true; } }, (W - 100) / 2, 28),
                new DialogGUIToggleButton(() => _access == 1, "Only with a password", on => { if (on && _access != 1) { _access = 1; _rebuild = true; } }, (W - 100) / 2, 28)));
            DialogGUITextInput pwIn = null;
            if (_access == 1)   // only asked for when it will be used
            {
                pwIn = new DialogGUITextInput(_pw, false, NationInfo.MaxPasswordLength, t => { _pw = t ?? ""; return _pw; }, W - 100, 28);
                items.Add(new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft, new DialogGUILabel("Password", 90, 28), pwIn));
            }
            items.Add(new DialogGUILabel("<color=#9aa4ad><size=11>Pick one. With a password (4+ characters) only friends you give it to can join. As founder you can change this, the name and the colour, remove members or hand the nation over at any time, from the Nation tab of the Conjunction window.</size></color>", W, 44));
            items.Add(new DialogGUIButton(() => "Found " + (Name.Length > 0 ? "<color=" + Col + ">" + ClientSession.Plain(Name) + "</color>" : "nation"),
                () => { string n = Name, c = Col, pw = _access == 1 ? _pw : ""; Confirm("Found " + n, "Found the nation " + n + (pw.Length > 0 ? ", locked with your password" : ", open to anyone") + "? You lead it, and you cannot change nation later.", "Found", () => { Session.SendNationJoin(n, c, "", pw); _pw = ""; }, false); },
                () => Hashing.IsValidName(Name) && !Session.Nations.ContainsKey(Name) && (_access == 0 || (_access == 1 && _pw.Length >= 4)), W, 30, false));
            var list = new List<NationInfo>(Session.Nations.Values);
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _nationsShown = Session.Nations.Count;
            if (list.Count > 0)
            {
                items.Add(new DialogGUISpace(8));
                items.Add(new DialogGUILabel("<b>Or join a nation</b>", W, 22));
                foreach (var n in list)
                {
                    int members = 0; foreach (var kv in Session.PlayerNations) if (string.Equals(kv.Value, n.Name, StringComparison.OrdinalIgnoreCase)) members++;
                    string nm = n.Name;
                    items.Add(new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                        new DialogGUILabel(NationView.Tag(nm) + "<color=#9aa4ad>  " + members + (members == 1 ? " member" : " members") + (n.Locked ? ", password" : "") + (Removed(n) ? ", you were removed" : "") + "</color>", W - 90, 28),
                        new DialogGUIButton("Join", () => { if (n.Locked) AskPassword(nm); else Confirm("Join " + nm, "Join " + nm + "? " + Shares() + " You cannot change nation later.", "Join", () => Session.SendNationJoin(nm, "", "")); }, () => !Removed(n), 80, 28, false)));
                }
            }
            items.Add(new DialogGUISpace(6));
            items.Add(new DialogGUIButton("Later (Conjunction window, Nation tab)", () => { }, W, 26, true));
            var dlg = new MultiOptionDialog("ConjNationChoice", "", "Choose your nation", HighLogic.UISkin, W + 20, items.ToArray());
            _dlg = SolidPopup.Apply(PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, false));
            if (_dlg == null) return;
            InputLockManager.SetControlLock(Locks, LockId); _openedIn = HighLogic.LoadedScene;
            var me = _dlg;   // a rebuild closes and reopens in one frame; the old dialog's destroy comes later and must leave the new one alone
            _dlg.onDestroy.AddListener(() => { if (_dlg == me) _dlg = null; if (_dlg != null) return; _swatch = null; _hexField = null; InputLockManager.RemoveControlLock(LockId); });
            _swatch = swatch.uiItem != null ? swatch.uiItem.GetComponent<UnityEngine.UI.Graphic>() : null;
            _hexField = hex.uiItem != null ? hex.uiItem.GetComponentInChildren<TMPro.TMP_InputField>() : null;
            Mask(pwIn);
            Debug.Log("[Conjunction] Nation choice opened (" + list.Count + " nations)");
        }

        /// <summary>A text field that shows dots instead of what is typed.</summary>
        public static void Mask(DialogGUITextInput input)
        {
            var f = input != null && input.uiItem != null ? input.uiItem.GetComponentInChildren<TMPro.TMP_InputField>() : null;
            if (f == null) return;
            f.contentType = TMPro.TMP_InputField.ContentType.Password; f.ForceLabelUpdate();
        }

        // A locked nation: ask for its password, then join (a wrong one comes back as NationRefused and reopens the choice).
        private static void AskPassword(string nation)
        {
            if (_confirm != null) _confirm.Dismiss();
            _joinPw = "";
            var input = new DialogGUITextInput("", false, NationInfo.MaxPasswordLength, t => { _joinPw = t ?? ""; return _joinPw; }, 300, 28);
            var dlg = new MultiOptionDialog("ConjNationPassword", "", "Join " + nation, HighLogic.UISkin, 340,
                new DialogGUISpace(4),
                new DialogGUILabel(nation + " is locked. Enter the password its founder gave you. You cannot change nation later.", 320, 60),
                input,
                new DialogGUIButton("Join", () => { Session.SendNationJoin(nation, "", "", _joinPw); _joinPw = ""; Close(); }, () => _joinPw.Length > 0, true),
                new DialogGUIButton("Cancel", () => { _joinPw = ""; }, true));
            _confirm = SolidPopup.Apply(PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, true));
            if (_confirm != null) { _confirm.onDestroy.AddListener(() => _confirm = null); Mask(input); }
        }

        /// <summary>The nation that removed me (its founder did), or null.</summary>
        public static string RemovedFrom()
        {
            if (!On) return null;
            foreach (var n in Session.Nations.Values) if (Removed(n)) return n.Name;
            return null;
        }

        // I was in a nation and now am not, and a founder removed me: say so in a popup, not only in the message app.
        private static void CheckRemoved()
        {
            string now = Session.MyNation;
            if (now == _lastNation) return;
            string was = _lastNation; _lastNation = now;
            if (was.Length == 0 || now.Length > 0) return;
            string by = RemovedFrom();
            if (by == null) return;
            _autoShown = true;   // this popup asks instead: the choice must not also pop up behind it
            var dlg = new MultiOptionDialog("ConjNationRemoved", "", "Removed from your nation", HighLogic.UISkin, 360,
                new DialogGUILabel("The founder of " + by + " removed you. Your ships and astronauts stay yours. You can found your own nation or join another one.", 340, 60),
                new DialogGUIButton("Choose a nation", () => Open(), true),
                new DialogGUIButton("Later", () => { }, true));
            SolidPopup.Apply(PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, true));
            Debug.Log("[Conjunction] Removed from nation " + by);
        }

        private static bool Removed(NationInfo n)
        {
            foreach (var b in n.Barred) if (string.Equals(b, Session.MyName, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static void Close() { if (_dlg != null) { var d = _dlg; _dlg = null; d.Dismiss(); } }

        private static string Name { get { return (_name ?? "").Trim(); } }
        /// <summary>The picked colour as the server will store it (normalised: readable on the dark UI).</summary>
        private static string Col { get { return NationInfo.NormalizeColor(Raw) ?? "#ffffff"; } }
        private static string Raw { get { return "#" + ColorUtility.ToHtmlStringRGB(Color.HSVToRGB(_h, _s, _v)).ToLowerInvariant(); } }
        // presets: the old 8-colour palette plus white and grey, as small colour buttons
        internal static readonly string[] Presets = { "#e6194b", "#f58231", "#ffe119", "#3cb44b", "#46f0f0", "#4363d8", "#911eb4", "#f032e6", "#ffffff", "#a9a9a9" };

        private static Color ColorOf(string hex) { Color c; return ColorUtility.TryParseHtmlString(hex, out c) ? c : Color.white; }

        private static DialogGUIHorizontalLayout SliderRow(string label, Func<float> get, Action<float> set)
        {
            return new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                new DialogGUILabel(label, 80, 22),
                new DialogGUISlider(get, 0f, 1f, false, 250, 22, f => set(f)));
        }

        internal static Sprite PresetSprite(string hex)
        {
            Sprite sp;
            if (_presetSprites.TryGetValue(hex, out sp) && sp != null) return sp;
            var t = new Texture2D(4, 4, TextureFormat.ARGB32, false);
            var px = new Color32[16]; Color32 c = ColorOf(hex); for (int i = 0; i < 16; i++) px[i] = c;
            t.SetPixels32(px); t.Apply(false, true);
            return _presetSprites[hex] = Sprite.Create(t, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
        }

        private static void SetHex(string hex)
        {
            Color c = ColorOf(hex); Color.RGBToHSV(c, out _h, out _s, out _v);
            _hexTyping = false;
        }

        // Hex field: applied as soon as it parses (#rgb, #rrggbb, rrggbb); the sliders follow.
        private static string OnHex(string s)
        {
            _hex = s ?? "";
            string raw = (_hex.Trim().StartsWith("#") ? "" : "#") + _hex.Trim();
            Color c;
            if (NationInfo.NormalizeColor(raw) != null && ColorUtility.TryParseHtmlString(raw, out c)) { Color.RGBToHSV(c, out _h, out _s, out _v); _hexTyping = true; }
            return _hex;
        }

        // Live swatch, and the hex field follows the sliders unless the player is typing in it.
        private static void UpdatePicker()
        {
            string col = Col;
            if (_swatch != null) _swatch.color = ColorOf(col);
            if (_hexField != null && !_hexField.isFocused && !_hexTyping && _hexField.text != col) _hexField.text = col;
        }

        // The server's answer to a Found that it refused: show why and keep the nation popup open so the name can be edited.
        private static void OnFeed(string line, FeedKind kind)
        {
            if (kind != FeedKind.NationRefused) return;
            if (_confirm != null) _confirm.Dismiss();
            if (_dlg == null) Open();
            var dlg = new MultiOptionDialog("ConjNationRefused", line, "Choose your nation", HighLogic.UISkin, 340,
                new DialogGUIButton("OK", () => { }, true));
            SolidPopup.Apply(PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, true));
            Debug.Log("[Conjunction] Nation refused: " + line);
        }

        private static void Confirm(string title, string text, string yes, Action act, bool closeAfter = true)
        {
            if (_confirm != null) _confirm.Dismiss();
            var dlg = new MultiOptionDialog("ConjNationConfirm", text, title, HighLogic.UISkin, 360,
                new DialogGUIButton(yes, () => { act(); if (closeAfter) Close(); }, true),
                new DialogGUIButton("Cancel", () => { }, true));
            _confirm = SolidPopup.Apply(PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, true));
            if (_confirm != null) _confirm.onDestroy.AddListener(() => _confirm = null);
        }
    }
}
