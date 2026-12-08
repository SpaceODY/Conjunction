using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// M3: live sync of vessels flown by other players ("puppets"). See docs/conjunction/bubble.md.
    ///
    /// - A puppet is kept on rails (packed): KSP then treats it as a kinematic object and never runs its
    ///   physics, so nothing fights the positions we give it.
    /// - Every physics step we place each puppet from the newest state its pilot sent.
    /// - Near other players, positions are RELATIVE to one anchor vessel (the vessel of the player with the
    ///   lowest id in the group). The anchor itself is placed from its absolute state. Everyone therefore
    ///   agrees on the geometry around the anchor even if their clocks disagree.
    /// - Sample times are universe (simulation) times, mapped to this client's universe time through a
    ///   slowly filtered offset per player. Wall-clock arrival times jitter by a whole rendered frame and
    ///   must never be multiplied by orbital speed.
    /// Contact between a puppet and a real vessel is one-sided until M4 (single-authority close approach).
    /// </summary>
    public sealed class BubbleSync
    {
        private sealed class Puppet
        {
            public Guid Id;
            public Part Ghosted;                 // root part whose vessel we switched colliders off for (a reload makes new parts)
            public int SeenCount;                // ReceivedState.Count already folded into the time filter
            public Vector3d PosNow;              // root position this step, WITHOUT the one-step lead
            public int Refused;                  // states in a row refused as an impossible jump (2026-12-06)
            public Vector3d Vel;                 // orbital or surface velocity (per Surface), world axes
            public bool Surface, Relative, Placed;
            public double Age;                   // seconds between the state's sample time and now
            // jitter measurement: second difference of (puppet - my vessel)
            public Vector3d D1, D2; public int DCount;
            public double JitterSumSq, JitterMax; public int JitterN;
            public double Distance; public int RatePrev; public float RateAt; public float Rate;
            public double LastJitterRms, LastJitterMax;
            public float NextDiag;
        }

        // Their universe time minus mine. Est follows the measurements; Offset is what placement uses and may only
        // move very slowly, because 1 ms of change is 2.2 m along the orbit. Ref is the value the rate lock defends.
        private sealed class PlayerClock
        {
            public double Est, Offset, Ref, Slow; public bool Has; public int Outliers, Samples, FedStep, AheadRun; public double AheadMin;
        }

        private const double MaxOffsetStep = 2e-6;   // seconds per state: 0.1 ms/s, i.e. at most ~0.2 m/s of anchor creep
        private bool _scaledTime;
        private const double JumpGap = 2.0; // seconds another player must be ahead before I jump forward to them
        private float _nextJump;
        private int _quietUntilStep;
        /// <summary>Largest universe-time gap to a nearby player, seconds (positive: they are ahead of me).</summary>
        public double TimeGap { get; private set; }

        private readonly ClientSession _session;
        private readonly Dictionary<Guid, Puppet> _puppets = new Dictionary<Guid, Puppet>();
        private readonly Dictionary<int, PlayerClock> _clocks = new Dictionary<int, PlayerClock>();
        private readonly HashSet<Guid> _rangesChanged = new HashSet<Guid>();
        private readonly List<Vessel> _work = new List<Vessel>();
        private readonly List<Guid> _scratch = new List<Guid>();
        private readonly List<string> _overlay = new List<string>();
        private bool _hooked;
        private int _step;
        private float _nextReport;

        public IList<string> OverlayLines => _overlay;
        /// <summary>Vessels this PC simulates for other players right now (UI status strip).</summary>
        public IEnumerable<Vessel> SimulatedVessels { get { foreach (var a in _authority.Values) if (a.Vessel != null) yield return a.Vessel; } }

        public BubbleSync(ClientSession session) { _session = session; }

        public void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            // Late in the physics step: after KSP has computed this step's vessel positions and velocities.
            TimingManager.FixedUpdateAdd(TimingManager.TimingStage.BetterLateThanNever, OnFixedUpdate);
            GameEvents.onVesselGoOffRails.Add(OnOffRails);
            LaunchBubble.KeepUnloaded = KeepUnloaded;
            LaunchBubble.RemotePosition = RemotePosition;
            GameEvents.onVesselsUndocking.Add(OnUndocking);
        }

        private float _undockAt = -100f;
        private void OnUndocking(Vessel a, Vessel b) { _undockAt = Time.realtimeSinceStartup; }

        // Vessel.Load prefix (LaunchBubble): another player's ship inside a launch bubble with my active one never loads here,
        // so it has no parts to collide with mine or crew to register (2026-12-06: loading it on a shared pad broke both ships).
        private bool KeepUnloaded(Vessel v)
        {
            if (!_session.InUniverse || HighLogic.LoadedScene != GameScenes.FLIGHT) return false;
            var active = FlightGlobals.ActiveVessel; int me = _session.MyId, o = _session.OwnerOf(v.id);
            if (active == null || active == v || o == 0 || o == me || _session.ControllerOf(v.id) == me || _session.DelegateOf(v.id) == me || _session.CustodianOf(v.id) == me) return false;
            return LaunchBubble.Shaded(active, v, Planetarium.GetUniversalTime(), RemoteLaunching(v));
        }

        // A ship becomes physical: shade at once, before its first physics step, not at the end of it (a ship spawned on a
        // pad another player's ship stands on collided in that first step, 2026-12-06).
        private void OnOffRails(Vessel v)
        {
            if (v != null) _unpackStep[v.id] = _step;
            try
            {
                if (!_session.InUniverse || HighLogic.LoadedScene != GameScenes.FLIGHT) return;
                var active = FlightGlobals.ActiveVessel;
                if (active != null) ApplyShades(active, Planetarium.GetUniversalTime(), _session.MyId);
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Launch bubble on unpack: " + e); }
        }

        private void ApplyShades(Vessel active, double ut, int me)
        {
            LaunchBubble.Apply(active, x => { int o = _session.OwnerOf(x.id); return o != 0 && o != me && _session.DelegateOf(x.id) != me; }, ut, RemoteLaunching, Guarded);
        }

        public void Unhook()
        {
            if (!_hooked) return;
            _hooked = false;
            TimingManager.FixedUpdateRemove(TimingManager.TimingStage.BetterLateThanNever, OnFixedUpdate);
            GameEvents.onVesselGoOffRails.Remove(OnOffRails);
            LaunchBubble.KeepUnloaded = null;
            LaunchBubble.RemotePosition = null;
            GameEvents.onVesselsUndocking.Remove(OnUndocking);
            RestoreAllRanges();
            if (_scaledTime) { Time.timeScale = 1f; _scaledTime = false; }
            foreach (var a in _authority.Values) if (a.Vessel != null) a.Vessel.OnFlyByWire -= a.Handler;
            _authority.Clear();
            _puppets.Clear(); _clocks.Clear(); _overlay.Clear(); _disabledColliders.Clear(); _ignoreBefore.Clear(); _riders.Clear(); _born.Clear(); EvaSync.Clear(); _evaName = null;
            Following = false; Guest = false; // M6: unhooked on a lost link; my ship is mine to fly alone until the link is back
        }

        // ---------------------------------------------------------------- frames

        // The game's fixed inertial frame. Orbit elements are defined in it, so it is identical on every client.
        private static Vector3d ToFixed(Vector3d world) { return Planetarium.Zup.LocalToWorld(world.xzy); }
        private static Vector3d FromFixed(Vector3d fixedVec) { return Planetarium.Zup.WorldToLocal(fixedVec).xzy; }
        private static Vector3d ToBody(CelestialBody b, Vector3d world) { return b.bodyTransform.InverseTransformDirection(world); }
        private static Vector3d FromBody(CelestialBody b, Vector3d local) { return b.bodyTransform.TransformDirection(local); }
        private static Vector3d ToAxes(bool surface, CelestialBody b, Vector3d world) { return surface ? ToBody(b, world) : ToFixed(world); }
        private static Vector3d FromAxes(bool surface, CelestialBody b, Vector3d v) { return surface ? FromBody(b, v) : FromFixed(v); }

        private static bool IsSurface(Vessel v)
        {
            return v.LandedOrSplashed || v.situation == Vessel.Situations.PRELAUNCH || v.situation == Vessel.Situations.FLYING;
        }

        // ---------------------------------------------------------------- per physics step

        private void OnFixedUpdate()
        {
            try { Step(); }
            catch (Exception e) { Debug.LogError("[Conjunction] Bubble sync error: " + e); }
        }

        private const float RejoinDelay = 5f; private float _lastHandBack = -100f;
        private Guid _handId; private Vector3d _handVel; private bool _handSurface; private float _handUntil; private int _handSeen;

        private void GiveHandBackVelocity(Vessel active)
        {
            if (active.id != _handId || Time.realtimeSinceStartup > _handUntil) { _handId = Guid.Empty; return; }
            if (active.packed) return;
            // One physics step after unpacking, so KSP's srf/obt velocities describe the unpacked ship; then add the difference
            // to every part (a difference is the same in every frame KSP uses).
            if (++_handSeen < 2) return;
            Vector3d now = _handSurface ? active.srf_velocity : active.obt_velocity;
            Vector3 d = (Vector3)(_handVel - now);
            for (int i = 0; i < active.parts.Count; i++) { var rb = active.parts[i].rb; if (rb != null) rb.velocity += d; }
            Debug.Log("[Conjunction] Hand-back: my ship keeps the followed speed (" + _handVel.magnitude.ToString("F1") + " m/s, was " + now.magnitude.ToString("F1") + ")");
            _handId = Guid.Empty;
        }

        private void Step()
        {
            if (!_session.InUniverse || _session.State != SessionState.Connected) return;
            if (HighLogic.LoadedScene != GameScenes.FLIGHT || !FlightGlobals.ready) return;
            var active = FlightGlobals.ActiveVessel;
            if (active == null) return;
            _step++;
            MeasurePerf();
            double ut = Planetarium.GetUniversalTime();
            int me = _session.MyId;

            // Who simulates the vessel I am looking at?
            //  - I fly it and simulate it: normal.
            //  - I fly it but handed its simulation to a nearby player (guest): it follows their states; I send controls.
            //  - Someone else flies it (I am a passenger after a docking): it follows states, unless I am its simulator.
            int activePilot = _session.ControllerOf(active.id);
            int activeSim = _session.DelegateOf(active.id);
            bool iFly = activePilot == 0 || activePilot == me;
            bool following = iFly ? (activeSim != 0 && activeSim != me) : activeSim != me;
            // The last state I hold for a vessel that just changed hands was sent under the old arrangement and can be
            // minutes old (automated run: ship drawn 174 m off for a moment at hand-back; guest left again at once).
            // Hand-back: while followed, my ship sat on rails where the surface mode leaves KSP's orbit idle, so KSP takes it off
            // rails with the speed it had when the hand-over began (seen 2026-12-05: a plane at 65 m/s came back at 3.6 m/s and
            // ran off the runway). Keep the last followed velocity and give it to the ship once it is physical again.
            Puppet hp;
            if (Following && !following)
            {
                _lastHandBack = Time.realtimeSinceStartup;
                if (active.isEVA) KerbalPose.Regrab(active, KerbalPose.LastFsm(active.id));
                // The simulator's last state carries the absolute velocity whatever the anchor was: use it. (A copy followed
                // for under a second has no settled puppet velocity: seen 2026-12-05, a 350 m/s plane handed back at 4 m/s.)
                ReceivedState hs;
                // Surface mode only: in orbit KSP's orbit driver kept the packed ship's velocity current, while a state's
                // absolute orbital velocity is stale by its age (the vector turns ~6 m/s per second in low orbit; seen
                // 2026-12-05: each reconnect pushed two docked-range ships 1-2 m/s apart).
                if (_session.States.TryGetValue(active.id, out hs) && hs.State.Surface && hs.State.Body >= 0 && hs.State.Body < FlightGlobals.Bodies.Count)
                {
                    var hb = FlightGlobals.Bodies[hs.State.Body]; var hv = new Vector3d(hs.State.Vx, hs.State.Vy, hs.State.Vz);
                    _handId = active.id; _handSurface = hs.State.Surface; _handVel = _handSurface ? FromBody(hb, hv) : FromFixed(hv);
                    _handUntil = Time.realtimeSinceStartup + 5f; _handSeen = 0;
                }
                else if (_puppets.TryGetValue(active.id, out hp) && hp.Placed && hp.Surface)
                { _handId = active.id; _handVel = hp.Vel; _handSurface = hp.Surface; _handUntil = Time.realtimeSinceStartup + 5f; _handSeen = 0; }
            }
            if (following) _handId = Guid.Empty;
            else if (_handId != Guid.Empty) GiveHandBackVelocity(active);
            if (following != Following) { _ignoreBefore[active.id] = _session.Clock.ServerNowUs(); _followSinceUs = _ignoreBefore[active.id]; }
            Following = following;
            if (following) LastFollowing = Time.realtimeSinceStartup;
            Guest = following && iFly;

            StayWithMyParts(active, activePilot, activeSim, me);
            Trace.Step(_session, active, ut, following, Guest);

            // 1. Sort the other vessels: puppets (follow states) and vessels I simulate for their pilots.
            _work.Clear(); _mine.Clear();
            var all = FlightGlobals.Vessels;
            for (int i = 0; i < all.Count; i++)
            {
                var v = all[i];
                if (v == null || v == active) continue;
                int pilot = _session.OwnerOf(v.id); // its pilot, or the custodian of a vessel nobody flies
                // M5: a vessel nobody in my time group flies, changed in my future, is a ghost: drawn on its orbit
                // (stock on-rails), never physical, no colliders, until I sync forward. Flown ghosts stay puppets below.
                if (_session.ControllerOf(v.id) == 0 && Ghosts.IsGhost(v.id))
                {
                    if (v.loaded) { SetPuppetRanges(v); if (!v.packed) v.GoOnRails(); GhostColliders(v); }
                    continue;
                }
                if (pilot != 0 && pilot != me)
                {
                    if (_session.DelegateOf(v.id) == me && v.loaded) { _mine.Add(v); _born.Remove(v.id); continue; }
                    // A piece that split off a ship in my simulation (undocking, decoupling) is physical here, and its pilot
                    // claims it a moment before handing its simulation back to me. Packing it in between put it back where
                    // the pilot's copy had it, docked (2026-12-05). Leave it physical for up to 2 s while the hand-back arrives.
                    if (v.loaded && !v.packed && !_puppets.ContainsKey(v.id) && !_authority.ContainsKey(v.id) && HoldBorn(v.id)) continue;
                    // Was mine to simulate until this step: whatever state I still hold for it predates the handover.
                    if (_authority.ContainsKey(v.id) && !_ignoreBefore.ContainsKey(v.id)) _ignoreBefore[v.id] = _session.Clock.ServerNowUs();
                    SetPuppetRanges(v);
                    if (v.loaded) _work.Add(v);
                    else { FeedUnloadedClock(v, pilot, active, ut); if ((_step % 25) == 0) UpdateUnloadedOrbit(v, ut); }
                }
                else if (_rangesChanged.Contains(v.id)) RestoreRanges(v);
            }
            // Launch bubbles (design.md 5d): other players' ships around a launch are not drawn and not solid here.
            ApplyShades(active, ut, me);
            if (!iFly && activeSim == me) _mine.Add(active);

            RecordOwn(active, ut, following);
            // 2. Place puppets: absolute ones first, because relative ones are placed against them. Then my own
            //    vessel if it is following someone else's simulation.
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < _work.Count; i++)
                    PlacePuppet(_work[i], active, ut, pass == 1, false);
            if (following)
            {
                OrbitPhysicsManager.HoldVesselUnpack(2); // KSP would take the active vessel off rails every frame
                PlacePuppet(active, active, ut, false, true);
                PlacePuppet(active, active, ut, true, true);
            }

            // 3. Vessels I simulate for other pilots: real physics here, their controls, my states.
            for (int i = 0; i < _mine.Count; i++) Simulate(_mine[i], active, ut);
            if (!Collisions && _mine.Count > 0 && (_step % 50) == 0) PassThrough(active, me);
            while (_session.Commands.Count > 0)
            {
                var cmd = _session.Commands.Dequeue();
                var cv = FlightGlobals.FindVessel(cmd.Vessel);
                int cp = _session.ControllerOf(cmd.Vessel), cs = _session.DelegateOf(cmd.Vessel);
                bool iSimulate = cs == me || (cs == 0 && cp == me);
                bool allowed = cmd.From == cp || (_riders.Contains(cmd.From) && (cmd.Kind == PilotCommand.PartEvent || cmd.Kind == PilotCommand.Eva || cmd.Kind == PilotCommand.CrewMove || cmd.Kind == PilotCommand.FieldSet));
                if (cv != null && iSimulate && allowed) PilotActions.Apply(cv, cmd);
                else Debug.LogWarning("[Conjunction] Command from player " + cmd.From + " dropped (simulated here: " + iSimulate + ", allowed: " + allowed + ")");
            }
            DropFinishedAuthority();

            TimeSync(active, ut);

            // forget puppets that are gone
            _scratch.Clear();
            foreach (var id in _puppets.Keys)
            {
                bool live = following && id == active.id;
                for (int i = 0; i < _work.Count && !live; i++) if (_work[i].id == id) live = true;
                if (!live) _scratch.Add(id);
            }
            for (int i = 0; i < _scratch.Count; i++) _puppets.Remove(_scratch[i]);

            // 3b. Vessels nobody flies that are in my custody (debris, a ship I left): others near me follow my states for them.
            if (_work.Count > 0 || _mine.Count > 0)
            {
                // Throttled (2026-12-06): a crash leaves 50+ pieces in one player's custody; one state each per physics step was
                // 2500 messages/s and the server cut the player off. Total kept near CustodyStatesPerSecond (receivers
                // extrapolate between states); a few pieces still go every step; pieces at rest once a second.
                var loadedNow = FlightGlobals.VesselsLoaded;
                float now = Time.realtimeSinceStartup, gap = CustodyGap(_custodyCount);
                int count = 0;
                for (int i = 0; i < loadedNow.Count; i++)
                {
                    var cv = loadedNow[i];
                    if (cv == active || cv.packed || cv.vesselType == VesselType.SpaceObject) continue;
                    if (_session.ControllerOf(cv.id) != 0 || _session.CustodianOf(cv.id) != me) continue;
                    count++;
                    float next;
                    if (gap > 0f && _custodyNext.TryGetValue(cv.id, out next) && now < next) continue;
                    bool resting = (cv.Landed || cv.Splashed) && cv.srfSpeed < 0.2;
                    _custodyNext[cv.id] = now + (resting ? Math.Max(gap, 1f) : gap);
                    SendState(cv, active, ut, false);
                }
                _custodyCount = count;
                if (_custodyNext.Count > 4 * count + 64) _custodyNext.Clear();
            }

            // 4. My own vessel: states when I simulate it, controls when someone else does.
            // Not for a piece I am handing straight back to the machine it split off on (_inheritSim): my copy of it is
            // not where that machine has it, and a state from me would place it there (2026-12-05: undocked half re-docked).
            if (iFly && !following && _inheritSim == 0 && (_work.Count > 0 || _mine.Count > 0 || (_step % 10) == 0)) SendState(active, active, ut, true);
            if (Guest) SendControls(active);
            if (Following) PilotActions.FlushFields();
            if (iFly && (_step % 25) == 0) ReportNear(active, me);
            TrackSettle(active);
            KerbalPose.Tick();
            if (iFly) DecideDelegation(active, me, activeSim);

            if (Time.realtimeSinceStartup >= _nextReport) { _nextReport = Time.realtimeSinceStartup + 2f; Report(active); }
        }

        // ---------------------------------------------------------------- sending

        /// <summary>
        /// Send the state of a vessel this client simulates: my own (own = true), or one I simulate for its pilot.
        /// A vessel I simulate for someone is always described relative to my own vessel, which is the anchor then.
        /// </summary>
        private readonly Dictionary<Guid, float> _custodyNext = new Dictionary<Guid, float>();
        private int _custodyCount;
        public const float CustodyStatesPerSecond = 200f;
        /// <summary>Seconds between two states of one piece in my custody, for n pieces: 0 (every step) up to 4, then n / CustodyStatesPerSecond, at most 1.</summary>
        public static float CustodyGap(int n) => n <= 4 ? 0f : Math.Min(1f, Math.Max(0.02f, n / CustodyStatesPerSecond));

        // Physics step at which each vessel last went off rails. KSP's obt_velocity is not right for the first steps after
        // unpacking (a ship freed by its pilot's EVA sent V ~ 1 m/s with an orbital position: the other game drew it 585 km
        // away, 2026-12-06). No state goes out for a vessel in those steps.
        private const double MaxStepJump = 2000;
        private readonly Dictionary<Guid, float> _badVelLog = new Dictionary<Guid, float>();
        private readonly Dictionary<Guid, int> _unpackStep = new Dictionary<Guid, int>();
        private const int SettleSteps = 3;

        private void SendState(Vessel a, Vessel active, double ut, bool own)
        {
            int up; if (_unpackStep.TryGetValue(a.id, out up)) { if (_step - up >= 0 && _step - up < SettleSteps) return; if (_step - up > 50) _unpackStep.Remove(a.id); }
            var body = a.mainBody;
            bool surface = IsSurface(a);
            Vector3d root = a.vesselTransform.position;
            // A surface state is stamped one physics step earlier than this step's UT: measured against the pilot's own
            // lat/lon/alt at the same UT, a plane was drawn one step (~0.02 s, 18-32 m at 600-950 m/s) behind; with the stamp
            // moved back, 0.15 step (formation, 2026-12-07). Orbital states were already right (orbit test ~1 m): unchanged.
            double back = IsSurface(a) ? TimeWarp.fixedDeltaTime : 0;
            var st = new VesselState { Vessel = a.id, ServerUs = _session.Clock.ServerNowUs() - (long)(back * 1e6), UT = ut - back, Body = (short)body.flightGlobalsIndex };
            if (surface) st.Flags |= VesselState.FlagSurface;
            if (a.Landed || a.situation == Vessel.Situations.PRELAUNCH) st.Flags |= VesselState.FlagLanded;
            if (a.Splashed) st.Flags |= VesselState.FlagSplashed;
            if (LaunchBubble.Launching(a, ut)) st.Flags |= VesselState.FlagLaunching; // its pilot's game decides, everyone else follows

            Vector3d myVel = surface ? a.srf_velocity : a.obt_velocity;
            if (surface)
            {
                st.Px = body.GetLatitude(root); st.Py = body.GetLongitude(root); st.Pz = body.GetAltitude(root);
                var v = ToBody(body, myVel); st.Vx = v.x; st.Vy = v.y; st.Vz = v.z;
            }
            else
            {
                // Nothing near a planet orbits at a few m/s: such an orbital velocity is a broken frame on this machine (a
                // ship freed by its pilot's EVA reported V ~ 1 m/s and was drawn 585 km away elsewhere, 2026-12-06). Not sent.
                double r = (a.CoMD - body.position).magnitude;
                if (r > 0 && myVel.sqrMagnitude < 0.0025 * body.gravParameter / r)
                {
                    float t; if (!_badVelLog.TryGetValue(a.id, out t) || Time.realtimeSinceStartup > t)
                    { _badVelLog[a.id] = Time.realtimeSinceStartup + 5f; Debug.LogWarning("[Conjunction] Not sending " + a.vesselName + " " + a.id.ToString("N").Substring(0, 8) + ": orbital speed " + myVel.magnitude.ToString("F1") + " m/s cannot be right (packed=" + a.packed + ", mode=" + a.orbitDriver.updateMode + ", sit=" + a.situation + ")"); }
                    return;
                }
                var p = ToFixed(a.CoMD - body.position); st.Px = p.x; st.Py = p.y; st.Pz = p.z;
                var v = ToFixed(myVel); st.Vx = v.x; st.Vy = v.y; st.Vz = v.z;
            }
            var f = ToAxes(surface, body, a.vesselTransform.forward); st.Fx = (float)f.x; st.Fy = (float)f.y; st.Fz = (float)f.z;
            var u = ToAxes(surface, body, a.vesselTransform.up); st.Ux = (float)u.x; st.Uy = (float)u.y; st.Uz = (float)u.z;

            Guid anchorId = Guid.Empty; Vector3d anchorPos = Vector3d.zero, anchorVel = Vector3d.zero;
            if (!own && a != active && IsSurface(active) == surface && _session.ControllerOf(active.id) == _session.MyId)
            {
                anchorId = active.id; anchorPos = active.vesselTransform.position; anchorVel = surface ? active.srf_velocity : active.obt_velocity;
            }
            else if (own && _step >= _quietUntilStep)
            {
                // Anchor: the puppet flown by the lowest-numbered player near me, if that number is below mine.
                int anchorPlayer = _session.MyId;
                foreach (var p in _puppets.Values)
                {
                    if (!p.Placed || p.Surface != surface) continue;
                    int who = _session.ControllerOf(p.Id);
                    if (who != 0 && who < anchorPlayer) { anchorPlayer = who; anchorId = p.Id; anchorPos = p.PosNow; anchorVel = p.Vel; }
                }
            }
            if (anchorId != Guid.Empty)
            {
                st.Flags |= VesselState.FlagHasAnchor;
                st.Anchor = anchorId;
                var r = ToAxes(surface, body, root - anchorPos); st.Rx = r.x; st.Ry = r.y; st.Rz = r.z;
                var rv = ToAxes(surface, body, myVel - anchorVel); st.RVx = (float)rv.x; st.RVy = (float)rv.y; st.RVz = (float)rv.z;
            }
            PutEngines(a, ref st);
            KerbalPose.Put(a, ref st);
            _session.SendState(ref st);
            Trace.Sent(a.id);
        }

        // ---------------------------------------------------------------- engine effects
        // Other players' copies are kinematic puppets on rails, where KSP never runs engine effects: only the simulating PC
        // showed plumes. The simulator sends each running engine's output with the state; every copy plays the effects from it.

        private readonly List<byte> _engBuf = new List<byte>();

        private void PutEngines(Vessel a, ref VesselState st)
        {
            if (!a.loaded) return;
            _engBuf.Clear();
            for (int i = 0; i < a.parts.Count && _engBuf.Count < VesselState.MaxEngines * 5; i++)
            {
                var part = a.parts[i]; float lvl = 0f; ModuleEngines running = null;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    var e = part.Modules[m] as ModuleEngines;
                    if (e != null && e.EngineIgnited && !e.flameout && e.currentThrottle >= lvl) { lvl = e.currentThrottle; running = e; }
                }
                // Ignited at zero throttle still goes out (as the lowest code, 1/255): the copies must keep the engine ignited,
                // or whoever flies the ship next (Request control, a new simulator) finds it shut down (2026-12-06).
                if (running == null) continue;
                var mme = part.FindModuleImplementing<MultiModeEngine>();
                int mode = mme == null ? EngineCode.Single : running != null && running.engineID == mme.secondaryEngineID ? EngineCode.Secondary : EngineCode.Primary;
                uint id = part.flightID;
                _engBuf.Add((byte)id); _engBuf.Add((byte)(id >> 8)); _engBuf.Add((byte)(id >> 16)); _engBuf.Add((byte)(id >> 24));
                _engBuf.Add(EngineCode.Encode(lvl, mode));
            }
            st.Engines = _engBuf.ToArray(); st.Flags |= VesselState.FlagEngines; // also when empty: "all engines off"
        }

        private static byte EngineByte(byte[] e, uint id)
        {
            if (e == null) return 0;
            for (int i = 0; i + 4 < e.Length; i += 5)
                if ((uint)(e[i] | e[i + 1] << 8 | e[i + 2] << 16 | e[i + 3] << 24) == id) return e[i + 4];
            return 0;
        }

        /// <summary>Show the simulator's engine output on a copy that is not simulated here (puppet, or my ship while followed).</summary>
        private static void ShowEngines(Vessel v, VesselState st)
        {
            if (!v.loaded || (st.Flags & VesselState.FlagEngines) == 0) return;
            for (int i = 0; i < v.parts.Count; i++)
            {
                var part = v.parts[i];
                float all = -1f; bool secondary = false; MultiModeEngine mme = null;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    var e = part.Modules[m] as ModuleEngines;
                    if (e == null) continue;
                    if (all < 0f)
                    {
                        mme = part.FindModuleImplementing<MultiModeEngine>();
                        all = EngineCode.Decode(EngineByte(st.Engines, part.flightID), mme != null, out secondary);
                        if (mme != null && all > 0f && mme.runningPrimary == secondary)
                        {
                            mme.runningPrimary = !secondary;
                            Debug.Log("[Conjunction] " + v.vesselName + ": " + part.partInfo.name + " shows mode " + (secondary ? mme.secondaryEngineID : mme.primaryEngineID));
                        }
                    }
                    // Two modes: only the running mode's module shows its plume (RAPIER: air-breathing or closed cycle).
                    float lvl = mme == null || e.engineID == (secondary ? mme.secondaryEngineID : mme.primaryEngineID) ? all : 0f;
                    bool on = lvl > 0f;
                    if (lvl <= EngineCode.IdleMax) lvl = 0f; // ignited, throttle at zero
                    if (!on && !e.EngineIgnited && e.currentThrottle <= 0f) continue; // idle and already shown idle
                    e.EngineIgnited = on; e.flameout = false;
                    e.requestedThrottle = lvl; e.currentThrottle = lvl; e.finalThrust = lvl * e.maxThrust;
                    try { e.FXUpdate(); } catch (Exception) { }
                }
            }
        }

        // ---------------------------------------------------------------- M4: one simulation for close approach

        private const float JoinDistance = 150f, LeaveDistance = 220f;
        // How far a chain of guests may reach from the simulator's own vessel. Its machine keeps every vessel it simulates
        // unpacked up to SimPack (SetSimRanges), comfortably beyond this.
        private const float ChainLimit = 1000f, SimPack = 1600f;

        /// <summary>True when player `who` simulates at least one vessel for another player.</summary>
        private bool Hosts(int who)
        {
            if (who == 0) return false;
            foreach (var kv in _session.Delegates) if (kv.Value == who && _session.ControllerOf(kv.Key) != who) return true;
            return false;
        }

        /// <summary>Distance from my vessel to the nearest placed puppet of player `sim`: their own vessels, and with
        /// guests=true also the vessels they simulate for others.</summary>
        private double NearestOf(int sim, Vessel active, bool guests)
        {
            double nearest = double.MaxValue;
            foreach (var p in _puppets.Values)
            {
                if (p.Id == active.id || !p.Placed) continue;
                bool theirs = _session.ControllerOf(p.Id) == sim && _session.DelegateOf(p.Id) == 0;
                if (!theirs && !(guests && _session.DelegateOf(p.Id) == sim)) continue;
                nearest = Math.Min(nearest, (p.PosNow - (Vector3d)active.vesselTransform.position).magnitude);
            }
            return nearest;
        }
        private static readonly KSPActionGroup[] Groups =
        {
            KSPActionGroup.Gear, KSPActionGroup.Light, KSPActionGroup.RCS, KSPActionGroup.SAS, KSPActionGroup.Brakes, KSPActionGroup.Abort,
            KSPActionGroup.Custom01, KSPActionGroup.Custom02, KSPActionGroup.Custom03, KSPActionGroup.Custom04, KSPActionGroup.Custom05,
            KSPActionGroup.Custom06, KSPActionGroup.Custom07, KSPActionGroup.Custom08, KSPActionGroup.Custom09, KSPActionGroup.Custom10
        };

        private sealed class Authority { public Vessel Vessel; public FlightInputCallback Handler; public int Seen, ReadyStep, Pilot, VelSteps; public bool FixVel, FixSurface; public Vector3d FixV; }
        private readonly HashSet<int> _riders = new HashSet<int>();
        private readonly Dictionary<Guid, Authority> _authority = new Dictionary<Guid, Authority>();
        private readonly List<Vessel> _mine = new List<Vessel>();

        /// <summary>My vessel follows another player's simulation (as guest, or as passenger after a docking).</summary>
        public bool Following { get; private set; }
        /// <summary>Time.realtimeSinceStartup when Following was last true.</summary>
        public float LastFollowing { get; private set; }
        /// <summary>I fly my vessel, but a nearby player's machine simulates it.</summary>
        public bool Guest { get; private set; }

        private static float Radius(Vessel v) { var s = v.vesselSize; return 0.5f * Mathf.Max(s.x, Mathf.Max(s.y, s.z)); }

        // Physics speed score for the server's simulator ranking (fastest PC simulates, decided 2026-12-05):
        // 50 x (physics steps per real second / steps expected at this timeScale) + 0.2 x frames per second (max 120).
        // A PC that keeps full physics rate scores ~50, plus up to 24 for frame-rate headroom.
        private int _perfSteps, _perfFrame = -1, _perfFrames; private float _perfStart = -1, _perfScore = -1;
        private void MeasurePerf()
        {
            float now = Time.realtimeSinceStartup;
            _perfSteps++;
            if (Time.frameCount != _perfFrame) { _perfFrame = Time.frameCount; _perfFrames++; }
            if (_perfStart < 0) { _perfStart = now; _perfSteps = 0; _perfFrames = 0; return; }
            float dt = now - _perfStart;
            if (dt < 2f) return;
            float expected = Time.timeScale / Time.fixedDeltaTime * dt;
            bool normal = TimeWarp.CurrentRateIndex == 0 && !FlightDriver.Pause && expected > 1f;
            if (normal)
            {
                float score = 50f * Mathf.Min(1f, _perfSteps / expected) + 0.2f * Mathf.Min(120f, _perfFrames / dt);
                _perfScore = _perfScore < 0 ? score : _perfScore + 0.3f * (score - _perfScore);
                _session.SetPerf(_perfScore);
            }
            _perfStart = now; _perfSteps = 0; _perfFrames = 0;
        }

        /// <summary>
        /// When two pilots get close, the one whose PC the server ranks slower hands the simulation of their vessel to the
        /// faster one, and takes it back when they separate. Close contact then happens inside ONE physics simulation.
        /// (Before 2026-12-05: the lower player id simulated.)
        /// </summary>
        private float _ladderLog;
        private readonly Dictionary<Guid, float> _custodySent = new Dictionary<Guid, float>();
        /// <summary>My ships nobody flies right next to my kerbal (the one it just left) go into the simulation the kerbal is in:
        /// there they would otherwise be copies nothing can hold on to or board (2026-12-07, out of the hatch right after boarding).</summary>
        private void ShipsWithKerbal(Vessel kerbal, int me, int sim)
        {
            var loaded = FlightGlobals.VesselsLoaded;
            float now = Time.realtimeSinceStartup;
            for (int i = 0; i < loaded.Count; i++)
            {
                var lv = loaded[i];
                if (lv == kerbal || lv.isEVA || _session.ControllerOf(lv.id) != 0 || _session.CustodianOf(lv.id) != me) continue;
                if ((lv.vesselTransform.position - kerbal.vesselTransform.position).sqrMagnitude > 100.0 * 100.0) continue;
                float t; if (_custodySent.TryGetValue(lv.id, out t) && now < t) continue;
                _custodySent[lv.id] = now + 2f;
                Debug.Log("[Conjunction] " + lv.vesselName + " goes with my kerbal into player " + sim + "'s simulation");
                _session.SendCustodyTo(lv.id, sim);
            }
        }
        private void DecideDelegation(Vessel active, int me, int currentSim)
        {
            if ((_step % 5) != 0 && _inheritSim == 0) return;
            bool surface = IsSurface(active);
            if (currentSim == 0 && _inheritSim != 0)
            {
                if (Time.realtimeSinceStartup > _inheritUntil) _inheritSim = 0;
                else if (_session.ControllerOf(active.id) == me)
                {
                    Debug.Log("[Conjunction] This piece came out of player " + _inheritSim + "'s simulation: leaving it there");
                    _session.SendDelegate(active.id, _inheritSim); _inheritSim = 0;
                }
                return;
            }
            if (currentSim == 0)
            {
                if (active.packed && !Following) return; // warping / on rails: nothing to hand over
                // I already simulate someone's ship: I stay their simulator (roles never switch during contact), so I do
                // not become a guest myself. Seen 2026-12-05: p2 simulated p3, then joined p1; p3's ship, still simulated on
                // p2's machine with p2's own ship on rails there, was handed back with a broken orbit (pe -600 km).
                if (Hosts(me)) return;
                // Server-decided bubbles (2026-12-06, BubblePlanner): the server groups the pilots from everyone's distance
                // reports and names the PC that simulates my ship. Before, each PC chose on its own and a long line of ships
                // split by luck into bubbles with seams between them.
                int target = _session.BubbleTarget;
                if (target <= 0 || target == me || !_session.Players.ContainsKey(target)) return;
                // Not again right after a hand-back: positions of the other ship are re-anchored then and can read short for a
                // moment (seen: 343 m read as 67 m), which made two planes at 350 m/s hand over and back four times in 3 s.
                if (Time.realtimeSinceStartup - _lastHandBack < RejoinDelay) return;
                double near = NearestOf(target, active, true);
                if (near == double.MaxValue || near > ChainLimit * 0.8) return; // their bubble is not placed here yet
                // Not while I overlap another ship (same launch pad): the two would start inside each other.
                foreach (var p in _puppets.Values)
                {
                    if (!p.Placed || p.Id == active.id || p.Distance > 60) continue;
                    var pv = FlightGlobals.FindVessel(p.Id);
                    if (pv != null && p.Distance < Radius(active) + Radius(pv) + 2f) return;
                }
                // A kerbal on the ladder of a ship simulated here stays here with it: on the other PC that ship is a copy that
                // nothing can hold on to, and the kerbal fell off (2026-12-07, out of the hatch right after boarding, before my
                // ship had rejoined). It joins once it lets go, or with the ship when I board it.
                if (active.isEVA)
                {
                    if (KerbalPose.Settling(active)) return; // first see whether it grabs its ship's ladder
                    ShipsWithKerbal(active, me, target);
                    var held = KerbalPose.LadderVessel(active);
                    if (held != null && held != active && !SimulatedElsewhere(held))
                    {
                        if (Time.realtimeSinceStartup > _ladderLog) { _ladderLog = Time.realtimeSinceStartup + 10f; Debug.Log("[Conjunction] " + active.vesselName + " holds on to " + held.vesselName + ", simulated here: not joining player " + target + "'s simulation yet"); }
                        return;
                    }
                }
                Debug.Log("[Conjunction] Close approach (" + near.ToString("F0") + " m): the server puts my vessel in player " + target + "'s simulation");
                _session.SendDelegate(active.id, target);
            }
            else if (currentSim != me)
            {
                if (active.isEVA) ShipsWithKerbal(active, me, currentSim); // custody of the ship it left reaches me a moment later
                // Leave when their vessel is far. When they have no vessel of their own any more (it docked into mine, so
                // we now share one ship and their machine still simulates it) stay for as long as their states keep coming.
                // Their bubble = their own vessels and their other guests: I stay while one of those is near, but never
                // further than ChainLimit from their own (beyond it their machine would pack my ship).
                double nearest = NearestOf(currentSim, active, true), own = NearestOf(currentSim, active, false);
                // The server decides (BubbleTarget); I still leave on my own when their ship is so far that their machine
                // would pack mine. A guest whose part of the chain broke off but is still in contact stays (server rule).
                int target = _session.BubbleTarget;
                bool leave = (target >= 0 && target != currentSim) || (own != double.MaxValue && own > ChainLimit) || (target < 0 && nearest > LeaveDistance);
                // Just switched to a piece made in their simulation (my EVA kerbal): the server has no position for it yet and
                // its target says "own PC"; leaving now stranded the kerbal with nobody simulating it (scenario-eva 2026-12-07).
                if (leave && Time.realtimeSinceStartup < _inheritUntil && own != double.MaxValue && own <= ChainLimit && nearest <= LeaveDistance) leave = false;
                if (own == double.MaxValue && nearest != double.MaxValue) nearest = double.MaxValue; // no vessel of their own: see below
                if (nearest == double.MaxValue)
                {
                    long now = _session.Clock.ServerNowUs(), last = _followSinceUs;
                    ReceivedState rs;
                    if (_session.States.TryGetValue(active.id, out rs) && rs.ArrivalServerUs > last) last = rs.ArrivalServerUs;
                    leave = now - last > 2000000;
                }
                if (leave)
                {
                    string why = nearest == double.MaxValue ? "The simulating player stopped sending my vessel" : (target >= 0 && target != currentSim ? "The server ends my place in this bubble" : "Separated") + " (" + nearest.ToString("F0") + " m)";
                    Debug.Log("[Conjunction] " + why + ": simulating my own vessel again");
                    _session.SendDelegate(active.id, 0);
                    if (HandBack != null) HandBack(active.id);
                }
            }
        }

        // Server-decided bubbles: twice a second, the distances from my ship to the other pilots' ships within 1 km, in the
        // same mode as mine (surface / orbit) and not ghosts. The server only uses a distance both pilots report.
        /// <summary>A ship flown on another machine: is it launching, by its pilot's last state (null: no fresh state, decide here)?</summary>
        /// <summary>
        /// Parked-ship protection (2026-12-06, design.md 5a): another player's ship that nobody is flying, on which I
        /// have less than Interact, is not solid for me (still drawn). I cannot ram, break or claw it; the server refuses my
        /// damage reports anyway (this keeps my screen honest). When its pilot is there flying it, crashes are real again.
        /// </summary>
        private bool Guarded(Vessel v)
        {
            if (v == null || !_session.VesselMeta.ContainsKey(v.id)) return false; // not described yet: just launched here, mine
            string owner = _session.OwnerNameOf(v.id);
            if (owner.Length == 0 || string.Equals(owner, _session.MyName, StringComparison.OrdinalIgnoreCase)) return false;
            int pilot = _session.ControllerOf(v.id); var access = _session.MyAccess(v.id);
            bool g = pilot == 0 && access < Access.Interact && _session.CustodianOf(v.id) != _session.MyId; // never one I simulate
            // Server setting "Vessel collisions" off: another player's flown ship drawn here (a puppet) is not solid, unless
            // base-anchored. One I simulate stays physical (it needs the ground): PassThrough ignores its contacts instead.
            if (!g && !Collisions && pilot != 0 && pilot != _session.MyId && _session.DelegateOf(v.id) != _session.MyId && !Anchored(v)) return true;
            if (_guardSeen.Add(v.id)) Debug.Log("[Conjunction] Protection check " + v.vesselName + " " + v.id.ToString("N").Substring(0, 8) + ": owner " + owner + ", pilot " + pilot + ", my access " + access + " -> " + (g ? "protected" : "solid"));
            return g;
        }
        /// <summary>Server setting (LimitSet.VesselCollisions, default on).</summary>
        public bool Collisions => _session.Limits == null || _session.Limits.VesselCollisions;

        /// <summary>Collisions off: in my bubble every ship stays physical, but parts of ships flown by different players
        /// ignore each other (Physics.IgnoreCollision, every second: new parts, KSP's collider refresh). Docking ports capture by
        /// distance, not by contact, so docking still works.</summary>
        private void PassThrough(Vessel active, int me)
        {
            _ptShips.Clear();
            if (!active.packed) _ptShips.Add(active);
            for (int i = 0; i < _mine.Count; i++) if (_mine[i] != null && !_mine[i].packed) _ptShips.Add(_mine[i]);
            for (int i = 0; i < _ptShips.Count; i++)
                for (int j = i + 1; j < _ptShips.Count; j++)
                {
                    Vessel a = _ptShips[i], b = _ptShips[j];
                    int pa = _session.OwnerOf(a.id), pb = _session.OwnerOf(b.id);
                    if (pa == 0) pa = me; if (pb == 0) pb = me;
                    if (pa == pb || Anchored(a) || Anchored(b)) continue;
                    // Docking ports stay solid to each other: without contact the ports' magnets pulled them through each other
                    // and back (Acquire, 0.8 m/s, never captured; 2026-12-07). Port to port only; all else passes through.
                    foreach (var x in Colliders(a)) foreach (var y in Colliders(b))
                        if (x != null && y != null) Physics.IgnoreCollision(x, y, !(IsPort(x) && IsPort(y)));
                }
        }
        private readonly List<Vessel> _ptShips = new List<Vessel>();
        private static bool IsPort(Collider c) { var p = c.GetComponentInParent<Part>(); return p != null && p.FindModuleImplementing<ModuleDockingNode>() != null; }
        private static IEnumerable<Collider> Colliders(Vessel v)
        {
            for (int i = 0; i < v.parts.Count; i++) { var p = v.parts[i]; if (p == null) continue; foreach (var c in p.GetComponentsInChildren<Collider>(true)) if (!c.isTrigger) yield return c; }
        }

        private readonly HashSet<Guid> _guardSeen = new HashSet<Guid>();

        private bool? RemoteLaunching(Vessel v)
        {
            ReceivedState rs;
            if (!_session.States.TryGetValue(v.id, out rs) || _session.Clock.ServerNowUs() - rs.ArrivalServerUs > 5000000) return null;
            return (rs.State.Flags & VesselState.FlagLaunching) != 0;
        }

        /// <summary>Where another player's ship is by its pilot's last fresh surface state (null: none, or not on the surface).
        /// My copy of an unloaded ship sits where its last snapshot put it, up to 5 s old (2026-12-07: a plane that had
        /// flown off stayed in the launch bubble because its copy was still on the runway).</summary>
        public Vector3d? RemotePosition(Vessel v)
        {
            ReceivedState rs;
            if (v == null || !_session.States.TryGetValue(v.id, out rs) || _session.Clock.ServerNowUs() - rs.ArrivalServerUs > 5000000) return null;
            var st = rs.State;
            if (!st.Surface || st.Body < 0 || st.Body >= FlightGlobals.Bodies.Count) return null;
            var b = FlightGlobals.Bodies[st.Body];
            var p = b.GetWorldSurfacePosition(st.Px, st.Py, st.Pz) + FromBody(b, new Vector3d(st.Vx, st.Vy, st.Vz)) * Reckon(st);
            return Finite(p) ? p : (Vector3d?)null;
        }

        // Clocks of players whose ships are near me but not loaded here (held by a launch bubble). Clocks were fed only
        // by placed puppets, so two players on one runway never compared clocks and never synced (2026-12-07 playtest:
        // 60 s apart, the one behind took off before anything noticed, and nobody could jump any more).
        private readonly Dictionary<Guid, int> _unloadedSeen = new Dictionary<Guid, int>();
        private void FeedUnloadedClock(Vessel v, int player, Vessel active, double ut)
        {
            ReceivedState rs;
            if (!_session.States.TryGetValue(v.id, out rs)) return;
            int seen; if (_unloadedSeen.TryGetValue(v.id, out seen) && seen == rs.Count) return;
            _unloadedSeen[v.id] = rs.Count;
            var at = RemotePosition(v);
            if (at == null || (at.Value - active.GetWorldPos3D()).magnitude > LaunchBubble.Range) return;
            PlayerClock c; if (!_clocks.TryGetValue(player, out c)) { c = new PlayerClock(); _clocks[player] = c; }
            FeedClock(c, rs.State.UT, rs.State.ServerUs, ut);
        }

        /// <summary>
        /// #14 (playtest 2026-12-07): my ship may be simulated on another PC only outside an atmosphere: above
        /// its top (orbit, RCS docking: slow, ships must not jitter on approach, ~0.3 s input lag is fine) or anywhere on a
        /// body without air (Mun landers, rovers). In air, landed or flying, each player's PC simulates its own ship: one tap
        /// changes a plane's path, and a hand-back at take-off would land mid-roll. Both pilots must report an edge
        /// (BubblePlanner), so reporting nobody keeps me out, and a guest that descends into the air is released (no report = calm).
        /// </summary>
        public static bool SharesPhysics(Vessel v) => !InAir(v);
        public static bool InAir(Vessel v) { var b = v.mainBody; return b != null && b.atmosphere && v.altitude < b.atmosphereDepth; }

        private readonly List<KeyValuePair<Guid, float>> _near = new List<KeyValuePair<Guid, float>>();
        private void ReportNear(Vessel active, int me)
        {
            _near.Clear();
            if ((!active.packed || Following) && SharesPhysics(active))
            {
                bool surface = IsSurface(active); Vector3d at = active.vesselTransform.position;
                var all = FlightGlobals.Vessels;
                for (int i = 0; i < all.Count; i++)
                {
                    var v = all[i];
                    if (v == null || v == active || !v.loaded) continue;
                    int pilot = _session.ControllerOf(v.id);
                    if (pilot == 0 || pilot == me || Ghosts.IsGhost(v.id) || LaunchBubble.IsHidden(v.id)) continue; // no bubble with a hidden ship
                    // (a ship that is only not solid, collisions off, still forms a bubble in orbit: docking needs one simulator)
                    Puppet p;
                    if (_puppets.TryGetValue(v.id, out p) ? (!p.Placed || p.Surface != surface) : IsSurface(v) != surface) continue;
                    double d = ((Vector3d)v.vesselTransform.position - at).magnitude;
                    if (d <= ChainLimit) _near.Add(new KeyValuePair<Guid, float>(v.id, (float)d));
                }
                _near.Sort((x, y) => x.Value.CompareTo(y.Value));
            }
            _session.SendNear(_near);
        }

        /// <summary>
        /// True when this machine is NOT the one that simulates the vessel: it is a puppet here, or my own vessel while
        /// another player simulates it. Only the simulating machine may decide that it crashed (one authority).
        /// </summary>
        // ---- Landed anchor ----
        // A ship standing on the ground that nobody is driving stays on rails: it cannot creep, and it never goes through a
        // pack/unpack cycle while KSP is still settling it (seen 2026-12-05: a parked plane re-packed mid-load came back with
        // its joints stretched, rose at 16 m/s and lost parts). It goes physical when its pilot gives any input, when its
        // pilot's states say it moves, or when a moving ship comes close; it stays released for AnchorHold seconds after that.
        private const float AnchorHold = 10f; private const double AnchorNear = 40, AnchorMoving = 0.5, AnchorNearSpeed = 1.0;
        private readonly Dictionary<Guid, float> _anchorFree = new Dictionary<Guid, float>();
        public static int AnchorRefusals; private float _anchorLog;

        // The anchor only keeps a ship that is ALREADY on rails here on rails; it never packs a ship that is physical (still
        // settling on its legs). Tried 2026-12-06: also waiting 10 s of stillness in the pilot's states before anchoring let a
        // parked plane go physical on load again and move 3.7 m (landed test 2/3): reverted.
        public bool Anchored(Vessel v)
        {
            if (v == null || !_session.InUniverse || v.isEVA) return false;
            if (!(v.LandedOrSplashed || v.situation == Vessel.Situations.PRELAUNCH)) return false;
            int me = _session.MyId, pilot = _session.ControllerOf(v.id);
            if (v == FlightGlobals.ActiveVessel && (pilot == 0 || pilot == me)) return false; // my own ship is always mine to drive
            float now = Time.realtimeSinceStartup, free;
            bool busy = false;
            ReceivedInput ri;
            string why = null;
            if (pilot != 0 && _session.Inputs.TryGetValue(v.id, out ri) && !Idle(ref ri.Input)) { busy = true; why = "input thr=" + ri.Input.Throttle.ToString("F2") + " p=" + ri.Input.Pitch.ToString("F2") + " ws=" + ri.Input.WheelSteer.ToString("F2") + " wt=" + ri.Input.WheelThrottle.ToString("F2"); }
            ReceivedState rs;
            if (!busy && pilot != 0 && _session.States.TryGetValue(v.id, out rs) && rs.State.Surface
                && rs.State.Vx * rs.State.Vx + rs.State.Vy * rs.State.Vy + rs.State.Vz * rs.State.Vz > AnchorMoving * AnchorMoving) { busy = true; why = "pilot state moves"; }
            if (!busy)
            {
                var loaded = FlightGlobals.VesselsLoaded;
                for (int i = 0; i < loaded.Count && !busy; i++)
                {
                    var o = loaded[i];
                    if (o == v || o.packed) continue;
                    // horizontal speed only: a ship settling onto its wheels after loading drops at ~1 m/s (seen 2026-12-05: that released the anchor)
                    Vector3d hv = Vector3d.Exclude(o.upAxis, o.srf_velocity);
                    if ((o.CoMD - v.CoMD).sqrMagnitude < AnchorNear * AnchorNear && hv.sqrMagnitude > AnchorNearSpeed * AnchorNearSpeed) { busy = true; why = "near moving " + o.vesselName + " " + o.srf_velocity.magnitude.ToString("F1"); }
                }
            }
            if (busy) { if (now > _anchorLog) { _anchorLog = now + 2f; Debug.Log("[Conjunction] Anchor released: " + v.vesselName + " " + why); } _anchorFree[v.id] = now + AnchorHold; return false; }
            return !(_anchorFree.TryGetValue(v.id, out free) && now < free);
        }

        private static bool Idle(ref PilotInput c)
        {
            const float e = 0.01f;
            return Math.Abs(c.Throttle) < e && Math.Abs(c.Pitch) < e && Math.Abs(c.Yaw) < e && Math.Abs(c.Roll) < e && Math.Abs(c.X) < e
                && Math.Abs(c.Y) < e && Math.Abs(c.Z) < e && Math.Abs(c.WheelSteer) < e && Math.Abs(c.WheelThrottle) < e;
        }

        public bool SimulatedElsewhere(Vessel v)
        {
            if (v == null || !_session.InUniverse) return false;
            if (v != FlightGlobals.ActiveVessel && Ghosts.IsGhost(v.id)) return true; // M5: in another time, not physical here
            int me = _session.MyId, sim = _session.DelegateOf(v.id);
            if (sim != 0) return sim != me;
            int owner = _session.OwnerOf(v.id);
            return owner != 0 && owner != me;
        }

        /// <summary>Raised on the guest at the moment it takes its vessel back.</summary>
        public event Action<Guid> HandBack;

        // ---- after an undocking or a break-up: stay with the part of the ship that is mine ----
        private uint _homePart; private Guid _aboardId; private bool _aboard; private float _seekUntil; private int _inheritSim; private float _inheritUntil;

        private static bool HasPart(Vessel v, uint flightId)
        {
            if (v == null || !v.loaded) return false;
            for (int i = 0; i < v.parts.Count; i++) if (v.parts[i].flightID == flightId) return true;
            return false;
        }

        /// <summary>
        /// "Home" is the root part of the last vessel I was the pilot of. While I ride on someone else's vessel (after a
        /// docking) and that vessel loses my home part (undocking, break-up), I move to the piece that has it and fly that.
        /// Only on that event: switching the camera to look at another player's vessel never pulls me back.
        /// </summary>
        /// <summary>I asked the simulator for an EVA of this crew member: switch to the kerbal when it arrives here.</summary>
        /// <summary>The vessel I move to now came out of this player's simulation: hand it straight back if I become its pilot.</summary>
        public void Inherit(int simulator)
        {
            if (simulator == 0 || simulator == _session.MyId) return;
            _inheritSim = simulator; _inheritUntil = Time.realtimeSinceStartup + 5f;
        }

        public void ExpectEva(string crew) { _evaName = crew; _evaUntil = Time.realtimeSinceStartup + 20f; }
        private string _evaName; private float _evaUntil;

        private bool SeekEva(Vessel active, int activePilot, int activeSim, int me)
        {
            if (_evaName == null) return false;
            if (Time.realtimeSinceStartup > _evaUntil) { Debug.LogWarning("[Conjunction] EVA of " + _evaName + " did not arrive"); _evaName = null; return false; }
            var loaded = FlightGlobals.VesselsLoaded;
            for (int i = 0; i < loaded.Count; i++)
            {
                var v = loaded[i];
                if (v == active || !v.isEVA || _session.ControllerOf(v.id) != 0) continue;
                var crew = v.GetVesselCrew();
                if (crew.Count == 0 || crew[0].name != _evaName) continue;
                Debug.Log("[Conjunction] On EVA: switching to " + _evaName + " " + v.id.ToString("N").Substring(0, 8));
                // The kerbal was made in the simulator's physics: it stays simulated there (same path as an undocked piece).
                _inheritSim = activeSim != 0 ? activeSim : activePilot; if (_inheritSim == me) _inheritSim = 0; _inheritUntil = Time.realtimeSinceStartup + 5f;
                _evaName = null;
                FlightGlobals.ForceSetActiveVessel(v);
                return true;
            }
            return false;
        }

        private bool OwnedByMe(Vessel v)
        {
            string o = _session.OwnerNameOf(v.id);
            return o.Length == 0 || string.Equals(o, _session.MyName, StringComparison.OrdinalIgnoreCase);
        }

        private void StayWithMyParts(Vessel active, int activePilot, int activeSim, int me)
        {
            if ((_step % 5) != 0) return;
            if (SeekEva(active, activePilot, activeSim, me)) return;
            // On EVA I left my part on purpose: the EVA made by the simulator split a piece off "my" vessel, and the move back
            // to my ship pulled the guest off its own kerbal (scenario-eva 2026-12-07).
            if (active.isEVA) { _aboardId = active.id; _aboard = false; _seekUntil = 0; return; }
            // Flying a ship that is not mine (a docked pair under the other player's id): my home part stays the one from my own
            // ship, so that after undocking I go back to my half (2026-12-06: the pilot stayed on the other player's half).
            bool mineToFly = activePilot == me && OwnedByMe(active);
            if (activePilot == 0 || mineToFly || (activePilot == me && (_homePart == 0 || HasPart(active, _homePart))))
            {
                if (mineToFly && active.rootPart != null) _homePart = active.rootPart.flightID;
                _aboardId = active.id; _aboard = true; _seekUntil = 0;
                return;
            }
            if (_homePart == 0) return;
            bool aboard = HasPart(active, _homePart);
            // Left my part behind: on the same vessel (it split), or KSP put me on the other half of an undocking just now.
            if (_aboard && !aboard && (_aboardId == active.id || Time.realtimeSinceStartup - _undockAt < 3f)) _seekUntil = Time.realtimeSinceStartup + 15f;
            _aboardId = active.id; _aboard = aboard;
            if (aboard || Time.realtimeSinceStartup > _seekUntil) return;
            var loaded = FlightGlobals.VesselsLoaded;
            for (int i = 0; i < loaded.Count; i++)
            {
                var v = loaded[i];
                if (v == active || !HasPart(v, _homePart) || (_session.ControllerOf(v.id) != 0 && _session.ControllerOf(v.id) != me)) continue;
                Debug.Log("[Conjunction] The vessel I was riding no longer holds my part of it; moving to " + v.vesselName + " " + v.id.ToString("N").Substring(0, 8));
                Say.Show("Separated: you are flying " + v.vesselName, 5f);
                // If another machine was simulating the ship I rode, it simulates this piece too: keep it there.
                _inheritSim = activeSim != 0 ? activeSim : activePilot; if (_inheritSim == me) _inheritSim = 0; _inheritUntil = Time.realtimeSinceStartup + 5f;
                _seekUntil = 0;
                FlightGlobals.ForceSetActiveVessel(v);
                return;
            }
        }

        private void SendControls(Vessel active)
        {
            var c = FlightInputHandler.state;
            if (c == null) return;
            var input = new PilotInput { Vessel = active.id, Pitch = c.pitch, Yaw = c.yaw, Roll = c.roll, X = c.X, Y = c.Y, Z = c.Z, Throttle = c.mainThrottle, WheelSteer = c.wheelSteer, WheelThrottle = c.wheelThrottle };
            for (int i = 0; i < Groups.Length; i++) if (active.ActionGroups[Groups[i]]) input.Groups |= (uint)Groups[i];
            input.SasMode = (byte)active.Autopilot.Mode;
            input.UT = Planetarium.GetUniversalTime(); input.ServerUs = _session.Clock.ServerNowUs();
            EvaSync.Capture(active, ref input);
            _session.SendInput(ref input);
        }

        /// <summary>A vessel whose pilot handed it to me: make it a real physical vessel here and fly it with their controls.</summary>
        private void Simulate(Vessel v, Vessel active, double ut)
        {
            Authority a;
            if (!_authority.TryGetValue(v.id, out a) || a.Vessel != v)
            {
                if (a != null && a.Vessel != null) a.Vessel.OnFlyByWire -= a.Handler;
                a = new Authority { Vessel = v, Pilot = _session.ControllerOf(v.id) };
                Guid id = v.id;
                a.Handler = s => ApplyControls(id, s);
                v.OnFlyByWire += a.Handler;
                _authority[v.id] = a;
                // Stop treating it as a puppet. Colliders first, and physics only three steps later: KSP's list of
                // "parts of one vessel do not collide with each other" skips disabled colliders, so it has to be rebuilt
                // before the parts become physical, or the ship collides with itself and sheds parts.
                SetColliders(v, true);
                a.ReadyStep = _step + 3;
                // A puppet sat on rails where the surface mode leaves KSP's orbit idle: KSP unpacks it with a stale speed
                // (seen 2026-12-05: a parked plane taken over by the simulator was thrown 13 m up and lost 5 parts).
                // Keep the pilot's last velocity and give it to the parts once it is physical.
                ReceivedState ts;
                if (_session.States.TryGetValue(v.id, out ts) && ts.State.Surface && ts.State.Body >= 0 && ts.State.Body < FlightGlobals.Bodies.Count) // surface only, as at hand-back
                {
                    var tb = FlightGlobals.Bodies[ts.State.Body]; var tv = new Vector3d(ts.State.Vx, ts.State.Vy, ts.State.Vz);
                    a.FixSurface = ts.State.Surface; a.FixV = a.FixSurface ? FromBody(tb, tv) : FromFixed(tv); a.FixVel = true;
                }
                _puppets.Remove(v.id);
                if (v.isEVA) KerbalPose.Regrab(v, KerbalPose.LastFsm(v.id)); // its FSM here never saw the ladder its pilot's held
                Debug.Log("[Conjunction] Now simulating " + v.vesselName + " for player " + _session.ControllerOf(v.id));
            }
            if (_step < a.ReadyStep) return;
            SetSimRanges(v);
            // Never ahead of my own vessel: after a time jump mine is held on rails for a few steps, and a ship that turns
            // physical before it ends up one physics step (45 m in low orbit) away from where it belongs.
            // Anchor: a parked ship nobody is driving stays on rails (GoOffRails is refused while Anchored).
            if (v.packed && v != active && !active.packed && TimeWarp.CurrentRateIndex == 0 && !Anchored(v)) { CollisionManager.UpdateAllColliders(); v.GoOffRails(); }
            if (a.FixVel && !v.packed && ++a.VelSteps >= 2)
            {
                // One step after unpacking, so srf/obt velocities describe the unpacked ship; add the difference to every part.
                a.FixVel = false;
                Vector3d now = a.FixSurface ? v.srf_velocity : v.obt_velocity;
                Vector3 d = (Vector3)(a.FixV - now);
                for (int i = 0; i < v.parts.Count; i++) { var rb = v.parts[i].rb; if (rb != null) { rb.velocity += d; if (v.LandedOrSplashed) rb.angularVelocity = Vector3.zero; } }
                Debug.Log("[Conjunction] Take-over: " + v.vesselName + " keeps the pilot's speed (" + a.FixV.magnitude.ToString("F1") + " m/s, was " + now.magnitude.ToString("F1") + ")");
            }

            ReceivedInput ri;
            if (_session.Inputs.TryGetValue(v.id, out ri) && ri.Count != a.Seen)
            {
                a.Seen = ri.Count;
                EvaSync.Feed(v, ref ri.Input);
                int pilot = _session.ControllerOf(v.id);
                if (pilot != 0 && ri.Input.ServerUs != 0)
                {
                    PlayerClock pc;
                    if (!_clocks.TryGetValue(pilot, out pc)) { pc = new PlayerClock(); _clocks[pilot] = pc; }
                    FeedClock(pc, ri.Input.UT, ri.Input.ServerUs, ut);
                }
                for (int i = 0; i < Groups.Length; i++)
                {
                    bool want = (ri.Input.Groups & (uint)Groups[i]) != 0;
                    if (v.ActionGroups[Groups[i]] != want)
                    {
                        Debug.Log("[Conjunction] " + v.vesselName + ": pilot set " + Groups[i] + " " + (want ? "on" : "off"));
                        v.ActionGroups.SetGroup(Groups[i], want);
                    }
                }
                var mode = (VesselAutopilot.AutopilotMode)ri.Input.SasMode;
                if (v.Autopilot != null && v.Autopilot.Enabled && v.Autopilot.Mode != mode && v.Autopilot.CanSetMode(mode)) v.Autopilot.SetMode(mode);
            }
            SendState(v, active, ut, false);
        }

        // Runs inside KSP's control pipeline for the simulated vessel, replacing whatever input it had.
        private void ApplyControls(Guid id, FlightCtrlState s)
        {
            ReceivedInput ri;
            if (!_session.Inputs.TryGetValue(id, out ri)) return;
            bool stale = MonoClock.NowUs - ri.ArrivalUs > 1000000; // pilot went quiet: let go of the stick, keep the throttle
            var i = ri.Input;
            s.pitch = stale ? 0 : i.Pitch; s.yaw = stale ? 0 : i.Yaw; s.roll = stale ? 0 : i.Roll;
            s.X = stale ? 0 : i.X; s.Y = stale ? 0 : i.Y; s.Z = stale ? 0 : i.Z;
            s.wheelSteer = stale ? 0 : i.WheelSteer; s.wheelThrottle = stale ? 0 : i.WheelThrottle;
            s.mainThrottle = i.Throttle;
        }

        /// <summary>Give back vessels whose pilots took them back, and report ones that ceased to exist here (docked, destroyed).</summary>
        private void DropFinishedAuthority()
        {
            if (_authority.Count == 0) return;
            _scratch.Clear();
            foreach (var kv in _authority)
            {
                bool still = false;
                for (int i = 0; i < _mine.Count; i++) if (_mine[i] == kv.Value.Vessel) { still = true; break; }
                if (!still) _scratch.Add(kv.Key);
            }
            for (int i = 0; i < _scratch.Count; i++)
            {
                var a = _authority[_scratch[i]];
                _authority.Remove(_scratch[i]);
                EvaSync.Forget(_scratch[i]);
                if (a.Vessel != null) a.Vessel.OnFlyByWire -= a.Handler;
                if (FlightGlobals.FindVessel(_scratch[i]) == null && _session.DelegateOf(_scratch[i]) == _session.MyId)
                {
                    // It no longer exists in the one simulation that counts: it docked into another vessel or was destroyed.
                    Debug.Log("[Conjunction] Simulated vessel " + _scratch[i].ToString("N").Substring(0, 8) + " no longer exists here; telling everyone");
                    // If it docked into a ship here, its pilot now rides that ship and may still use its part buttons (undock).
                    if (a.Pilot != 0) _riders.Add(a.Pilot);
                    _session.SendVesselRemove(_scratch[i]);
                }
                else Debug.Log("[Conjunction] No longer simulating " + (a.Vessel != null ? a.Vessel.vesselName : _scratch[i].ToString()));
            }
        }

        public int SimulatedCount => _authority.Count;

        /// <summary>True when this client is the simulator of that vessel on its pilot's behalf.</summary>
        public bool Simulating(Guid id) { return _authority.ContainsKey(id); }

        // ---------------------------------------------------------------- receiving

        private void FeedClock(PlayerClock c, double theirUt, long serverUs, double utNow)
        {
            // (their UT when sampled + how long ago that was) - my UT now  =  their UT minus mine, right now.
            double latency = (_session.Clock.ServerNowUs() - serverUs) / 1000000.0;
            double sample = theirUt + latency - utNow;
            c.FedStep = _step;
            // For the decision to jump forward, unfiltered: when I run slower than they do the gap never holds still, and
            // the filtered estimate below keeps restarting (run of 2026-11-25: 60 s behind at 10 steps/s, never synced).
            if (sample > JumpGap) { c.AheadMin = c.AheadRun == 0 ? sample : Math.Min(c.AheadMin, sample); c.AheadRun++; }
            else c.AheadRun = 0;
            if (!c.Has) { c.Est = c.Offset = c.Ref = c.Slow = sample; c.Has = true; c.Outliers = 0; c.Samples = 1; return; }
            if (Math.Abs(sample - c.Est) > 0.25)
            {
                // A pause, a warp or a long hitch: accept the new offset at once instead of dragging the puppet for seconds.
                if (++c.Outliers >= 5) { c.Est = c.Offset = c.Ref = c.Slow = sample; c.Outliers = 0; c.Samples = 1; }
                return;
            }
            c.Outliers = 0;
            c.Est += (sample - c.Est) * 0.02;
            c.Samples++;
            c.Slow += (sample - c.Slow) * (c.Samples < 50 ? 1.0 / c.Samples : 0.005); // plain average first, then a slow follower
            double diff = c.Est - c.Offset;
            double step = Math.Abs(diff) > 0.005 ? Math.Abs(diff) * 0.02 : MaxOffsetStep;
            c.Offset += Math.Max(-step, Math.Min(step, diff));
        }

        /// <summary>Universe time on this client at which the given state was true.</summary>
        private double LocalTimeOf(ReceivedState rs, Puppet p, int player, double utNow)
        {
            PlayerClock c;
            if (!_clocks.TryGetValue(player, out c)) { c = new PlayerClock(); _clocks[player] = c; }
            if (rs.Count != p.SeenCount) { p.SeenCount = rs.Count; FeedClock(c, rs.State.UT, rs.State.ServerUs, utNow); }
            return rs.State.UT - c.Offset;
        }

        /// <summary>
        /// Keeps nearby players at (almost) the same universe time. A gap does not misplace anyone any more, but while
        /// it exists each player sees the other where their orbit was/will be at the viewer's own time, which goes wrong
        /// as soon as someone fires an engine. Two tools, and time never goes backwards:
        ///  - whoever is BEHIND by more than 0.25 s (up to 2 min) jumps forward, the same way on-rails warp moves a ship;
        ///  - whoever is AHEAD of a nearby player runs slower (down to half speed) until the other has caught up; the one
        ///    behind jumps forward only when the gap is more than 2 s.
        /// Gaps of more than 2 minutes are left alone: that is a deliberate warp, and syncing it is the player's call (M5).
        /// </summary>
        private void TimeSync(Vessel active, double utNow)
        {
            double ahead = 0, behind = 0; int aheadPlayer = 0; // largest gap to someone ahead of me / behind me
            // Every player whose clock I heard in the last two seconds: pilots of puppets (their states) and pilots whose
            // vessels I simulate (their inputs). A big gap needs only a few samples: when one side runs slow the gap keeps
            // drifting, the estimate keeps restarting and 25 clean samples never arrive (automated M4 run: 41 s apart, no sync).
            // The simulator's clock leads its bubble: pilots whose vessels I simulate follow me, I never jump or slow for them
            // (2026-12-05: slow simulator jumped 2.9 s every 3 s to catch its guest; one jump threw a 3 m docking gap to 145 m).
            _guestPilots.Clear();
            foreach (var a in _authority.Values) if (a.Pilot != 0) _guestPilots.Add(a.Pilot);
            foreach (var kv in _clocks)
            {
                var c = kv.Value; int who = kv.Key;
                if (!c.Has || _step - c.FedStep > 100) continue;
                if (_guestPilots.Contains(who)) continue;
                if (c.AheadRun >= 5) { if (c.AheadMin > ahead) { ahead = c.AheadMin; aheadPlayer = who; } continue; }
                if (c.Samples < 5) continue;
                // Another time group (M5): their ship is a ghost here; neither slow down nor jump for it (2026-12-05: the ahead
                // player ran at half speed for a guest 25 h behind).
                if (Math.Abs(c.Est) > Ghosts.GroupGapS) continue;
                // Est follows a drifting gap within a fraction of a second; Slow is too slow for a machine that keeps falling behind.
                if (c.Est > ahead) { ahead = c.Est; aheadPlayer = who; }
                if (c.Est < behind) behind = c.Est;
            }
            TimeGap = ahead > -behind ? ahead : behind;

            bool normalTime = TimeWarp.CurrentRateIndex == 0 && !FlightDriver.Pause;
            // A jump puts my ship on rails for a moment (no thrust, rotation lost), so it is only for real gaps: a pause, a
            // loading hitch, a warp. Small and drifting gaps are closed by the side that is AHEAD running slower (below).
            if (normalTime && ahead > JumpGap && ahead <= 120 && Time.realtimeSinceStartup > _nextJump && CanJumpLogged(active, ahead))
            {
                _nextJump = Time.realtimeSinceStartup + 3f;
                JumpForward(active, utNow + ahead, aheadPlayer);
                return;
            }
            // Someone near me is behind: run slower, down to half speed, so a machine that cannot keep 50 physics steps a
            // second is not thrown forward every few seconds (2026-12-04: both instances starved, a jump every 3 s, the
            // pilot's ship on rails half the time). 0.5 s behind = half speed; beyond what that can hold, they jump.
            // Only for drift (up to JumpGap): a bigger gap is theirs to jump, and when they cannot (flying) it stays as it is.
            // Slowing for it ran the player ahead at half speed for minutes, and the changing clock rate made their plane
            // snap ~70 m forward every 2 s (2026-12-07 playtest, 60 s gap, #12).
            if (normalTime && behind < -0.02 && behind >= -JumpGap)
            {
                Time.timeScale = Mathf.Clamp(1f + (float)(behind + 0.02), 0.5f, 1f);
                _scaledTime = true;
            }
            else if (_scaledTime)
            {
                if (normalTime) Time.timeScale = 1f;
                _scaledTime = false;
            }
        }

        private readonly HashSet<int> _guestPilots = new HashSet<int>();
        private string _jumpRefused;
        private bool CanJumpLogged(Vessel a, double seconds)
        {
            string why = JumpRefusal(a, seconds);
            if (why != _jumpRefused && why != null) Debug.Log("[Conjunction] Time sync held: " + why + " (" + seconds.ToString("F1") + " s behind; the player ahead runs slower meanwhile)");
            _jumpRefused = why;
            return why == null;
        }

        /// <summary>
        /// May my ship skip <paramref name="seconds"/> on rails (a time sync)? It moves with no control for that long, so
        /// only when nothing can go wrong (2026-12-06: a lander near a base 90 s ahead must not be warped into the
        /// ground): standing still on the ground, or coasting (no engine running) on a path that stays clear of the atmosphere
        /// and of the terrain, with a margin, for the whole jump. Otherwise null is not returned: the reason is.
        /// </summary>
        public static string JumpRefusal(Vessel a, double seconds)
        {
            if (a.LandedOrSplashed || a.situation == Vessel.Situations.PRELAUNCH)
                return a.id != _stillId || Time.realtimeSinceStartup - _stillSince < SettleTime ? "still settling on the ground" : null; // fixed to the ground: only the clock moves
            if (a.situation != Vessel.Situations.ORBITING && a.situation != Vessel.Situations.ESCAPING) return "flying or falling";
            var body = a.mainBody;
            if (a.altitude <= body.atmosphereDepth) return "in the atmosphere";
            if (EnginesRunning(a)) return "an engine is running";
            // The path for the whole jump: above the atmosphere and at least 500 m over the terrain under it.
            double now = Planetarium.GetUniversalTime(), span = Math.Max(1.0, seconds);
            int n = (int)Math.Min(400, Math.Max(10, span / 2));
            double spin = body.rotates && body.rotationPeriod > 0 ? 360.0 / body.rotationPeriod : 0;
            for (int i = 1; i <= n; i++)
            {
                double t = span * i / n;
                Vector3d pos = a.orbit.getPositionAtUT(now + t);
                double alt = body.GetAltitude(pos);
                if (alt <= body.atmosphereDepth) return "its path enters the atmosphere";
                if (body.pqsController != null && alt < body.pqsController.radiusMax - body.Radius + 500)
                {
                    double lat = body.GetLatitude(pos), lon = body.GetLongitude(pos) - spin * t;
                    double ground = body.TerrainAltitude(lat, lon, false);
                    if (alt - ground < 500) return "its path passes " + Math.Max(0, alt - ground).ToString("F0") + " m over the ground";
                }
            }
            return null;
        }

        // Settled = landed, under 0.2 m/s, hardly turning and no part moving against the rest (legs, suspension, wheels)
        // for SettleTime without a break (2026-12-06: a lander on suspension legs is "landed" the moment it touches).
        private const float SettleTime = 3f;
        private static Guid _stillId; private static float _stillSince;
        private static void TrackSettle(Vessel a)
        {
            float now = Time.realtimeSinceStartup;
            bool still = (a.LandedOrSplashed || a.situation == Vessel.Situations.PRELAUNCH) && a.srfSpeed < 0.2 && a.angularVelocity.magnitude < 0.05f;
            if (still && !a.packed)
            {
                Vector3 vv = a.rb_velocity;
                for (int i = 0; i < a.parts.Count && still; i++) { var rb = a.parts[i].rb; if (rb != null && (rb.velocity - vv).sqrMagnitude > 0.01f) still = false; }
            }
            if (a.id != _stillId) { _stillId = a.id; _stillSince = float.MaxValue; }
            if (!still) _stillSince = float.MaxValue;
            else if (_stillSince == float.MaxValue) _stillSince = now;
        }

        public static bool CanJump(Vessel a, double seconds) { return JumpRefusal(a, seconds) == null; }

        private static bool EnginesRunning(Vessel a)
        {
            if (a.isEVA) return false;
            for (int i = 0; i < a.parts.Count; i++)
            {
                var ms = a.parts[i].Modules;
                for (int k = 0; k < ms.Count; k++) { var e = ms[k] as ModuleEngines; if (e != null && e.EngineIgnited && e.finalThrust > 0.01f) return true; }
            }
            return false;
        }

        public void JumpForward(Vessel active, double targetUt, int toPlayer)
        {
            double by = targetUt - Planetarium.GetUniversalTime();
            if (by <= 0) return;
            // Like stock on-rails warp: put what I am simulating on rails, move the clock, let the orbits place everything.
            OrbitPhysicsManager.HoldVesselUnpack(3);
            // Ships I simulate for other pilots must keep their exact place next to mine. Left to their own orbits they came
            // out one physics step apart along the track (automated run: 0.6 s jump, guest's ship shifted 43 m).
            _jumpRel.Clear();
            foreach (var kv in _authority)
            {
                var sv = kv.Value.Vessel;
                if (sv == null || sv == active || !sv.loaded || sv.packed || sv.mainBody != active.mainBody) continue;
                _jumpRel.Add(new JumpRel { V = sv, P = ToFixed(sv.CoMD - active.CoMD), Vel = ToFixed(sv.obt_velocity - active.obt_velocity) });
            }
            var loaded = FlightGlobals.VesselsLoaded;
            for (int i = 0; i < loaded.Count; i++)
                if (!loaded[i].packed && !loaded[i].LandedOrSplashed && loaded[i].situation != Vessel.Situations.PRELAUNCH) loaded[i].GoOnRails();
            Planetarium.SetUniversalTime(targetUt);
            for (int i = 0; i < loaded.Count; i++)
                if (loaded[i].packed && loaded[i].orbitDriver != null && loaded[i].orbitDriver.updateMode == OrbitDriver.UpdateMode.UPDATE) loaded[i].orbitDriver.updateFromParameters();
            if (active.packed && active.orbitDriver != null)
                for (int i = 0; i < _jumpRel.Count; i++)
                {
                    var r = _jumpRel[i]; var o = active.orbitDriver.orbit;
                    r.V.orbitDriver.orbit.UpdateFromStateVectors(o.getRelativePositionAtUT(targetUt) + FromFixed(r.P).xzy,
                                                                 o.getOrbitalVelocityAtUT(targetUt) + FromFixed(r.Vel).xzy, active.mainBody, targetUt);
                    r.V.orbitDriver.updateFromParameters();
                }
            _jumpRel.Clear();
            foreach (var c in _clocks.Values) { c.Has = false; c.AheadRun = 0; } // measure the gap afresh
            // My ship just moved kilometres along its orbit but the puppets are still where they were. Until they have
            // been placed again, nothing may be measured relative to them (test 3: one 7.3 km relative vector got out).
            foreach (var p in _puppets.Values) { p.Placed = false; p.DCount = 0; }
            _quietUntilStep = _step + 5;
            // My own clock entry measures the simulator of my ship (its states come under my id): name that player.
            if (toPlayer == _session.MyId && _session.DelegateOf(active.id) != 0) toPlayer = _session.DelegateOf(active.id);
            PlayerInfo info; _session.Players.TryGetValue(toPlayer, out info);
            string msg = "Time synced forward " + by.ToString("F1") + " s to " + (info != null ? info.Name : "player " + toPlayer);
            Debug.Log("[Conjunction] " + msg + " (UT " + targetUt.ToString("F2") + ")");
            Say.Show(msg, 4f);
        }

        // Own history (bubble.md "Relative to own history"): my active vessel's surface state each physics step, stamped
        // exactly as SendState stamps it. A nearby surface ship's state at UT u is compared with MY state at the same u:
        // the gap between us is then exact whatever bias the stamp or clock carries (it is the same on both sides), and
        // the drawn error scales with our RELATIVE velocity and acceleration, not with how fast we both fly.
        private struct OwnSample { public double UT, Lat, Lon, Alt; public Vector3d Vel; }
        private readonly List<OwnSample> _own = new List<OwnSample>();
        private Guid _ownId; private int _ownBody = -1;
        private const double OwnSpan = 5.0;
        private const double OwnRange = 200000.0; // every loaded ship; only a broken state is further

        private void RecordOwn(Vessel a, double ut, bool following)
        {
            if (following || !IsSurface(a) || a.id != _ownId || a.mainBody.flightGlobalsIndex != _ownBody) { _own.Clear(); _ownId = a.id; _ownBody = a.mainBody.flightGlobalsIndex; if (following || !IsSurface(a)) return; }
            var body = a.mainBody; Vector3d root = a.vesselTransform.position;
            var s = new OwnSample { UT = ut - TimeWarp.fixedDeltaTime, Lat = body.GetLatitude(root), Lon = body.GetLongitude(root), Alt = body.GetAltitude(root), Vel = ToBody(body, a.srf_velocity) };
            if (_own.Count > 0 && s.UT <= _own[_own.Count - 1].UT) _own.Clear(); // time never runs back; a revert or a jump: start again
            _own.Add(s);
            int drop = 0; while (drop < _own.Count && _own[drop].UT < s.UT - OwnSpan) drop++;
            if (drop > 0) _own.RemoveRange(0, drop);
        }

        /// <summary>My own surface state at UT u, from the history (linear between physics steps; up to one step beyond the newest).</summary>
        private bool OwnAt(double u, out OwnSample o)
        {
            o = default(OwnSample);
            int n = _own.Count; if (n == 0) return false;
            var last = _own[n - 1];
            double dt = TimeWarp.fixedDeltaTime;
            if (u > last.UT) { if (u - last.UT > dt * 1.01) return false; o = last; double k = u - last.UT; o.UT = u; return Shift(ref o, k); }
            if (u < _own[0].UT) return false;
            int lo = 0, hi = n - 1;
            while (hi - lo > 1) { int mid = (lo + hi) / 2; if (_own[mid].UT <= u) lo = mid; else hi = mid; }
            var A = _own[lo]; var B = _own[hi];
            double span = B.UT - A.UT, t = span > 1e-9 ? (u - A.UT) / span : 0;
            if (t < 0) t = 0; else if (t > 1) t = 1;
            double dLon = B.Lon - A.Lon; if (dLon > 180) dLon -= 360; else if (dLon < -180) dLon += 360;
            o = new OwnSample { UT = u, Lat = A.Lat + (B.Lat - A.Lat) * t, Lon = A.Lon + dLon * t, Alt = A.Alt + (B.Alt - A.Alt) * t, Vel = A.Vel + (B.Vel - A.Vel) * t };
            return true;
        }
        private bool Shift(ref OwnSample o, double k)
        {
            if (k <= 0) return true;
            var body = FlightGlobals.Bodies[_ownBody];
            Vector3d w = body.GetWorldSurfacePosition(o.Lat, o.Lon, o.Alt) + FromBody(body, o.Vel) * k;
            o.Lat = body.GetLatitude(w); o.Lon = body.GetLongitude(w); o.Alt = body.GetAltitude(w);
            return true;
        }

        private void PlacePuppet(Vessel v, Vessel active, double utNow, bool relativePass, bool self)
        {
            ReceivedState rs;
            if (!_session.States.TryGetValue(v.id, out rs)) return;
            long notBefore;
            if (_ignoreBefore.TryGetValue(v.id, out notBefore))
            {
                if (rs.ArrivalServerUs < notBefore) return;
                _ignoreBefore.Remove(v.id);
            }
            var st = rs.State;
            if (st.Body < 0 || st.Body >= FlightGlobals.Bodies.Count) return;

            // Near me, on the surface, with my own history covering their stamp: placed against my own history instead of an anchor.
            OwnSample mine = default(OwnSample);
            bool ownRel = !self && st.Surface && !Following && st.Body == _ownBody && active.id == _ownId && OwnAt(st.UT, out mine)
                && (FlightGlobals.Bodies[st.Body].GetWorldSurfacePosition(st.Px, st.Py, st.Pz) - FlightGlobals.Bodies[st.Body].GetWorldSurfacePosition(mine.Lat, mine.Lon, mine.Alt)).sqrMagnitude < OwnRange * OwnRange;
            // Relative only when the anchor is something this client has in front of it.
            Vessel anchorVessel = null; Puppet anchorPuppet = null;
            if (st.HasAnchor && !ownRel)
            {
                if (!self && st.Anchor == active.id && IsSurface(active) == st.Surface && !Following) anchorVessel = active;
                else if (_puppets.TryGetValue(st.Anchor, out anchorPuppet) && anchorPuppet.Placed && anchorPuppet.Surface == st.Surface && !anchorPuppet.Relative) { }
                else anchorPuppet = null;
            }
            // A relative vector longer than physics range cannot be right (the sender would not have the anchor loaded).
            if ((anchorVessel != null || anchorPuppet != null) && st.Rx * st.Rx + st.Ry * st.Ry + st.Rz * st.Rz > 3000.0 * 3000.0) { anchorVessel = null; anchorPuppet = null; }
            bool relative = anchorVessel != null || anchorPuppet != null;
            if (relative != relativePass) return;

            Puppet p;
            bool isNew = !_puppets.TryGetValue(v.id, out p);
            if (isNew) { p = new Puppet { Id = v.id }; _puppets[v.id] = p; }
            Vector3d before = (Vector3d)v.vesselTransform.position - (Vector3d)active.vesselTransform.position;
            // Right after loading, KSP has not computed the centre of mass yet.
            Vector3 localCoM = v.localCoM;
            if (float.IsNaN(localCoM.x) || float.IsNaN(localCoM.y) || float.IsNaN(localCoM.z) || localCoM.sqrMagnitude > 1e6f) localCoM = Vector3.zero;

            // Should not happen any more (GoOffRails is refused for vessels simulated elsewhere): log it when it does.
            if (!v.packed) { if ((_repacks++ % 200) == 0) Debug.LogWarning("[Conjunction] Puppet " + v.vesselName + " was unpacked; packing it again (" + _repacks + ")"); v.GoOnRails(); }
            if (!self && p.Ghosted != v.rootPart) { SetColliders(v, false); p.Ghosted = v.rootPart; }
            var body = FlightGlobals.Bodies[st.Body];
            double stateUt = LocalTimeOf(rs, p, _session.OwnerOf(v.id), utNow);
            double age = utNow - stateUt;
            // In the same present (clocks within a second, TimeSync keeps them there) a surface ship is drawn where it is at
            // MY universe time, like the orbit branch: their UT stamp against mine. The clock-offset estimate carried
            // 20-40 ms of error, and a 900 m/s plane in formation was drawn 17-32 m behind where its pilot had it at the
            // same UT (measured against the pilot's own lat/lon/alt, 2026-12-07, no network lag).
            if (st.Surface && !relative && Math.Abs(utNow - st.UT) < 1.0) age = utNow - st.UT;
            if (age < -1) age = -1; else if (age > 2) age = 2; // never extrapolate far on bad data
            bool surface = st.Surface;

            // attitude
            Vector3 fwd = (Vector3)FromAxes(surface, body, new Vector3d(st.Fx, st.Fy, st.Fz));
            Vector3 up = (Vector3)FromAxes(surface, body, new Vector3d(st.Ux, st.Uy, st.Uz));
            if (fwd.sqrMagnitude < 1e-6f || up.sqrMagnitude < 1e-6f) return;
            Quaternion rot = Quaternion.LookRotation(fwd, up);

            Vector3d root, vel;
            if (relative)
            {
                Vector3d anchorPos = anchorVessel != null ? (Vector3d)anchorVessel.vesselTransform.position : anchorPuppet.PosNow;
                Vector3d anchorVel = anchorVessel != null ? (surface ? anchorVessel.srf_velocity : anchorVessel.obt_velocity) : anchorPuppet.Vel;
                var relVel = new Vector3d(st.RVx, st.RVy, st.RVz);
                root = anchorPos + FromAxes(surface, body, new Vector3d(st.Rx, st.Ry, st.Rz) + relVel * age);
                // Relative surface placement trailed by two steps of the pair's own motion (measured as above, 1.9 steps
                // with the stamp fixed): carried forward by them here. Orbital relative placement measured right.
                if (surface) root += anchorVel * (2 * TimeWarp.fixedDeltaTime);
                vel = anchorVel + FromAxes(surface, body, relVel);
            }
            else if (ownRel)
            {
                // Their root minus mine at the same stamp, carried forward by our relative velocity to my newest stamp
                // (this step, one step back, as SendState stamps), then added to where I am. Stamp and clock bias cancel.
                Vector3d gap = body.GetWorldSurfacePosition(st.Px, st.Py, st.Pz) - body.GetWorldSurfacePosition(mine.Lat, mine.Lon, mine.Alt);
                Vector3d relVel = FromBody(body, new Vector3d(st.Vx, st.Vy, st.Vz) - mine.Vel);
                double since = (utNow - TimeWarp.fixedDeltaTime) - st.UT;
                if (since < 0) since = 0; else if (since > 2) since = 2;
                root = (Vector3d)active.vesselTransform.position + gap + relVel * since;
                vel = active.srf_velocity + relVel;
                age = since;
            }
            else if (surface)
            {
                vel = FromBody(body, new Vector3d(st.Vx, st.Vy, st.Vz));
                root = body.GetWorldSurfacePosition(st.Px, st.Py, st.Pz) + vel * age;
            }
            else
            {
                // Absolute and orbital: hand KSP the orbit, stamped with THEIR universe time, and let it show where that
                // orbit is at MY universe time. Do not shift the epoch by the gap between our clocks: a vessel 200 m from
                // me in the save is 200 m from me at any one universe time, but (gap x 2.2 km/s) away "right now".
                // (Test 2: a 4.98 s gap put the other ship 11.3 km away.)
                // Worked out on a scratch orbit first: a degenerate state (no velocity, a wreck's last frame) gives a NaN orbit,
                // which KSP answers by deleting the vessel and, on the way, crediting escape milestones (seen 2026-12-06).
                var scratch = new Orbit();
                scratch.UpdateFromFixedVectors(new Vector3d(st.Px, st.Py, st.Pz), new Vector3d(st.Vx, st.Vy, st.Vz), body, st.UT);
                Vector3d com = scratch.getPositionAtUT(utNow);
                vel = scratch.getOrbitalVelocityAtUT(utNow).xzy;
                if (!Finite(com) || !Finite(vel))
                {
                    if (Time.realtimeSinceStartup > p.NextDiag) { p.NextDiag = Time.realtimeSinceStartup + 5f; Debug.LogWarning("[Conjunction] Skipped an unusable orbit for " + v.vesselName + " " + v.id.ToString("N").Substring(0, 8) + " (state P=" + st.Px.ToString("F0") + "," + st.Py.ToString("F0") + "," + st.Pz.ToString("F0") + " V=" + st.Vx.ToString("F1") + "," + st.Vy.ToString("F1") + "," + st.Vz.ToString("F1") + ")"); }
                    return;
                }
                v.orbitDriver.orbit.UpdateFromFixedVectors(new Vector3d(st.Px, st.Py, st.Pz), new Vector3d(st.Vx, st.Vy, st.Vz), body, st.UT);
                root = com - (Vector3d)(rot * localCoM);
            }

            if (!Finite(root) || !Finite(vel)) return; // a broken state: keep the last good placement
            // A ship in my bubble does not move kilometres in one step: such a state was sent from a broken frame (a vessel
            // just unpacked, 2026-12-06: drawn 585 km away). Keep the last placement; a few in a row = a real move, take it.
            double jumpBy = Math.Abs((root - (Vector3d)active.vesselTransform.position).magnitude - p.Distance);
            if (p.Placed && !self && !isNew && jumpBy > MaxStepJump && p.Refused < 10)
            {
                p.Refused++;
                if (Time.realtimeSinceStartup > p.NextDiag) { p.NextDiag = Time.realtimeSinceStartup + 1f; Debug.LogWarning("[Conjunction] Refused a state that would move " + v.vesselName + " " + v.id.ToString("N").Substring(0, 8) + " by " + jumpBy.ToString("F0") + " m in one step (" + p.Refused + " in a row)"); }
                return;
            }
            p.Refused = 0;
            // Keep KSP's own bookkeeping in step with where we put the vessel.
            v.Landed = (st.Flags & VesselState.FlagLanded) != 0;
            v.Splashed = (st.Flags & VesselState.FlagSplashed) != 0;
            if (surface)
            {
                if (v.orbitDriver.updateMode != OrbitDriver.UpdateMode.IDLE) v.orbitDriver.SetOrbitMode(OrbitDriver.UpdateMode.IDLE);
                // From where it is drawn after this step (root + lead, below): KSP re-places a packed surface vessel from these,
                // so set from root alone it was shown one step behind (16.5 m at 820 m/s, dense trace 2026-12-07).
                Vector3d shown = self ? root : root + vel * TimeWarp.fixedDeltaTime; // vel: surface velocity, so one step on in the body's frame
                v.latitude = body.GetLatitude(shown); v.longitude = body.GetLongitude(shown); v.altitude = body.GetAltitude(shown);
            }
            else
            {
                if (v.orbitDriver.updateMode != OrbitDriver.UpdateMode.UPDATE) v.orbitDriver.SetOrbitMode(OrbitDriver.UpdateMode.UPDATE);
                if (relative)
                {
                    Vector3d com = root + (Vector3d)(rot * localCoM);
                    v.orbitDriver.orbit.UpdateFromStateVectors((com - body.position).xzy, vel.xzy, body, utNow);
                }
            }
            v.srfRelRotation = Quaternion.Inverse(body.bodyTransform.rotation) * rot;

            // My own vessel is about to be moved by this physics step; the puppet is kinematic and is not.
            // Lead it by one step so both are drawn at the same instant.
            Vector3d myVel = self ? vel : (surface ? active.srf_velocity : active.obt_velocity);
            Vector3d lead = self ? Vector3d.zero : (active.rb_velocityD + (vel - myVel)) * TimeWarp.fixedDeltaTime;
            // Krakensbane (above ~750 m/s) shifts everything off-rails-free, packed puppets included, back by its frame velocity
            // each step while my rigidbody keeps its reduced velocity: without this the puppet was drawn one step behind
            // (16 m at 800 m/s, dense trace 2026-12-07). Surface only: an orbital puppet is re-placed from its orbit.
            if (!self && surface) lead += Krakensbane.GetFrameVelocity() * TimeWarp.fixedDeltaTime;
            if (!Finite(root) || !Finite(lead) || !Finite(vel)) return; // never hand KSP a NaN position
            v.SetRotation(rot);
            v.SetPosition(root + lead);

            // Diagnostics: the first placement of a puppet, and any single-step move of more than 100 m.
            Vector3d after = root - (Vector3d)active.vesselTransform.position;
            bool jump = p.Placed && !self && Math.Abs(after.magnitude - p.Distance) > 50; // distance to me changed by > 50 m in one step
            if (isNew || (jump && Time.realtimeSinceStartup > p.NextDiag))
            {
                p.NextDiag = Time.realtimeSinceStartup + 1f;
                PlayerClock dc; _clocks.TryGetValue(_session.OwnerOf(v.id), out dc);
                Debug.Log("[Conjunction] " + (isNew ? "Now following " : "JUMP ") + v.vesselName + " " + v.id.ToString("N").Substring(0, 8) + " player " + _session.ControllerOf(v.id)
                    + " mode=" + (relative ? "relative" : ownRel ? "own-history" : "absolute") + (surface ? "/surface" : "/orbit") + " dist before=" + before.magnitude.ToString("F1") + " after=" + after.magnitude.ToString("F1")
                    + " lead=" + lead.magnitude.ToString("F2") + " age=" + (age * 1000).ToString("F0") + "ms offset=" + (dc != null ? dc.Offset.ToString("F3") : "?") + " est=" + (dc != null ? dc.Est.ToString("F3") : "?")
                    + " states=" + rs.Count + " localCoM=" + v.localCoM.magnitude.ToString("F1") + " parts=" + v.parts.Count + " packed=" + v.packed + " sit=" + v.situation + " myUT=" + utNow.ToString("F2") + " theirUT=" + st.UT.ToString("F2"));
            }

            p.PosNow = root; p.Vel = vel; p.Surface = surface; p.Relative = relative; p.Placed = true; p.Age = age;
            ShowEngines(v, st);
            KerbalPose.Show(v, st, utNow - st.UT);
            if (!self) { KeepCool(v); Measure(p, root - (Vector3d)active.vesselTransform.position, rs); }
        }

        /// <summary>
        /// Another player's ship is never destroyed by heat on my PC: its pilot's game decides (one authority). Without this my
        /// game overheated the drawn copy on its own at ~1 km/s (packed parts still run thermal), the pilot's next snapshot
        /// re-created it, and it was drawn re-placed every 5 s: the 20-36 cm "blips" (dense trace 2026-12-08). Cap at 90 %.
        /// </summary>
        private static void KeepCool(Vessel v)
        {
            var ps = v.parts;
            for (int i = 0; i < ps.Count; i++)
            {
                var pt = ps[i]; if (pt == null) continue;
                if (pt.temperature > pt.maxTemp * 0.9) pt.temperature = pt.maxTemp * 0.9;
                if (pt.skinTemperature > pt.skinMaxTemp * 0.9) pt.skinTemperature = pt.skinMaxTemp * 0.9;
            }
        }

        /// <summary>Live orbit for a remote vessel that is out of physics range: keeps the map view current.</summary>
        /// <summary>Seconds to carry an unloaded ship's last state forward: its age in my time when we share the present (0-3 s,
        /// network delay: formation test under 100-200 ms lag, 2026-12-07, a 500 m/s plane drawn 200 m behind where its pilot
        /// had it), 0 when our clocks are apart (#15: never move a ship along a path its pilot has not flown yet).</summary>
        // Real seconds since the state was true (server clock), not my UT minus theirs: with their clock ahead of mine that was
        // negative, so nothing was reckoned and an unloaded plane sat ~100 m behind (seen at 550 m/s on launch-bubble release, 2026-12-07).
        private double Reckon(VesselState st) { double a = (_session.Clock.ServerNowUs() - st.ServerUs) / 1000000.0; return a > 0 && a <= MaxReckon ? a : 0; }
        private const double MaxReckon = 3;

        /// <summary>#15 (2026-12-07): a copy just re-created from a snapshot carries its pilot's orbit, which at my time can be a
        /// minute down a ballistic arc (seen: a plane at 2.9 km drawn at -48 km right after its 5-second snapshot update).
        /// Placed from the latest state at once instead of at the next 25-step pass.</summary>
        public void PlaceUnloadedNow(Guid id)
        {
            var v = FlightGlobals.FindVessel(id);
            if (v == null || v.loaded) return;
            // Far copies only: a ship added near mine (an undocked half) is placed by the puppet code once it loads. Placing
            // it here, the moment it was added, gave it a NaN orbit once and stock removed it (dock20 2026-12-07).
            var a = FlightGlobals.ActiveVessel;
            if (a != null && a.mainBody == v.mainBody && (a.GetWorldPos3D() - v.GetWorldPos3D()).sqrMagnitude < 25e6) return;
            UpdateUnloadedOrbit(v, Planetarium.GetUniversalTime());
        }

        private void UpdateUnloadedOrbit(Vessel v, double utNow)
        {
            ReceivedState rs;
            if (!_session.States.TryGetValue(v.id, out rs) || v.orbitDriver == null) return;
            var st = rs.State;
            if (st.Body < 0 || st.Body >= FlightGlobals.Bodies.Count) return;
            double latency = (_session.Clock.ServerNowUs() - st.ServerUs) / 1000000.0;
            if (latency > 5) return; // stale
            // No clock sample here: this ship is far away, and a clock heard here made a player in orbit jump forward
            // with every warp of a player in the atmosphere on the other side of Kerbin (2026-12-07 playtest, #16).
            // Auto sync is only for ships within physics range (puppets, FeedUnloadedClock).
            var body = FlightGlobals.Bodies[st.Body];
            if ((st.Flags & (VesselState.FlagLanded | VesselState.FlagSplashed)) != 0) return; // parked: its spot is right as it is
            // Coasting above the atmosphere: its orbit at my time is where it really is. Flying in the air or under thrust:
            // only where its pilot last saw it is real. Moving that along a ballistic arc by the gap between our clocks drew
            // a plane 2 min behind me falling through Kerbin (#15). Placed at its last real spot, with my UT as epoch.
            bool coasting = !st.Surface && (st.Flags & VesselState.FlagEngines) == 0
                            && (!body.atmosphere || new Vector3d(st.Px, st.Py, st.Pz).magnitude - body.Radius > body.atmosphereDepth);
            // A state with no real position (a just-split half's first state) gave KSP a NaN orbit, and stock removed the
            // ship, reported as gone: the guest lost its own undocked half (dock20 2026-12-07).
            if (!Sane(new Vector3d(st.Px, st.Py, st.Pz), new Vector3d(st.Vx, st.Vy, st.Vz), body, st.Surface)) return;
            if (coasting) { v.orbitDriver.orbit.UpdateFromFixedVectors(new Vector3d(st.Px, st.Py, st.Pz), new Vector3d(st.Vx, st.Vy, st.Vz), body, st.UT); return; }
            if (st.Surface)
            {
                Vector3d sv = FromBody(body, new Vector3d(st.Vx, st.Vy, st.Vz));
                Vector3d pos = body.GetWorldSurfacePosition(st.Px, st.Py, st.Pz) + sv * Reckon(st);
                Vector3d vel = sv + body.getRFrmVel(pos);
                if (!Finite(pos) || !Finite(vel)) return;
                if (v.orbitDriver.updateMode != OrbitDriver.UpdateMode.UPDATE) v.orbitDriver.SetOrbitMode(OrbitDriver.UpdateMode.UPDATE);
                v.orbitDriver.orbit.UpdateFromStateVectors((pos - body.position).xzy, vel.xzy, body, utNow);
            }
            else
            {
                var scratch = new Orbit();
                scratch.UpdateFromFixedVectors(new Vector3d(st.Px, st.Py, st.Pz), new Vector3d(st.Vx, st.Vy, st.Vz), body, st.UT);
                double at = st.UT + Reckon(st);
                Vector3d p = scratch.getRelativePositionAtUT(at), w = scratch.getOrbitalVelocityAtUT(at);
                if (!Finite(p) || !Finite(w)) return;
                v.orbitDriver.orbit.UpdateFromStateVectors(p, w, body, utNow);
            }
            v.orbitDriver.updateFromParameters();
        }

        // ---------------------------------------------------------------- vessel ranges

        // Never unpack (stays kinematic), and never let KSP delete it for being "on rails in atmosphere":
        // that rule compares against the pack distance, so the pack distance is made effectively infinite.
        // A vessel I simulate for someone else stays physical out to SimPack (stock packs at 350 m in orbit): a chain of
        // guests can reach further from my own ship than that. Load distance stays stock (2.25 km).
        private void SetSimRanges(Vessel v)
        {
            if (v.vesselRanges != null && v.vesselRanges.orbit.pack == SimPack) return;
            var r = new VesselRanges(PhysicsGlobals.Instance.VesselRangesDefault);
            foreach (var s in new[] { r.prelaunch, r.landed, r.splashed, r.flying, r.subOrbital, r.orbit, r.escaping })
            { s.pack = Math.Max(s.pack, Math.Min(SimPack, s.load - 100f)); s.unpack = Math.Max(s.unpack, s.pack - 50f); }
            r.orbit.pack = SimPack; r.orbit.unpack = SimPack - 50f;
            v.vesselRanges = r;
            _rangesChanged.Add(v.id);
        }

        private void SetPuppetRanges(Vessel v)
        {
            // Check the vessel itself, not a list of ids: a reload or replacement makes a NEW Vessel object with default
            // ranges under the same id. (Found by the first automated run: KSP unpacked the puppet and we re-packed it
            // every single frame, 1200 times a minute.)
            if (v.vesselRanges != null && v.vesselRanges.orbit.unpack == 0f && v.vesselRanges.orbit.pack > 1e14f) return;
            var r = new VesselRanges(PhysicsGlobals.Instance.VesselRangesDefault);
            foreach (var s in new[] { r.prelaunch, r.landed, r.splashed, r.flying, r.subOrbital, r.orbit, r.escaping }) { s.unpack = 0f; s.pack = 1e15f; }
            v.vesselRanges = r;
            _rangesChanged.Add(v.id);
        }

        // Until M4 a puppet is kinematic: touching it would be a collision with an immovable object that the other
        // player never feels. So puppets do not collide at all (design principle "ghosts never collide"). This also
        // stops a newly launched craft from exploding inside another player's craft sitting on the same pad.
        // Remember exactly which colliders WE switched off. Many parts keep some colliders disabled on purpose; turning
        // every collider on when a puppet becomes a real vessel made it collide with itself and shed parts
        // (first automated M4 run: 121 -> 111 parts and three pieces of debris at the moment of takeover).
        private struct JumpRel { public Vessel V; public Vector3d P, Vel; }
        private readonly List<JumpRel> _jumpRel = new List<JumpRel>();
        private long _followSinceUs;
        private readonly Dictionary<Guid, long> _ignoreBefore = new Dictionary<Guid, long>();
        private readonly Dictionary<Guid, float> _born = new Dictionary<Guid, float>();
        private int _repacks;
        private bool HoldBorn(Guid id)
        {
            float now = Time.realtimeSinceStartup, first;
            if (!_born.TryGetValue(id, out first)) { if (_born.Count > 64) _born.Clear(); _born[id] = first = now; }
            return now - first < 2f;
        }
        private readonly Dictionary<Guid, List<Collider>> _disabledColliders = new Dictionary<Guid, List<Collider>>();

        private readonly Dictionary<Guid, Part> _ghostRoot = new Dictionary<Guid, Part>();
        // Colliders off once per loaded copy of a ghost (a reload makes new parts). RestoreRanges turns them back on.
        private void GhostColliders(Vessel v)
        {
            Part root;
            if (_ghostRoot.TryGetValue(v.id, out root) && root == v.rootPart) return;
            SetColliders(v, false); _ghostRoot[v.id] = v.rootPart;
            Debug.Log("[Conjunction] " + v.vesselName + " is a ghost here (" + Ghosts.Describe(Ghosts.GapOf(v.id)) + ")");
        }

        private void SetColliders(Vessel v, bool on)
        {
            if (v == null) return;
            List<Collider> list;
            if (on)
            {
                if (!_disabledColliders.TryGetValue(v.id, out list)) return;
                for (int i = 0; i < list.Count; i++) if (list[i] != null) list[i].enabled = true;
                _disabledColliders.Remove(v.id);
                GameEvents.OnCollisionIgnoreUpdate.Fire(); // stock rebuilds its same-vessel ignore list on the next step
                return;
            }
            if (v.parts == null) return;
            if (!_disabledColliders.TryGetValue(v.id, out list)) { list = new List<Collider>(); _disabledColliders[v.id] = list; }
            for (int i = 0; i < v.parts.Count; i++)
            {
                var part = v.parts[i];
                if (part == null) continue;
                foreach (var c in part.GetComponentsInChildren<Collider>(true))
                    if (c.enabled) { c.enabled = false; list.Add(c); }
            }
        }

        private void RestoreRanges(Vessel v)
        {
            if (v.loaded) { SetColliders(v, true); OrbitPhysicsManager.HoldVesselUnpack(3); } // ignore list is rebuilt before it turns physical
            v.vesselRanges = new VesselRanges(PhysicsGlobals.Instance.VesselRangesDefault);
            _rangesChanged.Remove(v.id);
            _puppets.Remove(v.id);
            _ghostRoot.Remove(v.id);
            Debug.Log("[Conjunction] " + v.vesselName + " is no longer flown by another player");
        }

        private void RestoreAllRanges()
        {
            if (FlightGlobals.fetch != null)
                foreach (var id in _rangesChanged) { var v = FlightGlobals.FindVessel(id); if (v != null) { v.vesselRanges = new VesselRanges(PhysicsGlobals.Instance.VesselRangesDefault); if (v.loaded) SetColliders(v, true); } }
            _rangesChanged.Clear();
        }

        // ---------------------------------------------------------------- measurement

        // Jitter = how far the puppet deviates, step to step, from smooth motion relative to my vessel:
        // |d[n] - 2 d[n-1] + d[n-2]|. Constant velocity gives 0; a real acceleration a gives a*dt^2 (tiny).
        private void Measure(Puppet p, Vector3d d, ReceivedState rs)
        {
            p.Distance = d.magnitude;
            if (p.DCount >= 2)
            {
                double j = (d - p.D1 * 2.0 + p.D2).magnitude;
                p.JitterSumSq += j * j; p.JitterN++; if (j > p.JitterMax) p.JitterMax = j;
            }
            p.D2 = p.D1; p.D1 = d; if (p.DCount < 2) p.DCount++;
        }

        private void Report(Vessel active)
        {
            _overlay.Clear();
            if (Guest) _overlay.Add("Close approach: player " + _session.DelegateOf(active.id) + " is simulating both ships (your controls are sent to them)");
            else if (Following) _overlay.Add("Following: player " + _session.ControllerOf(active.id) + " flies this vessel");
            foreach (var a in _authority.Values) if (a.Vessel != null) _overlay.Add("Simulating " + a.Vessel.vesselName + " for player " + _session.ControllerOf(a.Vessel.id));
            foreach (var p in _puppets.Values)
            {
                if (p.Id == active.id) continue;
                ReceivedState rs; _session.States.TryGetValue(p.Id, out rs);
                int count = rs != null ? rs.Count : 0;
                p.Rate = (count - p.RatePrev) / Mathf.Max(0.1f, Time.realtimeSinceStartup - p.RateAt);
                p.RatePrev = count; p.RateAt = Time.realtimeSinceStartup;
                p.LastJitterRms = p.JitterN > 0 ? Math.Sqrt(p.JitterSumSq / p.JitterN) : 0; p.LastJitterMax = p.JitterMax;
                p.JitterSumSq = 0; p.JitterMax = 0; p.JitterN = 0;

                var v = FlightGlobals.FindVessel(p.Id);
                PlayerClock c; _clocks.TryGetValue(_session.OwnerOf(p.Id), out c);
                string line = (v != null ? v.vesselName : "?") + ": " + p.Distance.ToString("F2") + " m, " + (p.Relative ? "relative" : "absolute") + (p.Surface ? "/surface" : "/orbit")
                              + ", jitter rms " + (p.LastJitterRms * 100).ToString("F2") + " cm max " + (p.LastJitterMax * 100).ToString("F2") + " cm, age " + (p.Age * 1000).ToString("F0") + " ms, "
                              + p.Rate.ToString("F0") + "/s, time gap " + (c != null ? c.Offset.ToString("F3") : "?") + " s"
                              + (c != null ? " (slow " + c.Slow.ToString("F3") + ")" : "") + (_scaledTime ? ", time x" + Time.timeScale.ToString("F3") : "");
                _overlay.Add(line);
                Debug.Log("[Conjunction] M3 " + p.Id.ToString("N").Substring(0, 8) + " " + line);
            }
        }

        private static bool Sane(Vector3d p, Vector3d w, CelestialBody body, bool surface)
        {
            if (!Finite(p) || !Finite(w)) return false;
            return surface ? p.z > -body.Radius * 0.5 : p.magnitude > body.Radius * 0.5;
        }

        private static bool Finite(Vector3d a) => !double.IsNaN(a.x + a.y + a.z) && !double.IsInfinity(a.x + a.y + a.z);
    }
}
