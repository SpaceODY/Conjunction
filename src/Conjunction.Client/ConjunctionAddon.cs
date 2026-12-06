using System;
using System.Collections.Generic;
using System.IO;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// M1: connection window (toggle with F8), handshake, clock sync, player list, event feed.
    /// Lives for the whole game session. All session work happens in Update() on the Unity main thread.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class ConjunctionAddon : MonoBehaviour
    {
        public static ConjunctionAddon Instance { get; private set; }

        private readonly ClientSession _session = new ClientSession();
        private readonly int _windowId = "Conjunction.Main".GetHashCode();
        private Rect _window = new Rect(20, 60, 340, 100);
        private bool _visible = true;
        private Vector2 _feedScroll;
        private string _host = "127.0.0.1", _port = Protocol.DefaultPort.ToString(), _name = "", _secret = "", _password = "";
        private HelloInfo _install;

        private UniverseSync _universe;

        public ClientSession Session => _session;

        // Command line (for running two test instances from one install):
        //   -conj-profile <id>   use settings-<id>.cfg, so each instance has its own name and secret
        //   -conj-name <name>    player name to use when the profile has none yet
        //   -conj-auto           connect and enter the universe without clicking
        private static string _profile = "", _argName = "";
        private static bool _auto;
        private float _autoAt = -1f;
        private bool _autoConnected, _autoEntered;

        private static string SettingsPath => Path.Combine(KSPUtil.ApplicationRootPath, "GameData/Conjunction/PluginData/settings" + (_profile.Length > 0 ? "-" + _profile : "") + ".cfg");

        private static void ReadCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "-conj-profile" && i + 1 < args.Length) _profile = args[++i];
                else if (args[i] == "-conj-name" && i + 1 < args.Length) _argName = args[++i];
                else if (args[i] == "-conj-auto") _auto = true;
            }
        }

        // Runs only until it has connected and entered once; after that the player is in charge.
        private void AutoStart()
        {
            if (!_auto || _autoEntered || HighLogic.LoadedScene != GameScenes.MAINMENU) return;
            if (_autoAt < 0) _autoAt = Time.realtimeSinceStartup + 3f; // let the main menu settle
            if (Time.realtimeSinceStartup < _autoAt) return;
            if (!_autoConnected)
            {
                _autoConnected = true;
                if (Hashing.IsValidName(_name.Trim())) Connect(); else Debug.LogWarning("[Conjunction] -conj-auto: no valid player name; use -conj-name");
            }
            else if (_session.State == SessionState.Connected && !_session.SnapshotPending && !_session.SnapshotReady && !_universe.Active)
            {
                _autoEntered = true;
                _session.RequestEnter();
            }
        }

        private void Awake()
        {
            if (Instance != null) { Destroy(gameObject); return; }
            Instance = this;
            DontDestroyOnLoad(gameObject);
            ReadCommandLine();
            _session.Log = line => Debug.Log("[Conjunction] " + line);
            Requirements.Check();
            _universe = new UniverseSync(_session);
            PilotActions.Session = _session; PilotActions.Bubble = _universe.Bubble; PilotActions.Install();
            EvaSync.Session = _session; EvaSync.Bubble = _universe.Bubble; EvaSync.Install();
            Ghosts.Session = _session; Ghosts.Install();
            NationView.Session = _session;
            RaceBoard.Session = _session;
            Permissions.Session = _session;
            try { Permissions.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Permission hooks failed (the rest works): " + e); }
            try { _universe.Crew.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Crew hook failed (the rest works): " + e); }
            try { _universe.Progress.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Progression hook failed (the rest works): " + e); }
            try { RaceBoard.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Space-race hook failed (the rest works): " + e); }
            RestartFeature.InstallPatch(new HarmonyLib.Harmony("conjunction.restart"));
            LoadSettings();
            Debug.Log("[Conjunction] v" + Protocol.ModVersion + " (protocol " + Protocol.Version + ") loaded on KSP " + Versioning.GetVersionString() + (_profile.Length > 0 ? ", profile " + _profile : "") + (_auto ? ", auto-connect" : ""));
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F8)) _visible = !_visible;
            _session.SetScene(HighLogic.LoadedScene.ToString());
            _session.Update();
            try
            {
                AutoStart();
                // The snapshot arrives over a few frames; enter as soon as it is complete.
                if (_session.SnapshotReady && !_universe.Active && HighLogic.LoadedScene == GameScenes.MAINMENU) _universe.EnterFromSnapshot();
                _universe.Update();
                NationView.Update();
                _universe.Progress.Update();
                _universe.Crew.Update();
                _universe.Servos.Update();
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Universe sync error: " + e); }
        }

        private void LateUpdate() { if (_universe != null) _universe.Servos.LateUpdate(); }

        private void OnApplicationQuit() { _session.Disconnect(); }
        private void OnDestroy() { if (Instance == this) { _session.Disconnect(); Instance = null; } }

        /// <summary>What this install looks like to the server. Parts are read after ModuleManager has patched them.</summary>
        private HelloInfo DescribeInstall()
        {
            var names = new List<string>();
            var parts = PartLoader.LoadedPartsList;
            if (parts != null) for (int i = 0; i < parts.Count; i++) names.Add(parts[i].name);

            var dlc = new List<string>();
            foreach (var id in new[] { "MakingHistory", "Serenity" })
                if (Expansions.ExpansionsLoader.IsExpansionInstalled(id)) dlc.Add(id);

            return new HelloInfo
            {
                KspVersion = Versioning.GetVersionString(),
                Dlc = string.Join(",", dlc.ToArray()),
                PartCount = names.Count,
                PartsHash = Hashing.PartsHash(names),
                Machine = Hashing.MachineHash(SystemInfo.deviceUniqueIdentifier)
            };
        }

        private void Connect()
        {
            if (!Requirements.Ok) { Debug.LogError("[Conjunction] Not connecting: missing " + Requirements.Missing); return; }
            int port;
            if (!int.TryParse(_port, out port) || port < 1 || port > 65535) port = Protocol.DefaultPort;
            _port = port.ToString();
            _name = _name.Trim();
            _host = _host.Trim();
            SaveSettings();
            if (_install == null)
            {
                _install = DescribeInstall();
                Debug.Log("[Conjunction] Install: KSP " + _install.KspVersion + ", DLC [" + _install.Dlc + "], " + _install.PartCount + " parts, hash " + _install.PartsHash.Substring(0, 12));
            }
            _install.PlayerName = _name;
            _install.Secret = _secret;
            _install.Password = Hashing.PasswordHash(_password);
            _session.Connect(_host, port, _install);
        }

        private void OnGUI()
        {
            if (!_visible) return;
            GUI.skin = HighLogic.Skin;
            _window = GUILayout.Window(_windowId, _window, DrawWindow, "Conjunction " + Protocol.ModVersion + "  (F8)", GUILayout.Width(340));
        }

        private void DrawWindow(int id)
        {
            var state = _session.State;
            bool busy = state == SessionState.Connecting || state == SessionState.Connected;

            if (!busy)
            {
                Row("Server", ref _host);
                Row("Port", ref _port);
                Row("Name", ref _name);
                GUILayout.BeginHorizontal(); GUILayout.Label("Password", GUILayout.Width(60)); _password = GUILayout.PasswordField(_password, '*', 64); GUILayout.EndHorizontal();
                if (!Requirements.Ok) GUILayout.Label("<color=red>Missing required mod(s): " + Requirements.Missing + "</color>");
                GUI.enabled = Requirements.Ok && Hashing.IsValidName(_name.Trim()) && _host.Trim().Length > 0;
                if (GUILayout.Button("Connect")) Connect();
                GUI.enabled = true;
            }
            else
            {
                if (state == SessionState.Connected && HighLogic.LoadedScene == GameScenes.MAINMENU)
                {
                    GUI.enabled = !_session.SnapshotPending && !_session.SnapshotReady;
                    if (GUILayout.Button(_session.SnapshotPending ? "Loading universe ..." : "Enter universe")) _session.RequestEnter();
                    GUI.enabled = true;
                }
                if (GUILayout.Button(state == SessionState.Connecting ? "Cancel" : "Disconnect")) _session.Disconnect();
            }
            if (_universe.Restart.NeedsFallbackButton && GUILayout.Button("Restart Flight")) _universe.Restart.ShowConfirm();
            if (_universe.Warning.Length > 0) GUILayout.Label("<color=orange>" + _universe.Warning + "</color>");

            GUILayout.Label(_session.StatusText);

            if (state == SessionState.Connected)
            {
                var clock = _session.Clock;
                GUILayout.Label("Clock: " + (clock.Synced ? "synced" : "syncing") + "   ping " + (clock.BestRttUs / 1000.0).ToString("F1") + " ms   noise " + (clock.SpreadUs / 1000.0).ToString("F1") + " ms   n=" + clock.SampleCount);
                DrawNation();
                DrawAccess();
                GUILayout.Label("Players (" + _session.Players.Count + ")");
                foreach (var p in _session.Players.Values)
                {
                    GUILayout.BeginHorizontal();
                    string pn = _session.NationOfPlayer(p.Name);
                    GUILayout.Label("  " + p.Name + (p.Id == _session.MyId ? " (you)" : "") + (pn.Length > 0 ? " [" + NationView.Tag(pn) + "]" : "") + "   " + p.Scene + "   " + p.PingMs + " ms" + TimeGap(p));
                    // M5: one click to jump forward to a player who is ahead (their ghosts become real)
                    if (p.Id != _session.MyId && p.UT > 0 && HighLogic.CurrentGame != null && p.UT - Planetarium.GetUniversalTime() > Ghosts.GroupGapS
                        && GUILayout.Button("Sync", GUILayout.Width(50)))
                        ScreenMessages.PostScreenMessage("Conjunction: " + _universe.SyncTo(p.Id), 5f, ScreenMessageStyle.UPPER_CENTER);
                    GUILayout.EndHorizontal();
                }
                RaceBoard.Draw(8);
                foreach (var line in _universe.Bubble.OverlayLines) GUILayout.Label(line);
                if (_universe.Active) GUILayout.Label("In universe   UT " + Planetarium.GetUniversalTime().ToString("F0") + "   vessels " + (FlightGlobals.fetch != null ? FlightGlobals.Vessels.Count : 0));
            }

            if (_session.Feed.Count > 0)
            {
                _feedScroll = GUILayout.BeginScrollView(_feedScroll, GUILayout.Height(90));
                for (int i = 0; i < _session.Feed.Count; i++) GUILayout.Label(_session.Feed[i]);
                GUILayout.EndScrollView();
            }
            GUI.DragWindow();
        }

        // M7: every player belongs to one nation. Join one, or found a new one with a colour from the palette.
        private string _newNation = ""; private int _newColor;
        private void DrawNation()
        {
            string mine = _session.MyNation;
            if (mine.Length > 0) { GUILayout.Label("Nation: " + NationView.Tag(mine)); return; }
            GUILayout.Label("<color=orange>Choose your nation (you cannot change it later):</color>");
            foreach (var n in _session.Nations.Values)
                if (GUILayout.Button("Join " + n.Name + " (founded by " + n.Founder + ")")) _session.SendNationJoin(n.Name, "", "");
            GUILayout.BeginHorizontal();
            _newNation = GUILayout.TextField(_newNation, Protocol.MaxNameLength, GUILayout.Width(150));
            var pal = NationInfo.Palette;
            if (GUILayout.Button("<color=" + pal[_newColor % pal.Length] + ">■</color>", GUILayout.Width(30))) _newColor = (_newColor + 1) % pal.Length;
            GUI.enabled = Hashing.IsValidName(_newNation.Trim()) && !_session.Nations.ContainsKey(_newNation.Trim());
            if (GUILayout.Button("Found")) _session.SendNationJoin(_newNation.Trim(), pal[_newColor % pal.Length], "");
            GUI.enabled = true;
            GUILayout.EndHorizontal();
        }

        // M7 step 4 (design.md 5a): the owner sets who may use the vessel they fly. One button per group cycles its level.
        private void DrawAccess()
        {
            var v = HighLogic.LoadedScene == GameScenes.FLIGHT ? FlightGlobals.ActiveVessel : null;
            if (v == null || !_session.VesselMeta.ContainsKey(v.id)) return;
            var meta = _session.VesselMeta[v.id];
            if (!string.Equals(meta.Owner, _session.MyName, StringComparison.OrdinalIgnoreCase))
            { GUILayout.Label("Vessel of " + meta.Owner + ": your access " + _session.MyAccess(v.id)); return; }
            GUILayout.Label("Who may use " + v.vesselName + ":");
            GUILayout.BeginHorizontal();
            AccessButton(v.id, meta, 0, "", "Everyone");
            foreach (var n in _session.Nations.Values) AccessButton(v.id, meta, 1, n.Name, n.Name);
            GUILayout.EndHorizontal();
        }

        private void AccessButton(Guid id, VesselMetaInfo meta, byte kind, string name, string label)
        {
            var rules = meta.Rules ?? new List<AccessRule>();
            int at = rules.FindIndex(r => r.Kind == kind && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
            string now = at >= 0 ? rules[at].Level.ToString() : "-";
            if (!GUILayout.Button(label + ": " + now)) return;
            // - -> None -> Track -> Interact -> Fly -> - (unset: the next less specific rule decides)
            var next = new List<AccessRule>(rules);
            if (at < 0) next.Add(new AccessRule { Kind = kind, Name = name, Level = Access.None });
            else if (rules[at].Level >= Access.Fly) next.RemoveAt(at);
            else next[at] = new AccessRule { Kind = kind, Name = name, Level = rules[at].Level + 1 };
            _session.SendVesselRules(id, next);
        }

        private static void Row(string label, ref string value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(60));
            value = GUILayout.TextField(value, 64);
            GUILayout.EndHorizontal();
        }

        private void LoadSettings()
        {
            try
            {
                var node = File.Exists(SettingsPath) ? ConfigNode.Load(SettingsPath) : null;
                if (node != null)
                {
                    _host = node.GetValue("host") ?? _host;
                    _port = node.GetValue("port") ?? _port;
                    _name = node.GetValue("name") ?? _name;
                    _secret = node.GetValue("secret") ?? _secret;
                    _password = node.GetValue("password") ?? _password;
                }
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Could not read settings: " + e.Message); }
            if (_name.Length == 0 && _argName.Length > 0) _name = _argName;
            // The secret proves to a server that a name is yours. It never leaves this file except to servers you join.
            if (_secret.Length < 16) { _secret = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"); SaveSettings(); }
        }

        private void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                var node = new ConfigNode("CONJUNCTION");
                node.AddValue("host", _host); node.AddValue("port", _port); node.AddValue("name", _name); node.AddValue("secret", _secret); node.AddValue("password", _password);
                node.Save(SettingsPath);
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Could not save settings: " + e.Message); }
        }
    
        // "   2d 3h ahead" / "behind" against my universe time (M5 step 1). Within 2 min = same time group: nothing shown.
        private string TimeGap(PlayerInfo p)
        {
            if (p.Id == _session.MyId || p.UT <= 0 || HighLogic.CurrentGame == null) return "";
            double gap = p.UT - Planetarium.GetUniversalTime();
            if (Math.Abs(gap) <= 120) return "";
            return "   " + KSPUtil.PrintTime(Math.Abs(gap), 2, false) + (gap > 0 ? " ahead" : " behind");
        }
}
}
