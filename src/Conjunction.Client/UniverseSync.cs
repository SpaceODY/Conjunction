using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// M2: the server owns the save. Builds the KSP game from the server snapshot, reports vessels this
    /// client is simulating, and applies other players' vessels while they are unloaded (on rails).
    /// Loaded-vessel (physics range) sync is M3 and deliberately not attempted here.
    /// Everything runs on the Unity main thread from ConjunctionAddon.Update().
    /// </summary>
    public sealed class UniverseSync
    {
        public const string SaveName = "Conjunction";
        private const float SendInterval = 5f;        // full vessel resend while loaded
        private const float SceneSettleSeconds = 3f;  // never judge "vessel is gone" while a scene is still loading
        private const float TimeReportInterval = 1f; // M5: sync targets come from these reports

        private readonly ClientSession _session;
        private readonly Dictionary<Guid, float> _nextSend = new Dictionary<Guid, float>();
        private readonly HashSet<Guid> _urgent = new HashSet<Guid>();
        private readonly Dictionary<Guid, float> _addedAt = new Dictionary<Guid, float>();
        // Urgent sends at most every MinUrgentGap s per vessel: debris bouncing on the ground flips LANDED/FLYING every frame
        // (seen 2026-12-05: one debris part replaced ~60 times a second on the other game).
        private readonly Dictionary<Guid, float> _lastSent = new Dictionary<Guid, float>();
        private const float MinUrgentGap = 0.5f;
        /// <summary>Vessels this client has reported. If one vanishes from the game, this client says so.</summary>
        private readonly HashSet<Guid> _reported = new HashSet<Guid>();
        private readonly List<Guid> _scratch = new List<Guid>();
        // Synced vessels seen in this game (wreck fix 2026-12-06): one this client is the authority for (pilot, simulator,
        // custodian, or free with Interact) that stock KSP destroys (on-rails pressure, crash through terrain, any Die) is
        // reported as gone even if this client never sent it, else the server kept it and the digest re-sent it forever.
        private readonly HashSet<Guid> _present = new HashSet<Guid>();
        private float _nextPresentScan;
        private Guid _sentControl = Guid.Empty;
        private float _sceneLoadedAt, _nextTimeReport;
        private bool _hooked, _wasConnected, _seenGameScene;
        private float _nextShapeWarning;
        // ---- M6: reconnect and desync repair
        private const float DigestInterval = 10f;
        private bool _reconnecting; private float _nextReconnect, _lostAt, _nextDigest; private int _attempts;
        private readonly HashSet<Guid> _pendingRemoves = new HashSet<Guid>(); // removed here while the link was down
        // Removed by the server this session (recovered / terminated / destroyed elsewhere). A scene that loads an older copy of
        // the game (KSC -> Tracking Station, 2026-12-06) must not bring them back: swept on each scene load.
        private readonly HashSet<Guid> _gone = new HashSet<Guid>();
        private float _sweptScene = -1;
        private readonly List<KeyValuePair<Guid, double>> _digest = new List<KeyValuePair<Guid, double>>();
        public bool Reconnecting => _reconnecting;
        public int Reconciles { get; private set; }

        public bool Active { get; private set; }
        public string Warning { get; private set; } = "";
        /// <summary>Shown (strip, window banner, one screen message) once the link has been down for LostGrace seconds.</summary>
        public const string LostText = "Connection lost, reconnecting…";
        /// <summary>Drops shorter than this are only logged: nothing on screen, toolbar dot stays green.</summary>
        public const float LostGrace = 5f;
        /// <summary>The link is down and the loss has been announced (past LostGrace), or the player disconnected on purpose.</summary>
        public bool LinkLost => (_reconnecting && _announced) || Warning.StartsWith("Disconnected");
        /// <summary>Reconnect attempts and the last reason, for the window's banner only.</summary>
        public string LostDetail { get; private set; } = "";
        private bool _announced;
        /// <summary>realtimeSinceStartup when LostText went on screen (the strip waits until that message has faded).</summary>
        public float LostShownAt { get; private set; }

        public readonly RestartFeature Restart;
        public readonly BubbleSync Bubble;

        /// <summary>The live instance (dev harness).</summary>
        public static UniverseSync Current { get; private set; }

        public UniverseSync(ClientSession session) {
            Current = this; _session = session; Restart = new RestartFeature(this); Bubble = new BubbleSync(session); Progress = new ProgressSync(session); Crew = new CrewSync(session); Servos = new ServoSync(session, Bubble); Bubble.HandBack += TakeResourcesBack; }

        // ---------------------------------------------------------------- entering

        /// <summary>Build a fresh KSP game from the server snapshot and start it.</summary>
        public readonly ProgressSync Progress;
        public readonly CrewSync Crew;
        public readonly ServoSync Servos;

        public void EnterFromSnapshot()
        {
            double ut = _session.SnapshotUniverseTime;
            var mode = ProgressSync.ModeOf(_session.MyProgress.Received ? _session.MyProgress.Mode : "sandbox");
            var pars = GameParameters.GetDefaultParameters(mode, GameParameters.Preset.Normal);
            // A node another nation member researched arrives with its parts: no second purchase.
            pars.Difficulty.BypassEntryPurchaseAfterResearch = true;
            // Revert and quickload rewind the clock, which the design forbids. "Restart Flight" (RestartFeature) replaces revert.
            pars.Flight.CanQuickLoad = false; pars.Flight.CanRestart = false; pars.Flight.CanLeaveToEditor = false;

            var game = GamePersistence.CreateNewGame(SaveName, mode, pars, "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            if (game.flightState == null) game.flightState = new FlightState();
            game.flightState.universalTime = ut; _highUT = ut;
            game.Title = "Conjunction: " + _session.ServerName;

            int loaded = 0, failed = 0;
            var aboard = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Ghosts.Clear(); LaunchBubble.Clear();
            foreach (var blob in _session.SnapshotVessels.Values)
            {
                Ghosts.Note(blob);
                try
                {
                    var node = VesselCodec.Decode(blob.Data);
                    EnsureCrew(game, node, aboard);
                    game.flightState.protoVessels.Add(new ProtoVessel(node, game));
                    loaded++;
                }
                catch (Exception e)
                {
                    failed++;
                    Debug.LogError("[Conjunction] Could not load vessel '" + blob.Name + "' " + blob.Id + ": " + e);
                }
            }
            Progress.Prepare(game);
            Crew.Prepare(game, aboard);
            Debug.Log("[Conjunction] Entering universe at UT " + ut.ToString("F1") + " with " + loaded + " vessels" + (failed > 0 ? ", " + failed + " FAILED to load (kept on the server)" : ""));

            // Game.Start() reads back from disk, so the save on disk must be this game.
            GamePersistence.SaveGame(game, "persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
            HighLogic.CurrentGame = game;

            _nextSend.Clear(); _urgent.Clear(); _addedAt.Clear(); _lastSent.Clear(); _reported.Clear(); _present.Clear();
            _sentControl = Guid.Empty;
            _sceneLoadedAt = Time.realtimeSinceStartup;
            Warning = failed > 0 ? failed + " vessel(s) could not be loaded on this install" : "";
            Hook();
            Active = true;
            _wasConnected = true;
            _seenGameScene = false; // the main menu stays loaded for a few frames after Start()
            _session.MarkEntered();
            game.Start();
        }

        /// <summary>Vessels reference kerbals by name; a kerbal missing from this player's roster breaks loading.</summary>
        private static void EnsureCrew(Game game, ConfigNode vesselNode, HashSet<string> aboard = null)
        {
            foreach (var part in vesselNode.GetNodes("PART"))
            {
                foreach (var name in part.GetValues("crew"))
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    if (aboard != null) aboard.Add(name);
                    if (game.CrewRoster.Exists(name))
                    {
                        // Stock loading does not mark crew as assigned (a normal save already says so). Without this
                        // a kerbal sitting in a vessel would also be offered for the next launch.
                        var have = game.CrewRoster[name];
                        CrewSync.EnsureTrait(have);
                        if (have.type != ProtoCrewMember.KerbalType.Tourist) have.type = ProtoCrewMember.KerbalType.Crew;
                        if (have.rosterStatus != ProtoCrewMember.RosterStatus.Assigned) have.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
                        continue;
                    }
                    var pcm = CrewSync.Create(game, name); // M8: their real trait and experience when the server has them
                    pcm.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
                }
            }
        }

        // ---------------------------------------------------------------- events

        private void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            GameEvents.onLevelWasLoaded.Add(OnLevelLoaded);
            GameEvents.onGameSceneLoadRequested.Add(OnSceneLeaving);
            GameEvents.onVesselWasModified.Add(MarkUrgent);
            GameEvents.onVesselGoOnRails.Add(MarkUrgent);
            GameEvents.onVesselCrewWasModified.Add(MarkUrgent);
            GameEvents.onVesselSituationChange.Add(OnSituation);
            GameEvents.onVesselRecovered.Add(OnRecovered);
            GameEvents.onVesselTerminated.Add(OnTerminated);
            GameEvents.onVesselCreate.Add(OnVesselCreate);
            Restart.Hook();
            Bubble.Hook();
        }

        private void Unhook()
        {
            if (!_hooked) return;
            _hooked = false;
            GameEvents.onLevelWasLoaded.Remove(OnLevelLoaded);
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneLeaving);
            GameEvents.onVesselWasModified.Remove(MarkUrgent);
            GameEvents.onVesselGoOnRails.Remove(MarkUrgent);
            GameEvents.onVesselCrewWasModified.Remove(MarkUrgent);
            GameEvents.onVesselSituationChange.Remove(OnSituation);
            GameEvents.onVesselRecovered.Remove(OnRecovered);
            GameEvents.onVesselTerminated.Remove(OnTerminated);
            GameEvents.onVesselCreate.Remove(OnVesselCreate);
            Restart.Unhook();
            Bubble.Unhook();
        }

        private void OnLevelLoaded(GameScenes scene) { _sceneLoadedAt = Time.realtimeSinceStartup; _sceneLoading = false; }
        private bool _sceneLoading; private float _loadRequestedAt; // between the load request and the loaded scene: the clock still shows the old scene's time
        private void MarkUrgent(Vessel v) { if (v != null) _urgent.Add(v.id); }
        private void OnSituation(GameEvents.HostedFromToAction<Vessel, Vessel.Situations> a) { MarkUrgent(a.host); }

        // Leaving flight: vessels are still alive here, so send their final state before KSP unloads them.
        private void OnSceneLeaving(GameScenes next)
        {
            _sceneLoading = true; _loadRequestedAt = Time.realtimeSinceStartup;
            if (!Active) return;
            var here = HighLogic.LoadedScene;
            if ((here == GameScenes.SPACECENTER || here == GameScenes.TRACKSTATION) && HighLogic.CurrentGame != null && next != GameScenes.MAINMENU)
            {
                // Same reason as below: KSC -> Tracking Station loaded a 54 s older clock and a server-removed vessel (2026-12-06).
                try { GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE); } catch (Exception e) { Debug.LogWarning("[Conjunction] Save on leaving " + here + " failed: " + e.Message); }
                return;
            }
            if (here != GameScenes.FLIGHT || !FlightGlobals.ready) return;
            var list = FlightGlobals.VesselsLoaded;
            for (int i = 0; i < list.Count; i++) SendVessel(list[i]);
            // The next scene loads "persistent": make sure it holds this flight's clock even when the scene change skipped
            // the stock save (scene changes by other mods / the dev harness), else the clock would rewind (guard above).
            if (HighLogic.CurrentGame != null && next != GameScenes.MAINMENU)
                try { GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE); } catch (Exception e) { Debug.LogWarning("[Conjunction] Save on leaving flight failed: " + e.Message); }
        }

        // Recovery and termination also happen from the space center and tracking station.
        private void OnRecovered(ProtoVessel pv, bool quick) { if (pv != null) RemoveOnServer(pv.vesselID, RemoveKind.Recover); }
        private void OnTerminated(ProtoVessel pv) { if (pv != null) RemoveOnServer(pv.vesselID, RemoveKind.Terminate); }
        // Seen in flight 2026-12-06: stock destroys a received wreck ("crashed through terrain") within the same half second it
        // was added, before the presence scan saw it: every vessel is noted as it is created.
        private void OnVesselCreate(Vessel v) { if (Active && IsSynced(v)) _present.Add(v.id); }

        /// <summary>Tell the server a vessel no longer exists (ignored if another player is flying it).</summary>
        public void RemoveOnServer(Guid id, RemoveKind kind = RemoveKind.Gone)
        {
            // A vessel being spawned (EVA kerbal) has no id for a frame: "Vessel removed (Gone): 00000000..." went to the server.
            if (id == Guid.Empty) { _present.Remove(id); return; }
            if (!Active || (_session.ControlledByOther(id) && _session.DelegateOf(id) != _session.MyId)) return;
            _reported.Remove(id); _present.Remove(id); _nextSend.Remove(id); _urgent.Remove(id);
            if (!_session.InUniverse || _session.State != SessionState.Connected) { _pendingRemoves.Add(id); return; } // sent after the reconnect (M6)
            _session.SendVesselRemove(id, kind);
            Debug.Log("[Conjunction] Vessel removed (" + kind + "): " + id);
        }

        // ---------------------------------------------------------------- per frame

        public void Update()
        {
            if (Ghosts.LeaveFlight)
            {
                Ghosts.LeaveFlight = false;
                if (HighLogic.LoadedScene == GameScenes.FLIGHT && FlightGlobals.ActiveVessel == null) HighLogic.LoadScene(GameScenes.SPACECENTER);
            }
            if (!Active) return;

            if (HighLogic.LoadedScene != GameScenes.MAINMENU) _seenGameScene = true;
            else if (!_seenGameScene) return;
            if (HighLogic.LoadedScene == GameScenes.MAINMENU)
            {
                Debug.Log("[Conjunction] Left the universe");
                Stop(true);
                return;
            }
            bool hasVessels = HighLogic.LoadedScene == GameScenes.FLIGHT || HighLogic.LoadedScene == GameScenes.SPACECENTER || HighLogic.LoadedScene == GameScenes.TRACKSTATION;
            bool settled = Time.realtimeSinceStartup - _sceneLoadedAt > SceneSettleSeconds && FlightGlobals.fetch != null
                           && (HighLogic.LoadedScene != GameScenes.FLIGHT || FlightGlobals.ready);
            // Time never moves backwards (design.md §3): a scene that loaded an older save (a path that skips the stock save
            // on leaving flight) must not rewind my clock. Seen 2026-12-05: FLIGHT -> SPACECENTER without a save, UT -90 000 s.
            if (_sceneLoading && Time.realtimeSinceStartup - _loadRequestedAt > 60f) _sceneLoading = false; // a cancelled load
            if (hasVessels && !_sceneLoading && FlightGlobals.fetch != null && (HighLogic.LoadedScene != GameScenes.FLIGHT || FlightGlobals.ready))
            {
                double utHere = Planetarium.GetUniversalTime();
                if (utHere > _highUT) _highUT = utHere;
                else if (utHere < _highUT - 1) { Debug.LogWarning("[Conjunction] Clock went back " + (_highUT - utHere).ToString("F1") + " s (an older save was loaded): moving it forward to UT " + _highUT.ToString("F1")); MoveClockTo(_highUT, 0); }
            }
            if (_session.State != SessionState.Connected || !_session.InUniverse || _reconnecting)
            {
                KeepReconnecting(hasVessels && settled);
                return;
            }
            if (!hasVessels || !settled) return; // remote events stay queued until this scene can take them
            if (_sweptScene != _sceneLoadedAt) { _sweptScene = _sceneLoadedAt; SweepGone(); }

            ApplyRemoteEvents();
            UpdateControl();
            if (HighLogic.LoadedScene == GameScenes.FLIGHT) ShowControlAsks();
            if (HighLogic.LoadedScene == GameScenes.FLIGHT) SendLoadedVessels();
            DetectVanished();

            if (Time.realtimeSinceStartup >= _nextTimeReport)
            {
                _nextTimeReport = Time.realtimeSinceStartup + TimeReportInterval;
                _session.SendTimeReport(Planetarium.GetUniversalTime());
            }
            if (Time.realtimeSinceStartup >= _nextDigest) { _nextDigest = Time.realtimeSinceStartup + DigestInterval; SendDigest(); }
        }

        // ---------------------------------------------------------------- M6: lost link, reconnect, desync repair

        /// <summary>
        /// The link is down (or back but the universe not yet re-joined). The game goes on: each player flies their own ships
        /// alone (bubble unhooked). Connect again with the same identity, ask for the universe, and merge it into the running
        /// game (Reconcile) instead of rebuilding it: no main menu, no reload, nothing rewound.
        /// </summary>
        private void KeepReconnecting(bool canMerge)
        {
            float now = Time.realtimeSinceStartup;
            if (_session.State == SessionState.Idle && !_reconnecting)
            {
                // Disconnected on purpose (the window's button): stay offline.
                if (_wasConnected) { _wasConnected = false; Warning = "Disconnected - nothing is being saved. Return to the main menu to join again."; }
                return;
            }
            if (!_reconnecting)
            {
                _reconnecting = true; _lostAt = now; _nextReconnect = now + 1f; _attempts = 0; _wasConnected = false;
                _announced = false; LostDetail = "";
                Bubble.Unhook(); ReleaseViewOnly(); // alone now: whatever I am on is mine to fly
                Debug.LogWarning("[Conjunction] Connection lost (" + _session.StatusText + "); reconnecting");
            }
            if (!_announced && now - _lostAt >= LostGrace)
            {
                _announced = true; Warning = LostText; LostShownAt = now;
                Say.Show(LostText, 6f);
                Debug.Log("[Conjunction] Connection still lost after " + LostGrace.ToString("F0") + " s: shown on screen");
            }
            var st = _session.State;
            if (st == SessionState.Connected)
            {
                if (_session.SnapshotReady) { if (canMerge) Reconcile(); return; }
                if (!_session.SnapshotPending && !_session.InUniverse) _session.RequestEnter();
                return;
            }
            if (st == SessionState.Connecting || now < _nextReconnect) return;
            _attempts++;
            _nextReconnect = now + Math.Min(10f, 2f + _attempts);
            if (_attempts > 1) LostDetail = "try " + _attempts + ": " + _session.StatusText;
            _session.Reconnect();
        }

        /// <summary>Merge the server's universe into the running game after a reconnect (M6, R2: nothing duplicated or rewound).</summary>
        private void Reconcile()
        {
            var snap = _session.SnapshotVessels;
            var onServer = new HashSet<Guid>(snap.Keys); // MarkEntered clears the snapshot
            int added = 0, updated = 0, kept = 0, removed = 0, resend = 0;
            // 1. The server's copies. A vessel I fly or have loaded keeps my state (sent again below); one I reported that is
            //    gone here was destroyed, docked or recovered while offline: it is removed on the server below, not brought back.
            foreach (var blob in snap.Values)
            {
                var v = FlightGlobals.FindVessel(blob.Id);
                if (_pendingRemoves.Contains(blob.Id)) continue;
                if (v == null && _reported.Contains(blob.Id)) { _pendingRemoves.Add(blob.Id); continue; }
                if (v != null && v.loaded) { kept++; continue; }
                try { bool had = v != null; ApplyUpdate(blob); if (had) updated++; else added++; }
                catch (Exception e) { Debug.LogError("[Conjunction] Reconnect: could not apply " + blob.Id + ": " + e); }
            }
            // 2. Vessels here the server does not have: mine (I reported them, or they were made while offline) go to the
            //    server; one the server told me about that it no longer has was removed by someone else meanwhile.
            _scratch.Clear();
            var all = FlightGlobals.Vessels;
            for (int i = 0; i < all.Count; i++)
            {
                var v = all[i];
                if (!IsSynced(v) || onServer.Contains(v.id)) continue;
                if (Ghosts.Known(v.id) && !_reported.Contains(v.id) && v != FlightGlobals.ActiveVessel) _scratch.Add(v.id);
            }
            _session.MarkEntered();
            for (int i = 0; i < _scratch.Count; i++) { ApplyRemove(_scratch[i]); removed++; }
            foreach (var id in _pendingRemoves) { _reported.Add(id); RemoveOnServer(id); }
            int pend = _pendingRemoves.Count; _pendingRemoves.Clear();
            for (int i = 0; i < all.Count; i++)
            {
                var v = all[i];
                if (!IsSynced(v) || !MayReport(v.id)) continue;
                if (v.loaded || !onServer.Contains(v.id)) { SendVessel(v); resend++; }
            }
            _sentControl = Guid.Empty; _nextTimeReport = 0; _nextDigest = Time.realtimeSinceStartup + DigestInterval;
            Bubble.Hook();
            bool shown = _announced;
            _reconnecting = false; _announced = false; LostDetail = ""; _wasConnected = true; Warning = ""; Reconciles++;
            string msg = "Reconnected after " + (Time.realtimeSinceStartup - _lostAt).ToString("F0") + " s";
            if (shown) Say.Show("Reconnected", 4f); // a short drop was never shown, so its end is not either
            Debug.Log("[Conjunction] " + msg + ": server " + onServer.Count + " vessels; added " + added + ", updated " + updated + ", kept " + kept + ", removed " + removed
                      + ", removals sent " + pend + ", sent " + resend);
        }

        /// <summary>Dev tests (M6): lose a vessel here without telling the server, as a desync would.</summary>
        public bool TestDrop(Guid id)
        {
            var v = FlightGlobals.FindVessel(id);
            if (v == null || v == FlightGlobals.ActiveVessel) return false;
            Forget(id);
            if (v.loaded) v.Die(); else DestroyUnloaded(v);
            return true;
        }

        /// <summary>M6: every 10 s tell the server which vessels I hold; it sends what I am missing or holding wrongly.</summary>
        private void SendDigest()
        {
            _digest.Clear();
            var all = FlightGlobals.Vessels;
            for (int i = 0; i < all.Count; i++)
            {
                var v = all[i];
                if (!IsSynced(v) || !Ghosts.Known(v.id)) continue; // not yet known to the server: SendLoadedVessels sends it
                _digest.Add(new KeyValuePair<Guid, double>(v.id, Ghosts.ChangedUT(v.id)));
            }
            _session.SendDigest(_digest);
        }

        /// <summary>Stop syncing. Call when back at the main menu or when the session ends.</summary>
        public void Stop(bool tellServer)
        {
            _reconnecting = false; _pendingRemoves.Clear(); _gone.Clear();
            Active = false;
            Unhook();
            ReleaseViewOnly();
            _nextSend.Clear(); _urgent.Clear(); _lastSent.Clear(); _reported.Clear(); _present.Clear();
            Warning = "";
            if (tellServer) _session.LeaveUniverse();
        }

        private void UpdateControl()
        {
            var active = HighLogic.LoadedScene == GameScenes.FLIGHT ? FlightGlobals.ActiveVessel : null;
            Guid want = active != null ? active.id : Guid.Empty;
            if (want != _sentControl) { _sentControl = want; _session.SendControl(want); }

            // Another player flies the ship I am on (2026-12-06): view only. Its motion, staging and engines come from
            // the pilot; my controls, action groups, staging and part right-click actions are locked until they let go.
            bool viewOnly = active != null && _session.ControlledByOther(active.id);
            if (viewOnly)
            {
                PlayerInfo p; int pilot = _session.ControllerOf(active.id);
                string who = _session.Players.TryGetValue(pilot, out p) && p.Name.Length > 0 ? p.Name : "Another player";
                Warning = who + " is flying this vessel - view only";
                if (!_viewOnlyLock)
                {
                    InputLockManager.SetControlLock(ViewOnlyControls, ViewOnlyLock); _viewOnlyLock = true;
                    Debug.Log("[Conjunction] View only: " + who + " is flying " + active.vesselName);
                }
            }
            else
            {
                if (Warning.EndsWith(" - view only")) Warning = "";
                ReleaseViewOnly();
            }
        }

        private const string ViewOnlyLock = "ConjunctionViewOnly";
        private const ControlTypes ViewOnlyControls = ControlTypes.ALL_SHIP_CONTROLS | ControlTypes.TWEAKABLES | ControlTypes.TWEAKABLES_ANYCONTROL
                                                      | ControlTypes.TWEAKABLES_FULLONLY | ControlTypes.ACTIONS_ALL | ControlTypes.GROUPS_ALL | ControlTypes.STAGING;
        private bool _viewOnlyLock;
        private void ReleaseViewOnly()
        {
            if (!_viewOnlyLock) return;
            InputLockManager.RemoveControlLock(ViewOnlyLock); _viewOnlyLock = false;
            Debug.Log("[Conjunction] View only: released");
        }
        public bool ViewOnly => _viewOnlyLock;

        // ---------------------------------------------------------------- control hand-over by request (2026-12-06)

        private float _askedAt = -100f;
        /// <summary>View only: ask the pilot to hand the ship over (the window's "Request control" button).</summary>
        public bool RequestControl()
        {
            var v = HighLogic.LoadedScene == GameScenes.FLIGHT ? FlightGlobals.ActiveVessel : null;
            if (v == null || !_viewOnlyLock || Time.realtimeSinceStartup - _askedAt < 5f) return false;
            _askedAt = Time.realtimeSinceStartup;
            _session.SendControlRequest(v.id);
            Debug.Log("[Conjunction] Asked for control of " + v.vesselName);
            return true;
        }
        public bool RequestPending => Time.realtimeSinceStartup - _askedAt < Protocol.ControlAskSeconds && _viewOnlyLock;

        private PopupDialog _askDialog; private ControlAskInfo _ask; private float _askShownAt;
        /// <summary>Someone aboard my ship asks to fly it: Approve / Deny (no answer = it lapses on the server).</summary>
        private void ShowControlAsks()
        {
            if (_askDialog != null)
            {
                bool stillMine = FlightGlobals.ActiveVessel != null && FlightGlobals.ActiveVessel.id == _ask.Vessel && !_session.ControlledByOther(_ask.Vessel);
                if (!stillMine || Time.realtimeSinceStartup - _askShownAt > Protocol.ControlAskSeconds) { _askDialog.Dismiss(); _askDialog = null; }
                return;
            }
            if (_session.ControlAsks.Count == 0) return;
            _ask = _session.ControlAsks.Dequeue();
            var v = FlightGlobals.FindVessel(_ask.Vessel);
            if (v == null || v != FlightGlobals.ActiveVessel) { _session.SendControlAnswer(_ask.Vessel, _ask.From, false); return; }
            var a = _ask; _askShownAt = Time.realtimeSinceStartup;
            Debug.Log("[Conjunction] " + a.Name + " asks for control of " + v.vesselName);
            _askDialog = PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("ConjunctionControlAsk", a.Name + " is aboard " + v.vesselName + " and asks to fly it. You would stay aboard, view only, until they hand it back.",
                    "Control request", HighLogic.UISkin, 380f,
                    new DialogGUIButton("Hand over to " + a.Name, () => Answer(a, true), true),
                    new DialogGUIButton("Keep control", () => Answer(a, false), true)),
                false, HighLogic.UISkin);
            _askDialog.onDestroy.AddListener(() => _askDialog = null);
        }

        private void Answer(ControlAskInfo a, bool ok)
        {
            _session.SendControlAnswer(a.Vessel, a.From, ok);
            Debug.Log("[Conjunction] Control request from " + a.Name + ": " + (ok ? "handed over" : "kept"));
        }

        /// <summary>
        /// May this client send the full vessel? Only the machine that simulates it: its pilot normally, or the player
        /// the pilot delegated it to during a close approach. A guest's own copy is stale (fuel, parts) and stays quiet.
        /// </summary>
        private bool MayReport(Guid id)
        {
            int sim = _session.DelegateOf(id);
            if (sim != 0) return sim == _session.MyId;
            if (_session.ControlledByOther(id)) return false;
            if (_session.ControllerOf(id) == _session.MyId) return true;
            int custodian = _session.CustodianOf(id); // nobody flies it: only its custodian reports it (free = first to report takes it)
            // ...and only with Interact on it: the server refuses Track-only writes (hardening), so do not send them
            return (custodian == 0 || custodian == _session.MyId) && _session.MyAccess(id) >= Access.Interact;
        }

        /// <summary>Same as MayReport, but a free vessel (no custodian) needs Manage: the server takes "gone" for it only from
        /// its owner (else a refusal puts it back, stock destroys it again, and so on).</summary>
        private bool MayReportGone(Guid id)
        {
            if (!MayReport(id)) return false;
            if (_session.DelegateOf(id) != 0 || _session.ControllerOf(id) == _session.MyId || _session.CustodianOf(id) == _session.MyId) return true;
            return _session.MyAccess(id) >= Access.Manage;
        }

        private static bool IsSynced(Vessel v)
        {
            // Asteroids and comets are spawned by each game on its own; syncing them needs one authority (later).
            return v != null && v.vesselType != VesselType.SpaceObject && v.state != Vessel.State.DEAD;
        }

        private ConfigNode _simCopy; private Guid _simCopyId;
        private static readonly string[] EngineRunFields = { "flameout", "EngineIgnited", "engineShutdown", "currentThrottle", "staged" };

        /// <summary>
        /// I am taking my vessel back from the player who simulated it. Fuel was burnt on THEIR copy; mine still has what
        /// it had at the hand-over. Take the amounts from the last copy they sent (at most about 2 s old).
        /// </summary>
        private void TakeResourcesBack(Guid id)
        {
            var v = FlightGlobals.ActiveVessel;
            if (_simCopy == null || _simCopyId != id || v == null || v.id != id || !v.loaded) { Debug.Log("[Conjunction] Hand-back: no copy from the simulator to take resources from"); return; }
            int changed = CopyResources(v, _simCopy);
            Debug.Log("[Conjunction] Hand-back: took " + changed + " resource amounts from the simulator's copy of " + v.vesselName);
            TakeFieldsBack(v);
        }

        /// <summary>Resource amounts of the simulator's copy onto mine (by part flightID). Also while I am a guest, at each copy
        /// that arrives: otherwise my gauges stood still while the simulator burned my fuel (#17 under lag, 2026-12-07: RCS fired
        /// on the simulator, monopropellant 70 -> 66.6 there, still 70 on my screen until the hand-back).</summary>
        private static int CopyResources(Vessel v, ConfigNode copy)
        {
            int changed = 0;
            foreach (var pn in copy.GetNodes("PART"))
            {
                uint uid;
                if (!uint.TryParse(pn.GetValue("uid"), out uid)) continue;
                Part part = null;
                for (int i = 0; i < v.parts.Count; i++) if (v.parts[i].flightID == uid) { part = v.parts[i]; break; }
                if (part == null) continue;
                foreach (var rn in pn.GetNodes("RESOURCE"))
                {
                    double amount;
                    // Intake air is made fresh each step from speed and altitude: the simulator's figure (its copy may have
                    // just been unpacked at the wrong speed) starved my jets at hand-back (2026-12-07, #13).
                    if (rn.GetValue("name") == "IntakeAir") continue;
                    var res = part.Resources.Get(rn.GetValue("name"));
                    if (res == null || !double.TryParse(rn.GetValue("amount"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out amount)) continue;
                    if (Math.Abs(res.amount - amount) > 1e-6) { res.amount = Math.Min(amount, res.maxAmount); changed++; }
                }
            }
            return changed;
        }

        private void TakeFieldsBack(Vessel v)
        {
            // Persistent module fields too (part-window toggles and sliders the pilot changed, deploy states...). Field values only:
            // a module that animates on load (solar panels, gear) may show the old pose until it next acts.
            int fields = 0;
            foreach (var pn in _simCopy.GetNodes("PART"))
            {
                uint uid; if (!uint.TryParse(pn.GetValue("uid"), out uid)) continue;
                Part part = null;
                for (int i = 0; i < v.parts.Count; i++) if (v.parts[i].flightID == uid) { part = v.parts[i]; break; }
                if (part == null) continue;
                var mods = pn.GetNodes("MODULE");
                for (int m = 0; m < mods.Length && m < part.Modules.Count; m++)
                {
                    if (mods[m].GetValue("name") != part.Modules[m].moduleName) continue;
                    bool engine = part.Modules[m] is ModuleEngines;
                    foreach (BaseField f in part.Modules[m].Fields)
                    {
                        if (!f.isPersistant) continue;
                        // An engine's running state stays as my copy has it: the pilot's own throttle decides from here on. The
                        // simulator's copy flamed out (or never lit) and handed that back: both jets out at 300 m/s (2026-12-07, #13).
                        if (engine && Array.IndexOf(EngineRunFields, f.name) >= 0) continue;
                        var val = mods[m].GetValue(f.name);
                        try { if (val != null && PilotActions.SetField(part, m, f.name, val)) fields++; } catch (Exception) { }
                    }
                }
            }
            Debug.Log("[Conjunction] Hand-back: took " + fields + " module field values from the simulator's copy");
            _simCopy = null;
        }

        /// <summary>
        /// Crew seats on my vessel as the simulator has them (a crew transfer or boarding happened there). Same part count, so
        /// the vessel is not replaced; only the crew lists change, with the IVA respawned when it is the vessel I look at.
        /// </summary>
        private static void SyncCrew(Vessel v, ConfigNode node)
        {
            var want = new Dictionary<uint, List<string>>();
            foreach (var pn in node.GetNodes("PART"))
            {
                uint uid; if (!uint.TryParse(pn.GetValue("uid"), out uid)) continue;
                want[uid] = new List<string>(pn.GetValues("crew"));
            }
            bool same = true;
            foreach (var p in v.parts)
            {
                List<string> w; if (!want.TryGetValue(p.flightID, out w)) continue;
                if (w.Count != p.protoModuleCrew.Count) { same = false; break; }
                foreach (var c in p.protoModuleCrew) if (!w.Contains(c.name)) { same = false; break; }
                if (!same) break;
            }
            if (same) return;
            var byName = new Dictionary<string, ProtoCrewMember>();
            foreach (var p in v.parts) foreach (var c in p.protoModuleCrew) byName[c.name] = c;
            int moved = 0;
            CrewSync.ChangeSeats(v, () =>
            {
                foreach (var p in v.parts) for (int i = p.protoModuleCrew.Count - 1; i >= 0; i--)
                {
                    var c = p.protoModuleCrew[i]; List<string> w;
                    if (want.TryGetValue(p.flightID, out w) && !w.Contains(c.name)) p.RemoveCrewmember(c);
                }
                foreach (var p in v.parts)
                {
                    List<string> w; if (!want.TryGetValue(p.flightID, out w)) continue;
                    foreach (var n in w)
                    {
                        ProtoCrewMember c;
                        if (p.protoModuleCrew.Exists(x => x.name == n) || !byName.TryGetValue(n, out c)) continue;
                        p.AddCrewmember(c); moved++;
                    }
                }
                Vessel.CrewWasModified(v);
            });
            Debug.Log("[Conjunction] Crew seats taken from the shared copy of " + v.vesselName + ": " + moved + " moved");
        }

        /// <summary>
        /// M5 "Sync": jump my universe time forward to another player's, so their ghosts become real for me (design.md 4).
        /// Never backwards. In flight only where an on-rails jump is safe (landed, or in orbit above the atmosphere).
        /// Returns a message for the player.
        /// </summary>
        public string SyncTo(int player)
        {
            PlayerInfo p;
            if (!_session.InUniverse || !_session.Players.TryGetValue(player, out p) || p.UT <= 0) return "No time known for that player yet";
            double target = p.UTNow(_session.Clock.ServerNowUs()), my = Planetarium.GetUniversalTime();
            if (target <= my + 1) return p.Name + " is not ahead of you";
            if (HighLogic.LoadedSceneIsFlight)
            {
                var a = FlightGlobals.ActiveVessel;
                if (a == null) return "No vessel";
                string why = BubbleSync.JumpRefusal(a, target - my);
                if (why != null) return "Cannot sync now (" + why + "): your ship would skip " + KSPUtil.PrintTime(target - my, 3, false) + " with no control. Land and stop, or coast on a safe orbit, then sync";
            }
            MoveClockTo(target, player);
            _session.SendTimeReport(target); _nextTimeReport = Time.realtimeSinceStartup + TimeReportInterval;
            string msg = "Synced forward " + KSPUtil.PrintTime(target - my, 3, false) + " to " + p.Name;
            Debug.Log("[Conjunction] " + msg + " (UT " + my.ToString("F1") + " -> " + target.ToString("F1") + ")");
            return msg;
        }

        private double _highUT; // the latest UT this session reached: the clock is never set below it

        /// <summary>Move my clock forward to <paramref name="target"/>: in flight like on-rails warp (BubbleSync.JumpForward), elsewhere directly.</summary>
        private void MoveClockTo(double target, int player)
        {
            if (TimeWarp.fetch != null && TimeWarp.CurrentRateIndex != 0) TimeWarp.SetRate(0, true);
            var a = HighLogic.LoadedSceneIsFlight ? FlightGlobals.ActiveVessel : null;
            if (a != null) Bubble.JumpForward(a, target, player);
            else
            {
                Planetarium.SetUniversalTime(target);
                foreach (var v in FlightGlobals.Vessels)
                    if (v != null && v.orbitDriver != null && v.orbitDriver.updateMode == OrbitDriver.UpdateMode.UPDATE) v.orbitDriver.updateFromParameters();
            }
            if (target > _highUT) _highUT = target;
        }

        private void SendLoadedVessels()
        {
            float now = Time.realtimeSinceStartup;
            var list = FlightGlobals.VesselsLoaded;
            for (int i = 0; i < list.Count; i++)
            {
                var v = list[i];
                if (!IsSynced(v) || !MayReport(v.id)) continue;
                float due;
                bool known = _nextSend.TryGetValue(v.id, out due);
                float last; bool urgent = _urgent.Contains(v.id) && (!_lastSent.TryGetValue(v.id, out last) || now - last >= MinUrgentGap);
                if (known && now < due && !urgent) continue;
                _urgent.Remove(v.id);
                SendVessel(v);
            }
        }

        /// <summary>The ORBIT node holds finite numbers and an orbit that was set (SMA not 0).</summary>
        private static string OrbitText(ConfigNode vessel)
        {
            var o = vessel.GetNode("ORBIT"); if (o == null) return "none";
            var sb = new System.Text.StringBuilder();
            foreach (ConfigNode.Value val in o.values) sb.Append(val.name).Append('=').Append(val.value).Append(' ');
            return sb.ToString();
        }

        internal static bool OrbitSane(ConfigNode vessel)
        {
            var o = vessel.GetNode("ORBIT");
            if (o == null) return false;
            foreach (ConfigNode.Value val in o.values)
            {
                double d;
                if (val.name == "REF" || val.name == "IDENT") continue;
                if (!double.TryParse(val.value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) { if (val.value.Contains("NaN") || val.value.Contains("Infinity")) return false; continue; }
                if (double.IsNaN(d) || double.IsInfinity(d)) return false;
                if (val.name == "SMA" && d == 0) return false; // all zeros: the orbit was never set (seen: an undocked half's first save)
            }
            return true;
        }

        private void SendVessel(Vessel v)
        {
            if (!IsSynced(v) || !MayReport(v.id)) return;
            if (Ghosts.IsGhost(v.id)) return; // changed in my future: my copy is older than the server's (M5)
            try
            {
                var proto = v.loaded ? v.BackupVessel() : v.protoVessel;
                if (proto == null) return;
                var node = new ConfigNode("VESSEL");
                proto.Save(node);
                // A half just split off by an undock can have no orbit yet for a frame: sent like that, every other game got
                // a NaN orbit, stock removed it there and its owner reported it gone (dock20 2026-12-07). Sent next frame.
                if (!OrbitSane(node)) { _urgent.Add(v.id); return; }
                Ghosts.Touched(v.id, Planetarium.GetUniversalTime());
                _session.SendVessel(new VesselBlob { Id = v.id, Name = v.vesselName ?? "", ChangedUT = Planetarium.GetUniversalTime(), Data = VesselCodec.Encode(node) });
                _reported.Add(v.id); _lastSent[v.id] = Time.realtimeSinceStartup;
                // A vessel I simulate for its pilot: often, because their own copy only learns its fuel from these.
                _nextSend[v.id] = Time.realtimeSinceStartup + (_session.DelegateOf(v.id) == _session.MyId ? 2f : SendInterval);
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Could not send vessel " + v.vesselName + ": " + e); }
        }

        /// <summary>
        /// A vessel this client reported that no longer exists was destroyed, docked into another vessel,
        /// or reverted away. Covers every way a vessel can end without relying on a dozen separate events.
        /// </summary>
        private void DetectVanished()
        {
            _scratch.Clear();
            foreach (var id in _reported) if (FlightGlobals.FindVessel(id) == null) _scratch.Add(id);
            for (int i = 0; i < _scratch.Count; i++) RemoveOnServer(_scratch[i]);
            if (Time.realtimeSinceStartup < _nextPresentScan) return;
            _nextPresentScan = Time.realtimeSinceStartup + 0.5f;
            // Vessels I never sent but am the authority for, destroyed by stock since the last scan.
            _scratch.Clear();
            foreach (var id in _present) if (FlightGlobals.FindVessel(id) == null) _scratch.Add(id);
            for (int i = 0; i < _scratch.Count; i++)
            {
                var id = _scratch[i]; _present.Remove(id);
                if (_gone.Contains(id) || !MayReportGone(id)) continue;
                // Added from the server a moment ago and gone already: stock removed it (a NaN orbit right at the add, seen
                // after undocks), this game did not destroy it. Reporting it gone lost the guest's own half (dock20 2026-12-07).
                float at;
                if (_addedAt.TryGetValue(id, out at) && Time.realtimeSinceStartup - at < 3f)
                { Debug.LogWarning("[Conjunction] " + id.ToString("N").Substring(0, 8) + " vanished right after it was added (stock removed it); not reported as gone"); continue; }
                Debug.Log("[Conjunction] Destroyed here (stock) while this game was its authority: " + id.ToString("N").Substring(0, 8) + ", reported as gone");
                RemoveOnServer(id);
            }
            var all = FlightGlobals.Vessels;
            for (int i = 0; i < all.Count; i++) { var v = all[i]; if (IsSynced(v) && !_gone.Contains(v.id)) _present.Add(v.id); }
        }

        // ---------------------------------------------------------------- remote vessels

        private void ApplyRemoteEvents()
        {
            while (_session.VesselEvents.Count > 0)
            {
                var ev = _session.VesselEvents.Dequeue();
                try
                {
                    if (ev.Removed) ApplyRemove(ev.Vessel.Id, ev.Refused);
                    else { _gone.Remove(ev.Vessel.Id); ApplyUpdate(ev.Vessel); }
                }
                catch (Exception e) { Debug.LogError("[Conjunction] Could not apply remote vessel " + ev.Vessel.Id + ": " + e); }
            }
        }

        private void Forget(Guid id) { _reported.Remove(id); _nextSend.Remove(id); _urgent.Remove(id); }

        private void ApplyRemove(Guid id, bool refused = false)
        {
            Ghosts.Forget(id);
            Forget(id); _present.Remove(id);
            _gone.Add(id);
            DropProto(id);
            var v = FlightGlobals.FindVessel(id);
            if (v == null) return;
            if (v == FlightGlobals.ActiveVessel && refused)
            {
                // limits.md: the server did not take this new vessel (over a limit). It was just launched: recover it, which
                // returns it to the space center with its cost and crew, exactly like the Recover button on the pad.
                Debug.Log("[Conjunction] The server refused " + v.vesselName + " (limits): recovering it");
                GameEvents.OnVesselRecoveryRequested.Fire(v);
                return;
            }
            if (v == FlightGlobals.ActiveVessel)
            {
                // Legitimate only when my vessel lives in someone else's simulation: it docked into theirs, or was destroyed there.
                if (!Bubble.Following && Time.realtimeSinceStartup - Bubble.LastFollowing > 3f) { Debug.LogWarning("[Conjunction] Server removed the vessel being flown; ignoring"); return; }
                Vessel next = null; double best = 500;
                var loaded = FlightGlobals.VesselsLoaded;
                for (int i = 0; i < loaded.Count; i++)
                {
                    if (loaded[i] == v) continue;
                    double d = Vector3d.Distance(loaded[i].vesselTransform.position, v.vesselTransform.position);
                    if (d < best) { best = d; next = loaded[i]; }
                }
                if (next == null) { Debug.LogWarning("[Conjunction] My vessel was removed and there is nothing nearby to switch to"); return; }
                Debug.Log("[Conjunction] My vessel no longer exists (docked or destroyed in the shared simulation); switching to " + next.vesselName);
                Say.Show("Your vessel is now part of " + next.vesselName, 6f);
                // If I end up flying it (my kerbal boarded my own ship there), it stays in that machine's simulation.
                Bubble.Inherit(_session.DelegateOf(id));
                FlightGlobals.ForceSetActiveVessel(next);
            }
            if (v.loaded) CrewSync.Shield(v, v.Die); // in physics range: let KSP tear the parts down properly (crew kept: M8)
            else DestroyUnloaded(v);
        }

        private void ApplyUpdate(VesselBlob blob)
        {
            Ghosts.Note(blob);
            // There must be exactly one Vessel per id. If a duplicate ever exists, keep the loaded one (or the first)
            // and remove the rest, and say so: a duplicate means a bug somewhere else.
            Vessel existing = null; int matches = 0;
            var all = FlightGlobals.Vessels;
            for (int i = all.Count - 1; i >= 0; i--)
            {
                var v = all[i];
                if (v == null || v.id != blob.Id) continue;
                matches++;
                if (existing == null) existing = v;
                else if (v.loaded && !existing.loaded) { DestroyUnloaded(existing); existing = v; }
                else if (!v.loaded) DestroyUnloaded(v);
            }
            if (matches > 1) Debug.LogWarning("[Conjunction] " + matches + " copies of vessel '" + blob.Name + "' " + blob.Id + " existed; removed the extras");

            var node = VesselCodec.Decode(blob.Data);
            if (!OrbitSane(node)) { Debug.LogWarning("[Conjunction] Ignored a copy of '" + blob.Name + "' " + blob.Id.ToString("N").Substring(0, 8) + " with no valid orbit"); return; }
            int newParts = node.GetNodes("PART").Length;
            if (existing != null && existing == FlightGlobals.ActiveVessel)
            {
                // My own vessel as the shared simulation has it. Only its structure matters here (docking, staging, a lost
                // part): then the vessel under the camera is replaced by the simulator's version.
                if (Bubble.Following && newParts == existing.parts.Count) { _simCopy = node; _simCopyId = blob.Id; SyncCrew(existing, node); if (existing.loaded) CopyResources(existing, node); }
                // Just after the bubble ended too: the server can end it (the halves drift apart) before the simulator's copy
                // of my undocked half arrives; I then flew on with the 50-part docked copy (dock20 2026-12-07).
                bool lately = !Bubble.Following && Time.realtimeSinceStartup - Bubble.LastFollowing < 3f;
                if (!(Bubble.Following || lately) || newParts == existing.parts.Count) return;
                if (lately) Debug.Log("[Conjunction] The shared simulation's copy of my vessel arrived after the bubble ended");
                Debug.Log("[Conjunction] My vessel changed structure in the shared simulation (" + existing.parts.Count + " -> " + newParts + " parts); replacing the local copy");
                try
                {
                    // The old vessel object stays alive (emptied, out of the game's lists) until the switch is done: stock code that
                    // listens to vessel loading and switching reads "the vessel we come from" and throws when there is none
                    // (seen: Rendezvous.onVesselLoaded, ManeuverTool.onVesselSwitching).
                    // IVA interiors live outside the vessel's object tree: the old copy's would stay behind (FreeIVA's interiors then
                    // throw every frame from a destroyed part). Taken down with the old copy.
                    var interiors = new List<GameObject>();
                    foreach (var p in existing.parts) if (p != null && p.internalModel != null) interiors.Add(p.internalModel.gameObject);
                    existing.Unload();
                    RemoveFromGame(existing);
                    Forget(blob.Id);
                    EnsureCrew(HighLogic.CurrentGame, node);
                    var replaced = HighLogic.CurrentGame.AddVessel(node);
                    var fresh = replaced != null ? replaced.vesselRef : null;
                    if (fresh == null) { UnityEngine.Object.Destroy(existing.gameObject); Debug.LogError("[Conjunction] Replacing my vessel failed: the new copy did not load"); return; }
                    FlightGlobals.fetch.activeVessel = fresh;
                    fresh.Load();
                    FlightGlobals.fetch.activeVessel = existing;
                    OrbitPhysicsManager.HoldVesselUnpack(5);
                    FlightGlobals.ForceSetActiveVessel(fresh);
                    UnityEngine.Object.Destroy(existing.gameObject);
                    int gone = 0; foreach (var g in interiors) if (g != null) { UnityEngine.Object.Destroy(g); gone++; }
                    if (gone > 0) Debug.Log("[Conjunction] Removed " + gone + " IVA interiors of the old copy");
                    Debug.Log("[Conjunction] Now on the replaced vessel: " + fresh.vesselName + ", " + fresh.parts.Count + " parts");
                }
                catch (Exception e) { Debug.LogError("[Conjunction] Replacing my vessel failed: " + e); }
                return;
            }
            if (existing != null && existing.loaded)
            {
                // In physics range. Its position comes from live state (BubbleSync); the full vessel is only needed
                // when its structure changed (staging, docking, a part lost) and it is flown by someone else.
                int from = _session.OwnerOf(blob.Id);
                if (from == 0 || from == _session.MyId) return;
                // Same structure: only crew seats can have changed (a transfer, or a FreeIVA seat in another part). Taken over, so
                // that if this machine later simulates the ship it does not hand back yesterday's seats (seen with FreeIVA, 2026-12-06).
                if (newParts == existing.parts.Count) { if (!Bubble.Simulating(blob.Id)) SyncCrew(existing, node); return; }
                Debug.Log("[Conjunction] " + existing.vesselName + " changed structure (" + existing.parts.Count + " -> " + newParts + " parts); reloading it");
                existing.Unload();
            }
            Forget(blob.Id);
            if (existing != null)
            {
                if (TryUpdateOrbitInPlace(existing, node)) return;
                Debug.Log("[Conjunction] Replacing unloaded vessel '" + blob.Name + "' " + blob.Id.ToString("N").Substring(0, 8) + " (sit " + existing.situation + " -> " + node.GetValue("sit") + ", parts "
                          + (existing.protoVessel != null ? existing.protoVessel.protoPartSnapshots.Count : -1) + " -> " + newParts + ", flown by other: " + _session.ControlledByOther(blob.Id) + ")");
                DestroyUnloaded(existing);
            }
            else Debug.Log("[Conjunction] Adding vessel '" + blob.Name + "' " + blob.Id.ToString("N").Substring(0, 8) + " ORBIT " + OrbitText(node));
            _addedAt[blob.Id] = Time.realtimeSinceStartup;
            EnsureCrew(HighLogic.CurrentGame, node);
            HighLogic.CurrentGame.AddVessel(node);
            _present.Add(blob.Id); // stock may destroy it before the next presence scan (DetectVanished)
            if (HighLogic.LoadedSceneIsFlight) Bubble.PlaceUnloadedNow(blob.Id);
        }

        private static bool SameCrew(ProtoVessel pv, ConfigNode node)
        {
            var parts = node.GetNodes("PART");
            if (parts.Length != pv.protoPartSnapshots.Count) return false;
            for (int i = 0; i < parts.Length; i++)
            {
                var want = parts[i].GetValues("crew"); var have = pv.protoPartSnapshots[i].protoModuleCrew;
                if (want.Length != have.Count) return false;
                for (int j = 0; j < want.Length; j++) if (have[j].name != want[j]) return false;
            }
            return true;
        }

        /// <summary>
        /// Cheap path for the common case: same vessel, still coasting, only the orbit moved. Avoids
        /// re-creating the vessel (which would drop it as a map target) every few seconds.
        /// </summary>
        private static bool TryUpdateOrbitInPlace(Vessel v, ConfigNode node)
        {
            var orbit = node.GetNode("ORBIT");
            if (orbit == null || v.protoVessel == null || v.orbitDriver == null) return false;
            if (node.GetNodes("PART").Length != v.protoVessel.protoPartSnapshots.Count) return false;
            if (node.GetValue("sit") != v.situation.ToString()) return false;
            if (!SameCrew(v.protoVessel, node)) return false; // a crew move: replace the copy, not just its orbit
            if (v.situation != Vessel.Situations.ORBITING && v.situation != Vessel.Situations.SUB_ORBITAL && v.situation != Vessel.Situations.ESCAPING) return false;

            double sma, ecc, inc, lpe, lan, mna, eph; int body;
            if (!double.TryParse(orbit.GetValue("SMA"), out sma) || !double.TryParse(orbit.GetValue("ECC"), out ecc) ||
                !double.TryParse(orbit.GetValue("INC"), out inc) || !double.TryParse(orbit.GetValue("LPE"), out lpe) ||
                !double.TryParse(orbit.GetValue("LAN"), out lan) || !double.TryParse(orbit.GetValue("MNA"), out mna) ||
                !double.TryParse(orbit.GetValue("EPH"), out eph) || !int.TryParse(orbit.GetValue("REF"), out body)) return false;
            if (body < 0 || body >= FlightGlobals.Bodies.Count) return false;

            v.orbitDriver.orbit.SetOrbit(inc, ecc, sma, lan, lpe, mna, eph, FlightGlobals.Bodies[body]);
            v.orbitDriver.updateFromParameters();
            var snap = v.protoVessel.orbitSnapShot;
            snap.semiMajorAxis = sma; snap.eccentricity = ecc; snap.inclination = inc; snap.argOfPeriapsis = lpe;
            snap.LAN = lan; snap.meanAnomalyAtEpoch = mna; snap.epoch = eph; snap.ReferenceBodyIndex = body;
            return true;
        }

        /// <summary>
        /// Remove an unloaded vessel without Vessel.Die(): Die is the "vessel was destroyed" path and has
        /// gameplay side effects. This only takes the object out of the game.
        /// </summary>
        private static void RemoveFromGame(Vessel v)
        {
            var target = FlightGlobals.fetch.VesselTarget;
            if (target != null && target.GetVessel() == v) FlightGlobals.fetch.SetVesselTarget(null);
            FlightGlobals.RemoveVessel(v);
            if (v.protoVessel != null && HighLogic.CurrentGame != null && HighLogic.CurrentGame.flightState != null)
                HighLogic.CurrentGame.flightState.protoVessels.Remove(v.protoVessel);
        }

        /// <summary>Take a vessel out of the game's saved flight state by id (the copy the next scene loads from).</summary>
        private static void DropProto(Guid id)
        {
            var fs = HighLogic.CurrentGame != null ? HighLogic.CurrentGame.flightState : null;
            if (fs != null) fs.protoVessels.RemoveAll(pv => pv != null && pv.vesselID == id);
        }

        /// <summary>After a scene load: vessels the server removed that came back from an older copy of the game go again.</summary>
        private void SweepGone()
        {
            if (_gone.Count == 0) return;
            var all = FlightGlobals.Vessels;
            for (int i = all.Count - 1; i >= 0; i--)
            {
                var v = all[i];
                if (v == null || !_gone.Contains(v.id) || v == FlightGlobals.ActiveVessel) continue;
                Debug.LogWarning("[Conjunction] " + v.vesselName + " was removed on the server but came back with this scene's load; removed again");
                if (v.loaded) CrewSync.Shield(v, v.Die); else DestroyUnloaded(v);
            }
            foreach (var id in _gone) DropProto(id);
        }

        private static void DestroyUnloaded(Vessel v)
        {
            RemoveFromGame(v);
            UnityEngine.Object.Destroy(v.gameObject);
        }
    }

    /// <summary>Vessel ConfigNode <-> compressed bytes. Uses the pure-managed zlib that ships with KSP (Ionic.Zip.dll).</summary>
    public static class VesselCodec
    {
        public static byte[] Encode(ConfigNode vesselNode) { return Ionic.Zlib.DeflateStream.CompressString(vesselNode.ToString()); }

        /// <summary>Security: inflate at most max bytes (default Wire.MaxInflatedBytes); a bomb throws instead of eating memory.
        /// Used for every compressed payload from the network (vessels, kerbals, scenarios).</summary>
        public static string Inflate(byte[] data, int max = Wire.MaxInflatedBytes)
        {
            using (var input = new Ionic.Zlib.DeflateStream(new System.IO.MemoryStream(data), Ionic.Zlib.CompressionMode.Decompress))
            using (var output = new System.IO.MemoryStream())
            {
                var buf = new byte[81920]; int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    if (output.Length + n > max) throw new InvalidOperationException("payload inflates beyond " + max + " bytes");
                    output.Write(buf, 0, n);
                }
                return System.Text.Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
            }
        }

        public static ConfigNode Decode(byte[] data)
        {
            var root = ConfigNode.Parse(Inflate(data));
            var vessel = root.GetNode("VESSEL");
            if (vessel == null) throw new InvalidOperationException("blob does not contain a VESSEL node");
            AlignModules(vessel);
            return vessel;
        }

        private static readonly HashSet<string> _alignNoted = new HashSet<string>();
        private static readonly Dictionary<string, Type> _moduleTypes = new Dictionary<string, Type>();

        /// <summary>One module type derives from the other (ModuleEnginesFX : ModuleEngines). A saved module whose type this
        /// install does not have at all (another player's mod) is never related.</summary>
        private static bool Related(string saved, string local)
        {
            Type a = ModuleType(saved), b = ModuleType(local);
            return a != null && b != null && a != typeof(PartModule) && b != typeof(PartModule) && (a.IsAssignableFrom(b) || b.IsAssignableFrom(a));
        }

        private static Type ModuleType(string name)
        {
            Type t;
            if (!_moduleTypes.TryGetValue(name, out t)) _moduleTypes[name] = t = AssemblyLoader.GetClassByName(typeof(PartModule), name);
            return t;
        }

        /// <summary>Each PART's MODULE list made to match this install's part (ModuleAlign): modules from another player's
        /// visual mods are dropped, modules this install adds get the part's own config.</summary>
        public static void AlignModules(ConfigNode vessel)
        {
            foreach (var part in vessel.GetNodes("PART"))
            {
                var info = PartLoader.getPartInfoByName((part.GetValue("name") ?? "").Replace('_', '.'));
                if (info == null || info.partPrefab == null) continue; // unknown part: the parts check deals with it
                var mods = info.partPrefab.Modules;
                var local = new List<string>(mods.Count);
                for (int i = 0; i < mods.Count; i++) local.Add(mods[i].moduleName);
                var savedNodes = part.GetNodes("MODULE");
                var saved = new List<string>(savedNodes.Length);
                foreach (var m in savedNodes) saved.Add(m.GetValue("name") ?? "");
                if (ModuleAlign.Same(local, saved)) continue;

                var plan = ModuleAlign.Plan(local, saved, Related);
                var cfg = info.partConfig != null ? info.partConfig.GetNodes("MODULE") : new ConfigNode[0];
                var fresh = new List<ConfigNode>(local.Count);
                for (int i = 0; i < local.Count; i++)
                {
                    if (plan[i] >= 0)
                    {
                        var s = savedNodes[plan[i]];
                        if (saved[plan[i]] != local[i]) s.SetValue("name", local[i]); // related type: KSP matches by name
                        fresh.Add(s); continue;
                    }
                    int nth = 0; for (int k = 0; k < i; k++) if (local[k] == local[i]) nth++;
                    ConfigNode def = null;
                    foreach (var c in cfg) if (c.GetValue("name") == local[i] && nth-- == 0) { def = c.CreateCopy(); break; }
                    if (def == null) { def = new ConfigNode("MODULE"); def.AddValue("name", local[i]); }
                    fresh.Add(def);
                }
                if (_alignNoted.Add(info.name + "|" + string.Join(",", saved.ToArray())))
                    Debug.Log("[Conjunction] Modules aligned on " + info.name + ": saved [" + string.Join(",", saved.ToArray()) + "] -> this install [" + string.Join(",", local.ToArray()) + "]");
                part.RemoveNodes("MODULE");
                foreach (var n in fresh) part.AddNode(n);
            }
        }
    }
}
