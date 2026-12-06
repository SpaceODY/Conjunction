using System;
using System.Collections.Generic;
using System.IO;
using Conjunction.Shared;
using KSP.UI.Screens;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// The Conjunction window (F8 or the toolbar button) and the status strip. IMGUI in KSP's skin, scaled with the game's UI scale.
    /// One tab per subject; tabs show only when they apply. Window state is kept in ui.cfg in the user data folder (ClientPaths).
    /// </summary>
    public partial class ConjunctionAddon
    {
        private enum Tab { Connect, Players, Vessel, Nation, Race, Mods, Log, Options, Diagnostics }

        private const float W = 520, H = 440;
        private readonly int _windowId = "Conjunction.Main".GetHashCode();
        private readonly int _stripId = "Conjunction.Strip".GetHashCode();
        private Rect _window = new Rect(80, 80, W, H);
        private bool _openMenu = false, _openGame;
        private bool _placed; // window position came from ui.cfg
        private bool _showStrip = true, _showDiag;
        private float _scaleMul = 1f;
        private Tab _tab = Tab.Players;
        private Vector2 _scroll, _logScroll;
        private int _logSeen;
        private Toolbar _toolbar;
        private bool _hoverLock;
        private const string LockId = "ConjunctionWindow";
        private SessionState _lastState;
        private string _lastRefusal = ""; // masked text of the last refusal popup: -conj-auto retries must not re-pop the same one
        private SpaceTracking _tracking;

        private static string UiPath => ClientPaths.File("ui" + (_profile.Length > 0 ? "-" + _profile : "") + ".cfg");

        private bool InMenu => HighLogic.LoadedScene == GameScenes.MAINMENU;
        private bool Open { get { return InMenu ? _openMenu : _openGame; } set { if (InMenu) _openMenu = value; else _openGame = value; SaveUi(); } }
        private float Scale => Mathf.Clamp(GameSettings.UI_SCALE * _scaleMul, 0.6f, 2.5f);

        private void UiAwake()
        {
            LoadUi();
            PruneReports();
            TrackingFilter.Changed = SaveUi;
            _toolbar = new Toolbar(() => { if (!Open) Open = true; }, () => { if (Open) Open = false; });
            _toolbar.Install();
            GameEvents.onGameSceneLoadRequested.Add(OnSceneRequested);
            ChatAwake();
        }

        private void UiDestroy()
        {
            SetHoverLock(false);
            if (_toolbar != null) _toolbar.Uninstall();
            ChatDestroy();
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneRequested);
            SaveUi();
        }

        private void OnSceneRequested(GameScenes s) { SetHoverLock(false); _tracking = null; SaveUi(); }

        private void UiUpdate()
        {
            if (Input.GetKeyDown(KeyCode.F8) && !_chatTyping) Open = !Open;
            ChatUpdate();
            var st = _session.State;
            if (st != _lastState)
            {
                if (st == SessionState.Refused && HighLogic.LoadedScene != GameScenes.MAINMENU) // the menu's Enter Universe shows its own
                {
                    string why = UiSafe(_session.StatusText);
                    if (why != _lastRefusal) { Popup("Conjunction: could not join", why); _lastRefusal = why; }
                }
                if (st == SessionState.Connected) _lastRefusal = "";
                if (st == SessionState.Connected && _tab == Tab.Connect) _tab = Tab.Players;
                _lastState = st;
            }
            if (_toolbar != null) _toolbar.Sync(Open, Light());
        }

        private Toolbar.Light Light()
        {
            if (_universe.Warning.StartsWith("CONNECTION LOST") || _universe.Warning.StartsWith("Disconnected")) return Toolbar.Light.Bad;
            switch (_session.State)
            {
                case SessionState.Connected: return Toolbar.Light.Good;
                case SessionState.Connecting: return Toolbar.Light.Warn;
                case SessionState.Refused: return Toolbar.Light.Bad;
                default: return Toolbar.Light.Off;
            }
        }

        private void OnGUI()
        {
            if (HighLogic.LoadedScene == GameScenes.LOADING || HighLogic.LoadedScene == GameScenes.LOADINGBUFFER) return;
            UiStyle.Ensure();
            GUI.skin = HighLogic.Skin;
            if (_entering) DrawEntering(); // launcher Enter Universe progress, unscaled
            float s = Scale;
            var keep = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
            float sw = Screen.width / s, sh = Screen.height / s;

            DrawStrip(sw);
            bool over = false;
            if (Open)
            {
                // first open without ui.cfg: top-right, clear of the navball (at first open, not first OnGUI: the screen size settles late)
                if (!_placed) { _window.x = sw - W - 70; _window.y = 50; _placed = true; }
                _window = GUILayout.Window(_windowId, _window, DrawWindow, "Conjunction " + Protocol.ModVersion, GUILayout.Width(W), GUILayout.Height(H));
                _window.x = Mathf.Clamp(_window.x, 0, Mathf.Max(0, sw - _window.width));
                _window.y = Mathf.Clamp(_window.y, 0, Mathf.Max(0, sh - 40));
                over = _window.Contains(Event.current.mousePosition);
            }
            if (ChatGUI(sw, sh)) over = true;
            if (Event.current.type == EventType.Repaint) SetHoverLock(over);
            GUI.matrix = keep;
        }

        // Clicks and scrolling over the window must not reach the game underneath (IMGUI lets them through).
        private void SetHoverLock(bool on)
        {
            if (on == _hoverLock) return;
            _hoverLock = on;
            if (HighLogic.LoadedSceneIsEditor && EditorLogic.fetch != null)
            {
                if (on) EditorLogic.fetch.Lock(true, true, true, LockId); else EditorLogic.fetch.Unlock(LockId);
            }
            if (on) InputLockManager.SetControlLock(ControlTypes.CAMERACONTROLS | ControlTypes.MAP_UI | ControlTypes.TRACKINGSTATION_UI | ControlTypes.KSC_FACILITIES | ControlTypes.ACTIONS_SHIP, LockId);
            else InputLockManager.RemoveControlLock(LockId);
        }

        // ---------- window ----------

        private void DrawWindow(int id)
        {
            var tabs = VisibleTabs();
            var shown = tabs.Contains(_tab) ? _tab : tabs[0]; // keep the player's pick for scenes where it shows
            if (tabs.Count > 1)
            {
                GUILayout.BeginHorizontal();
                foreach (var t in tabs)
                    if (GUILayout.Button(TabLabel(t), t == shown ? UiStyle.TabOn : UiStyle.Tab)) { _tab = t; _scroll = Vector2.zero; SaveUi(); }
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
            DrawBanner();
            if (shown != Tab.Options && _identity != null) _identity.DrawReminder(); // 16: first-run backup reminder, on every tab until answered

            _scroll = GUILayout.BeginScrollView(_scroll);
            try
            {
                switch (shown)
                {
                    case Tab.Connect: DrawConnect(); break;
                    case Tab.Players: DrawPlayers(); break;
                    case Tab.Vessel: DrawVessel(); break;
                    case Tab.Nation: DrawNation(); break;
                    case Tab.Race: DrawRace(); break;
                    case Tab.Mods: DrawMods(); break;
                    case Tab.Log: DrawLog(); break;
                    case Tab.Options: DrawOptions(); break;
                    case Tab.Diagnostics: DrawDiagnostics(); break;
                }
            }
            catch (Exception e) { GUILayout.Label(UiStyle.C(UiStyle.Bad, "UI error: " + e.Message)); }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            GUILayout.Label(StatusLine(), UiStyle.Small);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close", GUILayout.Width(60))) Open = false;
            GUILayout.EndHorizontal();
            GUI.DragWindow();
        }

        private List<Tab> VisibleTabs()
        {
            var l = new List<Tab>();
            bool on = _session.State == SessionState.Connected;
            if (!on) { if (Dev) l.Add(Tab.Connect); }
            else
            {
                l.Add(Tab.Players);
                if (SelectedVessel() != null) l.Add(Tab.Vessel);
                l.Add(Tab.Nation);
                l.Add(Tab.Race);
            }
            l.Add(Tab.Mods);
            l.Add(Tab.Log);
            l.Add(Tab.Options);
            if (_showDiag) l.Add(Tab.Diagnostics);
            return l;
        }

        private string TabLabel(Tab t)
        {
            switch (t)
            {
                case Tab.Players: return "Players (" + _session.Players.Count + ")";
                case Tab.Nation: return _session.MyNation.Length == 0 ? UiStyle.C(UiStyle.Warn, "Nation !") : "Nation";
                case Tab.Mods: return Requirements.Ok ? "Mods" : UiStyle.C(UiStyle.Bad, "Mods !");
                case Tab.Log: return _session.Feed.Count > _logSeen && _tab != Tab.Log ? "Log •" : "Log";
                case Tab.Diagnostics: return "Diag";
                default: return t.ToString();
            }
        }

        private void DrawBanner()
        {
            string w = UiSafe(_universe.Warning);
            if (InMenu && !Dev && _session.State != SessionState.Connected) UiStyle.Hint("Join a server from the Conjunction launcher.");
            if (w.Length > 0)
            {
                bool bad = w.StartsWith("CONNECTION LOST") || w.StartsWith("Disconnected");
                GUILayout.Label(UiStyle.C(bad ? UiStyle.Bad : UiStyle.Warn, w), UiStyle.Banner);
            }
            if (_universe.Restart.NeedsFallbackButton && GUILayout.Button("Restart Flight")) _universe.Restart.ShowConfirm();
        }

        private string StatusLine()
        {
            switch (_session.State)
            {
                case SessionState.Connected:
                    var c = _session.Clock;
                    return UiStyle.C(UiStyle.Good, "● ") + "Connected   " + (c.BestRttUs / 1000.0).ToString("F0") + " ms" + (c.Synced ? "" : UiStyle.C(UiStyle.Warn, "   clock syncing"));
                case SessionState.Connecting: return UiStyle.C(UiStyle.Warn, "● ") + "Connecting ...";
                case SessionState.Refused: return UiStyle.C(UiStyle.Bad, "● ") + UiSafe(_session.StatusText);
                default: return UiStyle.C(UiStyle.Dim, "● ") + "Not connected";
            }
        }

        // ---------- status strip ----------

        private Rect _strip;
        private void DrawStrip(float sw)
        {
            if (!_showStrip || _session.State != SessionState.Connected && _universe.Warning.Length == 0) return;
            if (InMenu) return;
            var parts = new List<string>();
            var w = UiSafe(_universe.Warning);
            bool bad = w.StartsWith("CONNECTION LOST") || w.StartsWith("Disconnected");
            if (bad) parts.Add(UiStyle.C(UiStyle.Bad, UiStyle.B(w)));
            else
            {
                parts.Add(UiStyle.C(UiStyle.Good, "●") + " " + (_session.Clock.BestRttUs / 1000.0).ToString("F0") + " ms");
                string role = RoleText();
                if (role.Length > 0) parts.Add(role);
                if (w.Length > 0) parts.Add(UiStyle.C(UiStyle.Warn, w));
            }
            if (parts.Count == 1 && !bad && HighLogic.LoadedScene != GameScenes.FLIGHT) return; // nothing to say outside flight
            string text = string.Join("   |   ", parts.ToArray());
            var size = UiStyle.Strip.CalcSize(new GUIContent(text));
            float width = Mathf.Min(size.x + 4, sw - 20);
            _strip = new Rect((sw - width) / 2f, StripTop(), width, size.y);
            GUI.Label(_strip, text, UiStyle.Strip);
        }

        // Under the stock altimeter in flight; near the top elsewhere. (Placement not yet checked in-game.)
        private float StripTop() { return HighLogic.LoadedScene == GameScenes.FLIGHT && !MapView.MapIsEnabled ? 80f : 6f; }

        private string RoleText()
        {
            var b = _universe.Bubble;
            var v = HighLogic.LoadedScene == GameScenes.FLIGHT ? FlightGlobals.ActiveVessel : null;
            if (v != null && b.Guest) return UiStyle.C(UiStyle.Accent, "Close approach: " + NameOf(_session.DelegateOf(v.id)) + " simulates both ships, your controls are sent to them");
            if (v != null && b.Following) return UiStyle.C(UiStyle.Accent, NameOf(_session.ControllerOf(v.id)) + " is flying this vessel");
            var sim = new List<string>();
            foreach (var sv in b.SimulatedVessels) sim.Add(NameOf(_session.ControllerOf(sv.id)));
            if (sim.Count > 0) return UiStyle.C(UiStyle.Accent, "Close approach: you simulate for " + string.Join(", ", sim.ToArray()));
            return "";
        }

        private string NameOf(int playerId)
        {
            PlayerInfo p;
            return playerId != 0 && _session.Players.TryGetValue(playerId, out p) ? p.Name : "another player";
        }

        // ---------- helpers ----------

        // Security display rule (ui.md): nothing on screen shows the server address or port, an IP, the password or the identity secret.
        // Every dynamic string the window, strip, popups and Log/Diag tabs show goes through here. Masking is regex work, so results
        // are cached per input string; the cache resets when the host, port or secrets change.
        private readonly Dictionary<string, string> _safe = new Dictionary<string, string>();
        private string _safeKey = "";
        private string UiSafe(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            string key = _host + "\n" + _port + "\n" + _password + "\n" + LegacySecretText;
            if (key != _safeKey || _safe.Count > 512) { _safe.Clear(); _safeKey = key; }
            string r;
            if (_safe.TryGetValue(text, out r)) return r;
            int port; int.TryParse(_port, out port);
            r = IssueReport.MaskForDisplay(text, _host, port, new[] { _password, LegacySecretText });
            _safe[text] = r;
            return r;
        }

        private static void Popup(string title, string text)
        {
            PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("ConjunctionInfo", text, title, HighLogic.UISkin, 380f, new DialogGUIButton("OK", () => { }, true)),
                false, HighLogic.UISkin);
        }

        private static void Confirm(string title, string text, string yes, Action onYes)
        {
            PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("ConjunctionConfirm", text, title, HighLogic.UISkin, 380f,
                    new DialogGUIButton(yes, () => onYes(), true), new DialogGUIButton("Cancel", () => { }, true)),
                false, HighLogic.UISkin);
        }

        private Vessel SelectedVessel()
        {
            if (HighLogic.LoadedScene == GameScenes.FLIGHT) return FlightGlobals.ActiveVessel;
            if (HighLogic.LoadedScene == GameScenes.TRACKSTATION)
            {
                if (_tracking == null) _tracking = FindObjectOfType<SpaceTracking>();
                return _tracking != null ? _tracking.SelectedVessel : null;
            }
            return null;
        }

        private void LoadUi()
        {
            try
            {
                var n = File.Exists(UiPath) ? ConfigNode.Load(UiPath) : null;
                if (n == null) return;
                float f; bool b;
                float y;
                if (float.TryParse(n.GetValue("x"), out f) && float.TryParse(n.GetValue("y"), out y)) { _window.x = f; _window.y = y; _placed = true; }
                if (float.TryParse(n.GetValue("scale"), out f)) _scaleMul = Mathf.Clamp(f, 0.7f, 1.6f);
                if (bool.TryParse(n.GetValue("openInGame"), out b)) _openGame = b;
                if (bool.TryParse(n.GetValue("strip"), out b)) _showStrip = b;
                if (bool.TryParse(n.GetValue("diagnostics"), out b)) _showDiag = b;
                int k; if (int.TryParse(n.GetValue("reportsKeepDays"), out k)) _reportsKeepDays = Mathf.Clamp(k, 0, 3650);
                try { _tab = (Tab)Enum.Parse(typeof(Tab), n.GetValue("tab") ?? "Players"); } catch (Exception) { }
                TrackingFilter.Load(n);
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Could not read ui.cfg: " + e.Message); }
        }

        private void SaveUi()
        {
            if (ClientPaths.DataDeleted) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(UiPath));
                var n = new ConfigNode("CONJUNCTION_UI");
                n.AddValue("x", _window.x.ToString("F0")); n.AddValue("y", _window.y.ToString("F0"));
                n.AddValue("scale", _scaleMul.ToString("F2")); n.AddValue("openInGame", _openGame);
                n.AddValue("strip", _showStrip); n.AddValue("diagnostics", _showDiag); n.AddValue("tab", _tab.ToString());
                n.AddValue("reportsKeepDays", _reportsKeepDays);
                TrackingFilter.Save(n);
                n.Save(UiPath);
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Could not save ui.cfg: " + e.Message); }
        }
    }
}
