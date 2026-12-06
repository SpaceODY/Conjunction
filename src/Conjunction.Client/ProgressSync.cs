using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// M7 step 3: progression per nation (career / science). The server holds funds, science, reputation, researched techs and
    /// completed milestones per nation. Here:
    ///  - a new game is built in the server's mode with my nation's state (scenario nodes: Funding, Reputation,
    ///    ResearchAndDevelopment with its Tech nodes, ProgressTracking);
    ///  - every change of funds / science / reputation is sent as a delta (deltas add up, so two members spending at once both
    ///    count: R4); a researched node is sent as a Tech transaction (the server refunds a node researched twice);
    ///  - the server's totals for my nation are applied here, plus my own deltas it has not processed yet (seq / ack), so
    ///    nothing flickers back.
    /// Space Center building levels are shared per nation too (highest level wins; a double upgrade is refunded).
    /// Not yet shared: contracts, strategies, science subjects (each member keeps their own; their payouts and
    /// costs do flow through the shared funds / science). A milestone a nation member completed while I was in the universe
    /// can pay out again here (only milestones known at entry are marked done).
    /// </summary>
    public sealed class ProgressSync
    {
        private readonly ClientSession _session;
        private bool _applying, _installed, _haveBase;
        private double _funds; private float _science, _rep;
        private int _appliedVersion = -1;

        private struct Pending { public int Seq, Epoch; public byte Kind; public double Delta; public int Reason; } // Epoch: link (Reconnects) it went out on
        private readonly List<Pending> _pending = new List<Pending>();      // sent but not yet in the server's totals, or unsent (Seq 0)
        private readonly List<KeyValuePair<string, int>> _unsentTech = new List<KeyValuePair<string, int>>();
        // limits.md anti-exploit: techs I sent and their seq; one the server has processed but not in my nation's list was refused
        private readonly Dictionary<string, KeyValuePair<int, int>> _sentTech = new Dictionary<string, KeyValuePair<int, int>>();

        public ProgressSync(ClientSession session) { _session = session; }

        public static Game.Modes ModeOf(string mode)
        {
            switch ((mode ?? "").ToLowerInvariant())
            {
                case "career": return Game.Modes.CAREER;
                case "science": return Game.Modes.SCIENCE_SANDBOX;
                default: return Game.Modes.SANDBOX;
            }
        }

        public void Install()
        {
            if (_installed) return;
            _installed = true;
            GameEvents.OnFundsChanged.Add(OnFunds);
            GameEvents.OnScienceChanged.Add(OnScience);
            GameEvents.OnReputationChanged.Add(OnRep);
            GameEvents.OnTechnologyResearched.Add(OnTech);
            GameEvents.OnKSCFacilityUpgrading.Add(OnFacilityUpgrading);
            GameEvents.OnKSCFacilityUpgraded.Add(OnFacilityUpgraded);
            GameEvents.onGameSceneLoadRequested.Add(OnSceneRequest);
        }

        /// <summary>Entering the universe: my nation's state goes into the new game before it starts.</summary>
        private readonly Dictionary<string, string> _sentScenario = new Dictionary<string, string>();

        private float _nextScenarioSave;

        /// <summary>M8: every 10 s and before each scene change, my own scenarios go to the server when they changed.</summary>
        public void SaveScenarios()
        {
            try
            {
                var g = HighLogic.CurrentGame;
                if (g == null || UniverseSync.Current == null || !UniverseSync.Current.Active || !_session.InUniverse) return;
                foreach (var psm in g.scenarios)
                {
                    if (psm == null || Array.IndexOf(Protocol.PlayerScenarios, psm.moduleName) < 0 || psm.moduleRef == null) continue;
                    // ProtoScenarioModule.Save writes the data it was loaded with (seen 2026-12-05: clusters missing); the live
                    // module's own Save has the current state.
                    var head = new ConfigNode("SCENARIO"); psm.Save(head);
                    var data = new ConfigNode(); psm.moduleRef.Save(data);
                    var sc = new ConfigNode("SCENARIO");
                    sc.AddValue("name", psm.moduleName); sc.AddValue("scene", head.GetValue("scene") ?? "5, 6, 7, 8");
                    foreach (ConfigNode.Value v in data.values) if (v.name != "name" && v.name != "scene") sc.AddValue(v.name, v.value);
                    foreach (var n in data.GetNodes()) sc.AddNode(n);
                    var wrap = new ConfigNode(); wrap.AddNode(sc);
                    string text = wrap.ToString(), last;
                    if (_sentScenario.TryGetValue(psm.moduleName, out last) && last == text) continue;
                    _sentScenario[psm.moduleName] = text;
                    _session.SendScenario(psm.moduleName, Ionic.Zlib.DeflateStream.CompressString(text));
                    Debug.Log("[Conjunction] Sent my " + psm.moduleName + " (" + text.Length + " chars)");
                }
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Saving my scenarios: " + e); }
        }

        private void OnSceneRequest(GameScenes s) { SaveScenarios(); }

        public void Prepare(Game game)
        {
            _pending.Clear(); _unsentTech.Clear(); _haveBase = false; _appliedVersion = _session.ProgressVersion;
            // M8: my own scenarios (deployed-science clusters ...) as I last left them
            _sentScenario.Clear();
            foreach (var kv in _session.MyScenarios)
            {
                try
                {
                    var text = VesselCodec.Inflate(kv.Value);
                    var parsed = ConfigNode.Parse(text);
                    var node = parsed.GetNode("SCENARIO"); if (node == null) foreach (var x in parsed.GetNodes()) { node = x.GetNode("SCENARIO") ?? x; break; }
                    if (node == null || node.GetValue("name") != kv.Key) { Debug.LogWarning("[Conjunction] My " + kv.Key + " from the server has no SCENARIO node"); continue; }
                    Put(game, new ProtoScenarioModule(node)); _sentScenario[kv.Key] = text;
                    Debug.Log("[Conjunction] Restored my " + kv.Key + " (" + kv.Value.Length + " bytes)");
                }
                catch (Exception e) { Debug.LogWarning("[Conjunction] Could not restore my " + kv.Key + ": " + e.Message); }
            }
            var p = _session.MyProgress;
            if (!p.Received || game.Mode == Game.Modes.SANDBOX) return;
            int[] scenes = { 5, 6, 7, 8 }; // SPACECENTER, EDITOR, FLIGHT, TRACKSTATION
            var rd = Scenario("ResearchAndDevelopment", scenes);
            rd.AddValue("sci", p.Science.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            foreach (var t in p.Techs)
            {
                var tn = rd.AddNode("Tech");
                tn.AddValue("id", t); tn.AddValue("state", "Available"); tn.AddValue("cost", "0");
                foreach (var part in PartsOf(t)) tn.AddValue("part", part.name);
            }
            Put(game, new ProtoScenarioModule(rd));
            var pt = Scenario("ProgressTracking", scenes);
            var root = pt.AddNode("Progress");
            foreach (var key in p.Progress)
            {
                if (key.Length < 3) continue;
                var parts = key.Substring(2).Split('/');
                var node = root;
                foreach (var name in parts) node = node.GetNode(name) ?? node.AddNode(name);
                if (!node.HasValue(key[0] == 'c' ? "completed" : "reached")) node.AddValue(key[0] == 'c' ? "completed" : "reached", "1");
            }
            Put(game, new ProtoScenarioModule(pt));
            if (game.Mode == Game.Modes.CAREER)
            {
                var f = Scenario("Funding", scenes); f.AddValue("funds", p.Funds.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                Put(game, new ProtoScenarioModule(f));
                var r = Scenario("Reputation", scenes); r.AddValue("rep", p.Reputation.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                Put(game, new ProtoScenarioModule(r));
            }
            // Space Center buildings: the nation's levels (a fresh game starts every building at level 1)
            if (game.Mode == Game.Modes.CAREER && p.Facilities.Count > 0)
            {
                var uf = Scenario("ScenarioUpgradeableFacilities", scenes);
                // Every building must be listed: KSP takes a building missing from this node as fully upgraded (seen 2026-12-06:
                // a nation with one upgrade got every other building at the top level).
                var ids = new HashSet<string>(StockFacilities);
                if (ScenarioUpgradeableFacilities.protoUpgradeables != null) foreach (var k in ScenarioUpgradeableFacilities.protoUpgradeables.Keys) ids.Add(k);
                foreach (var k in p.Facilities.Keys) ids.Add(k);
                foreach (var id in ids)
                {
                    float lv; p.Facilities.TryGetValue(id, out lv);
                    uf.AddNode(id).AddValue("lvl", lv.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                }
                Put(game, new ProtoScenarioModule(uf));
            }
            Debug.Log("[Conjunction] Nation progress: " + game.Mode + ", funds " + p.Funds.ToString("F0") + ", science " + p.Science.ToString("F1") + ", " + p.Techs.Count + " techs, " + p.Progress.Count + " milestones");
        }

        private static readonly string[] StockFacilities = {
            "SpaceCenter/Administration", "SpaceCenter/AstronautComplex", "SpaceCenter/LaunchPad", "SpaceCenter/MissionControl",
            "SpaceCenter/ResearchAndDevelopment", "SpaceCenter/Runway", "SpaceCenter/SpaceplaneHangar", "SpaceCenter/TrackingStation",
            "SpaceCenter/VehicleAssemblyBuilding" };

        private static void Put(Game game, ProtoScenarioModule m)
        {
            game.scenarios.RemoveAll(x => x.moduleName == m.moduleName);
            game.scenarios.Add(m);
        }

        private static ConfigNode Scenario(string name, int[] scenes)
        {
            var n = new ConfigNode("SCENARIO");
            n.AddValue("name", name);
            n.AddValue("scene", string.Join(", ", Array.ConvertAll(scenes, s => s.ToString())));
            return n;
        }

        private static IEnumerable<AvailablePart> PartsOf(string tech)
        {
            var all = PartLoader.LoadedPartsList;
            if (all == null) yield break;
            for (int i = 0; i < all.Count; i++) if (all[i] != null && all[i].TechRequired == tech) yield return all[i];
        }

        // ---------------------------------------------------------------- local changes -> server

        private void Delta(byte kind, double delta, TransactionReasons reason)
        {
            if (Math.Abs(delta) < 1e-6) return;
            int seq = _session.SendCurrency(kind, delta, (int)reason);
            _pending.Add(new Pending { Seq = seq, Epoch = _session.Reconnects, Kind = kind, Delta = delta, Reason = (int)reason });
        }

        // Not InUniverse: a change made while the link is down (M6 reconnect in progress) is still mine; it waits in _pending.
        private bool Live => !_applying && _haveBase && _session.MyProgress.Received && UniverseSync.Current != null && UniverseSync.Current.Active;

        public void OnFunds(double total, TransactionReasons reason)
        {
            if (Live) Delta(0, total - _funds, reason);
            _funds = total;
        }

        public void OnScience(float total, TransactionReasons reason)
        {
            if (Live) Delta(1, total - _science, reason);
            _science = total;
        }

        public void OnRep(float total, TransactionReasons reason)
        {
            if (Live) Delta(2, total - _rep, reason);
            _rep = total;
        }

        public void OnTech(GameEvents.HostTargetAction<RDTech, RDTech.OperationResult> a)
        {
            if (_applying || UniverseSync.Current == null || !UniverseSync.Current.Active || a.target != RDTech.OperationResult.Successful || a.host == null) return;
            int seq = _session.SendTech(a.host.techID, a.host.scienceCost);
            if (seq == 0) _unsentTech.Add(new KeyValuePair<string, int>(a.host.techID, a.host.scienceCost));
            else _sentTech[a.host.techID] = new KeyValuePair<int, int>(seq, a.host.scienceCost);
            Debug.Log("[Conjunction] Researched " + a.host.techID + " (" + a.host.scienceCost + " science)");
        }

        // ---------------------------------------------------------------- server -> here

        /// <summary>Each frame while in a scene with the career modules: send what waited for the link, apply the server's totals.</summary>
        public void Update()
        {
            if (Time.realtimeSinceStartup >= _nextScenarioSave) { _nextScenarioSave = Time.realtimeSinceStartup + 10f; SaveScenarios(); }
            if (!_session.InUniverse || !_session.MyProgress.Received) return;
            if (!_haveBase)
            {
                // Baseline from the loaded game: changes are measured from here.
                if (Funding.Instance != null) _funds = Funding.Instance.Funds;
                if (ResearchAndDevelopment.Instance != null) _science = ResearchAndDevelopment.Instance.Science;
                if (Reputation.Instance != null) _rep = Reputation.Instance.reputation;
                _haveBase = ResearchAndDevelopment.Instance != null || Funding.Instance != null;
                if (!_haveBase) return;
                _appliedVersion = -1;
            }
            for (int i = 0; i < _pending.Count; i++)
                if (_pending[i].Seq == 0)
                {
                    var p = _pending[i]; p.Seq = _session.SendCurrency(p.Kind, p.Delta, p.Reason); p.Epoch = _session.Reconnects;
                    if (p.Seq == 0) break; _pending[i] = p;
                }
            while (_unsentTech.Count > 0)
            {
                int ts = _session.SendTech(_unsentTech[0].Key, _unsentTech[0].Value); if (ts == 0) break;
                _sentTech[_unsentTech[0].Key] = new KeyValuePair<int, int>(ts, _unsentTech[0].Value); _unsentTech.RemoveAt(0);
            }
            while (_unsentFacility.Count > 0 && _session.SendFacility(_unsentFacility[0].Key, _unsentFacility[0].Value.Key, _unsentFacility[0].Value.Value) != 0) _unsentFacility.RemoveAt(0);
            if (_session.ProgressVersion == _appliedVersion) return;
            _appliedVersion = _session.ProgressVersion;
            Apply();
        }

        private void Apply()
        {
            var s = _session.MyProgress;
            _pending.RemoveAll(p => p.Seq != 0 && p.Seq <= s.AckSeq);
            // Back after a lost link: what went out on an older link and is not acked died with it; send it again. Anything
            // sent on this link is in flight (the ack may come with a later Progress).
            for (int i = 0; i < _pending.Count; i++)
                if (_pending[i].Seq != 0 && _pending[i].Epoch != _session.Reconnects) { var p = _pending[i]; p.Seq = 0; _pending[i] = p; }
            double funds = s.Funds; float sci = s.Science, rep = s.Reputation;
            foreach (var p in _pending) { if (p.Kind == 0) funds += p.Delta; else if (p.Kind == 1) sci += (float)p.Delta; else rep += (float)p.Delta; }
            _applying = true;
            try
            {
                if (Funding.Instance != null && Math.Abs(Funding.Instance.Funds - funds) > 0.01) Funding.Instance.SetFunds(funds, TransactionReasons.None);
                if (ResearchAndDevelopment.Instance != null && Math.Abs(ResearchAndDevelopment.Instance.Science - sci) > 0.001f) ResearchAndDevelopment.Instance.SetScience(sci, TransactionReasons.None);
                if (Reputation.Instance != null && Math.Abs(Reputation.Instance.reputation - rep) > 0.001f) Reputation.Instance.SetReputation(rep, TransactionReasons.None);
                if (Funding.Instance != null) _funds = Funding.Instance.Funds;
                if (ResearchAndDevelopment.Instance != null)
                {
                    _science = ResearchAndDevelopment.Instance.Science;
                    int unlocked = 0;
                    foreach (var t in s.Techs)
                    {
                        if (ResearchAndDevelopment.GetTechnologyState(t) == RDTech.State.Available) continue;
                        var proto = new ProtoTechNode { techID = t, state = RDTech.State.Available, scienceCost = 0, partsPurchased = new List<AvailablePart>(PartsOf(t)) };
                        ResearchAndDevelopment.Instance.UnlockProtoTechNode(proto);
                        unlocked++;
                    }
                    if (unlocked > 0) { ResearchAndDevelopment.RefreshTechTreeUI(); Debug.Log("[Conjunction] " + unlocked + " tech node(s) researched by my nation unlocked here"); }
                    // limits.md: a node the server processed (ack) but did not add was refused (not paid): lock it again here
                    List<string> relock = null;
                    foreach (var kv in _sentTech) if (kv.Value.Key <= s.AckSeq) (relock = relock ?? new List<string>()).Add(kv.Key);
                    if (relock != null)
                        foreach (var t in relock)
                        {
                            int cost = _sentTech[t].Value; _sentTech.Remove(t);
                            if (s.Techs.Contains(t) || ResearchAndDevelopment.GetTechnologyState(t) != RDTech.State.Available) continue;
                            ResearchAndDevelopment.Instance.SetTechState(t, new ProtoTechNode { techID = t, state = RDTech.State.Unavailable, scienceCost = cost, partsPurchased = new List<AvailablePart>() });
                            ResearchAndDevelopment.RefreshTechTreeUI();
                            Debug.Log("[Conjunction] The server refused research of " + t + ": locked again");
                        }
                }
                if (Reputation.Instance != null) _rep = Reputation.Instance.reputation;
                ApplyFacilities(s);
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Applying nation progress failed: " + e); }
            finally { _applying = false; }
        }

        // ---- Space Center buildings (per nation) ----
        private readonly Dictionary<string, double> _upgradeCost = new Dictionary<string, double>();
        private readonly Dictionary<string, int> _raising = new Dictionary<string, int>();
        private readonly List<KeyValuePair<string, KeyValuePair<float, double>>> _unsentFacility = new List<KeyValuePair<string, KeyValuePair<float, double>>>();

        private void OnFacilityUpgrading(Upgradeables.UpgradeableFacility f, int level)
        {
            if (_applying || f == null || string.IsNullOrEmpty(f.id)) return;
            try { _upgradeCost[f.id] = f.GetUpgradeCost(); } catch (Exception) { }
        }

        private void OnFacilityUpgraded(Upgradeables.UpgradeableFacility f, int level)
        {
            if (_applying || f == null || string.IsNullOrEmpty(f.id) || UniverseSync.Current == null || !UniverseSync.Current.Active) return;
            int raised; if (_raising.TryGetValue(f.id, out raised) && raised == level) { _raising.Remove(f.id); return; } // my raise, fired late
            double paid; if (!_upgradeCost.TryGetValue(f.id, out paid)) paid = 0; _upgradeCost.Remove(f.id);
            float norm = f.GetNormLevel();
            Debug.Log("[Conjunction] I upgraded " + f.id + " to level " + (level + 1) + " (" + norm.ToString("F2") + ") for " + paid.ToString("F0"));
            if (_session.SendFacility(f.id, norm, paid) == 0) _unsentFacility.Add(new KeyValuePair<string, KeyValuePair<float, double>>(f.id, new KeyValuePair<float, double>(norm, paid)));
        }

        /// <summary>My nation's building levels, here: raise any building that is below them (never lower one).</summary>
        private void ApplyFacilities(NationProgress s)
        {
            var sc = ScenarioUpgradeableFacilities.Instance;
            if (sc == null || ScenarioUpgradeableFacilities.protoUpgradeables == null || s.Facilities.Count == 0) return;
            foreach (var kv in s.Facilities)
            {
                ScenarioUpgradeableFacilities.ProtoUpgradeable pu;
                if (!ScenarioUpgradeableFacilities.protoUpgradeables.TryGetValue(kv.Key, out pu) || pu == null) continue;
                if (pu.GetLevel() >= kv.Value - 1e-4f) continue;
                if (pu.configNode != null) pu.configNode.SetValue("lvl", kv.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture), true);
                int shown = -1;
                if (pu.facilityRefs != null)
                    foreach (var f in pu.facilityRefs)
                    {
                        if (f == null) continue;
                        // levels are 0..MaxLevel; the nation's value is normalised (0.5 = level 1 of 0..2). Seen 2026-12-06: the
                        // proto's level count read 1, every building stayed at 0 and the raise repeated forever.
                        int lvl = Mathf.Clamp((int)Math.Round(kv.Value * f.MaxLevel, MidpointRounding.AwayFromZero), 0, f.MaxLevel);
                        if (f.FacilityLevel >= lvl) continue;
                        _raising[f.id] = lvl; f.SetLevel(lvl); shown = lvl;
                    }
                if (shown >= 0) Debug.Log("[Conjunction] " + kv.Key + " raised to level " + (shown + 1) + " (my nation upgraded it)");
            }
        }

        /// <summary>For the harness: "funds=.. science=.. rep=.. techs=a,b".</summary>
        public string Describe()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("mode=").Append(HighLogic.CurrentGame != null ? HighLogic.CurrentGame.Mode.ToString() : "-");
            sb.Append(" funds=").Append(Funding.Instance != null ? Funding.Instance.Funds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) : "-");
            sb.Append(" science=").Append(ResearchAndDevelopment.Instance != null ? ResearchAndDevelopment.Instance.Science.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "-");
            sb.Append(" rep=").Append(Reputation.Instance != null ? Reputation.Instance.reputation.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "-");
            sb.Append(" pending=").Append(_pending.Count).Append(" fac=");
            if (ScenarioUpgradeableFacilities.protoUpgradeables != null)
                foreach (var kv in ScenarioUpgradeableFacilities.protoUpgradeables)
                    if (kv.Value != null && kv.Value.GetLevel() > 0.001f) sb.Append(kv.Key.Substring(kv.Key.LastIndexOf('/') + 1)).Append(':').Append(kv.Value.GetLevel().ToString("F2", System.Globalization.CultureInfo.InvariantCulture)).Append(',');
            sb.Append(" techs=");
            if (ResearchAndDevelopment.Instance != null)
                foreach (var t in _session.MyProgress.Techs) if (ResearchAndDevelopment.GetTechnologyState(t) == RDTech.State.Available) sb.Append(t).Append(',');
            return sb.ToString();
        }
    }
}
