using System;
using System.Collections.Generic;
using System.IO;
using Conjunction.Shared;
using KSP.UI.Screens;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Chat window (Chat.cs): Global and Nation tabs, player text drawn as plain text (rich text off). Opens with the chat key
    /// (default BackQuote), the "Chat" button on the Players tab, or the chat toolbar button when Icons/chat.png is shipped.
    /// Per player, in chat[-profile].cfg (LocalData.ChatFile): word filter shown on/off (on by default), toasts on/off, players
    /// muted on this PC, the one-time notice, the key. Chat lines themselves are never saved.
    /// </summary>
    public partial class ConjunctionAddon
    {
        private const float ChatW = 440, ChatH = 320;
        private readonly int _chatId = "Conjunction.Chat".GetHashCode();
        private Rect _chatRect = new Rect(10, 300, ChatW, ChatH);
        private bool _chatOpen, _chatPlaced, _chatFilter = true, _chatToasts = true, _chatNoticeSeen, _chatOptions, _chatTyping;
        private ChatChannel _chatTab = ChatChannel.Global;
        private string _chatInput = "", _chatPick = "";
        private Vector2 _chatScroll, _chatFitFor; private int _chatShown = -1, _chatUnread, _chatFollow;
        private KeyCode _chatKey = KeyCode.BackQuote;
        private readonly HashSet<string> _chatMuted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private GUIStyle _chatText, _chatSys, _chatName;
        private ApplicationLauncherButton _chatButton;
        private const string ChatInputName = "ConjChatInput", ChatLockId = "ConjunctionChatTyping";
        // While the chat field has focus, the game's own keys stay quiet (staging on Space, warp, map, pause ...).
        private const ControlTypes ChatLocks = ControlTypes.KEYBOARDINPUT | ControlTypes.ALL_SHIP_CONTROLS | ControlTypes.STAGING | ControlTypes.ACTIONS_ALL
            | ControlTypes.TIMEWARP | ControlTypes.MAP_TOGGLE | ControlTypes.CAMERAMODES | ControlTypes.PAUSE | ControlTypes.QUICKSAVE | ControlTypes.QUICKLOAD
            | ControlTypes.VESSEL_SWITCHING | ControlTypes.EVA_INPUT | ControlTypes.THROTTLE | ControlTypes.MISC;

        private static string ChatPath => ClientPaths.File(LocalData.ChatFile + (_profile.Length > 0 ? "-" + _profile : "") + ".cfg");

        private void ChatAwake()
        {
            LoadChat();
            _session.ChatAdded = OnChatLine;
            GameEvents.onGUIApplicationLauncherReady.Add(ChatButtonOn);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(ChatButtonOff);
        }

        private void ChatDestroy()
        {
            ChatTyping(false);
            GameEvents.onGUIApplicationLauncherReady.Remove(ChatButtonOn);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(ChatButtonOff);
            ChatButtonOff();
        }

        /// <summary>Opens or closes the chat window (the one-time notice comes first).</summary>
        public void ToggleChat() { SetChat(!_chatOpen); }

        private void SetChat(bool open)
        {
            if (open && !_chatNoticeSeen)
            {
                _chatNoticeSeen = true; SaveChat();
                Popup("Conjunction chat", "Chat and server names are written by players and server hosts. Conjunction does not moderate them, " +
                    "and chat is not saved by your game or the server.\n\nCommon swear words are hidden for you (Options in the chat window). " +
                    "Click a name to mute that player on your PC. Server admins can mute or kick players: report abuse to the server's host.");
            }
            _chatOpen = open; _chatUnread = 0;
            if (!open) ChatTyping(false);
            if (_chatButton != null)
            {
                if (open && _chatButton.toggleButton.CurrentState != KSP.UI.UIRadioButton.State.True) _chatButton.SetTrue(false);
                else if (!open && _chatButton.toggleButton.CurrentState == KSP.UI.UIRadioButton.State.True) _chatButton.SetFalse(false);
            }
        }

        private void ChatUpdate()
        {
            if (_session.State != SessionState.Connected) { if (_chatOpen) ChatTyping(false); return; }
            if (!_chatTyping && Input.GetKeyDown(_chatKey) && GUIUtility.keyboardControl == 0) ToggleChat();
        }

        private void OnChatLine(ChatLine l)
        {
            if (!l.System && _chatMuted.Contains(l.Name)) return;
            bool mine = !l.System && l.From == _session.MyId;
            if (mine || l.System) return;
            if (_chatOpen && l.Channel == _chatTab) return;
            _chatUnread++;
            if (!_chatToasts || InMenu) return;
            try { ScreenMessages.PostScreenMessage((l.Channel == ChatChannel.Nation ? "[" + ClientSession.Plain(l.Nation) + "] " : "") + ClientSession.Plain(l.Name) + ": " + ClientSession.Plain(l.Shown(_chatFilter)), 6f, ScreenMessageStyle.UPPER_LEFT); }
            catch (Exception) { } // no ScreenMessages in this scene
        }

        private void ChatTyping(bool on)
        {
            if (on == _chatTyping) return;
            _chatTyping = on;
            if (on) InputLockManager.SetControlLock(ChatLocks, ChatLockId); else InputLockManager.RemoveControlLock(ChatLockId);
        }

        /// <summary>Called from OnGUI inside the scaled matrix. Returns true while the mouse is over the window.</summary>
        private bool ChatGUI(float sw, float sh)
        {
            if (!_chatOpen || _session.State != SessionState.Connected) { ChatTyping(false); return false; }
            if (_chatText == null)
            {
                _chatText = new GUIStyle(HighLogic.Skin.label) { richText = false, wordWrap = true, fontSize = 13, margin = new RectOffset(2, 2, 1, 1) };
                _chatSys = new GUIStyle(_chatText) { fontStyle = FontStyle.Italic }; _chatSys.normal.textColor = new Color(0.6f, 0.64f, 0.68f);
                _chatName = new GUIStyle(_chatText) { wordWrap = false, fontStyle = FontStyle.Bold, stretchWidth = false };
                _chatName.normal.textColor = _chatName.hover.textColor = new Color(0.56f, 0.83f, 1f);
            }
            // first open: clear of the KSC facility buttons / flight staging stack (left edge, ~60 px) and the flight gauges (bottom-left ~130 px)
            if (!_chatPlaced) { _chatRect.x = 70; _chatRect.y = Mathf.Max(60, sh - ChatH - 140); _chatPlaced = true; }
            float ch = Mathf.Min(ChatH, Mathf.Max(200, sh - 20));   // fits a small screen at a large UI scale
            _chatRect.height = Mathf.Min(_chatRect.height, ch);
            _chatRect = GUILayout.Window(_chatId, _chatRect, DrawChat, "Chat", GUILayout.Width(ChatW), GUILayout.Height(ch));
            _chatRect.x = Mathf.Clamp(_chatRect.x, 0, Mathf.Max(0, sw - _chatRect.width));
            _chatRect.y = Mathf.Clamp(_chatRect.y, 0, Mathf.Max(0, sh - 40));
            var fit = new Vector2(sw, sh);
            if (fit != _chatFitFor) { _chatFitFor = fit; if (_chatRect.yMax > sh) _chatRect.y = Mathf.Max(0, sh - _chatRect.height); }
            if (Event.current.type == EventType.Repaint) ChatTyping(GUI.GetNameOfFocusedControl() == ChatInputName);
            return _chatRect.Contains(Event.current.mousePosition);
        }

        private void DrawChat(int id)
        {
            // Enter sends, Escape leaves the field (before the text field eats the key)
            var e = Event.current;
            bool focused = GUI.GetNameOfFocusedControl() == ChatInputName;
            if (focused && e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)) { SendChatInput(); e.Use(); }
            else if (focused && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { GUI.FocusControl(null); GUIUtility.keyboardControl = 0; e.Use(); }

            string nation = _session.MyNation;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Global", _chatTab == ChatChannel.Global ? UiStyle.TabOn : UiStyle.Tab)) { _chatTab = ChatChannel.Global; _chatShown = -1; }
            if (GUILayout.Button(nation.Length > 0 ? "Nation: " + ClientSession.Plain(nation) : "Nation", _chatTab == ChatChannel.Nation ? UiStyle.TabOn : UiStyle.Tab)) { _chatTab = ChatChannel.Nation; _chatShown = -1; }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(_chatOptions ? "Options ▴" : "Options ▾", UiStyle.Tab)) _chatOptions = !_chatOptions;
            GUILayout.EndHorizontal();

            if (_chatOptions) DrawChatOptions();

            var lines = _session.ChatOf(_chatTab);
            // follow new lines: IMGUI clamps the position in the layout pass, so keep pushing to the end for a few repaints
            if (lines.Count != _chatShown) { _chatShown = lines.Count; _chatFollow = 3; }
            if (_chatFollow > 0) { _chatScroll.y = 1e6f; if (Event.current.type == EventType.Repaint) _chatFollow--; }
            _chatScroll = GUILayout.BeginScrollView(_chatScroll, GUILayout.ExpandHeight(true));
            if (_chatTab == ChatChannel.Nation && nation.Length == 0) UiStyle.Hint("Choose a nation (Conjunction window, Nation tab) to talk with its members.");
            else if (lines.Count == 0) UiStyle.Hint(_chatTab == ChatChannel.Global ? "Nobody has said anything yet. Everyone on the server reads this channel." : "Only your nation's members read this channel.");
            foreach (var l in lines)
            {
                if (l.System) { GUILayout.Label(l.Text, _chatSys); continue; }
                if (_chatMuted.Contains(l.Name)) continue;
                GUILayout.BeginHorizontal();
                GUILayout.Label(l.Local.ToString("HH:mm"), _chatSys, GUILayout.Width(36));
                if (GUILayout.Button(ClientSession.Plain(l.Name) + ":", _chatName)) _chatPick = _chatPick == l.Name ? "" : l.Name;
                GUILayout.Label(l.Shown(_chatFilter), _chatText);
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();

            if (_chatPick.Length > 0 && _chatPick != _session.MyName)
            {
                GUILayout.BeginHorizontal();
                bool muted = _chatMuted.Contains(_chatPick);
                GUILayout.Label((muted ? "Show " : "Hide ") + ClientSession.Plain(_chatPick) + "'s messages on your PC?", UiStyle.Small);
                if (GUILayout.Button(muted ? "Unmute" : "Mute", GUILayout.Width(70))) { MuteLocally(_chatPick, !muted); _chatPick = ""; }
                if (GUILayout.Button("Cancel", GUILayout.Width(60))) _chatPick = "";
                GUILayout.EndHorizontal();
            }

            GUILayout.BeginHorizontal();
            bool can = !_session.ChatMuted && (_chatTab == ChatChannel.Global || nation.Length > 0);
            GUI.enabled = can;
            GUI.SetNextControlName(ChatInputName);
            string typed = GUILayout.TextField(_session.ChatMuted ? _session.ChatMuteText : _chatInput, Chat.MaxChars, GUILayout.ExpandWidth(true));
            if (can) _chatInput = typed.Replace("\n", " ");
            if (GUILayout.Button("Send", GUILayout.Width(60))) SendChatInput();
            GUI.enabled = true;
            GUILayout.EndHorizontal();
            GUI.DragWindow();
        }

        private void DrawChatOptions()
        {
            GUILayout.BeginVertical(HighLogic.Skin.box);
            bool f = GUILayout.Toggle(_chatFilter, " Hide swear words (chat and server names)");
            bool t = GUILayout.Toggle(_chatToasts, " Show new messages on screen while the chat is closed");
            if (f != _chatFilter || t != _chatToasts) { _chatFilter = f; _chatToasts = t; SaveChat(); }
            UiStyle.Hint("Chat key: " + _chatKey + " (chat.cfg). Not moderated by Conjunction; server admins can mute and kick.");
            if (_chatMuted.Count > 0)
            {
                GUILayout.Label("Muted on this PC:", UiStyle.Small);
                foreach (var n in new List<string>(_chatMuted))
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(ClientSession.Plain(n), _chatText);
                    if (GUILayout.Button("Unmute", GUILayout.Width(70))) MuteLocally(n, false);
                    GUILayout.EndHorizontal();
                }
            }
            GUILayout.EndVertical();
        }

        /// <summary>Hide (or show again) a player's lines on this PC only; the server is not told.</summary>
        public void MuteLocally(string name, bool on)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (on) _chatMuted.Add(name); else _chatMuted.Remove(name);
            _chatShown = -1; SaveChat();
        }

        private void SendChatInput()
        {
            string t = Chat.Clean(_chatInput);
            if (t.Length == 0) return;
            if (_session.SendChat(_chatTab, t)) _chatInput = "";
        }

        /// <summary>Server names (main menu) with the word filter applied when the player keeps it on.</summary>
        internal string FilteredServerName(string name) { return _chatFilter ? WordFilter.Default.MaskText(name ?? "") : name ?? ""; }

        // ---- toolbar button: only with shipped art (Icons/chat.png); no drawn placeholder ----

        private void ChatButtonOn()
        {
            if (_chatButton != null || ApplicationLauncher.Instance == null) return;
            var tex = Icons.Texture("chat");
            if (tex == null) return;
            _chatButton = ApplicationLauncher.Instance.AddModApplication(() => { if (!_chatOpen) SetChat(true); }, () => { if (_chatOpen) SetChat(false); },
                null, null, null, null, ApplicationLauncher.AppScenes.SPACECENTER | ApplicationLauncher.AppScenes.FLIGHT | ApplicationLauncher.AppScenes.MAPVIEW
                | ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH | ApplicationLauncher.AppScenes.TRACKSTATION, tex);
        }

        private void ChatButtonOff()
        {
            if (_chatButton != null && ApplicationLauncher.Instance != null) ApplicationLauncher.Instance.RemoveModApplication(_chatButton);
            _chatButton = null;
        }

        // ---- chat.cfg ----

        private void LoadChat()
        {
            try
            {
                var n = File.Exists(ChatPath) ? ConfigNode.Load(ChatPath) : null;
                if (n == null) return;
                bool b;
                if (bool.TryParse(n.GetValue("filter"), out b)) _chatFilter = b;
                if (bool.TryParse(n.GetValue("toasts"), out b)) _chatToasts = b;
                if (bool.TryParse(n.GetValue("noticeSeen"), out b)) _chatNoticeSeen = b;
                try { var k = n.GetValue("key"); if (!string.IsNullOrEmpty(k)) _chatKey = (KeyCode)Enum.Parse(typeof(KeyCode), k, true); } catch (Exception) { }
                foreach (var m in n.GetValues("muted")) if (!string.IsNullOrEmpty(m)) _chatMuted.Add(m);
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Could not read chat.cfg: " + e.Message); }
        }

        private void SaveChat()
        {
            if (ClientPaths.DataDeleted) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ChatPath));
                var n = new ConfigNode("CONJUNCTION_CHAT");
                n.AddValue("filter", _chatFilter); n.AddValue("toasts", _chatToasts); n.AddValue("noticeSeen", _chatNoticeSeen); n.AddValue("key", _chatKey.ToString());
                foreach (var m in _chatMuted) n.AddValue("muted", m);
                n.Save(ChatPath);
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Could not save chat.cfg: " + e.Message); }
        }
    }
}
