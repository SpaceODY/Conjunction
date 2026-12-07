using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// M8 (design.md 5a, R3): astronauts belong to the player who hired them; the server holds the roster.
    /// - Entering: my game's roster is rebuilt from the server: my kerbals, plus everyone's who sits in a vessel. A new player
    ///   keeps the stock starting crew whose names nobody has, and gets new kerbals (same trait) for the taken ones.
    /// - Every 2 s my own kerbals are compared with what I last sent; changes (status, experience, trait ...) go to the server.
    ///   A kerbal the server does not know is claimed when it is in my complex or in a vessel I own.
    /// - Only the owner's reports count, so another game's view (a vessel removed by the network, a crash simulated there)
    ///   never kills my kerbal. Network removals are shielded here too (Shield), so my own game does not either.
    /// - Another player's kerbal cannot be sent on EVA or moved between parts without Fly (MayCommand; the hooks are in EvaSync
    ///   and PilotActions). Their EVA vessel belongs to them (server), so switching to it is gated like any vessel.
    /// </summary>
    public sealed class CrewSync
    {
        public static CrewSync Current { get; private set; }
        private readonly ClientSession _s;
        private readonly Dictionary<string, string> _sent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Names this game made itself (hired, or renamed by the player) since entering: one that turns out to be another
        // player's is renamed, never removed (a hired astronaut must not vanish; career funds were paid for it).
        private readonly HashSet<string> _madeHere = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<KerbalInfo> _out = new List<KerbalInfo>();
        private float _nextScan;
        private readonly System.Random _rng = new System.Random();
        private bool _installed, _internal;
        public int Sent { get; private set; }
        public int Renamed { get; private set; }
        public int Shielded { get; private set; }

        public CrewSync(ClientSession s) { _s = s; Current = this; }

        public void Install()
        {
            if (_installed) return; _installed = true;
            GameEvents.onKerbalRemoved.Add(OnRemoved);
            GameEvents.onKerbalNameChanged.Add(OnRenamed);
            GameEvents.onKerbalTypeChange.Add(OnTypeChange);
            GameEvents.onKerbalAdded.Add(OnAdded);
            GameEvents.onKerbalStatusChange.Add(OnStatus);
        }

        // Another player's kerbal turning Available here (their ship left my game) is taken out of my roster at once, not at
        // the next 2-second scan: a launch in between gave it a seat in my ship too, one kerbal in two ships (playtest
        // 2026-12-07; reproduced by an EVA test: the guest's ship carried the simulator's two kerbals).
        private void OnStatus(ProtoCrewMember pcm, ProtoCrewMember.RosterStatus from, ProtoCrewMember.RosterStatus to)
        {
            KerbalInfo k;
            if (Live && pcm != null && to == ProtoCrewMember.RosterStatus.Available && _s.Kerbals.TryGetValue(pcm.name, out k) && !IsMine(k)) _nextScan = 0;
        }

        // Hiring in the astronaut complex turns an applicant into crew.
        private void OnTypeChange(ProtoCrewMember pcm, ProtoCrewMember.KerbalType from, ProtoCrewMember.KerbalType to)
        {
            if (Live && pcm != null && from == ProtoCrewMember.KerbalType.Applicant && to == ProtoCrewMember.KerbalType.Crew) _madeHere.Add(pcm.name);
        }
        // New crew at the Space Center outside our own roster work (other players' crew arrive in flight or while entering).
        private void OnAdded(ProtoCrewMember pcm)
        {
            if (Live && pcm != null && pcm.type == ProtoCrewMember.KerbalType.Crew && HighLogic.LoadedScene == GameScenes.SPACECENTER) _madeHere.Add(pcm.name);
        }

        private string Me => _s.MyName ?? "";
        private bool IsMine(KerbalInfo k) { return k != null && string.Equals(k.Owner, Me, StringComparison.OrdinalIgnoreCase); }

        private bool Live
        {
            get
            {
                if (_internal || !_s.InUniverse || !_s.KerbalsReceived || UniverseSync.Current == null || !UniverseSync.Current.Active) return false;
                if (HighLogic.CurrentGame == null || HighLogic.CurrentGame.CrewRoster == null) return false;
                var sc = HighLogic.LoadedScene;
                return sc == GameScenes.SPACECENTER || sc == GameScenes.FLIGHT || sc == GameScenes.TRACKSTATION || sc == GameScenes.EDITOR;
            }
        }

        // ---------------------------------------------------------------- entering

        /// <summary>Before game.Start(): the roster becomes the server's. inVessels: crew named by the vessels being loaded.</summary>
        public void Prepare(Game game, HashSet<string> inVessels)
        {
            _internal = true;
            try
            {
                var roster = game.CrewRoster; var server = _s.Kerbals;
                bool newPlayer = true; foreach (var k in server.Values) if (IsMine(k)) { newPlayer = false; break; }
                int mine = 0, foreign = 0, removed = 0;
                foreach (var pcm0 in new List<ProtoCrewMember>(roster.Crew))
                {
                    var pcm = pcm0; KerbalInfo k; bool known = server.TryGetValue(pcm.name, out k);
                    bool inV = inVessels.Contains(pcm.name);
                    if (known && (inV || IsMine(k))) pcm = FromServer(roster, pcm, k, game.Mode);
                    if (inV) { pcm.rosterStatus = ProtoCrewMember.RosterStatus.Assigned; if (IsMine(k)) mine++; else foreign++; continue; }
                    if (known && IsMine(k)) { pcm.rosterStatus = Free(k.Status); mine++; continue; }
                    // A new player's stock starting four are not kept on a server (2026-12-06): fresh ones are made below.
                    roster.Remove(pcm); removed++;
                }
                foreach (var k in server.Values)
                {
                    if (!IsMine(k) || roster.Exists(k.Name)) continue;
                    var pcm = FromServer(roster, null, k, game.Mode);
                    if (pcm != null) { pcm.rosterStatus = Free(k.Status); mine++; }
                }
                if (newPlayer)
                {
                    // A new player starts with four of their own instead of the stock four (nobody on a server gets Jebediah, Bill,
                    // Bob and Valentina): the same jobs and genders, random names nobody on the server has. Claimed by the
                    // first scan; the server keeps each name to one owner, so a name two players made at once is renamed.
                    for (int i = 0; i < Starters.Length; i++)
                    {
                        var n = NewKerbal(roster, Starters[i].Trait, Starters[i].Gender, true);
                        if (n != null) { _madeHere.Add(n.name); Debug.Log("[Conjunction] Crew: starting astronaut " + n.name + " (" + Starters[i].Trait + ", " + n.gender + ")"); }
                    }
                }
                _sent.Clear();
                Debug.Log("[Conjunction] Crew: " + mine + " of mine, " + foreign + " of other players aboard vessels, " + removed + " left out" + (newPlayer ? " (new player)" : ""));
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Crew roster setup failed: " + e); }
            finally { _internal = false; }
        }

        // The vessel that held them is gone from the universe: they are back at the complex (never killed by the network).
        private static ProtoCrewMember.RosterStatus Free(byte s)
        {
            var st = (ProtoCrewMember.RosterStatus)s;
            return st == ProtoCrewMember.RosterStatus.Assigned ? ProtoCrewMember.RosterStatus.Available : st;
        }

        private static ProtoCrewMember FromServer(KerbalRoster roster, ProtoCrewMember have, KerbalInfo k, Game.Modes mode)
        {
            if (k.Node == null || k.Node.Length == 0)
            {
                if (have != null) return have;
                return Blank(roster, k.Name);
            }
            try
            {
                var parsed = ConfigNode.Parse(VesselCodec.Inflate(k.Node, 1024 * 1024));
                var node = parsed.GetNode("KERBAL"); if (node == null) foreach (var x in parsed.GetNodes()) { node = x.GetNode("KERBAL") ?? x; break; }
                if (node == null || !node.HasValue("name")) throw new InvalidOperationException("no KERBAL node in " + parsed.CountNodes + " nodes / " + parsed.CountValues + " values");
                var pcm = new ProtoCrewMember(mode, node, ProtoCrewMember.KerbalType.Crew);
                if (pcm.name != k.Name) pcm.ChangeName(k.Name);
                if (have != null) roster.Remove(have);
                roster.AddCrewMember(pcm);
                return pcm;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Conjunction] Crew: could not read " + k.Name + " from the server: " + e);
                if (have != null) return have;
                return Blank(roster, k.Name);
            }
        }

        /// <summary>A kerbal known only by name (another player's crew, no record yet). The name-only constructor leaves no
        /// experience trait, and loading a part with such a kerbal throws in Part.RegisterCrew and ModuleCommand (2026-12-06):
        /// give it the Pilot trait until its real record arrives.</summary>
        public static ProtoCrewMember Blank(KerbalRoster roster, string name)
        {
            var pcm = new ProtoCrewMember(ProtoCrewMember.KerbalType.Crew, name);
            KerbalRoster.SetExperienceTrait(pcm, "Pilot");
            roster.AddCrewMember(pcm); return pcm;
        }

        /// <summary>Just before a vessel loads (Vessel.Load prefix, LaunchBubble): every seat its parts name must hold a kerbal
        /// with a trait. A seat whose kerbal was not in my roster when the vessel was added holds null, and Part.RegisterCrew
        /// then throws halfway through loading: the vessel comes up with broken or missing parts (2026-12-06, another
        /// player's ship loading next to mine). Put the kerbal back (from the server's record, else by name).</summary>
        public static void RepairCrew(Vessel v)
        {
            try
            {
                if (v == null || v.protoVessel == null || HighLogic.CurrentGame == null) return;
                var roster = HighLogic.CurrentGame.CrewRoster; int fixedSeats = 0;
                foreach (var pp in v.protoVessel.protoPartSnapshots)
                {
                    if (pp == null || pp.protoModuleCrew == null) continue;
                    for (int i = 0; i < pp.protoModuleCrew.Count; i++)
                    {
                        var pcm = pp.protoModuleCrew[i];
                        if (pcm == null)
                        {
                            string name = pp.protoCrewNames != null && i < pp.protoCrewNames.Count ? pp.protoCrewNames[i] : null;
                            if (string.IsNullOrEmpty(name)) continue;
                            pcm = roster.Exists(name) ? roster[name] : Create(HighLogic.CurrentGame, name);
                            if (pcm == null) continue;
                            pcm.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
                            pp.protoModuleCrew[i] = pcm; fixedSeats++;
                        }
                        EnsureTrait(pcm);
                    }
                }
                if (fixedSeats > 0) Debug.Log("[Conjunction] Crew: " + fixedSeats + " empty seat(s) on " + v.vesselName + " filled before it loads");
            }
            catch (Exception e) { Debug.LogError("[Conjunction] Crew repair before load: " + e); }
        }

        /// <summary>Gives a trait-less kerbal (made by an older build or a failed read) the Pilot trait before a part loads it.</summary>
        public static void EnsureTrait(ProtoCrewMember pcm)
        {
            if (pcm != null && pcm.experienceTrait == null) KerbalRoster.SetExperienceTrait(pcm, string.IsNullOrEmpty(pcm.trait) ? "Pilot" : pcm.trait);
        }

        /// <summary>A kerbal named by an incoming vessel and missing here: built from the server's record when there is one.</summary>
        public static ProtoCrewMember Create(Game game, string name)
        {
            KerbalInfo k; var c = Current;
            if (c != null && c._s.Kerbals.TryGetValue(name, out k)) return FromServer(game.CrewRoster, null, k, game.Mode);
            return Blank(game.CrewRoster, name);
        }

        private struct Starter { public string Trait; public ProtoCrewMember.Gender Gender; }
        // the stock four's jobs and genders: pilot, engineer, scientist (male), pilot (female)
        private static readonly Starter[] Starters =
        {
            new Starter { Trait = "Pilot", Gender = ProtoCrewMember.Gender.Male }, new Starter { Trait = "Engineer", Gender = ProtoCrewMember.Gender.Male },
            new Starter { Trait = "Scientist", Gender = ProtoCrewMember.Gender.Male }, new Starter { Trait = "Pilot", Gender = ProtoCrewMember.Gender.Female },
        };
        /// <summary>The stock starting four: never made for anyone on a server.</summary>
        public static readonly HashSet<string> StockNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Jebediah Kerman", "Bill Kerman", "Bob Kerman", "Valentina Kerman" };

        private bool NameFree(KerbalRoster roster, string name)
        {
            return !string.IsNullOrEmpty(name) && !StockNames.Contains(name) && !_s.Kerbals.ContainsKey(name) && !roster.Exists(name);
        }

        private ProtoCrewMember NewKerbal(KerbalRoster roster, string trait, ProtoCrewMember.Gender? gender = null, bool starter = false)
        {
            for (int i = 0; i < 20; i++)
            {
                var k = roster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
                if (k == null) return null;
                if (gender.HasValue && k.gender != gender.Value)
                {
                    k.gender = gender.Value;
                    string nm = null;
                    for (int j = 0; j < 20 && nm == null; j++) { var c = CrewGenerator.GetRandomName(gender.Value, _rng); if (NameFree(roster, c)) nm = c; }
                    if (nm == null || !k.ChangeName(nm)) { roster.Remove(k); continue; }
                }
                if (StockNames.Contains(k.name) || _s.Kerbals.ContainsKey(k.name)) { roster.Remove(k); continue; }
                if (!string.IsNullOrEmpty(trait)) KerbalRoster.SetExperienceTrait(k, trait);
                if (starter)
                {
                    // ordinary recruits, a little braver than average: no badass, no veteran badge, no experience
                    k.courage = 0.4f + (float)_rng.NextDouble() * 0.2f; k.stupidity = 0.2f + (float)_rng.NextDouble() * 0.3f;
                    k.isBadass = false; k.veteran = false; k.rosterStatus = ProtoCrewMember.RosterStatus.Available;
                }
                return k;
            }
            return null;
        }

        // ---------------------------------------------------------------- running

        public void Update()
        {
            if (Time.realtimeSinceStartup < _nextScan || !Live) return;
            _nextScan = Time.realtimeSinceStartup + 2f;
            try { Scan(); } catch (Exception e) { Debug.LogError("[Conjunction] Crew scan: " + e); }
        }

        private void Scan()
        {
            var roster = HighLogic.CurrentGame.CrewRoster;
            var where = new Dictionary<string, Vessel>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in FlightGlobals.Vessels) { if (v == null) continue; foreach (var c in v.GetVesselCrew()) if (c != null) where[c.name] = v; }
            _out.Clear();
            foreach (var pcm in new List<ProtoCrewMember>(roster.Crew))
            {
                KerbalInfo k; Vessel v; _s.Kerbals.TryGetValue(pcm.name, out k); where.TryGetValue(pcm.name, out v);
                if (k == null)
                {
                    bool claim = pcm.rosterStatus == ProtoCrewMember.RosterStatus.Available
                                 || (v != null && pcm.rosterStatus == ProtoCrewMember.RosterStatus.Assigned && MyVessel(v));
                    if (claim) Report(pcm);
                    continue;
                }
                if (IsMine(k)) { Report(pcm); continue; }
                // someone else's
                if (v == null && pcm.rosterStatus == ProtoCrewMember.RosterStatus.Available)
                {
                    _internal = true;
                    try
                    {
                        if (_sent.ContainsKey(pcm.name) || _madeHere.Contains(pcm.name))
                        {
                            // I claimed (or made) this name at the same moment as its owner and lost: mine gets a new name
                            string old = pcm.name; _sent.Remove(old); _madeHere.Remove(old);
                            string fresh = FreshName(roster, pcm.gender);
                            if (fresh != null && pcm.ChangeName(fresh)) { Renamed++; Debug.Log("[Conjunction] Crew: " + old + " belongs to " + k.Owner + "; mine is now " + fresh); }
                        }
                        else { roster.Remove(pcm); Debug.Log("[Conjunction] Crew: " + pcm.name + " belongs to " + k.Owner + ": not in my complex"); }
                    }
                    finally { _internal = false; }
                }
            }
            // Applicants are generated by this game alone: one carrying a name another player already owns would be renamed
            // the moment it is hired. Give it a free name while it is still an applicant.
            foreach (var ap in new List<ProtoCrewMember>(roster.Applicants))
            {
                if (ap == null || !_s.Kerbals.ContainsKey(ap.name)) continue;
                string fresh = FreshName(roster, ap.gender), old = ap.name;
                _internal = true;
                try { if (fresh != null && ap.ChangeName(fresh)) Debug.Log("[Conjunction] Crew: applicant " + old + " is taken on this server; shown as " + fresh); }
                finally { _internal = false; }
            }
            if (_out.Count > 0) { _s.SendKerbals(_out); Sent += _out.Count; }
            _s.KerbalsChanged.Clear();
        }

        private bool MyVessel(Vessel v)
        {
            string o = _s.OwnerNameOf(v.id);
            return o.Length == 0 || string.Equals(o, Me, StringComparison.OrdinalIgnoreCase);
        }

        private void Report(ProtoCrewMember pcm)
        {
            string text = Text(pcm), last;
            if (_sent.TryGetValue(pcm.name, out last) && last == text) return;
            _sent[pcm.name] = text;
            _out.Add(new KerbalInfo { Name = pcm.name, Status = (byte)pcm.rosterStatus, Node = Ionic.Zlib.DeflateStream.CompressString(text) });
        }

        // Values that change every frame in flight (g-forces, seat) are left out: they would make a report every 2 s.
        private static readonly string[] Volatile = { "gExperienced", "outDueToG", "idx", "geeForce", "gIncrement", "inactiveTimeEnd" };

        private static string Text(ProtoCrewMember pcm)
        {
            var root = new ConfigNode(); var n = root.AddNode("KERBAL");
            pcm.Save(n);
            foreach (var key in Volatile) n.RemoveValues(key);
            return root.ToString();
        }

        private string FreshName(KerbalRoster roster, ProtoCrewMember.Gender gender)
        {
            for (int i = 0; i < 20; i++)
            {
                string n = CrewGenerator.GetRandomName(gender, _rng); // same gender: a name matches the kerbal it goes to
                if (NameFree(roster, n)) return n;
            }
            return null;
        }

        private void OnRemoved(ProtoCrewMember pcm)
        {
            if (pcm == null || !Live) return;
            KerbalInfo k;
            if (!_s.Kerbals.TryGetValue(pcm.name, out k) || !IsMine(k)) return;
            _sent.Remove(pcm.name);
            _s.SendKerbals(new List<KerbalInfo> { new KerbalInfo { Name = pcm.name, Status = (byte)pcm.rosterStatus, Removed = true } });
            Debug.Log("[Conjunction] Crew: " + pcm.name + " left my roster");
        }

        private void OnRenamed(ProtoCrewMember pcm, string oldName, string newName)
        {
            if (!Live) return;
            if (_madeHere.Remove(oldName) || pcm.type == ProtoCrewMember.KerbalType.Crew) _madeHere.Add(newName);
            KerbalInfo k;
            if (!_s.Kerbals.TryGetValue(oldName, out k) || !IsMine(k)) return;
            _sent.Remove(oldName);
            _s.SendKerbals(new List<KerbalInfo> { new KerbalInfo { Name = oldName, Removed = true } }); // the new name is claimed by the next scan
        }

        // ---------------------------------------------------------------- rules

        /// <summary>Send on EVA, move between parts: the kerbal's owner, or a player with Fly by the owner's defaults.</summary>
        public static bool MayCommand(ProtoCrewMember pcm)
        {
            var c = Current; if (c == null || pcm == null || !c._s.InUniverse) return true;
            string owner = c._s.KerbalOwner(pcm.name);
            if (owner.Length == 0 || string.Equals(owner, c.Me, StringComparison.OrdinalIgnoreCase)) return true;
            return Perm.LevelOf(c.Me, c._s.MyNation, owner, Perm.Defaults(c._s.NationOfPlayer(owner)), null) >= Access.Fly;
        }

        /// <summary>
        /// Changes crew seats on a loaded vessel; on the one I look at, its IVA (interiors, seated kerbals, portraits) is rebuilt.
        /// Part.DespawnIVA destroys the interior but keeps Part.internalModel set (KSP 1.12.5 IL), and Unity destroys at the end
        /// of the frame: a SpawnIVA in the same frame reuses the dying interior and the ship is left with no IVA at all (seen
        /// 2026-12-06: no IVA kerbals, no portraits, FreeIVA hatches gone). So the field is cleared between the two. An IVA
        /// camera on a kerbal being rebuilt goes back to the flight camera first.
        /// </summary>
        public static void ChangeSeats(Vessel v, Action change)
        {
            bool iva = v == FlightGlobals.ActiveVessel;
            if (iva)
            {
                var cm = CameraManager.Instance;
                if (cm != null && (cm.currentCameraMode == CameraManager.CameraMode.IVA || cm.currentCameraMode == CameraManager.CameraMode.Internal)) cm.SetCameraFlight();
                v.DespawnCrew();
                foreach (var p in v.parts) p.internalModel = null;
            }
            change();
            if (iva) v.SpawnCrew();
        }

        public static string OwnerOf(ProtoCrewMember pcm) { var c = Current; return c == null || pcm == null ? "" : c._s.KerbalOwner(pcm.name); }

        /// <summary>
        /// A vessel removed because the universe says so (docked into another, destroyed in someone else's simulation, admin):
        /// Vessel.Die() kills its crew in this game; they are put back as they were. Only the owner's own game loses a kerbal.
        /// </summary>
        public static void Shield(Vessel v, Action remove)
        {
            var before = new List<KeyValuePair<ProtoCrewMember, ProtoCrewMember.RosterStatus>>();
            try { foreach (var c in v.GetVesselCrew()) if (c != null) before.Add(new KeyValuePair<ProtoCrewMember, ProtoCrewMember.RosterStatus>(c, c.rosterStatus)); } catch { }
            remove();
            foreach (var kv in before)
            {
                var st = kv.Key.rosterStatus;
                if ((st == ProtoCrewMember.RosterStatus.Dead || st == ProtoCrewMember.RosterStatus.Missing) && st != kv.Value)
                {
                    kv.Key.rosterStatus = kv.Value;
                    if (Current != null) Current.Shielded++;
                    Debug.Log("[Conjunction] Crew: " + kv.Key.name + " kept " + kv.Value + " (vessel removed by the universe, not lost here)");
                }
            }
        }

        public string Describe()
        {
            int mine = 0, all = _s.Kerbals.Count; foreach (var k in _s.Kerbals.Values) if (IsMine(k)) mine++;
            var roster = HighLogic.CurrentGame != null ? HighLogic.CurrentGame.CrewRoster : null;
            var sb = new System.Text.StringBuilder("crew server=" + all + " mine=" + mine + " sent=" + Sent + " renamed=" + Renamed + " shielded=" + Shielded + " refused=" + Permissions.Refused + " roster=");
            if (roster != null)
            {
                var parts = new List<string>();
                foreach (var p in roster.Crew)
                {
                    string o = _s.KerbalOwner(p.name);
                    parts.Add(p.name.Replace(' ', '_') + ":" + p.rosterStatus + ":" + (o.Length == 0 ? "?" : o) + ":" + p.trait + ":" + p.experienceLevel);
                }
                sb.Append(string.Join(",", parts.ToArray()));
            }
            return sb.ToString();
        }
    }
}
