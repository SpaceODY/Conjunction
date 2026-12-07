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
    public partial class ConjunctionAddon : MonoBehaviour
    {
        public static ConjunctionAddon Instance { get; private set; }

        private readonly ClientSession _session = new ClientSession();
        private string _host = "127.0.0.1", _port = Protocol.DefaultPort.ToString(), _name = "", _password = "";
        /// <summary>For the main menu (MenuPanel): the server Enter Universe joins, and its name once connected. Never shown.</summary>
        internal string MenuHost => (_host ?? "").Trim();
        internal int MenuPort { get { int p; return int.TryParse(_port, out p) ? p : 0; } }
        internal string MenuServerName => _session != null ? _session.ServerName : "";
        // 16: the player's key pair, in the user profile (IdentityPanel / Shared/Identity.cs). No secret is kept in the KSP install.
        private IdentityPanel _identity;
        private KnownServers _knownServers;
        /// <summary>The old 0.10 secret (if this player had one), only so issue reports and screens can mask it.</summary>
        private string LegacySecretText => (_identity != null && _identity.Identity != null ? _identity.Identity.LegacySecret : null) ?? "";
        private HelloInfo _install;

        private UniverseSync _universe;

        public ClientSession Session => _session;

        // Command line (for running two test instances from one install):
        //   -conj-profile <id>   use settings-<id>.cfg and identity-<id>.cjid, so each instance is its own player
        //   -conj-name <name>    player name to use when the profile has none yet
        //   -conj-auto           connect and enter the universe without clicking
        private static string _profile = "", _argName = "";
        private static bool _auto;
        // Dev mode: -conj-auto, -conj-profile or "dev = True" in settings.cfg. Only dev mode shows the Connect tab (ui.md, security display rule).
        private static bool _devArg, _devCfg;
        private static bool Dev => _devArg || _devCfg;
        private float _autoAt = -1f;
        private bool _autoConnected, _autoEntered;
        private int _autoRetries; // first connect can beat the server's start: retry every 10 s, at most 30 times
        private int _kjrErrors;

        private static string SettingsPath => ClientPaths.File("settings" + (_profile.Length > 0 ? "-" + _profile : "") + ".cfg"); // user data folder: survives mod updates

        private static void ReadCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "-conj-profile" && i + 1 < args.Length) _profile = args[++i];
                else if (args[i] == "-conj-name" && i + 1 < args.Length) _argName = args[++i];
                else if (args[i] == "-conj-auto") _auto = true;
                else LaunchGate.ReadArg(args, ref i); // -conj-server / -conj-launch, set by the launcher (M9)
            }
            _devArg = _auto || _profile.Length > 0;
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
            else if ((_session.State == SessionState.Refused || _session.State == SessionState.Disconnected || _session.State == SessionState.Idle) && _autoRetries < 30)
            {
                if (Time.realtimeSinceStartup < _autoAt + 10f) return;
                _autoAt = Time.realtimeSinceStartup;
                _autoRetries++;
                Debug.Log("[Conjunction] -conj-auto: connect failed (" + _session.State + "), retry " + _autoRetries + "/30");
                Connect();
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
            ClientPaths.ApplyStorageChoice(); // before anything reads or writes the player's files
            ClientPaths.MigrateOnce(); // before settings and ui.cfg are read
            _session.Log = line => Debug.Log("[Conjunction] " + line);
            Requirements.Check();
            _universe = new UniverseSync(_session);
            PilotActions.Session = _session; PilotActions.Bubble = _universe.Bubble; PilotActions.Install();
            EvaSync.Session = _session; EvaSync.Bubble = _universe.Bubble; KerbalPose.Bubble = _universe.Bubble; EvaSync.Install();
            Ghosts.Session = _session; Ghosts.Install();
            NationView.Session = _session;
            RaceBoard.Session = _session;
            Permissions.Session = _session; SpawnLimits.Session = _session; TerrainPin.Session = _session; KjrPin.Session = _session; ModGroundColliders.Session = _session; FireflyFeed.Session = _session;
            try { TerrainPin.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Terrain detail hook failed: " + e); }
            try { SpawnLimits.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Launch limit hook failed (the server still checks): " + e); }
            try { Permissions.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Permission hooks failed (the rest works): " + e); }
            try { FreeIvaCompat.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] FreeIVA hooks failed (the rest works): " + e); }
            try { _universe.Crew.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Crew hook failed (the rest works): " + e); }
            try { _universe.Progress.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Progression hook failed (the rest works): " + e); }
            try { RaceBoard.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Space-race hook failed (the rest works): " + e); }
            TrackingFilter.Session = _session;
            try { TrackingFilter.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Tracking Station hooks failed (the rest works): " + e); }
            try { StockBehaviour.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Stock overrides failed (the rest works): " + e); }
            RestartFeature.InstallPatch(new HarmonyLib.Harmony("conjunction.restart"));
            try { LaunchBubble.InstallPatch(new HarmonyLib.Harmony("conjunction.launchbubble")); } catch (Exception e) { Debug.LogError("[Conjunction] Launch bubble hook failed (the rest works): " + e); }
            LoadSettings();
            LaunchGate.Check();
            if (LaunchGate.Ticket != null)
            {
                // The launcher's choice wins over the last server typed into this window.
                _host = LaunchGate.Host; _port = LaunchGate.Port.ToString(); _password = LaunchGate.Ticket.Password; _passwordFromTicket = true;
                if (Hashing.IsValidName(LaunchGate.Ticket.Name)) _name = LaunchGate.Ticket.Name;
            }
            LaunchGate.InstallMenuPatch(new HarmonyLib.Harmony("conjunction.menu"), EnterUniverse);
            EscReport.Report = ReportFromMenu; try { EscReport.Install(new HarmonyLib.Harmony("conjunction.escreport")); } catch (Exception e) { Debug.LogError("[Conjunction] Esc menu hook failed: " + e); }
            Notices.Mask = UiSafe; Notices.Install(_session);
            SyncButton.Session = _session; SyncButton.DoSync = pid => UiSafe(_universe.SyncTo(pid));
            AdminPanel.Session = _session; AdminPanel.Mask = UiSafe; NationChoice.Session = _session; NationManage.Session = _session; NationManage.Mask = UiSafe;
            try { AdminPanel.Install(); } catch (Exception e) { Debug.LogError("[Conjunction] Administration panel: " + e); }
            UiAwake();
            Debug.Log("[Conjunction] v" + Protocol.ModVersion + " (protocol " + Protocol.Version + ") loaded on KSP " + Versioning.GetVersionString() + (_profile.Length > 0 ? ", profile " + _profile : "") + (_auto ? ", auto-connect" : ""));
        }

        private void Update()
        {
            // UI first, each on its own: an exception in one must never stop the network update below (it would drop the connection)
            Guarded(UiUpdate, "window");
            Guarded(StockBehaviour.Update, "stock overrides");
            Guarded(VesselAccess.Update, "vessel access");
            Guarded(SyncButton.Update, "sync button");
            Guarded(AdminPanel.Update, "Administration panel"); Guarded(NationChoice.Update, "nation choice"); Guarded(NationManage.Update, "nation management");
            Guarded(Notices.Update, "notices");
            Guarded(WindowBrand.Update, "window brand");
            _session.SetScene(HighLogic.LoadedScene.ToString());
            _session.Update();
            Guarded(DiagUpdate, "diagnostics");
            try
            {
                LaunchGate.MenuUpdate();
                EnterUpdate();
                AutoStart();
                // The snapshot arrives over a few frames; enter as soon as it is complete.
                if (_session.SnapshotReady && !_universe.Active && HighLogic.LoadedScene == GameScenes.MAINMENU) _universe.EnterFromSnapshot();
                _universe.Update();
                NationView.Update();
                TrackingBar.Update();
                _universe.Progress.Update();
                SpawnLimits.Update();
                TerrainPin.Update();
                try { KjrPin.Update(); } catch (Exception e) { if ((_kjrErrors++ % 600) == 0) Debug.LogWarning("[Conjunction] KJR pin: " + e.Message); }
                _universe.Crew.Update();
                _universe.Servos.Update();
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Universe sync error: " + e); }
        }

        private readonly Dictionary<string, float> _guardLogged = new Dictionary<string, float>();
        private void Guarded(Action a, string what)
        {
            try { a(); }
            catch (Exception e)
            {
                float t; float now = Time.realtimeSinceStartup;
                if (!_guardLogged.TryGetValue(what, out t) || now - t > 10f) { _guardLogged[what] = now; Debug.LogError("[Conjunction] UI (" + what + "): " + e); }
            }
        }

        /// <summary>Harness (conjui call LimitsProbe state|skip on|skip off): limits.md tests.</summary>
        private static string LimitsProbe(string what) => SpawnLimits.Probe(what ?? "state");

        private void LateUpdate() { if (_universe != null) _universe.Servos.LateUpdate(); Guarded(ModGroundColliders.Update, "mod ground colliders"); Guarded(FireflyFeed.Update, "Firefly feed"); }

        private void OnApplicationQuit() { _session.Disconnect(); }
        private void OnDestroy() { if (Instance == this) { UiDestroy(); _session.Disconnect(); Instance = null; } }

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
            if (ClientPaths.DataDeleted) return; // Privacy: local data deleted, identity gone until restart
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
            var id = _identity.Identity;
            if (id == null) { Debug.LogError("[Conjunction] Not connecting: " + _identity.LoadError); return; }
            if (_knownServers == null) _knownServers = KnownServers.ForProfile(_profile);
            ClientSession.PunchPlan punch = null;
            var t = LaunchGate.Ticket;
            byte[] key = t != null && string.Equals(_host, LaunchGate.Host, StringComparison.OrdinalIgnoreCase) && port == LaunchGate.Port ? t.KeyBytes() : null;
            if (key != null)
            {
                // The launcher knows this server's key (public list, proven): pin it before the first connect. A key remembered
                // earlier is left alone: if it differs, the key exchange refuses with the "different identity" message.
                if (_knownServers.Check(_host, port, key) == KnownServers.Result.New) _knownServers.Remember(_host, port, key);
                if (t.Punch) punch = new ClientSession.PunchPlan { ListUrl = PublicList.DefaultUrl, ServerKey = key };
            }
            _session.Connect(_host, port, _install, id, _password, _knownServers, punch);
        }

        // ---- Enter Universe (main menu Start Game, LaunchGate) ----
        // Like stock loading a save: the press cuts straight to KSP's black loading screen (LoadingBufferMask); connect, join and
        // the universe download happen behind it, then game.Start() carries on into the Space Center. No dialog, no Cancel.
        // A failure or timeout hides the mask (back to the main menu) and shows the reason in a stock popup, never host/port.
        private bool _entering;
        private float _enterAt, _enterStepAt;
        private const float JoinTimeout = 45f, SnapshotTimeout = 180f;
        private void EnterUniverse()
        {
            if (_entering || _universe.Active) return;
            string why = !Requirements.Ok ? "Missing required mod(s): " + Requirements.Missing
                       : !Hashing.IsValidName(_name.Trim()) ? "No valid player name. Set your name in the Conjunction launcher."
                       : _host.Trim().Length == 0 ? "No server chosen." : null;
            if (why != null) { ShowEnterError(why); return; }
            _entering = true;
            _enterAt = _enterStepAt = Time.realtimeSinceStartup;
            ShowLoadingMask(true);
            if (_session.State != SessionState.Connected && _session.State != SessionState.Connecting) Connect();
            Debug.Log("[Conjunction] Enter Universe: " + _host + ":" + _port + " as " + _name);
        }

        private void EnterUpdate()
        {
            if (!_entering) return;
            if (HighLogic.LoadedScene != GameScenes.MAINMENU || _universe.Active) { _entering = false; return; }
            var st = _session.State;
            float now = Time.realtimeSinceStartup;
            if (st == SessionState.Refused || st == SessionState.Disconnected || st == SessionState.Idle) { EnterFailed(EnterErrorText()); return; }
            if (_session.SnapshotPending && _enterStepAt <= _enterAt) _enterStepAt = now; // universe download started
            if (!_session.SnapshotPending && !_session.SnapshotReady && now - _enterAt > JoinTimeout)
            { _session.Disconnect(); EnterFailed("The server did not answer in time. It may be offline or busy; try again in a moment."); return; }
            if (_session.SnapshotPending && now - _enterStepAt > SnapshotTimeout)
            { _session.Disconnect(); EnterFailed("Loading the universe from the server took too long. Try again in a moment."); return; }
            if (st == SessionState.Connected && !_session.SnapshotPending && !_session.SnapshotReady) _session.RequestEnter();
        }

        private void EnterFailed(string text)
        {
            _entering = false;
            ShowLoadingMask(false);
            ShowEnterError(text);
        }

        /// <summary>Player-facing reason for a failed join. Session status texts can carry the address; these never do.</summary>
        private string EnterErrorText()
        {
            var st = _session.State;
            if (st == SessionState.Refused)
            {
                if (_session.ServerKeyChanged)
                    return "This server's identity is different from last time you joined. If the host reinstalled the server, use Forget server key in the Conjunction window and try again.";
                string t = _session.StatusText ?? "";
                if (t.StartsWith("Refused: ")) t = t.Substring(9);
                if (t.IndexOf(_host.Trim(), StringComparison.OrdinalIgnoreCase) >= 0 && _host.Trim().Length > 0) t = "";
                return t.Length > 0 ? "The server refused to let you in: " + t : "The server refused to let you in.";
            }
            string s = _session.StatusText ?? "";
            if (s.StartsWith("Could not open a UDP socket")) return "Could not open a network connection on this computer.";
            if (s.StartsWith("Bad address")) return "The server's address could not be found.";
            if (s.StartsWith("Connection lost")) return "The connection to the server was lost while joining. Try again in a moment.";
            return "The server did not answer. It may be offline, or your connection may be blocked.";
        }

        /// <summary>Stock black loading screen (the mask KSP shows between scenes). Show also hides KSP's own UI; Hide brings it back.</summary>
        private static void ShowLoadingMask(bool show)
        {
            try
            {
                var m = UnityEngine.Object.FindObjectOfType<LoadingBufferMask>();
                if (m == null) { Debug.LogWarning("[Conjunction] Enter Universe: no loading mask"); return; }
                HarmonyLib.AccessTools.Method(typeof(LoadingBufferMask), show ? "Show" : "Hide").Invoke(m, null); // private in 1.12.5
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Enter Universe: loading mask " + e.Message); }
        }

        private void ShowEnterError(string text)
        {
            Debug.Log("[Conjunction] Enter Universe failed: " + text);
            PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("ConjunctionEnterError", UiSafe(text), "Could not enter the universe", HighLogic.UISkin, 400f,
                    new DialogGUIButton("Quit KSP", Application.Quit, true),
                    new DialogGUIButton("OK", () => { }, true)),
                false, HighLogic.UISkin);
        }

        private void LoadSettings()
        {
            string legacy = null;
            try
            {
                var node = File.Exists(SettingsPath) ? ConfigNode.Load(SettingsPath) : null;
                if (node != null)
                {
                    _host = node.GetValue("host") ?? _host;
                    _port = node.GetValue("port") ?? _port;
                    _name = node.GetValue("name") ?? _name;
                    legacy = node.GetValue("secret");
                    _password = node.GetValue("password") ?? _password;
                    _filePassword = _password;
                    bool dev; _devCfg = bool.TryParse(node.GetValue("dev"), out dev) && dev;
                }
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Could not read settings: " + e.Message); }
            if (_name.Length == 0 && _argName.Length > 0) _name = _argName;
            // 16: the identity key pair lives in the user profile. A protocol-15 secret moves out of settings into it (proved,
            // never sent, once per old server to move that account to the key) and is no longer written to settings.
            if (_identity == null) _identity = new IdentityPanel(() => _profile);
            _identity.Load(legacy);
            if (legacy != null && _identity.Identity != null) SaveSettings();
        }

        // Privacy: a password handed over by the launcher is for this session only; settings keep what they had (dev connect's own).
        private bool _passwordFromTicket;
        private string _filePassword = "";

        private void SaveSettings()
        {
            if (ClientPaths.DataDeleted) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                var node = new ConfigNode("CONJUNCTION");
                node.AddValue("host", _host); node.AddValue("port", _port); node.AddValue("name", _name); node.AddValue("password", _passwordFromTicket ? _filePassword : _password);
                if (_devCfg) node.AddValue("dev", true);
                node.Save(SettingsPath);
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Could not save settings: " + e.Message); }
        }
    
}
}
