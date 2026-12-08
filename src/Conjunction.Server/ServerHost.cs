using System;
using System.Linq;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Conjunction.Shared;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Conjunction.Server
{
    /// <summary>
    /// The Conjunction server. Single-threaded: everything except clock-sync replies runs inside Tick().
    /// It never runs physics; it validates, orders and relays.
    /// </summary>
    public sealed partial class ServerHost : INetEventListener
    {
        private sealed class Conn
        {
            public int Id; public string Name; public string Scene = ""; public NetPeer Peer; public HelloInfo Hello; public string Warning;
            public ushort Protocol => Hello.ProtocolVersion; // agreed in the key exchange; the message set to use for this player
            public string Key = ""; internal Admission Admit; // 16: the player's public key (base64) and how they were let in
            public Dictionary<int, double> Near = new Dictionary<int, double>(); public long NearUs; public int BubbleSent = -1; // bubbles
            public long BadStates; // security: states refused for NaN / impossible numbers
            public bool InUniverse; public Guid Controlling; public int DelegateTo; // DelegateTo: player id simulating my vessel, 0 = me
            public double StateTokens = ServerHost.StatesBurst; public long DropWindowUs; public int WindowDrops, WindowStateDrops; public long StateDrops; // own budget for live states
            public double ByteTokens = ServerHost.BytesBurst, MsgTokens = ServerHost.MsgsBurst; public long BudgetUs, EnterUs = long.MinValue / 2, DigestUs = long.MinValue / 2; public int Dropped; // security
            public double[] Gains = new double[3]; public long GainSinceUs = MonoClock.NowUs; // security: gains this 10 min
            public int Firsts; public long FirstsSinceUs = MonoClock.NowUs; // security: space-race firsts claimed this 10 min
            public float Perf = -1; public long FasterSinceUs; public long UtReportUs;
            public long NationPwUs = long.MinValue / 2; // security: last nation password hashed or checked for this player (one per NationPwGapUs)
            public double ChatTokens = Chat.Burst; public long ChatUs = MonoClock.NowUs; // chat rate limit (ServerHost.Chat.cs)
            public double DiagTokens = Diagnostics.UploadBurst; public long DiagUs; // opt-in diagnostics rate limit (ServerHost.Diagnostics.cs)
            public long LostVesselUs; public Guid PendingClaim; public long PendingClaimUs; public Guid Aboard; public long AboardUs; public int BadMessages; // Aboard: the vessel their game is in (last claim, granted or not) // M7: arriving aboard by docking / boarding
            // physics speed score; since when clearly faster than the player ranked above
            public int DockCredit; public long DockCreditUs; public double ResearchCredit; public long ResearchCreditUs; // limits.md
            public Dictionary<Guid, VesselState> LastStates = new Dictionary<Guid, VesselState>(); // anti-exploit teleport check
            // Digest repairs of a vessel this game keeps losing (persistence.md "Repair cap"): digests in a row that lacked it, and
            // the ones given up on (changedUT then): not re-sent until the vessel changes.
            public Dictionary<Guid, int> Missing = new Dictionary<Guid, int>(); public Dictionary<Guid, double> GaveUp = new Dictionary<Guid, double>();
        }

        // Simulator preference (design.md §3 "fastest PC"): ids in order, best first. A newcomer joins at the end; two
        // neighbours swap only when the lower one has been clearly faster (PerfMargin) for PerfHoldUs, so the role does
        // not flap. A swap never interrupts a running close approach: clients only use the order when a new one starts.
        private readonly List<int> _simOrder = new List<int>();
        private const float PerfMargin = 1.2f;
        public static long PerfHoldUs = 10000000; // tests shorten it

        private void UpdateSimOrder(long now)
        {
            var live = new Dictionary<int, Conn>();
            foreach (var c in _conns.Values) live[c.Id] = c;
            _simOrder.RemoveAll(id => !live.ContainsKey(id));
            foreach (var id in live.Keys) if (!_simOrder.Contains(id)) _simOrder.Add(id);
            for (int i = 1; i < _simOrder.Count; i++)
            {
                Conn up = live[_simOrder[i - 1]], me = live[_simOrder[i]];
                bool faster = me.Perf > 0 && (up.Perf <= 0 || me.Perf > up.Perf * PerfMargin);
                if (!faster) { me.FasterSinceUs = 0; continue; }
                if (me.FasterSinceUs == 0) { me.FasterSinceUs = now; continue; }
                if (now - me.FasterSinceUs < PerfHoldUs) continue;
                _simOrder[i - 1] = me.Id; _simOrder[i] = up.Id; me.FasterSinceUs = 0; up.FasterSinceUs = 0;
                Log("Simulator preference: " + me.Name + " (" + me.Perf.ToString("F1") + ") now ahead of " + up.Name + " (" + up.Perf.ToString("F1") + ")");
            }
        }
        private sealed class VesselRecord
        {
            public VesselBlob Blob; public string Owner = ""; public string Nation = ""; public bool Dirty;
            // M7 step 4 (design.md 5a): grants, and the nations ("~player" without one) that found it up close (Track from then on)
            public List<AccessRule> Rules = new List<AccessRule>(); public List<string> Found = new List<string>();
            public byte[] Tail; // fields a newer build appended to the vessel file: written back unchanged (docs/compatibility.md)
            public VesselBlob PlaceOf; public Proximity.Place Place; // M7 4b: position read from this blob (cached)
            // Custody (same idea as LunaMultiplayer's "update lock"): the ONE player whose machine simulates and reports a
            // vessel nobody is flying. Without it every player in range simulated debris on their own and the copies drifted.
            public int Custodian; public long LastWriteUs;
        }
        public static long CustodyTimeoutUs = 12000000; // tests shorten it; // custodian silent this long (vessel left their range): custody is free
        private struct Inbound { public NetPeer Peer; public byte[] Data; }

        private const long RosterIntervalUs = 2000000;
        private long _staleWrites, _badBlobs;
        private long _digests, _repairs; // M6: digests received, vessels re-sent or removed because a client had drifted
        public long Repairs => _repairs;
        public long Digests => _digests; // vessel writes refused because the sender is behind the vessel's last change

        private readonly string _dir;
        private readonly ConcurrentQueue<Inbound> _inbox = new ConcurrentQueue<Inbound>();
        private readonly Dictionary<NetPeer, Conn> _conns = new Dictionary<NetPeer, Conn>();
        private readonly NetDataWriter _writer = new NetDataWriter();
        private readonly NetDataWriter _timeWriter = new NetDataWriter(); // network thread only, under lock
        private NetManager _net;
        private int _nextId = 1;
        private long _nextRosterUs, _nextFlushUs, _lastClockUs;
        private readonly Dictionary<Guid, VesselRecord> _vessels = new Dictionary<Guid, VesselRecord>();
        private readonly List<Guid> _deletedVessels = new List<Guid>();
        // Ids of vessels that were removed. An id never comes back: a late update from a client that had not heard of the
        // removal yet would otherwise put the vessel back (2026-12-02: a docked ship reappeared inside the merged one and both blew up).
        private readonly HashSet<Guid> _gone = new HashSet<Guid>();
        private bool _universeDirty;
        private long _statesRelayed;
        public long StatesRelayed => _statesRelayed;

        public int VesselCount => _vessels.Count;
        private string VesselDir => Path.Combine(_dir, "vessels");

        public ServerConfig Config { get; private set; }
        public Universe Universe { get; private set; }
        // Security: names from players (vessels, nations) go into the console, command-output.txt and the admin page's log;
        // control characters (terminal escapes, fake new lines) are shown as '?' so a log line cannot be forged.
        private Action<string> _log = delegate { };
        public Action<string> Log { get { var l = _log; return line => l(CleanLog(line)); } set { _log = value ?? delegate { }; } }
        public static string CleanLog(string s)
        {
            if (s == null) return "";
            char[] a = null;
            for (int i = 0; i < s.Length; i++) if (char.IsControl(s[i]) || s[i] == (char)0x2028 || s[i] == (char)0x2029) { if (a == null) a = s.ToCharArray(); a[i] = '?'; }
            return a == null ? s : new string(a);
        }
        /// <summary>Added to the monotonic clock to form server time. Tests use it to prove offsets are really estimated.</summary>
        public long TimeShiftUs;
        public int Port => _net != null ? _net.LocalPort : 0;
        public int PlayerCount => _conns.Count;
        public long ServerNowUs => MonoClock.NowUs + TimeShiftUs;

        private string ConfigPath => Path.Combine(_dir, "config.json");
        private string UniversePath => Path.Combine(_dir, "universe.json");

        public ServerHost(string dataDir, Action<string> log = null)
        {
            _dir = dataDir; if (log != null) Log = log;
            Directory.CreateDirectory(_dir);
            DataVersion.Prepare(_dir, Log); // refuses data from a newer format; upgrades an older one after copying it (docs/compatibility.md)
            Config = Store.Load<ServerConfig>(ConfigPath);
            if (!File.Exists(ConfigPath)) Store.Save(ConfigPath, Config);
            Universe = Store.Load<Universe>(UniversePath);
            // JSON gives back a case-sensitive dictionary; names must be case-insensitive.
            Universe.Players = new Dictionary<string, KnownPlayer>(Universe.Players, StringComparer.OrdinalIgnoreCase);
            Universe.Nations = new Dictionary<string, Nation>(Universe.Nations ?? new Dictionary<string, Nation>(), StringComparer.OrdinalIgnoreCase);
            LoadVessels();
            LoadServerIdentity();
        }

        // Vessel file: [name length int32][name utf8][owner length int32][owner utf8][blob]. One file per vessel.
        private void LoadVessels()
        {
            Directory.CreateDirectory(VesselDir);
            foreach (var file in Directory.GetFiles(VesselDir, "*.vessel"))
            {
                try
                {
                    Guid id = new Guid(Path.GetFileNameWithoutExtension(file));
                    _vessels[id] = ReadVesselFile(file, id);
                }
                catch (Exception e) { Log("Skipping unreadable vessel file " + Path.GetFileName(file) + ": " + e.Message); }
            }
            // M6: removed ids stay removed after a restart (a client that reconnects with an old copy must not bring one back).
            string bin = Path.Combine(VesselDir, "removed");
            if (Directory.Exists(bin))
                foreach (var file in Directory.GetFiles(bin, "*.vessel"))
                {
                    string n = Path.GetFileNameWithoutExtension(file); int dash = n.IndexOf('-');
                    Guid id; if (Guid.TryParse(dash > 0 ? n.Substring(0, dash) : n, out id) && !_vessels.ContainsKey(id)) _gone.Add(id);
                }
        }

        // Vessel file: [name][owner][blob length int32][blob][changed UT double][nation][rules][found] (later fields optional).
        private VesselRecord ReadVesselFile(string file, Guid id)
        {
            using (var br = new BinaryReader(File.OpenRead(file)))
            {
                string name = br.ReadString(); string owner = br.ReadString();
                byte[] data = br.ReadBytes(br.ReadInt32());
                double changed = br.BaseStream.Position + 8 <= br.BaseStream.Length ? br.ReadDouble() : 0; // added in v0.6.0
                string nation = br.BaseStream.Position < br.BaseStream.Length ? br.ReadString() : NationOf(owner); // added in v0.8.0
                var vr = new VesselRecord { Blob = new VesselBlob { Id = id, Name = name, Data = data, ChangedUT = changed }, Owner = owner, Nation = nation };
                if (br.BaseStream.Position < br.BaseStream.Length) // added in v0.9.0
                {
                    int nr = br.ReadInt32(); for (int k = 0; k < nr; k++) vr.Rules.Add(new AccessRule { Kind = br.ReadByte(), Name = br.ReadString(), Level = (Access)br.ReadByte() });
                    int nf = br.ReadInt32(); for (int k = 0; k < nf; k++) vr.Found.Add(br.ReadString());
                    long rest = br.BaseStream.Length - br.BaseStream.Position;
                    if (rest > 0) vr.Tail = br.ReadBytes((int)Math.Min(rest, 64 * 1024 * 1024));
                }
                else vr.Rules = Perm.Defaults(nation);
                return vr;
            }
        }

        // ---------------------------------------------------------------- R6 backups
        private long _nextBackupUs;
        public string BackupDir => Path.Combine(_dir, "backups");

        /// <summary>Copy universe.json and vessels/ (not vessels/removed) to backups/yyyyMMdd-HHmmss; keep the newest BackupKeep.</summary>
        public string Backup()
        {
            FlushVessels();
            string to = Path.Combine(BackupDir, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"));
            try
            {
                Directory.CreateDirectory(Path.Combine(to, "vessels"));
                if (File.Exists(UniversePath)) File.Copy(UniversePath, Path.Combine(to, "universe.json"), true);
                if (File.Exists(ConfigPath)) File.Copy(ConfigPath, Path.Combine(to, "config.json"), true);
                string stamp = Path.Combine(_dir, DataVersion.FileName); if (File.Exists(stamp)) File.Copy(stamp, Path.Combine(to, DataVersion.FileName), true);
                if (File.Exists(ServerKeyPath)) { File.Copy(ServerKeyPath, Path.Combine(to, "server-identity.key"), true); PlayerIdentity.RestrictToOwner(Path.Combine(to, "server-identity.key")); }
                foreach (var f in Directory.GetFiles(VesselDir, "*.vessel")) File.Copy(f, Path.Combine(to, "vessels", Path.GetFileName(f)), true);
                var all = Directory.GetDirectories(BackupDir); Array.Sort(all, StringComparer.Ordinal);
                for (int i = 0; i < all.Length - Math.Max(1, Config.BackupKeep); i++) Directory.Delete(all[i], true);
                Log("Backup written: " + to);
                return to;
            }
            catch (Exception e) { Log("ERROR writing backup: " + e.Message); return null; }
        }

        private void FlushVessels()
        {
            try
            {
                foreach (var id in _deletedVessels)
                {
                    // R2/R6: never hard-delete. A wrongly removed vessel can be restored by moving the file back.
                    string f = Path.Combine(VesselDir, id.ToString("N") + ".vessel");
                    string bin = Path.Combine(VesselDir, "removed");
                    Directory.CreateDirectory(bin);
                    string to = Path.Combine(bin, id.ToString("N") + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".vessel");
                    // Never written yet (removed within 5 s of being made): an empty file still records the removal (M6: survives a restart).
                    // Debris cleanup (limits.md): the file goes, only the empty marker stays (the removal still survives a restart).
                    if (_purge.Remove(id)) { if (File.Exists(f)) File.Delete(f); File.WriteAllBytes(to, new byte[0]); }
                    else if (File.Exists(f)) File.Move(f, to, true); else File.WriteAllBytes(to, new byte[0]);
                }
                _deletedVessels.Clear();
                foreach (var kv in _vessels)
                {
                    if (!kv.Value.Dirty) continue;
                    string f = Path.Combine(VesselDir, kv.Key.ToString("N") + ".vessel"), tmp = f + ".tmp";
                    using (var bw = new BinaryWriter(File.Create(tmp)))
                    {
                        bw.Write(kv.Value.Blob.Name); bw.Write(kv.Value.Owner);
                        bw.Write(kv.Value.Blob.Data.Length); bw.Write(kv.Value.Blob.Data); bw.Write(kv.Value.Blob.ChangedUT); bw.Write(kv.Value.Nation ?? "");
                        bw.Write(kv.Value.Rules.Count); foreach (var ru in kv.Value.Rules) { bw.Write(ru.Kind); bw.Write(ru.Name ?? ""); bw.Write((byte)ru.Level); }
                        bw.Write(kv.Value.Found.Count); foreach (var fo in kv.Value.Found) bw.Write(fo);
                        if (kv.Value.Tail != null) bw.Write(kv.Value.Tail);
                    }
                    File.Move(tmp, f, true);
                    kv.Value.Dirty = false;
                }
            }
            catch (Exception e) { Log("ERROR saving vessels: " + e.Message); }
            if (_universeDirty) { _universeDirty = false; SaveUniverse(); }
        }

        private int InUniverseCount { get { int n = 0; foreach (var c in _conns.Values) if (c.InUniverse) n++; return n; } }

        private void BroadcastControl()
        {
            _writer.Reset(); _writer.Put((byte)MsgType.ControlState);
            int n = 0; foreach (var c in _conns.Values) if (c.Controlling != Guid.Empty) n++;
            _writer.Put(n);
            foreach (var c in _conns.Values) if (c.Controlling != Guid.Empty) { Wire.PutGuid(_writer, c.Controlling); _writer.Put(c.Id); _writer.Put(c.DelegateTo); }
            int m = 0; foreach (var v in _vessels) if (v.Value.Custodian != 0 && ControllerOf(v.Key) == null) m++;
            _writer.Put(m);
            foreach (var v in _vessels) if (v.Value.Custodian != 0 && ControllerOf(v.Key) == null) { Wire.PutGuid(_writer, v.Key); _writer.Put(v.Value.Custodian); }
            foreach (var c in _conns.Values) if (c.InUniverse) c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        private readonly Dictionary<string, long> _controlAsks = new Dictionary<string, long>(); // "vessel:requester" -> expires (us)

        private Conn ControllerOf(Guid vessel)
        {
            foreach (var c in _conns.Values) if (c.Controlling == vessel) return c;
            return null;
        }

        /// <summary>May this player write the vessel? Yes if nobody flies it, they fly it, or its pilot delegated it to them.</summary>
        private bool MayWrite(Conn c, Guid vessel)
        {
            var pilot = ControllerOf(vessel);
            if (pilot != null) return pilot == c || pilot.DelegateTo == c.Id;
            VesselRecord rec;
            if (!_vessels.TryGetValue(vessel, out rec) || rec.Custodian == 0 || rec.Custodian == c.Id) return true;
            var holder = ById(rec.Custodian);
            return holder == null || !holder.InUniverse || MonoClock.NowUs - rec.LastWriteUs > CustodyTimeoutUs;
        }

        // The furthest universe time c can plausibly be at: its last report plus full warp (100 000x) since then, plus slack.
        private double MaxUtOf(Conn c)
        {
            double ut = FurthestUt(); // anyone may sync forward to the player furthest ahead
            double since = c.UtReportUs > 0 ? (MonoClock.NowUs - c.UtReportUs) / 1e6 : 60;
            return ut + (since + 10) * 100000;
        }

        // security: totals per nation / universe and per player, and the shape of ids that become keys.
        /// <summary>Most a player may gain in 10 minutes: funds, science, reputation (stock contracts pay well under this).</summary>
        public static double[] GainLimit = { 5000000, 20000, 2000 };
        public static int MaxFirstsPer10Min = 40;
        public static int MaxProgressEntries = 5000, MaxVessels = 5000; // per-player vessel and part limits: ServerHost.Limits.cs
        private static bool Plain(string s, string extra)
        {
            foreach (char ch in s) if (!(char.IsLetterOrDigit(ch) && ch < 128) && ch != '_' && ch != '-' && ch != '.' && extra.IndexOf(ch) < 0) return false;
            return true;
        }

        // security: per-connection budgets for valid traffic. Over budget = dropped (counted); a client that keeps
        // flooding is disconnected. Heavy requests (whole-universe replies) are limited to one per HeavyEveryUs.
        public static double BytesPerSecond = 4 * 1024 * 1024, BytesBurst = 24 * 1024 * 1024, MsgsPerSecond = 400, MsgsBurst = 2000;
        public static long HeavyEveryUs = 2000000; public static int FloodKick = 5000;
        // Live states (State / Poses) have their own budget: a big crash puts 50+ pieces in one player's custody, and their
        // states must never starve that player's vessel updates or count as flooding (2026-12-06: honest players kicked every
        // 7 s after a runway crash). Over budget they are dropped (the next one replaces them anyway). A sender is cut off
        // only for StateFloodKick drops within one FloodWindowUs: thousands per second beyond the budget, never a real game.
        public static double StatesPerSecond = 600, StatesBurst = 1200; public static int StateFloodKick = 50000; public static long FloodWindowUs = 10000000;
        private long _dropped, _stateDropped;
        public long Dropped => _dropped;
        public long StateDropped => _stateDropped;
        private bool Admit(Conn c, byte[] data, long now)
        {
            double dt = c.BudgetUs == 0 ? 0 : (now - c.BudgetUs) / 1e6; c.BudgetUs = now;
            if (dt > 0) { c.ByteTokens = Math.Min(BytesBurst, c.ByteTokens + dt * BytesPerSecond); c.MsgTokens = Math.Min(MsgsBurst, c.MsgTokens + dt * MsgsPerSecond); c.StateTokens = Math.Min(StatesBurst, c.StateTokens + dt * StatesPerSecond); }
            var t = data.Length > 0 ? (MsgType)data[0] : MsgType.Status;
            bool live = t == MsgType.State || t == MsgType.Poses;
            long last = t == MsgType.EnterReq ? c.EnterUs : t == MsgType.Digest ? c.DigestUs : long.MinValue / 2;
            bool ok = (live ? c.StateTokens >= 1 : c.MsgTokens >= 1) && c.ByteTokens >= data.Length && now - last >= HeavyEveryUs;
            if (ok)
            {
                if (live) c.StateTokens -= 1; else c.MsgTokens -= 1;
                c.ByteTokens -= data.Length;
                if (t == MsgType.EnterReq) c.EnterUs = now; else if (t == MsgType.Digest) c.DigestUs = now;
                return true;
            }
            // Flooding is judged per window: drops long ago (a busy minute last hour) never add up to a kick.
            if (now - c.DropWindowUs > FloodWindowUs) { c.DropWindowUs = now; c.WindowDrops = 0; c.WindowStateDrops = 0; }
            if (live)
            {
                _stateDropped++; c.StateDrops++; c.WindowStateDrops++;
                if (c.StateDrops == 1 || c.StateDrops % 10000 == 0) Log(c.Name + " sends more live states than its budget (" + StatesPerSecond + "/s): " + c.StateDrops + " dropped so far");
                if (StateFloodKick > 0 && c.WindowStateDrops == StateFloodKick) { Log(c.Name + " kept flooding live states (" + c.WindowStateDrops + " dropped in " + FloodWindowUs / 1000000 + " s): disconnected"); c.Peer.Disconnect(); }
                return false;
            }
            _dropped++; c.Dropped++; c.WindowDrops++;
            if (c.Dropped <= 3) Log(c.Name + " over its message budget: " + t + " (" + data.Length + " bytes) dropped");
            if (FloodKick > 0 && c.WindowDrops == FloodKick) { Log(c.Name + " kept flooding (" + c.WindowDrops + " dropped in " + FloodWindowUs / 1000000 + " s): disconnected"); c.Peer.Disconnect(); }
            return false;
        }

        private const double RaceFirstTolS = 1; // two claims this close in game time: the one already on the board keeps it

        private double FurthestUt()
        {
            double ut = Universe.CommonTime;
            foreach (var kp in Universe.Players.Values) if (kp.UniverseTime > ut) ut = kp.UniverseTime;
            return ut;
        }

        private int OwnedBy(string player) { int n = 0; foreach (var v in _vessels.Values) if (string.Equals(v.Owner, player, StringComparison.OrdinalIgnoreCase)) n++; return n; }

        private bool FliesOrSimulates(Conn c, Guid vessel)
        {
            var pilot = ControllerOf(vessel);
            return pilot != null && (pilot == c || pilot.DelegateTo == c.Id);
        }

        private Conn ById(int id) { foreach (var c in _conns.Values) if (c.Id == id) return c; return null; }

        private void RelayToUniverse(Conn except)
        {
            foreach (var c in _conns.Values) if (c.InUniverse && c != except) c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>Fetch SpaceODY's mod compatibility data from the repo at start (tests turn it off: no network).</summary>
        public static bool CompatFetch = true;
        private volatile string _compatText;
        private string CompatCache => Path.Combine(_dir, ModCompatData.CacheName);

        public bool Start(int portOverride = -1)
        {
            var compat = ModCompatData.LoadLocal(CompatCache, Log);
            if (compat != null) Log("Mod compatibility data: " + compat.Source + ", issued " + compat.Issued + ", " + compat.Mods.Count + " mods");
            if (CompatFetch) System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    using (var h = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(8) })
                    using (var r = await h.GetAsync(ModCompatData.RepoUrl).ConfigureAwait(false))
                    {
                        if (!r.IsSuccessStatusCode) return;   // 404 while the repo is private: the built-in copy stays
                        var b = await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (b.Length <= ModCompatData.MaxBytes) _compatText = System.Text.Encoding.UTF8.GetString(b);
                    }
                }
                catch (Exception) { }
            });
            if (!LoadModPack()) return false;
            _layer = new SecureLayer(true);
            _net = new NetManager(this, _layer) { UnsyncedReceiveEvent = true, AutoRecycle = true, DisconnectTimeout = 10000, UnconnectedMessagesEnabled = true };
            int port = portOverride >= 0 ? portOverride : Config.Port;
            if (!_net.Start(port)) { Log("Could not bind UDP port " + port); _net = null; return false; }
            Log("\"" + Config.ServerName + "\" listening on UDP " + _net.LocalPort + ", protocol " + Protocol.Version + ", encrypted");
            Log("Server identity " + ServerFingerprint + ": players see this the first time they join. Keep server-identity.key with your backups.");
            if (Universe.HasReference)
                Log("Reference install: KSP " + Universe.KspVersion + ", DLC [" + Universe.Dlc + "], " + Universe.PartCount + " parts");
            else
                Log("No reference install yet: the first player to join defines it");
            ListingStart();
            return true;
        }

        public void Stop()
        {
            if (_net == null) return;
            ListingStop();
            _net.Stop(true); _net = null; _conns.Clear();
            FlushVessels();
            SaveUniverse();
        }

        public void ResetReference()
        {
            Universe.KspVersion = ""; Universe.Dlc = ""; Universe.PartCount = 0; Universe.PartsHash = ""; Universe.PartNames.Clear(); Universe.TechCosts.Clear(); _partSet = null;
            SaveUniverse();
            Log("Reference install cleared; the next player to join defines it");
        }

        public IEnumerable<string> DescribePlayers()
        {
            foreach (var c in _conns.Values) yield return "#" + c.Id + " " + c.Name + " [" + c.Scene + "] " + c.Peer.Ping + " ms";
        }

        public void Tick()
        {
            var ct = _compatText; if (ct != null) { _compatText = null; ModCompatData.Offer(ct, CompatCache, Log); } // applied on the server thread
            if (_net == null) return;
            _net.PollEvents();
            ListingTick();

            Inbound msg;
            while (_inbox.TryDequeue(out msg))
            {
                Conn c;
                if (!_conns.TryGetValue(msg.Peer, out c)) continue;
                if (!Admit(c, msg.Data, MonoClock.NowUs)) continue;
                try { Handle(c, msg.Data); }
                catch (Exception e)
                {
                    // M8: a broken or hostile client cannot flood the log or keep the server busy forever
                    c.BadMessages++; _badMessages++;
                    if (c.BadMessages <= 5) Log("Bad message from " + c.Name + ": " + e.Message);
                    if (Config.MaxBadMessages > 0 && c.BadMessages == Config.MaxBadMessages)
                    { Log(c.Name + " sent " + c.BadMessages + " malformed messages: disconnected"); c.Peer.Disconnect(); }
                }
            }

            long now = MonoClock.NowUs;
            PruneSessions(now);
            // R1: the common clock only runs while somebody is actually in the universe.
            if (_lastClockUs != 0 && InUniverseCount > 0) { Universe.CommonTime += (now - _lastClockUs) / 1000000.0; _universeDirty = true; }
            _lastClockUs = now;
            try { DebrisTick(now); } catch (Exception e) { Log("ERROR in the debris cleanup: " + e.Message); }
            DiagTick(now);
            if (now >= _nextFlushUs) { _nextFlushUs = now + 5000000; FlushVessels(); }
            if (now >= _nextFindUs) { _nextFindUs = now + 1000000; FlushKerbals(); try { FindHidden(); } catch (Exception e) { Log("ERROR finding hidden vessels: " + e.Message); } }
            if (Config.BackupMinutes > 0 && InUniverseCount > 0)
            {
                if (_nextBackupUs == 0) _nextBackupUs = now + Config.BackupMinutes * 60000000L;
                else if (now >= _nextBackupUs) { _nextBackupUs = now + Config.BackupMinutes * 60000000L; Backup(); }
            }

            if (now >= _nextBubbleUs) { _nextBubbleUs = now + BubbleIntervalUs; try { PlanBubbles(now); } catch (Exception e) { Log("ERROR planning bubbles: " + e.Message); } }
            if (now >= _nextRosterUs && _conns.Count > 0)
            {
                _nextRosterUs = now + RosterIntervalUs;
                bool freed = false;
                foreach (var v in _vessels.Values) if (v.Custodian != 0 && now - v.LastWriteUs > CustodyTimeoutUs) { v.Custodian = 0; freed = true; }
                if (freed) BroadcastControl();
                if (_controlAsks.Count > 0)
                    foreach (var kv in new List<KeyValuePair<string, long>>(_controlAsks))
                    {
                        if (kv.Value > now) continue;
                        _controlAsks.Remove(kv.Key);
                        int rid; var req = int.TryParse(kv.Key.Substring(kv.Key.IndexOf(':') + 1), out rid) ? ById(rid) : null;
                        if (req != null) SendFeedTo(req, "No answer to your control request");
                    }
                UpdateSimOrder(now);
                _writer.Reset(); _writer.Put((byte)MsgType.Roster); _writer.Put(_conns.Count);
                foreach (var c in _conns.Values) { _writer.Put(c.Id); _writer.Put(c.Scene); _writer.Put(c.Peer.Ping); _writer.Put(_simOrder.IndexOf(c.Id)); _writer.Put(c.Perf);
                    KnownPlayer kp; _writer.Put(Universe.Players.TryGetValue(c.Name, out kp) ? kp.UniverseTime : 0.0);
                    _writer.Put(c.UtReportUs > 0 ? now - c.UtReportUs : -1L); }
                foreach (var c in _conns.Values) c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
            }
        }

        private void Handle(Conn c, byte[] data)
        {
            var r = new NetDataReader(data);
            switch ((MsgType)r.GetByte())
            {
                case MsgType.Status:
                    c.Scene = r.GetString(32);
                    break;

                case MsgType.Perf:
                {
                    float p = r.GetFloat();
                    if (!float.IsNaN(p) && p >= 0 && p <= 100) c.Perf = p; // security: the client's score is at most ~75 (50 physics + 24 frames)
                    break;
                }

                case MsgType.EnterReq:
                {
                    // Where a player's clock starts (2026-12-06): a returning player picks up at their own last time,
                    // never pushed forward; a new player (no time of their own yet) starts at the newest time anyone has reached.
                    KnownPlayer known;
                    double start = Universe.Players.TryGetValue(c.Name, out known) && known.UniverseTime > 0 ? known.UniverseTime : FurthestUt();
                    int visible = 0; foreach (var v in _vessels.Values) if (Visible(c, v)) visible++;
                    _writer.Reset(); _writer.Put((byte)MsgType.SnapshotBegin); _writer.Put(start); _writer.Put(visible);
                    c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
                    foreach (var v in _vessels.Values)
                    {
                        if (!Visible(c, v)) continue; // M7 4b: hidden from this player
                        _writer.Reset(); _writer.Put((byte)MsgType.VesselUpdate); Wire.PutVessel(_writer, v.Blob);
                        c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
                    }
                    c.InUniverse = true;
                    SendAllMeta(c);
                    SendProgress(c);
                    SendKerbals(c, null);
                    if (Universe.Players.TryGetValue(c.Name, out known) && known.Scenarios != null)
                        foreach (var kv in known.Scenarios)
                        { _writer.Reset(); _writer.Put((byte)MsgType.PlayerScenario); _writer.Put(kv.Key); _writer.Put(kv.Value.Length); _writer.Put(kv.Value); c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered); }
                    BroadcastControl();
                    SendGameSettings(c); // M10: the universe's difficulty settings, before the client builds its game
                    _writer.Reset(); _writer.Put((byte)MsgType.SnapshotEnd);
                    c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
                    SendFeed(c.Name + " entered the universe (" + _vessels.Count + " vessels)");
                    break;
                }
                case MsgType.LeaveUniverse:
                    LeaveUniverse(c);
                    break;

                case MsgType.Achieved:
                {
                    if (!c.InUniverse) break;
                    string path = r.GetString(120); double ut = r.GetDouble(); byte kind = r.AvailableBytes > 0 ? r.GetByte() : (byte)0;
                    if (double.IsNaN(ut) || double.IsInfinity(ut)) { NonFinite(c, "achievement " + path); break; }
                    var np = ProgressOf(c.Name);
                    string key = (kind == 1 ? "r:" : "c:") + path;
                    if (!Plain(path, "/") || np.Progress.Count >= MaxProgressEntries) break; // security: known shape, bounded
                    if (path.Length > 0 && !np.Progress.Contains(key)) { np.Progress.Add(key); _universeDirty = true; }
                    if (kind != 0 || path.StartsWith("Records")) break;
                    if (path.Length == 0) break;
                    // Firsts go by game time (UT), not by who reported first (2026-12-06): a later report with an earlier
                    // UT takes the title over. Security: the UT may not be later than the player's clock allows, nor earlier
                    // than the last time they reported (time never moves backwards; a claim "at UT 0" is moved to their clock).
                    if (double.IsNaN(ut) || double.IsInfinity(ut)) break;
                    KnownPlayer kpUt; double floor = Universe.Players.TryGetValue(c.Name, out kpUt) ? kpUt.UniverseTime : 0;
                    ut = Math.Min(Math.Max(ut, floor - RaceFirstTolS), MaxUtOf(c));
                    string nation = NationOf(c.Name);
                    var held = Universe.Firsts.Find(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
                    if (held == null && Universe.Firsts.Count >= MaxProgressEntries) break;
                    if (held != null && (ut >= held.UT - RaceFirstTolS || string.Equals(held.Player, c.Name, StringComparison.OrdinalIgnoreCase))) break;
                    // security: a real game reaches a handful of firsts per flight. A client claiming them by the hundred would fill
                    // the board (MaxProgressEntries) so nobody could record a first again, and rewrite the universe file each time.
                    long nowF = MonoClock.NowUs; if (nowF - c.FirstsSinceUs > 600000000) { c.FirstsSinceUs = nowF; c.Firsts = 0; }
                    if (++c.Firsts > MaxFirstsPer10Min) { if (c.Firsts == MaxFirstsPer10Min + 1) Log(c.Name + " claims more space-race firsts than a game can reach (" + MaxFirstsPer10Min + " in 10 min): further claims ignored"); break; }
                    string was = held == null ? null : (held.Nation.Length > 0 ? held.Nation : held.Player) + " (" + held.Player + ")";
                    if (held == null) Universe.Firsts.Add(held = new RaceFirstRecord { Path = path });
                    held.Nation = nation; held.Player = c.Name; held.Utc = DateTime.UtcNow; held.UT = ut;
                    SaveUniverse();
                    if (was != null) Log("First reassigned by game time: " + path + " now " + c.Name + " at UT " + ut.ToString("F0") + ", was " + was);
                    SendFeed("FIRST: " + (nation.Length > 0 ? nation : c.Name) + " - " + RaceFirst.Title(path) + " (" + c.Name + ")"
                             + (was != null ? ", earlier in game time than " + was : ""), FeedKind.Achievement);
                    SendBoard(null);
                    break;
                }
                case MsgType.Currency:
                {
                    if (!c.InUniverse) break;
                    int seq = r.GetInt(); byte kind = r.GetByte(); double delta = r.GetDouble(); int reason = r.GetInt();
                    if (seq <= SeqOf(c.Name)) break;
                    if (double.IsNaN(delta) || double.IsInfinity(delta)) { NonFinite(c, kind == 0 ? "funds" : kind == 1 ? "science" : "reputation"); break; }
                    _progressSeqs[c.Name] = seq;
                    var np = ProgressOf(c.Name);
                    // security (cheap part): gains per player are bounded per 10 minutes; a refused gain is logged and
                    // the nation's true totals are sent back so that game corrects itself. Spending is never limited.
                    if (kind <= 2 && delta > 0)
                    {
                        long now = MonoClock.NowUs; if (now - c.GainSinceUs > 600000000) { c.GainSinceUs = now; c.Gains = new double[3]; }
                        if (c.Gains[kind] + delta > GainLimit[kind])
                        {
                            Log(c.Name + " gain refused: " + (kind == 0 ? "funds" : kind == 1 ? "science" : "reputation") + " +" + delta.ToString("F0") + " (already +" + c.Gains[kind].ToString("F0") + " in 10 min, limit " + GainLimit[kind] + ")");
                            BroadcastProgress(c.Name); break;
                        }
                        c.Gains[kind] += delta;
                    }
                    if (kind == 1 && delta < 0 && reason == ReasonTechResearch) ResearchSpent(c, delta); // anti-exploit: research must be paid
                    if (kind == 0) np.Funds += delta; else if (kind == 1) np.Science += (float)delta; else if (kind == 2) np.Reputation += (float)delta;
                    _universeDirty = true;
                    BroadcastProgress(c.Name);
                    break;
                }
                case MsgType.Tech:
                {
                    if (!c.InUniverse) break;
                    int seq = r.GetInt(); string tech = r.GetString(64); int cost = r.GetInt();
                    if (seq <= SeqOf(c.Name)) break;
                    if (!Plain(tech, "") || cost < 0 || cost > 100000) break; // security: a tech id, a plausible cost
                    _progressSeqs[c.Name] = seq;
                    var np = ProgressOf(c.Name);
                    if (np.Techs.Contains(tech))
                    {
                        np.Science += Math.Max(0, cost); // R4: researched twice at the same moment: the second one is paid back
                        SendFeedTo(c, tech + " was already researched by your nation: " + cost + " science refunded");
                        Log(c.Name + " researched " + tech + " again: refunded " + cost);
                    }
                    else if (np.Techs.Count >= MaxProgressEntries) break;
                    else if (!ResearchPaid(c, tech, cost, out string unpaid) || (Limits.AntiExploit && np.Science < -0.5f))
                    {
                        // anti-exploit (limits.md): not paid, or the nation did not have the science (two members at once): refused, the spend refunded
                        if (unpaid == null) { int back = Universe.TechCosts.TryGetValue(tech, out int rc) ? rc : cost; np.Science += back; unpaid = "your nation did not have the science (" + back + " refunded)"; }
                        SendFeedTo(c, "Research of " + tech + " refused: " + unpaid, FeedKind.Alert);
                        LimitHit(c.Name, "research", tech + ": " + unpaid);
                    }
                    else { np.Techs.Add(tech); Log(c.Name + " researched " + tech + " for " + NationKey(c.Name)); }
                    _universeDirty = true;
                    BroadcastProgress(c.Name);
                    break;
                }
                case MsgType.Reference:
                {
                    if (!c.InUniverse) break;
                    int n = r.GetInt();
                    if (n <= 0 || n > ReferenceData.MaxBytes || n > r.AvailableBytes) break;
                    var b = new byte[n]; r.GetBytes(b, n);
                    OnReference(c, b);
                    break;
                }
                case MsgType.SettingsSchema:
                {
                    int n = r.GetInt();
                    if (n <= 0 || n > GameSettings.MaxSchemaBytes || n > r.AvailableBytes) break;
                    var b = new byte[n]; r.GetBytes(b, n);
                    OnSettingsSchema(c, b);
                    break;
                }
                case MsgType.Facility:
                {
                    if (!c.InUniverse) break;
                    int seq = r.GetInt(); string fid = r.GetString(80); float level = r.GetFloat(); double paid = r.GetDouble();
                    if (seq <= SeqOf(c.Name)) break;
                    _progressSeqs[c.Name] = seq; // processed (also when refused below), so the client's ack moves on
                    // security: a plain "Folder/Name" id, a level in 0..1, a plausible price
                    if (float.IsNaN(level) || float.IsInfinity(level) || double.IsNaN(paid) || double.IsInfinity(paid)) { NonFinite(c, "facility " + fid); break; }
                    if (!FacilityId(fid) || float.IsNaN(level) || level < 0f || level > 1f || double.IsNaN(paid) || paid < 0 || paid > 10000000) break;
                    var np = ProgressOf(c.Name);
                    float had; np.Facilities.TryGetValue(fid, out had);
                    if (level <= had + 1e-4f && paid <= 0) break; // nothing paid, nothing new: ignore (no refund, no broadcast)
                    if (level <= had + 1e-4f)
                    {
                        np.Funds += paid; // upgraded twice at the same moment (or already had it): the second one is paid back
                        SendFeedTo(c, fid.Substring(fid.LastIndexOf('/') + 1) + " was already upgraded by your nation: " + paid.ToString("F0") + " funds refunded");
                        Log(c.Name + " upgraded " + fid + " again: refunded " + paid.ToString("F0"));
                    }
                    else if (np.Facilities.Count >= 64 && !np.Facilities.ContainsKey(fid)) break;
                    else { np.Facilities[fid] = level; Log(c.Name + " upgraded " + fid + " to " + level.ToString("F2") + " for " + NationKey(c.Name)); }
                    _universeDirty = true;
                    BroadcastProgress(c.Name);
                    break;
                }
                case MsgType.PlayerScenario:
                {
                    if (!c.InUniverse) break;
                    string name = r.GetString(64); int n = r.GetInt();
                    if (Array.IndexOf(Protocol.PlayerScenarios, name) < 0 || n < 0 || n > Protocol.MaxScenarioBytes || n > r.AvailableBytes) break;
                    var b = new byte[n]; r.GetBytes(b, n);
                    KnownPlayer kp;
                    if (!Universe.Players.TryGetValue(c.Name, out kp)) break;
                    if (kp.Scenarios == null) kp.Scenarios = new Dictionary<string, byte[]>();
                    kp.Scenarios[name] = b; _universeDirty = true;
                    break;
                }
                case MsgType.KerbalReport:
                {
                    if (!c.InUniverse) break;
                    int n = r.GetInt();
                    for (int i = 0; i < n && i < 1000; i++) { var k = KerbalInfo.Get(r); if (k == null) break; KerbalReport(c, k); }
                    break;
                }
                case MsgType.VesselRules:
                {
                    if (!c.InUniverse) break; // security
                    var id = Wire.GetGuid(r); var rules = Perm.GetRules(r);
                    VesselRecord rec;
                    if (!_vessels.TryGetValue(id, out rec)) break;
                    // security: an ownerless vessel is not anyone's to re-rule
                    if (!string.Equals(rec.Owner, c.Name, StringComparison.OrdinalIgnoreCase) || rec.Owner.Length == 0)
                    { _permRefusals++; SendFeedTo(c, "Only " + rec.Owner + " can change who may use " + rec.Blob.Name); break; }
                    ApplyRules(id, rec, rules, c.Name);
                    break;
                }
                case MsgType.ChatSend: HandleChat(c, r); break;
                case MsgType.NationManage:
                {
                    var op = (NationOp)r.GetByte(); string arg = r.GetString(NationInfo.MaxPasswordLength);
                    string why = FounderManage(c, op, arg);
                    if (why != null) SendFeedTo(c, why, FeedKind.Notice);
                    break;
                }
                case MsgType.DiagUpload: HandleDiagUpload(c, r); break;
                case MsgType.DiagDelete: HandleDiagDelete(c); break;

                case MsgType.NationJoin:
                {
                    string name = r.GetString(64).Trim(), color = r.GetString(16), flag = r.GetString(200);
                    string pw = r.AvailableBytes > 0 ? r.GetString(NationInfo.MaxPasswordLength) : "";
                    string why = PlayerJoinNation(c, name, color, flag, pw);
                    if (why != null) SendFeedTo(c, why, FeedKind.NationRefused);
                    break;
                }

                case MsgType.Digest:
                {
                    if (!c.InUniverse) break;
                    int n = r.GetInt();
                    if (n < 0 || n > 100000) break;
                    var held = new HashSet<Guid>(); int sent = 0, removed = 0;
                    for (int i = 0; i < n; i++)
                    {
                        var id = Wire.GetGuid(r); double changed = r.GetDouble();
                        held.Add(id);
                        VesselRecord v;
                        if (!_vessels.TryGetValue(id, out v) || !Visible(c, v))
                        {
                            _writer.Reset(); _writer.Put((byte)MsgType.VesselRemove); Wire.PutGuid(_writer, id);
                            c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered); removed++;
                        }
                        // Its copy is older than mine by more than the ghost tolerance: an update it missed.
                        else if (v.Blob.ChangedUT > changed + Wire.GhostToleranceS && ControllerOf(id) != c && v.Custodian != c.Id)
                        {
                            _writer.Reset(); _writer.Put((byte)MsgType.VesselUpdate); Wire.PutVessel(_writer, v.Blob);
                            c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered); sent++;
                        }
                    }
                    List<VesselRecord> lost = null;
                    foreach (var v in _vessels.Values)
                    {
                        var vid = v.Blob.Id;
                        if (held.Contains(vid)) { c.Missing.Remove(vid); c.GaveUp.Remove(vid); continue; }
                        if (!Visible(c, v)) continue;
                        // A vessel this game keeps losing (stock destroyed it again, e.g. a wreck at FLYING on the ground) is not
                        // re-sent forever: after MissingRepairLimit digests in a row it is removed or no longer re-sent to them.
                        c.Missing.TryGetValue(vid, out int miss); c.Missing[vid] = ++miss;
                        if (c.GaveUp.TryGetValue(vid, out double at)) { if (v.Blob.ChangedUT <= at) continue; c.GaveUp.Remove(vid); c.Missing[vid] = miss = 1; }
                        if (miss > MissingRepairLimit) { (lost = lost ?? new List<VesselRecord>()).Add(v); continue; }
                        _writer.Reset(); _writer.Put((byte)MsgType.VesselUpdate); Wire.PutVessel(_writer, v.Blob);
                        c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered); sent++;
                    }
                    if (lost != null) foreach (var v in lost) GiveUpRepair(c, v);
                    if (c.Missing.Count > _vessels.Count) { var stale = new List<Guid>(); foreach (var k in c.Missing.Keys) if (!_vessels.ContainsKey(k)) stale.Add(k); foreach (var k in stale) { c.Missing.Remove(k); c.GaveUp.Remove(k); } }
                    _digests++;
                    if (sent + removed > 0) { _repairs += sent + removed; Log("Desync repaired for " + c.Name + ": sent " + sent + ", removed " + removed + " (client held " + n + ", server " + _vessels.Count + ")"); }
                    break;
                }

                case MsgType.VesselUpdate:
                {
                    if (!c.InUniverse) break;
                    var blob = Wire.GetVessel(r);
                    if (blob.Data == null || blob.Data.Length == 0 || blob.Data.Length > Wire.MaxVesselBytes) break;
                    if (!MayWrite(c, blob.Id)) break; // someone else is flying it; their word wins
                    // Security: inflate once, bounded; a bomb or garbage is never stored nor relayed to anyone.
                    VesselFacts facts;
                    try { facts = VesselFacts.Scan(VesselTools.Decode(blob.Data)); }
                    catch (Exception) { _badBlobs++; if (_badBlobs <= 5) Log(c.Name + " sent a vessel blob that does not inflate within the cap; refused"); break; }
                    if (facts.NonFinite) { NonFinite(c, "vessel '" + blob.Name + "' " + blob.Id.ToString("N").Substring(0, 8) + " (NaN / Infinity in its orbit or position)"); break; }
                    if (_refused.Contains(blob.Id) && !_vessels.ContainsKey(blob.Id)) { SendRefusedRemove(c, blob.Id); break; } // limits.md: refused before
                    if (_gone.Contains(blob.Id))
                    {
                        _writer.Reset(); _writer.Put((byte)MsgType.VesselRemove); Wire.PutGuid(_writer, blob.Id);
                        c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
                        break;
                    }
                    VesselRecord rec;
                    // Security: an existing vessel is written only by whoever flies / simulates it, or by a player with
                    // Interact on it (its own nation by default; docking guests the owner granted). Track alone never writes.
                    if (_vessels.TryGetValue(blob.Id, out rec) && !FliesOrSimulates(c, blob.Id) && LevelOf(c.Name, blob.Id) < Access.Interact)
                    { _permRefusals++; break; }
                    // limits.md: every new vessel, however it was made (VAB / SPH, KSC launch dialog, split, cheat), is checked here
                    string newOwner = rec == null ? EvaOwner(blob) : null; if (rec == null && newOwner.Length == 0) newOwner = c.Name;
                    // Undocking: the split-off half belongs to whoever its parts came from, not to the simulator that wrote it first.
                    string splitFrom = rec == null && newOwner == c.Name && !facts.IsDebris ? SplitOwner(c, facts) : null;
                    if (splitFrom != null) newOwner = splitFrom;
                    Conn handBack = null;
                    if (rec == null ? !AdmitNewVessel(c, blob, facts, newOwner) : !AdmitWrite(c, rec, blob, facts)) break;
                    bool announce = false, isNew = rec == null;
                    if (rec == null)
                    {
                        string owner = newOwner;
                        rec = new VesselRecord { Owner = owner, Nation = NationOf(owner) }; rec.Rules = Perm.Defaults(rec.Nation);
                        _vessels[blob.Id] = rec;
                        SendMeta(null, blob.Id, rec);
                        Log(c.Name + " added vessel '" + blob.Name + "' " + blob.Id.ToString("N").Substring(0, 8) + " (" + blob.Data.Length + " bytes, " + facts.Parts + " parts, " + (facts.Type.Length > 0 ? facts.Type : "?") + ")");
                        announce = !facts.IsDebris && !facts.Exempt && c.InUniverse; // limits.md: fresh counts for the launch check, once stored
                        if (splitFrom != null)
                        {
                            handBack = OnlineByName(splitFrom); if (handBack != null && !handBack.InUniverse) handBack = null;
                            Log("'" + blob.Name + "' " + blob.Id.ToString("N").Substring(0, 8) + " split off in " + c.Name + "'s simulation: its parts are " + splitFrom + "'s, so it is theirs" + (handBack != null ? " (custody back to them)" : ""));
                        }
                    }
                    NoteParts(blob.Id, facts, rec.Owner, isNew ? c : null);
                    // changedUT never goes back (a write from a player behind it cannot make it "older")
                    if (double.IsNaN(blob.ChangedUT) || double.IsInfinity(blob.ChangedUT)) blob.ChangedUT = 0;
                    // Security: never later than the sender's own clock allows (else 1e300 would make every honest write stale)
                    blob.ChangedUT = Math.Min(blob.ChangedUT, FurthestUt() + Wire.GhostToleranceS);
                    // A write from a player behind the last change is refused: that vessel is a ghost to them (design.md 4.1).
                    if (rec.Blob != null && blob.ChangedUT < rec.Blob.ChangedUT - Wire.GhostToleranceS) { _staleWrites++; break; }
                    if (rec.Blob != null && rec.Blob.ChangedUT > blob.ChangedUT) blob.ChangedUT = rec.Blob.ChangedUT;
                    rec.Blob = blob; rec.Dirty = true; rec.LastWriteUs = MonoClock.NowUs; RememberFacts(blob, facts);
                    if (announce) SendProgress(c);
                    _writer.Reset(); _writer.Put((byte)MsgType.VesselUpdate); Wire.PutVessel(_writer, blob);
                    RelayVisible(c, rec);
                    // Nobody flies it: whoever just wrote it is its custodian from now on.
                    if (handBack != null) { rec.Custodian = handBack.Id; BroadcastControl(); }
                    else if (ControllerOf(blob.Id) == null && rec.Custodian != c.Id) { rec.Custodian = c.Id; BroadcastControl(); }
                    break;
                }
                case MsgType.VesselRemove:
                {
                    if (!c.InUniverse) break;
                    var id = Wire.GetGuid(r);
                    var kind = r.AvailableBytes >= 1 ? (RemoveKind)r.GetByte() : RemoveKind.Gone; // older clients send no kind
                    if (kind > RemoveKind.Terminate) kind = RemoveKind.Gone;
                    if (!MayWrite(c, id)) break;
                    VesselRecord rec;
                    if (!_vessels.TryGetValue(id, out rec)) break;
                    // design.md 5a/5d: recover / terminate needs Manage or the vessel's Recover / Terminate setting (Only me /
                    // My nation / Anyone), unless the remover is simulating it right now (physics: it was destroyed or docked into
                    // another there; a deliberate recover or terminate is checked even then). Refused: their copy is put back.
                    var flier = ControllerOf(id);
                    // Nobody flies it and nobody holds custody (free): its owner (Manage) may say it is gone (stock destroyed it in
                    // their game: on-rails pressure, crash through terrain). Interact alone is not enough for a free vessel (security);
                    // a copy that keeps vanishing elsewhere ends at the digest's repair cap (ServerHost.Repair.cs).
                    var lvl = LevelOf(c.Name, id);
                    bool simulating = kind == RemoveKind.Gone && (flier != null ? (flier == c || flier.DelegateTo == c.Id) : rec.Custodian == c.Id ? lvl >= Access.Interact : rec.Custodian == 0 && lvl >= Access.Manage);
                    if (!simulating && !Perm.MayRemove(kind, LevelOf(c.Name, id), NationOf(c.Name), NationOf(rec.Owner), rec.Rules))
                    {
                        string what = kind == RemoveKind.Recover ? "recover" : kind == RemoveKind.Terminate ? "terminate" : "remove";
                        _permRefusals++; SendFeedTo(c, "You may not " + what + " " + rec.Blob.Name + " (owner " + rec.Owner + ")");
                        Log(c.Name + " refused: " + what + " " + rec.Blob.Name + " (" + Perm.ScopeOf(rec.Rules, kind == RemoveKind.Terminate ? Perm.TerminateRule : Perm.RecoverRule) + ")");
                        _writer.Reset(); _writer.Put((byte)MsgType.VesselUpdate); Wire.PutVessel(_writer, rec.Blob);
                        c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
                        break;
                    }
                    if (simulating) DockCreditFor(c, rec); // docking: its parts may turn up in the vessel it joined (limits.md)
                    bool counted = !FactsOf(rec).IsDebris;
                    _vessels.Remove(id); _deletedVessels.Add(id); _gone.Add(id); _facts.Remove(id);
                    if (counted) UsageChanged(rec.Owner);
                    Log(c.Name + " removed vessel '" + rec.Blob.Name + "' " + id.ToString("N").Substring(0, 8));
                    // The removal goes out BEFORE the control change: a client that first hears "you fly nothing" and only then
                    // "your vessel is gone" spends a moment believing it owns a free vessel, and reports it.
                    _writer.Reset(); _writer.Put((byte)MsgType.VesselRemove); Wire.PutGuid(_writer, id);
                    RelayToUniverse(c);
                    // Whoever was flying it is not flying anything now (their vessel docked into another, or was destroyed).
                    bool freed = false;
                    foreach (var other in _conns.Values) if (other.Controlling == id) { other.Controlling = Guid.Empty; other.DelegateTo = 0; other.LostVesselUs = MonoClock.NowUs; freed = true;
                            if (other.PendingClaim != Guid.Empty && MonoClock.NowUs - other.PendingClaimUs < ArrivalWindowUs && ControllerOf(other.PendingClaim) == null)
                            { other.Controlling = other.PendingClaim; Log(other.Name + " came aboard " + NameOf(other.PendingClaim) + " (Interact)"); }
                            other.PendingClaim = Guid.Empty; }
                    if (freed) BroadcastControl();
                    break;
                }
                case MsgType.Control:
                {
                    if (!c.InUniverse) break;
                    var id = Wire.GetGuid(r);
                    if (c.Aboard != id) c.AboardUs = MonoClock.NowUs;
                    c.Aboard = id;
                    var pilot = id == Guid.Empty ? null : ControllerOf(id);
                    // refused: tell them who has it. Their own vessel stays theirs: a guest riding a docked pair claims the pair, and
                    // releasing here lost the guest's half at the next undock (2026-12-07, dock20 cycle 2).
                    if (pilot != null && pilot != c) { BroadcastControl(); break; }
                    // design.md 5a: flying needs Fly. Arriving aboard with Interact (their ship docked into it, or they boarded it: the vessel
                    // they flew was removed just now) also takes control: that is what docking / boarding does in stock.
                    var lv = id == Guid.Empty ? Access.Manage : LevelOf(c.Name, id);
                    bool arrived = lv >= Access.Interact && MonoClock.NowUs - c.LostVesselUs < ArrivalWindowUs;
                    if (id != Guid.Empty && lv < Access.Fly && !arrived)
                    {
                        // The claim may come just before the removal of the ship they docked with: held until that removal.
                        if (lv >= Access.Interact && c.Controlling != Guid.Empty) { c.PendingClaim = id; c.PendingClaimUs = MonoClock.NowUs; break; }
                        _permRefusals++; SendFeedTo(c, "You may not fly " + NameOf(id) + " (owner " + OwnerName(id) + ")");
                        Log(c.Name + " refused control of " + NameOf(id) + ": no Fly permission");
                        BroadcastControl(); break;
                    }
                    if (c.Controlling != id)
                    {
                        Release(c);
                        c.Controlling = id; c.DelegateTo = 0; BroadcastControl();
                    }
                    break;
                }
                case MsgType.CustodyTo:
                {
                    // Only the current custodian of a ship nobody flies, to a player in the universe who may Interact with it.
                    if (!c.InUniverse) break;
                    var id = Wire.GetGuid(r); int to = r.GetInt();
                    VesselRecord rec; var target = ById(to);
                    if (!_vessels.TryGetValue(id, out rec) || rec.Custodian != c.Id || ControllerOf(id) != null) break;
                    if (target == null || target == c || !target.InUniverse || LevelOf(target.Name, id) < Access.Interact) break;
                    rec.Custodian = to; rec.LastWriteUs = MonoClock.NowUs;
                    Log(c.Name + " handed custody of " + NameOf(id) + " to " + target.Name);
                    BroadcastControl();
                    break;
                }
                case MsgType.ControlRequest:
                {
                    if (!c.InUniverse) break;
                    var id = Wire.GetGuid(r);
                    var pilot = ControllerOf(id);
                    if (pilot == null || pilot == c || c.Aboard != id) break; // nobody flies it (just take it) / not aboard
                    // design.md 5a: flying needs Fly; without it only the owner, flying it, can hand it over
                    if (LevelOf(c.Name, id) < Access.Fly && !string.Equals(pilot.Name, OwnerName(id), StringComparison.OrdinalIgnoreCase))
                    { SendFeedTo(c, "You need Fly permission on " + NameOf(id) + " to ask for control (owner " + OwnerName(id) + ")"); break; }
                    var key = id.ToString("N") + ":" + c.Id; long now = MonoClock.NowUs; long until;
                    if (_controlAsks.TryGetValue(key, out until) && until > now) break; // already asked
                    _controlAsks[key] = now + Protocol.ControlAskSeconds * 1000000L;
                    _writer.Reset(); _writer.Put((byte)MsgType.ControlAsk); Wire.PutGuid(_writer, id); _writer.Put(c.Id); _writer.Put(c.Name);
                    pilot.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
                    SendFeedTo(c, "Asked " + pilot.Name + " for control of " + NameOf(id));
                    Log(c.Name + " asked " + pilot.Name + " for control of " + NameOf(id));
                    break;
                }
                case MsgType.ControlAnswer:
                {
                    if (!c.InUniverse) break;
                    var id = Wire.GetGuid(r); int reqId = r.GetInt(); bool ok = r.GetBool();
                    var key = id.ToString("N") + ":" + reqId; long until;
                    if (!_controlAsks.TryGetValue(key, out until)) break;
                    _controlAsks.Remove(key);
                    var req = ById(reqId);
                    if (ControllerOf(id) != c || until < MonoClock.NowUs) break; // not theirs to give (any more), or too late
                    if (req == null || !req.InUniverse || req.Aboard != id) { SendFeedTo(c, "They are no longer aboard " + NameOf(id)); break; }
                    if (!ok) { SendFeedTo(req, c.Name + " kept control of " + NameOf(id)); Log(c.Name + " kept control of " + NameOf(id)); break; }
                    // Hand over: the requester flies it from now; the old pilot stays aboard, view only. The ship the requester
                    // flew before stays with the machine that simulated it (as on any switch).
                    VesselRecord left;
                    if (req.Controlling != Guid.Empty && req.Controlling != id && _vessels.TryGetValue(req.Controlling, out left)) { left.Custodian = req.DelegateTo != 0 ? req.DelegateTo : req.Id; left.LastWriteUs = MonoClock.NowUs; }
                    c.Controlling = Guid.Empty; c.DelegateTo = 0;
                    req.Controlling = id; req.DelegateTo = 0;
                    BroadcastControl();
                    SendFeedTo(req, "You have control of " + NameOf(id)); SendFeedTo(c, req.Name + " now has control of " + NameOf(id));
                    Log(c.Name + " handed control of " + NameOf(id) + " to " + req.Name);
                    break;
                }
                case MsgType.Near:
                {
                    if (!c.InUniverse || c.Controlling == Guid.Empty) break;
                    int n = r.GetByte(); if (n > 64) break; // security: bounded
                    c.Near.Clear(); c.NearUs = MonoClock.NowUs;
                    for (int i = 0; i < n; i++)
                    {
                        var g = Wire.GetGuid(r); float d = r.GetFloat();
                        if (float.IsNaN(d) || d < 0 || d > 2000 || g == Guid.Empty) continue;
                        foreach (var o in _conns.Values) if (o != c && o.InUniverse && o.Controlling == g) c.Near[o.Id] = d;
                    }
                    break;
                }
                case MsgType.Delegate:
                {
                    // Only the pilot can hand the simulation of their vessel to someone, and only to a player in the universe.
                    if (!c.InUniverse) break;
                    var id = Wire.GetGuid(r); int to = r.GetInt();
                    if (id == Guid.Empty || c.Controlling != id) break;
                    var target = to == 0 ? null : ById(to);
                    if (to != 0 && (target == null || !target.InUniverse || target == c)) to = 0;
                    if (c.DelegateTo != to)
                    {
                        c.DelegateTo = to;
                        Log(c.Name + (to == 0 ? " simulates their own vessel again" : " handed simulation of their vessel to " + target.Name));
                        BroadcastControl();
                    }
                    break;
                }
                case MsgType.Input:
                {
                    if (!c.InUniverse || c.DelegateTo == 0 || data.Length < 17) break;
                    if (Wire.GetGuid(r) != c.Controlling) break;
                    var sim = ById(c.DelegateTo);
                    if (sim != null && sim.InUniverse) sim.Peer.Send(data, DeliveryMethod.Sequenced);
                    break;
                }
                case MsgType.Command:
                {
                    // Goes to whoever simulates that vessel: its pilot, or the player the pilot delegated it to. The sender is
                    // stamped here; the simulator decides whether that player may operate the vessel (pilot or someone riding it).
                    if (!c.InUniverse || data.Length < 17) break;
                    var cmd = PilotCommand.Read(r);
                    var pilot = ControllerOf(cmd.Vessel);
                    if (pilot == null) break;
                    var sim = pilot.DelegateTo != 0 ? ById(pilot.DelegateTo) : pilot;
                    if (sim == null || sim == c || !sim.InUniverse) break;
                    cmd.From = c.Id;
                    _writer.Reset(); cmd.Write(_writer);
                    sim.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
                    break;
                }
                case MsgType.State:
                case MsgType.Poses:
                {
                    // Relayed untouched, and only for the vessel this player is flying.
                    if (!c.InUniverse || data.Length < 17) break;
                    var sid = Wire.GetGuid(r);
                    var owner = ControllerOf(sid);
                    // From the pilot while they simulate it themselves, or from the player they delegated it to.
                    bool ok = owner != null && ((owner == c && c.DelegateTo == 0) || (owner != c && owner.DelegateTo == c.Id));
                    // ...or from the custodian of a vessel nobody flies.
                    VesselRecord srec; _vessels.TryGetValue(sid, out srec);
                    if (owner == null && srec != null && srec.Custodian == c.Id && LevelOf(c.Name, sid) >= Access.Interact) ok = true;
                    if (!ok) break;
                    // Security: a state with NaN or impossible numbers is not passed on (it would break every receiver).
                    if (data[0] == (byte)MsgType.State) { var chk = VesselState.Read(new NetDataReader(data, 1, data.Length)); if (!chk.Sane()) { if (c.BadStates++ % 500 == 0) Log(c.Name + " sent an impossible vessel state (NaN / Infinity / out of range), refused (" + c.BadStates + ")"); break; } CheckTeleport(c, chk); }
                    // Security: a hidden vessel's motion goes only to players who may see it.
                    foreach (var other in _conns.Values)
                        if (other.InUniverse && other != c && (srec == null || Visible(other, srec))) other.Peer.Send(data, DeliveryMethod.Sequenced);
                    _statesRelayed++;
                    break;
                }
                case MsgType.TimeReport:
                {
                    double ut = r.GetDouble();
                    KnownPlayer known;
                    if (c.InUniverse && !double.IsNaN(ut) && !double.IsInfinity(ut) && Universe.Players.TryGetValue(c.Name, out known) && ut > known.UniverseTime && ut <= MaxUtOf(c))
                    { known.UniverseTime = ut; _universeDirty = true; c.UtReportUs = MonoClock.NowUs; }
                    break;
                }
            }
        }

        // ---- operator commands (console) ----

        private List<VesselRecord> SortedVessels()
        {
            var list = new List<VesselRecord>(_vessels.Values);
            list.Sort((a, b) => { int c = string.Compare(a.Blob.Name, b.Blob.Name, StringComparison.OrdinalIgnoreCase); return c != 0 ? c : a.Blob.Id.CompareTo(b.Blob.Id); });
            return list;
        }

        public IEnumerable<string> DescribeVessels()
        {
            int i = 1;
            foreach (var v in SortedVessels())
            {
                string info; try { info = VesselTools.Describe(VesselTools.Decode(v.Blob.Data)); } catch (Exception e) { info = "unreadable: " + e.Message; }
                var pilot = ControllerOf(v.Blob.Id);
                yield return (i++) + ". '" + v.Blob.Name + "' " + v.Blob.Id.ToString("N").Substring(0, 8) + " by " + v.Owner + " (" + info + ")" + (pilot != null ? " flown by " + pilot.Name : "");
            }
        }

        private VesselRecord Pick(int number)
        {
            var list = SortedVessels();
            if (number < 1 || number > list.Count) { Log("No vessel number " + number + " (use 'vessels')"); return null; }
            if (ControllerOf(list[number - 1].Blob.Id) != null) { Log("That vessel is being flown right now"); return null; }
            return list[number - 1];
        }

        private void StoreAndRelay(VesselBlob blob, string owner)
        {
            VesselRecord rec;
            if (!_vessels.TryGetValue(blob.Id, out rec))
            {
                rec = new VesselRecord { Owner = owner, Nation = NationOf(owner) };
                // test aids act as another player's vessel anyone may use; a player's own keeps the defaults
                rec.Rules = owner == "(server)" ? new List<AccessRule> { new AccessRule { Kind = 0, Name = "", Level = Access.Fly } } : Perm.Defaults(rec.Nation);
                _vessels[blob.Id] = rec; SendMeta(null, blob.Id, rec);
            }
            rec.Blob = blob; rec.Dirty = true;
            _writer.Reset(); _writer.Put((byte)MsgType.VesselUpdate); Wire.PutVessel(_writer, blob);
            RelayVisible(null, rec);
        }

        /// <summary>Test aid: makes a copy of a stored vessel appear, as if another player had launched it.</summary>
        public bool DebugClone(int number)
        {
            var src = Pick(number); if (src == null) return false;
            var id = Guid.NewGuid(); string name = src.Blob.Name + " (clone)";
            StoreAndRelay(new VesselBlob { Id = id, Name = name, ChangedUT = src.Blob.ChangedUT, Data = VesselTools.Encode(VesselTools.Clone(VesselTools.Decode(src.Blob.Data), id, name, new Random())) }, "(server)");
            Log("Cloned '" + src.Blob.Name + "' as '" + name + "' " + id.ToString("N").Substring(0, 8));
            return true;
        }

        /// <summary>Test aid: raises a stored vessel's orbit by 20 km, as if another player had burned.</summary>
        public bool DebugNudge(int number)
        {
            var v = Pick(number); if (v == null) return false;
            StoreAndRelay(new VesselBlob { Id = v.Blob.Id, Name = v.Blob.Name, ChangedUT = v.Blob.ChangedUT, Data = VesselTools.Encode(VesselTools.Nudge(VesselTools.Decode(v.Blob.Data), 20000)) }, v.Owner);
            Log("Raised the orbit of '" + v.Blob.Name + "' by 20 km");
            return true;
        }

        public bool AdminRemove(int number)
        {
            var v = Pick(number); if (v == null) return false;
            if (v.Dirty) FlushVessels(); // M10: write it first so vessels/removed holds a copy that can be restored
            _vessels.Remove(v.Blob.Id); _deletedVessels.Add(v.Blob.Id); _gone.Add(v.Blob.Id);
            _writer.Reset(); _writer.Put((byte)MsgType.VesselRemove); Wire.PutGuid(_writer, v.Blob.Id);
            RelayToUniverse(null);
            UsageChanged(v.Owner);
            Log("Removed '" + v.Blob.Name + "' (kept in vessels/removed)");
            return true;
        }

        /// <summary>Remove every vessel nobody is flying (test resets). Files go to vessels/removed like any removal.</summary>
        public int AdminRemoveAll()
        {
            int n = 0;
            foreach (var v in SortedVessels())
            {
                if (ControllerOf(v.Blob.Id) != null) continue;
                _vessels.Remove(v.Blob.Id); _deletedVessels.Add(v.Blob.Id); _gone.Add(v.Blob.Id);
                _writer.Reset(); _writer.Put((byte)MsgType.VesselRemove); Wire.PutGuid(_writer, v.Blob.Id);
                RelayToUniverse(null);
                n++;
            }
            foreach (var c in _conns.Values) if (c.InUniverse) SendProgress(c); // limits.md: fresh counts
            return n;
        }

        /// <summary>
        /// #19 (playtest 2026-12-07): control follows whoever is aboard. The pilot leaving a vessel (switching to another one
        /// they may fly, or leaving the universe) lets go of it; the vessel they leave stays with the machine that was simulating it until that machine
        /// goes quiet, and the player who came aboard last and may fly it (Fly) takes control. Does not broadcast.
        /// </summary>
        private void Release(Conn c)
        {
            var id = c.Controlling;
            if (id == Guid.Empty) return;
            VesselRecord left;
            if (_vessels.TryGetValue(id, out left)) { left.Custodian = c.DelegateTo != 0 ? c.DelegateTo : c.Id; left.LastWriteUs = MonoClock.NowUs; }
            c.Controlling = Guid.Empty; c.DelegateTo = 0;
            // Control lent through a request ends here: it goes back to the owner if they are aboard, else to whoever came aboard
            // last with Fly. Coming back without Fly means asking again.
            Conn next = null; string owner = OwnerName(id);
            foreach (var o in _conns.Values)
            {
                if (o == c || !o.InUniverse || o.Aboard != id || o.Controlling != Guid.Empty || LevelOf(o.Name, id) < Access.Fly) continue;
                bool own = string.Equals(o.Name, owner, StringComparison.OrdinalIgnoreCase), nextOwn = next != null && string.Equals(next.Name, owner, StringComparison.OrdinalIgnoreCase);
                if (next == null || (own && !nextOwn) || (own == nextOwn && o.AboardUs > next.AboardUs)) next = o;
            }
            if (next == null || left == null) return;
            next.Controlling = id; next.DelegateTo = 0;
            SendFeedTo(next, "You have control of " + NameOf(id) + " (" + c.Name + " left it)");
            Log(c.Name + " left " + NameOf(id) + "; " + next.Name + " (aboard) takes control");
        }

        private void LeaveUniverse(Conn c)
        {
            if (!c.InUniverse) return;
            c.InUniverse = false;
            bool changed = c.Controlling != Guid.Empty;
            Release(c);
            foreach (var v in _vessels.Values) if (v.Custodian == c.Id) { v.Custodian = 0; changed = true; }
            // Anyone who had handed their vessel to this player gets it back.
            foreach (var other in _conns.Values) if (other.DelegateTo == c.Id) { other.DelegateTo = 0; changed = true; }
            if (changed) BroadcastControl();
        }

        private void SaveUniverse()
        {
            try { Store.Save(UniversePath, Universe); }
            catch (Exception e) { Log("ERROR saving universe: " + e.Message); }
        }

        /// <summary>Set a vessel's grants and tell everyone; players who gain or lose Track get it added or removed.</summary>
        private void ApplyRules(Guid id, VesselRecord rec, List<AccessRule> rules, string by)
        {
            var saw = new HashSet<int>(); foreach (var o in _conns.Values) if (o.InUniverse && Visible(o, rec)) saw.Add(o.Id);
            rec.Rules = rules; rec.Dirty = true;
            Log(by + " set access on " + rec.Blob.Name + ": " + string.Join(", ", rules));
            SendMeta(null, id, rec);
            foreach (var o in _conns.Values)
            {
                if (!o.InUniverse) continue;
                bool sees = Visible(o, rec);
                if (sees && !saw.Contains(o.Id)) { _writer.Reset(); _writer.Put((byte)MsgType.VesselUpdate); Wire.PutVessel(_writer, rec.Blob); o.Peer.Send(_writer, DeliveryMethod.ReliableOrdered); }
                else if (!sees && saw.Contains(o.Id)) { _writer.Reset(); _writer.Put((byte)MsgType.VesselRemove); Wire.PutGuid(_writer, id); o.Peer.Send(_writer, DeliveryMethod.ReliableOrdered); }
            }
        }

        // ---------------------------------------------------------------- M7 nations

        private string NationOf(string player) { KnownPlayer k; return player != null && Universe.Players.TryGetValue(player, out k) ? k.Nation ?? "" : ""; }

        /// <summary>Put a player in a nation, founding it if new. Returns null, or why not. admin = the console may move players.</summary>
        public string JoinNation(string player, string nation, string color, string flag, bool admin)
        {
            KnownPlayer k;
            if (!Universe.Players.TryGetValue(player, out k)) return "Unknown player " + player;
            if (!Hashing.IsValidName(nation)) return "Nation names are 1-" + Protocol.MaxNameLength + " characters: letters, digits, space, _ and -.";
            if (!admin && (k.Nation ?? "").Length > 0) return "You already belong to " + k.Nation + ". Only the server admin can move you.";
            Nation n;
            if (!Universe.Nations.TryGetValue(nation, out n))
            {
                if (admin && color == null) return "No nation called " + nation;
                // Only a new name is checked, at the moment it is founded: existing nations are never re-checked or changed
                // when the filter or the host's blocklist grows later (ui.md "Found-nation screen").
                string blocked = BlockedNationName(nation);
                if (blocked != null) { Log(player + " tried to found a nation with a blocked name"); return blocked; }
                string col = string.IsNullOrEmpty(color) ? NationInfo.Palette[Universe.Nations.Count % NationInfo.Palette.Length] : NationInfo.NormalizeColor(color);
                if (col == null) return "That colour is not valid. Pick one in the colour picker.";
                color = NationInfo.NormalizeColor(col);
                n = new Nation { Color = color, Flag = flag ?? "", Founder = player, FoundedUtc = DateTime.UtcNow };
                Universe.Nations[nation] = n;
                SendFeed(player + " founded the nation " + nation, FeedKind.Nation);
            }
            else
            {
                foreach (var kv in Universe.Nations) if (kv.Value == n) nation = kv.Key; // the stored spelling
                SendFeed(player + " joined " + nation, FeedKind.Nation);
            }
            k.Nation = nation;
            SaveUniverse();
            SendNations(null);
            return null;
        }

        private void SendNations(Conn to)
        {
            int shown = 0; foreach (var kv in Universe.Nations) if (!kv.Key.StartsWith("~")) shown++;
            _writer.Reset(); _writer.Put((byte)MsgType.Nations); _writer.Put(shown);
            foreach (var kv in Universe.Nations) { if (kv.Key.StartsWith("~")) continue; _writer.Put(kv.Key); _writer.Put(kv.Value.Color); _writer.Put(kv.Value.Flag); _writer.Put(kv.Value.Founder); }
            int n = 0; foreach (var p in Universe.Players.Values) if ((p.Nation ?? "").Length > 0) n++;
            _writer.Put(n);
            foreach (var kv in Universe.Players) if ((kv.Value.Nation ?? "").Length > 0) { _writer.Put(kv.Key); _writer.Put(kv.Value.Nation); }
            _writer.Put(shown); // trailing: which nations are locked (older clients stop before it)
            foreach (var kv in Universe.Nations) { if (kv.Key.StartsWith("~")) continue; _writer.Put(kv.Key); _writer.Put(!string.IsNullOrEmpty(kv.Value.JoinHash)); }
            _writer.Put(shown); // trailing block 2: players each founder removed
            foreach (var kv in Universe.Nations)
            {
                if (kv.Key.StartsWith("~")) continue;
                var b = kv.Value.Barred ?? new List<string>(); _writer.Put(kv.Key); _writer.Put(b.Count); foreach (var w in b) _writer.Put(w);
            }
            if (to != null) to.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
            else foreach (var c in _conns.Values) c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        // ---------------------------------------------------------------- M7 step 3 progression

        // M7: last Currency/Tech seq processed per player, kept across their reconnects (in memory) so a delta sent on a link
        // that died is known to be lost (client resends seq > this) and one that arrived is never counted twice.
        private readonly Dictionary<string, int> _progressSeqs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int SeqOf(string player) { int s; return _progressSeqs.TryGetValue(player, out s) ? s : 0; }

        private static bool FacilityId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 80 || id.IndexOf('/') <= 0 || id.EndsWith("/")) return false;
            foreach (char ch in id) if (!(char.IsLetterOrDigit(ch) || ch == '/' || ch == '_' || ch == '-')) return false;
            return true;
        }

        private string NationKey(string player) { string n = NationOf(player); return n.Length > 0 ? n : "~" + player; }

        /// <summary>The progression a player shares: their nation's, or a solo one ("~name") while they have no nation.</summary>
        private Nation ProgressOf(string player)
        {
            string key = NationKey(player);
            Nation n;
            if (!Universe.Nations.TryGetValue(key, out n)) { n = new Nation { Founder = player, FoundedUtc = DateTime.UtcNow }; Universe.Nations[key] = n; }
            if (double.IsNaN(n.Funds)) { n.Funds = Config.StartFunds; n.Science = Config.StartScience; n.Reputation = Config.StartReputation; }
            if (n.Techs.Count == 0) n.Techs.Add("start");
            return n;
        }

        private void SendProgress(Conn c)
        {
            var n = ProgressOf(c.Name);
            _writer.Reset(); _writer.Put((byte)MsgType.Progress); _writer.Put(Config.GameMode ?? "career");
            _writer.Put(n.Funds); _writer.Put(n.Science); _writer.Put(n.Reputation); _writer.Put(SeqOf(c.Name));
            _writer.Put(n.Techs.Count); foreach (var t in n.Techs) _writer.Put(t);
            _writer.Put(n.Progress.Count); foreach (var p in n.Progress) _writer.Put(p);
            _writer.Put(n.Facilities.Count); foreach (var f in n.Facilities) { _writer.Put(f.Key); _writer.Put(f.Value); }
            // limits.md (trailing, older clients stop before it): the limits, then my usage, for the client's launch check
            Limits.Write(_writer); var u = UsageOf(c.Name);
            _writer.Put(u.Vessels); _writer.Put(u.Parts); _writer.Put(u.TotalParts); _writer.Put(u.LaunchesInWindow); _writer.Put(u.WaitSeconds);
            c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        private void BroadcastProgress(string player)
        {
            string key = NationKey(player);
            foreach (var c in _conns.Values) if (c.InUniverse && NationKey(c.Name) == key) SendProgress(c);
        }

        /// <summary>Test / season reset: the space-race board and every nation's progression back to the start values. Players
        /// get it when they next enter the universe (their running game keeps what it has until then).</summary>
        public int RaceReset()
        {
            Universe.Firsts.Clear();
            int n = 0;
            foreach (var nat in Universe.Nations.Values) { nat.Funds = double.NaN; nat.Techs.Clear(); nat.Progress.Clear(); nat.Facilities.Clear(); n++; }
            SaveUniverse(); SendBoard(null);
            foreach (var c in _conns.Values) if (c.InUniverse) SendProgress(c);
            Log("Race reset: board cleared, " + n + " nations back to the start");
            return n;
        }

        private void SendBoard(Conn to)
        {
            _writer.Reset(); _writer.Put((byte)MsgType.Board); _writer.Put(Universe.Firsts.Count);
            foreach (var f in Universe.Firsts) { _writer.Put(f.Path); _writer.Put(f.Nation ?? ""); _writer.Put(f.Player ?? ""); _writer.Put(f.Utc.Ticks); _writer.Put(f.UT); }
            if (to != null) to.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
            else foreach (var c in _conns.Values) c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        private void SendMeta(Conn to, Guid id, VesselRecord rec)
        {
            _writer.Reset(); _writer.Put((byte)MsgType.VesselMeta); _writer.Put(1);
            PutMeta(id, rec);
            if (to != null) to.Peer.Send(_writer, DeliveryMethod.ReliableOrdered); else RelayToUniverse(null);
        }

        private void PutMeta(Guid id, VesselRecord rec)
        {
            Wire.PutGuid(_writer, id); _writer.Put(rec.Owner ?? ""); _writer.Put(rec.Nation ?? "");
            Perm.PutRules(_writer, rec.Rules);
            _writer.Put(rec.Found.Count); foreach (var f in rec.Found) _writer.Put(f);
        }

        /// <summary>M7 step 4: a player's access to a vessel (design.md 5a). Unknown vessel: Manage (it is theirs once written).</summary>
        private Access LevelOf(string player, Guid id)
        {
            VesselRecord rec;
            if (!_vessels.TryGetValue(id, out rec)) return Access.Manage;
            return Perm.LevelOf(player, NationOf(player), rec.Owner, rec.Rules, rec.Found);
        }
        private string NameOf(Guid id) { VesselRecord rec; return _vessels.TryGetValue(id, out rec) && rec.Blob != null ? rec.Blob.Name : id.ToString("N").Substring(0, 8); }
        private string OwnerName(Guid id) { VesselRecord rec; return _vessels.TryGetValue(id, out rec) ? rec.Owner : ""; }
        // ---------------------------------------------------------------- M7 step 4b: hidden vessels

        /// <summary>A vessel is sent to a player only with Track (design.md 5a): hidden ones stay off their tracking station and map.</summary>
        private bool Visible(Conn c, VesselRecord rec)
        {
            if (rec.Blob == null) return false;
            if (ControllerOf(rec.Blob.Id) == c) return true;
            return Perm.LevelOf(c.Name, NationOf(c.Name), rec.Owner, rec.Rules, rec.Found) >= Access.Track;
        }

        private void RelayVisible(Conn except, VesselRecord rec)
        {
            foreach (var c in _conns.Values) if (c.InUniverse && c != except && Visible(c, rec)) c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        private static Proximity.Place PlaceOf(VesselRecord rec)
        {
            if (rec.PlaceOf != rec.Blob) { rec.PlaceOf = rec.Blob; rec.Place = Proximity.Read(rec.Blob.Data); }
            return rec.Place;
        }

        private long _nextFindUs;
        public long Finds { get; private set; }

        /// <summary>
        /// Once a second: a player whose flown vessel is within 2.5 km (stored orbits at their UT) of a vessel hidden from them
        /// finds it. Their nation (or they alone, without one) keeps Track from then on; everyone allowed to see it now gets it.
        /// </summary>
        private void FindHidden()
        {
            List<VesselRecord> found = null;
            foreach (var c in _conns.Values)
            {
                // the vessel they fly, or ride in (aboard a ship someone else pilots, e.g. after docking with Interact)
                Guid at = c.Controlling != Guid.Empty ? c.Controlling : c.Aboard;
                if (!c.InUniverse || at == Guid.Empty) continue;
                VesselRecord mine;
                if (!_vessels.TryGetValue(at, out mine) || mine.Blob == null) continue;
                var here = PlaceOf(mine);
                if (!here.Ok) continue;
                KnownPlayer kp; double ut = Universe.Players.TryGetValue(c.Name, out kp) && kp.UniverseTime > 0 ? kp.UniverseTime : Universe.CommonTime;
                foreach (var rec in _vessels.Values)
                {
                    if (rec == mine || Visible(c, rec)) continue;
                    double d = Proximity.Distance(here, PlaceOf(rec), ut);
                    if (double.IsNaN(d) || d > Proximity.FindRangeM) continue;
                    string key = Perm.FinderKey(c.Name, NationOf(c.Name));
                    if (!rec.Found.Contains(key)) rec.Found.Add(key);
                    rec.Dirty = true; Finds++;
                    Log(c.Name + " found hidden vessel " + rec.Blob.Name + " of " + rec.Owner + " at " + d.ToString("F0") + " m: " + key + " keeps Track");
                    SendFeedTo(c, "Found " + rec.Blob.Name + " (" + (rec.Nation.Length > 0 ? rec.Nation : rec.Owner) + ")");
                    (found ?? (found = new List<VesselRecord>())).Add(rec);
                }
            }
            if (found == null) return;
            foreach (var rec in found)
            {
                SendMeta(null, rec.Blob.Id, rec);
                _writer.Reset(); _writer.Put((byte)MsgType.VesselUpdate); Wire.PutVessel(_writer, rec.Blob);
                RelayVisible(null, rec); // the ones who saw it already just get a fresh copy
            }
        }

        private long _badMessages;
        public long BadMessages => _badMessages;
        // ---------------------------------------------------------------- M8: astronauts (design.md 5a, R3)
        public const int MaxKerbalsPerPlayer = 300;
        private readonly HashSet<string> _kerbalsChanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private long _kerbalRefusals;
        public long KerbalRefusals => _kerbalRefusals;

        /// <summary>
        /// A player reports one astronaut. A name nobody has is claimed for them; their own is updated (a death counts only
        /// here: the owner's game); anyone else's is refused and the true record sent back so their game can correct itself.
        /// </summary>
        public static readonly HashSet<string> StockKerbals = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Jebediah Kerman", "Bill Kerman", "Bob Kerman", "Valentina Kerman" };

        private void KerbalReport(Conn c, KerbalInfo k)
        {
            KerbalRecord rec;
            if (!Universe.Kerbals.TryGetValue(k.Name, out rec))
            {
                if (k.Removed) return;
                // Nobody on a server gets the stock starting four (2026-12-06): new players start with four random kerbals.
                // Names already owned (servers older than this rule) stay with their owner.
                if (StockKerbals.Contains(k.Name)) { _kerbalRefusals++; SendFeedTo(c, k.Name + " is not available on this server"); return; }
                int mine = 0; foreach (var x in Universe.Kerbals.Values) if (string.Equals(x.Owner, c.Name, StringComparison.OrdinalIgnoreCase)) mine++;
                if (mine >= MaxKerbalsPerPlayer) { _kerbalRefusals++; SendFeedTo(c, "You already have " + mine + " astronauts"); return; }
                Universe.Kerbals[k.Name] = new KerbalRecord { Owner = c.Name, Status = k.Status, Node = k.Node, ChangedUtc = DateTime.UtcNow };
                Log(c.Name + " hired " + k.Name);
            }
            else if (!string.Equals(rec.Owner, c.Name, StringComparison.OrdinalIgnoreCase))
            {
                _kerbalRefusals++;
                if (_kerbalRefusals % 50 == 1) Log("Refused " + c.Name + "'s report of " + k.Name + " (belongs to " + rec.Owner + ")");
                var one = new List<string> { k.Name }; SendKerbals(c, one);
                return;
            }
            else if (k.Removed) { Universe.Kerbals.Remove(k.Name); Log(c.Name + " let " + k.Name + " go"); }
            else
            {
                if (rec.Status != k.Status) Log(c.Name + "'s " + k.Name + ": " + StatusName(rec.Status) + " -> " + StatusName(k.Status));
                rec.Status = k.Status; if (k.Node.Length > 0) rec.Node = k.Node; rec.ChangedUtc = DateTime.UtcNow;
            }
            _kerbalsChanged.Add(k.Name); _universeDirty = true;
        }

        private static string StatusName(byte s) { return s == 0 ? "Available" : s == 1 ? "Assigned" : s == 2 ? "Dead" : "Missing"; }

        /// <summary>To one player: everything (names == null) or the named astronauts.</summary>
        private void SendKerbals(Conn c, ICollection<string> names)
        {
            _writer.Reset(); _writer.Put((byte)MsgType.Kerbals); _writer.Put(names == null);
            PutKerbals(names);
            c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        private void PutKerbals(ICollection<string> names)
        {
            var list = new List<KerbalInfo>();
            if (names == null) foreach (var kv in Universe.Kerbals) list.Add(Info(kv.Key, kv.Value));
            else foreach (var n in names) { KerbalRecord rec; list.Add(Universe.Kerbals.TryGetValue(n, out rec) ? Info(n, rec) : new KerbalInfo { Name = n, Removed = true }); }
            _writer.Put(list.Count); foreach (var k in list) k.Put(_writer);
        }

        private static KerbalInfo Info(string name, KerbalRecord r) { return new KerbalInfo { Name = name, Owner = r.Owner, Status = r.Status, Node = r.Node ?? new byte[0] }; }

        /// <summary>Once a second: what changed goes to everyone in the universe.</summary>
        private void FlushKerbals()
        {
            if (_kerbalsChanged.Count == 0) return;
            _writer.Reset(); _writer.Put((byte)MsgType.Kerbals); _writer.Put(false);
            PutKerbals(_kerbalsChanged); _kerbalsChanged.Clear();
            foreach (var c in _conns.Values) if (c.InUniverse) c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>A kerbal on EVA is its own vessel, named after them: it belongs to the kerbal's owner, whoever spawned it.</summary>
        private string EvaOwner(VesselBlob blob)
        {
            KerbalRecord k;
            if (blob.Name == null || !Universe.Kerbals.TryGetValue(blob.Name, out k)) return "";
            try { foreach (var line in VesselTools.Decode(blob.Data).Split('\n')) { var t = line.Trim(); if (t == "type = EVA") return k.Owner; if (t.StartsWith("PART")) break; } }
            catch { }
            return "";
        }

        public IEnumerable<string> KerbalLines()
        {
            foreach (var kv in Universe.Kerbals) yield return kv.Key + " owner=" + kv.Value.Owner + " " + StatusName(kv.Value.Status);
        }

        private long _permRefusals;
        private const long ArrivalWindowUs = 15000000;
        public long PermRefusals => _permRefusals;

        private void SendAllMeta(Conn to)
        {
            _writer.Reset(); _writer.Put((byte)MsgType.VesselMeta); _writer.Put(_vessels.Count);
            foreach (var kv in _vessels) PutMeta(kv.Key, kv.Value);
            to.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        private void SendFeedTo(Conn c, string line, FeedKind kind = FeedKind.Notice)
        {
            _writer.Reset(); _writer.Put((byte)MsgType.Feed); _writer.Put(line); _writer.Put((byte)kind);
            c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        private void SendFeed(string line, FeedKind kind = FeedKind.Event)
        {
            Log(line);
            _writer.Reset(); _writer.Put((byte)MsgType.Feed); _writer.Put(line); _writer.Put((byte)kind);
            foreach (var c in _conns.Values) c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>The admin's notice to every player (console `notice`, web admin): shown in their message app. Null = sent.</summary>
        public string AdminNotice(string text)
        {
            text = Chat.Clean(text ?? "");
            if (text.Length == 0) return "notice <text>";
            if (text.Length > 180) text = text.Substring(0, 180);
            SendFeed("Server: " + text, FeedKind.Server);
            return null;
        }

        /// <summary>Returns null when the player may join, otherwise the reason and a message a human can act on.</summary>
        private string Validate(HelloInfo h, IPEndPoint from, Admission admission, out RefuseReason reason, out string warning)
        {
            warning = null;
            reason = RefuseReason.ProtocolMismatch;
            if (!Protocol.Speaks(h.ProtocolVersion))
                return "This server uses Conjunction protocol " + Protocol.Version + " (mod " + Protocol.ModVersion + "), you have protocol " + h.ProtocolVersion + ". Install the same Conjunction version as the server.";
            if (!Protocol.SameBuild(h.ModVersion))
                return "This server runs Conjunction " + Protocol.ModVersion + " and you have " + Clip(h.ModVersion ?? "") + ". Server, launcher and game must be the same version: "
                     + (ReleaseVersion.Compare(h.ModVersion ?? "", Protocol.ModVersion) < 0 ? "update your launcher, it updates Conjunction in your KSP too." : "this server has not been updated yet.");

            if (!Protocol.StockKspVersion(h.KspVersion)) { reason = RefuseReason.KspVersionMismatch; return Protocol.StockKspOnly + " (you have KSP " + h.KspVersion + ")."; }

            string idProblem = ValidateIdentity(h, from, admission, out reason);
            if (idProblem != null) return idProblem;

            reason = RefuseReason.ServerFull;
            bool returning = false; foreach (var c in _conns.Values) if (c.Key == admission.Key) returning = true;
            if (!returning && _conns.Count >= Config.MaxPlayers) return "Server is full (" + Config.MaxPlayers + " players).";

            // A published mod list (web admin Mods tab) replaces the first joiner's install for the KSP version and part checks:
            // the launcher makes every player's GameData match the list before KSP starts.
            bool listed = ModPackPublished;
            if (listed && ModPack != null && ModPack.KspVersion.Length > 0 && h.KspVersion != ModPack.KspVersion)
            {
                reason = RefuseReason.KspVersionMismatch;
                return "This server runs KSP " + ModPack.KspVersion + ", you have KSP " + h.KspVersion + ".";
            }
            if (listed)
            {
                // The host chose which expansions this universe needs (Mods tab). Having more is fine.
                reason = RefuseReason.DlcMismatch;
                var have = (h.Dlc ?? "").Split(',');
                foreach (var d in RequiredDlc() ?? new List<(string game, string title)>())
                    if (!have.Contains(d.game, StringComparer.OrdinalIgnoreCase))
                        return "This server requires the " + d.title + " expansion for KSP. It is sold by the game's publisher and cannot be downloaded through Conjunction: buy it, install it, then join.";
            }
            if (Universe.HasReference)
            {
                reason = RefuseReason.KspVersionMismatch;
                if (!listed && h.KspVersion != Universe.KspVersion)
                    return "This universe runs KSP " + Universe.KspVersion + ", you have KSP " + h.KspVersion + ".";
                reason = RefuseReason.DlcMismatch;
                if (!listed && h.Dlc != Universe.Dlc)
                    return "DLC mismatch. Universe: [" + Universe.Dlc + "], you: [" + h.Dlc + "].";
                if (!listed && h.PartsHash != Universe.PartsHash && Config.PartsCheck != "off")
                {
                    string text = "Your part list differs from the universe (" + h.PartCount + " parts vs " + Universe.PartCount + "). Everyone needs the same part mods and ModuleManager patches.";
                    if (Config.PartsCheck == "warn") warning = text;
                    else { reason = RefuseReason.PartsMismatch; return text; }
                }
            }
            reason = RefuseReason.None;
            return null;
        }

        // ---- LiteNetLib callbacks ----

        // Network thread. Clock replies are answered here so no queueing delay is added to the exchange.
        void INetEventListener.OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
        {
            long t1 = ServerNowUs;
            if (reader.AvailableBytes < 1) return;
            if (reader.PeekByte() == (byte)MsgType.TimeReq)
            {
                if (reader.AvailableBytes < 9) return;
                reader.GetByte();
                long t0 = reader.GetLong();
                lock (_timeWriter)
                {
                    _timeWriter.Reset(); _timeWriter.Put((byte)MsgType.TimeRep); _timeWriter.Put(t0); _timeWriter.Put(t1); _timeWriter.Put(ServerNowUs);
                    peer.Send(_timeWriter, DeliveryMethod.Unreliable);
                }
                var net = _net; if (net != null) net.TriggerUpdate();
                return;
            }
            _inbox.Enqueue(new Inbound { Peer = peer, Data = reader.GetRemainingBytes() });
        }

        void INetEventListener.OnConnectionRequest(ConnectionRequest request)
        {
            HelloInfo hello; RefuseReason reason; string warning = null; string refusal; var admission = new Admission();
            try { hello = HelloInfo.Read(request.Data); refusal = Validate(hello, request.RemoteEndPoint, admission, out reason, out warning); }
            catch (Exception) { hello = null; reason = RefuseReason.BadRequest; refusal = "Malformed join request (is this a Conjunction client?)."; }

            if (refusal != null)
            {
                Log("Refused " + request.RemoteEndPoint + (hello != null && hello.PlayerName.Length > 0 ? " (" + hello.PlayerName + ")" : "") + ": " + reason);
                var w = new NetDataWriter(); w.Put((byte)reason); w.Put(refusal);
                request.Reject(w);
                return;
            }

            // M6: the same player (same key) coming back while the server has not noticed the old link died yet: the new
            // connection replaces the old one.
            Conn old = null;
            foreach (var c in _conns.Values) if (c.Key == admission.Key) old = c;
            if (old != null)
            {
                Log(old.Name + " reconnected: closing the old connection");
                ((INetEventListener)this).OnPeerDisconnected(old.Peer, new DisconnectInfo { Reason = DisconnectReason.RemoteConnectionClose });
                old.Peer.Disconnect();
            }
            var peer = request.Accept();
            peer.Tag = new Conn { Id = _nextId++, Name = admission.Name, Peer = peer, Hello = hello, Warning = warning, Key = admission.Key, Admit = admission };
        }

        void INetEventListener.OnPeerConnected(NetPeer peer)
        {
            var c = peer.Tag as Conn;
            if (c == null) { peer.Disconnect(); return; }
            var h = c.Hello;

            if (!Universe.HasReference)
            {
                Universe.KspVersion = h.KspVersion; Universe.Dlc = h.Dlc; Universe.PartCount = h.PartCount; Universe.PartsHash = h.PartsHash;
                Log("Reference install set by " + c.Name + ": KSP " + h.KspVersion + ", DLC [" + h.Dlc + "], " + h.PartCount + " parts");
            }
            KnownPlayer known = ApplyAdmission(c, c.Admit);
            known.LastSeenUtc = DateTime.UtcNow;
            NoteJoin(known, peer.Address, h.Machine);
            SaveUniverse();

            // Tell the others first, then register, then welcome the newcomer with the full list.
            _writer.Reset(); _writer.Put((byte)MsgType.PlayerJoined); _writer.Put(c.Id); _writer.Put(c.Name);
            foreach (var other in _conns.Values) other.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
            _conns[peer] = c;

            _writer.Reset(); _writer.Put((byte)MsgType.Welcome); _writer.Put(c.Id); _writer.Put(Config.ServerName); _writer.Put(_conns.Count);
            foreach (var p in _conns.Values) { _writer.Put(p.Id); _writer.Put(p.Name); _writer.Put(p.Scene); _writer.Put(p.Peer.Ping); }
            peer.Send(_writer, DeliveryMethod.ReliableOrdered);

            SendNations(c);
            SendBoard(c);
            if (MuteLeft(c.Name) != 0) SendChatState(c);
            SendFeed(c.Name + " joined");
            _announceNow = true; // the public list shows the new player count at the next allowed heartbeat (>= 65 s apart)
            if (c.Warning != null) SendFeed("Warning for " + c.Name + ": " + c.Warning, FeedKind.Alert);
            if (c.Admit.Note != null) SendFeedTo(c, c.Admit.Note);
        }

        void INetEventListener.OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            Conn c;
            if (!_conns.TryGetValue(peer, out c)) return;
            LeaveUniverse(c);
            _conns.Remove(peer);
            KnownPlayer known;
            if (Universe.Players.TryGetValue(c.Name, out known)) { known.LastSeenUtc = DateTime.UtcNow; SaveUniverse(); }
            _writer.Reset(); _writer.Put((byte)MsgType.PlayerLeft); _writer.Put(c.Id);
            foreach (var other in _conns.Values) other.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
            SendFeed(c.Name + " left (" + (info.Reason == DisconnectReason.Timeout ? "timed out" : "disconnected") + ")");
            _announceNow = true; // the public list shows the new player count at the next allowed heartbeat (>= 65 s apart)
        }

        void INetEventListener.OnNetworkError(IPEndPoint endPoint, SocketError error) { Log("Socket error from " + endPoint + ": " + error); }
        // Server-list status (ServerPing) and modpack pages (ModPackQuery): run on the network thread; read only config, the
        // connection count and the packed modpack. Capped at PingBudget replies per second overall, so a flood cannot turn the
        // server into a traffic source (and no reply is larger than its request).
        private const int PingBudget = 50;
        private long _pingWindow; private int _pingCount;
        private readonly NetDataWriter _pingWriter = new NetDataWriter();
        void INetEventListener.OnNetworkReceiveUnconnected(IPEndPoint ep, NetPacketReader reader, UnconnectedMessageType type)
        {
            if (type != UnconnectedMessageType.BasicMessage || _net == null) return;
            // server list (serverlist.md): raw STUN answers in punch mode, then listing proofs. By magic first, then size.
            if (reader.AvailableBytes <= 1024)
            {
                byte[] raw = reader.RawData; int at = reader.Position, len = reader.AvailableBytes;
                if (_punchMode && Stun.LooksLikeStun(raw, at, len)) { OnStunAnswer(ep, reader.GetRemainingBytes()); return; }
                if (len >= 4 && raw[at] == ListingProof.AskMagic[0] && raw[at + 1] == ListingProof.AskMagic[1] && raw[at + 2] == ListingProof.AskMagic[2] && raw[at + 3] == ListingProof.AskMagic[3])
                {
                    if (len == ListingProof.AskSize) OnListingProof(ep, reader.GetRemainingBytes());
                    return;
                }
            }
            // 16: key exchange (CJX1, fixed size) first; everything else is the server-list ping or a modpack page.
            if (reader.AvailableBytes == Handshake.Kx1Size)
            {
                var kx = reader.GetRemainingBytes();
                if (Handshake.HasMagic(kx, Handshake.Kx1Magic)) OnKeyExchange(ep, kx);
                return;
            }
            var token = ServerPing.ReadRequest(reader);
            long mpToken = 0; int mpPage = 0;
            bool modpack = token == null && ModPackQuery.ReadRequest(reader, out mpToken, out mpPage);
            if (token == null && !modpack) return;
            lock (_pingWriter)
            {
                long sec = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond;
                if (sec != _pingWindow) { _pingWindow = sec; _pingCount = 0; }
                if (++_pingCount > PingBudget) return;
                if (modpack)
                {
                    if (!ModPackQuery.WriteReply(_pingWriter, mpToken, mpPage, _modPackPacked)) return;
                }
                else
                    ServerPing.WriteReply(_pingWriter, new ServerPing.Status
                    {
                        Token = token.Value, Protocol = Protocol.Version, MinProtocol = Protocol.MinVersion, ModVersion = Protocol.ModVersion, Name = Config.ServerName,
                        Players = _conns.Count, MaxPlayers = Config.MaxPlayers, Password = !string.IsNullOrEmpty(Config.Password),
                        GameMode = Config.GameMode, Limits = Limits // what players can build here, shown before they join (launcher.md "Server details")
                    });
                _net.SendUnconnectedMessage(_pingWriter, ep);
            }
        }

        // M9: the mods this server requires, as a CKAN metapackage. modpack.ckan in the server folder if the admin made one
        // (CKAN "Export modpack"), else stock: Conjunction + Harmony + ModuleManager. Never the mods themselves.
        private byte[] _modPackPacked = new byte[0];
        public ModPack ModPack { get; private set; }
        private string ModPackPath => Path.Combine(_dir, "modpack.ckan");

        private bool LoadModPack()
        {
            string json; string source;
            try
            {
                if (File.Exists(ModPackPath))
                {
                    json = File.ReadAllText(ModPackPath); source = "modpack.ckan";
                    // Upgraded server: the list still pins the Conjunction it was published with. Pin this build (backup kept).
                    string repinned = ModPack.Repin(json, Protocol.ModVersion);
                    if (repinned != null && ModPack.Parse(repinned).Find("Conjunction")?.Version == Protocol.ModVersion)
                    {
                        File.Copy(ModPackPath, ModPackPath + ".before-" + Protocol.ModVersion, true);
                        File.WriteAllText(ModPackPath, repinned); json = repinned;
                        Log("Mod list: Conjunction pin moved to " + Protocol.ModVersion + " (this server's version); the old file is kept as modpack.ckan.before-" + Protocol.ModVersion);
                    }
                }
                else { json = ModPack.DefaultJson(Config.ServerName); source = "stock (no modpack.ckan)"; }
                ModPack = ModPack.Parse(json);
            }
            catch (Exception e) { Log("modpack.ckan is not a valid CKAN modpack: " + e.Message + ". Not starting."); return false; }
            // One summary line; only problems are named one by one (no long list of mod names).
            int modded = 0;
            foreach (var d in ModPack.Depends)
            {
                var b = ModCompat.FindBlocked(d.Id);
                if (b != null) { Log("modpack requires " + d.Id + ", which is known not to work with Conjunction (" + b.Why + "). Not starting."); return false; }
                if (ModCompat.IsDlc(d.Id)) { Log("Requires the " + ModCompat.FindDlc(d.Id).Name + " expansion (players import it from their own KSP)."); continue; }
                if (RequiredMods.Contains(d.Id, StringComparer.OrdinalIgnoreCase)) continue;
                modded++;
            }
            if (modded > 0) Log("Modded server (" + modded + " mod" + (modded == 1 ? "" : "s") + "): " + ModCompat.ModdedDisclaimer);
            var packed = ModPack.Compress(json);
            if (ModPackQuery.PageCount(packed) > ModPackQuery.MaxPages) { Log("modpack.ckan is too large to serve. Not starting."); return false; }
            _modPackPacked = packed;
            Log("Mod list: " + source + ", " + ModPack.Depends.Count + " mod(s)");
            return true;
        }
        void INetEventListener.OnNetworkLatencyUpdate(NetPeer peer, int latency) { }
    }
}
