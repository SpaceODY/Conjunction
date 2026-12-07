using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// The nation choice as a stock popup (ui.md "Administration building"): pops up by itself once per connection when a player with
    /// no nation reaches the Space Center, and from the Administration panel's "Choose your nation..." button. Found a nation
    /// (listed first: name, colour picker with hue / saturation / brightness sliders, live swatch, hex field, preset row, optional join
    /// password) or join one (a locked one asks for its password); each asks for
    /// confirmation because the choice is permanent. The server checks a new name against the word filter and the host's blocklist
    /// and normalises the colour (NationInfo.NormalizeColor); a refusal comes back as FeedKind.NationRefused and this popup stays open.
    /// </summary>
    public static class NationChoice
    {
        public static ClientSession Session;
        private static PopupDialog _dlg, _confirm;
        private static string _name = "", _pw = "", _joinPw = "";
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
        public static bool IsOpen { get { return _dlg != null; } }

        private static bool On { get { return Session != null && Session.State == SessionState.Connected; } }

        /// <summary>Every frame from ConjunctionAddon.Update.</summary>
        public static void Update()
        {
            if (Session != null && !_hooked) { _hooked = true; Session.FeedAdded += OnFeed; }
            if (!On) { _autoShown = false; if (_dlg != null) Close(); if (_confirm != null) _confirm.Dismiss(); return; }
            if (_dlg != null && Session.MyNation.Length > 0) Close();
            if (_dlg != null && _nationsShown != Session.Nations.Count) { Close(); Open(); }   // someone founded one meanwhile
            if (_dlg != null) UpdatePicker();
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
            items.Add(new DialogGUILabel("<color=#9aa4ad>Found your own nation or join one: both are equal ways to play. Your nation shares one career: funds, science, reputation and the tech tree. Other nations race you for the firsts. You cannot change nation later.</color>", W, 68));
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
            var pwIn = new DialogGUITextInput(_pw, false, NationInfo.MaxPasswordLength, t => { _pw = t ?? ""; return _pw; }, W - 160, 28);
            items.Add(new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                new DialogGUILabel("Password", 70, 28), pwIn, new DialogGUILabel("<color=#9aa4ad>(optional)</color>", 80, 28)));
            items.Add(new DialogGUILabel("<color=#9aa4ad><size=11>With a password only friends you give it to can join. Leave it empty to let anyone join. You can change this later in the Administration building.</size></color>", W, 30));
            items.Add(new DialogGUIButton(() => "Found " + (Name.Length > 0 ? "<color=" + Col + ">" + ClientSession.Plain(Name) + "</color>" : "nation"),
                () => { string n = Name, c = Col, pw = _pw; Confirm("Found " + n, "Found the nation " + n + (pw.Length > 0 ? ", locked with your password" : ", open to anyone") + "? You lead it, and you cannot change nation later.", "Found", () => { Session.SendNationJoin(n, c, "", pw); _pw = ""; }, false); },
                () => Hashing.IsValidName(Name) && !Session.Nations.ContainsKey(Name) && (_pw.Length == 0 || _pw.Length >= 4), W, 30, false));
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
                        new DialogGUILabel(NationView.Tag(nm) + "<color=#9aa4ad>  " + members + (members == 1 ? " member" : " members") + (n.Locked ? ", password" : "") + "</color>", W - 90, 28),
                        new DialogGUIButton("Join", () => { if (n.Locked) AskPassword(nm); else Confirm("Join " + nm, "Join " + nm + "? You share its career, funds and science, and you cannot change nation later.", "Join", () => Session.SendNationJoin(nm, "", "")); }, 80, 28, false)));
                }
            }
            items.Add(new DialogGUISpace(6));
            items.Add(new DialogGUIButton("Later (choose in the Administration building)", () => { }, W, 26, true));
            var dlg = new MultiOptionDialog("ConjNationChoice", "", "Choose your nation", HighLogic.UISkin, W + 20, items.ToArray());
            _dlg = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, false);
            if (_dlg == null) return;
            InputLockManager.SetControlLock(ControlTypes.KEYBOARDINPUT | ControlTypes.KSC_FACILITIES | ControlTypes.TIMEWARP | ControlTypes.PAUSE | ControlTypes.QUICKSAVE | ControlTypes.QUICKLOAD | ControlTypes.MISC, LockId);
            _dlg.onDestroy.AddListener(() => { _dlg = null; _swatch = null; _hexField = null; InputLockManager.RemoveControlLock(LockId); });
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
            var dlg = new MultiOptionDialog("ConjNationPassword", nation + " is locked. Enter the password its founder gave you. You share its career, funds and science, and you cannot change nation later.", "Join " + nation, HighLogic.UISkin, 340,
                input,
                new DialogGUIButton("Join", () => { Session.SendNationJoin(nation, "", "", _joinPw); _joinPw = ""; Close(); }, () => _joinPw.Length > 0, true),
                new DialogGUIButton("Cancel", () => { _joinPw = ""; }, true));
            _confirm = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, true);
            if (_confirm != null) { _confirm.onDestroy.AddListener(() => _confirm = null); Mask(input); }
        }

        public static void Close() { if (_dlg != null) { var d = _dlg; _dlg = null; d.Dismiss(); } }

        private static string Name { get { return (_name ?? "").Trim(); } }
        /// <summary>The picked colour as the server will store it (normalised: readable on the dark UI).</summary>
        private static string Col { get { return NationInfo.NormalizeColor(Raw) ?? "#ffffff"; } }
        private static string Raw { get { return "#" + ColorUtility.ToHtmlStringRGB(Color.HSVToRGB(_h, _s, _v)).ToLowerInvariant(); } }
        // presets: the old 8-colour palette plus white and grey, as small colour buttons
        private static readonly string[] Presets = { "#e6194b", "#f58231", "#ffe119", "#3cb44b", "#46f0f0", "#4363d8", "#911eb4", "#f032e6", "#ffffff", "#a9a9a9" };

        private static Color ColorOf(string hex) { Color c; return ColorUtility.TryParseHtmlString(hex, out c) ? c : Color.white; }

        private static DialogGUIHorizontalLayout SliderRow(string label, Func<float> get, Action<float> set)
        {
            return new DialogGUIHorizontalLayout(false, false, 4, new RectOffset(), TextAnchor.MiddleLeft,
                new DialogGUILabel(label, 80, 22),
                new DialogGUISlider(get, 0f, 1f, false, 250, 22, f => set(f)));
        }

        private static Sprite PresetSprite(string hex)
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
            PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, true);
            Debug.Log("[Conjunction] Nation refused: " + line);
        }

        private static void Confirm(string title, string text, string yes, Action act, bool closeAfter = true)
        {
            if (_confirm != null) _confirm.Dismiss();
            var dlg = new MultiOptionDialog("ConjNationConfirm", text, title, HighLogic.UISkin, 360,
                new DialogGUIButton(yes, () => { act(); if (closeAfter) Close(); }, true),
                new DialogGUIButton("Cancel", () => { }, true));
            _confirm = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), dlg, false, HighLogic.UISkin, true);
            if (_confirm != null) _confirm.onDestroy.AddListener(() => _confirm = null);
        }
    }
}
