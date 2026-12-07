using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Conjunction.Shared
{
    public enum SessionState { Idle, Connecting, Connected, Refused, Disconnected }

    /// <summary>
    /// Client side of a Conjunction connection. Owns no game state and no Unity types, so the same code
    /// runs inside KSP and inside the automated test bots.
    /// Threading: call Connect/Update/Disconnect from ONE thread (the Unity main thread in KSP). Packets
    /// are time-stamped on LiteNetLib's network thread and handed over through a queue; only clock-sync
    /// replies are consumed on the network thread, and they touch nothing but ClockSync (which locks).
    /// </summary>
    public sealed class ClientSession : INetEventListener
    {
        private struct Inbound { public long ArrivalUs; public byte[] Data; }

        private const int BurstSamples = 10;
        private const long BurstIntervalUs = 100000;   // 100 ms
        private const long SteadyIntervalUs = 1000000; // 1 s
        private const int MaxFeedLines = 50;

        private readonly ConcurrentQueue<Inbound> _inbox = new ConcurrentQueue<Inbound>();
        private readonly NetDataWriter _writer = new NetDataWriter();
        private NetManager _net;
        private NetPeer _server;
        private long _nextTimeReqUs;
        private int _burstLeft;
        private string _scene = "", _sentScene;

        public readonly ClockSync Clock = new ClockSync();
        public readonly Dictionary<int, PlayerInfo> Players = new Dictionary<int, PlayerInfo>();
        public readonly List<string> Feed = new List<string>();
        /// <summary>Main thread: each feed line as it arrives, with its kind (ui.md "Notices").</summary>
        public Action<string, FeedKind> FeedAdded = delegate { };

        // ---- universe (M2) ----
        /// <summary>Vessels received in the snapshot; valid once SnapshotReady is true.</summary>
        public readonly Dictionary<Guid, VesselBlob> SnapshotVessels = new Dictionary<Guid, VesselBlob>();
        /// <summary>Live vessel changes from other players, in server order. The game layer drains this.</summary>
        public readonly Queue<VesselEvent> VesselEvents = new Queue<VesselEvent>();
        /// <summary>Vessel id -> id of the player flying it.</summary>
        public readonly Dictionary<Guid, int> Controllers = new Dictionary<Guid, int>();
        /// <summary>Vessel id -> id of the player whose machine simulates it, when that is not its pilot (M4).</summary>
        public readonly Dictionary<Guid, int> Delegates = new Dictionary<Guid, int>();
        /// <summary>Newest controls received for vessels this client simulates on behalf of their pilots.</summary>
        public readonly Dictionary<Guid, ReceivedInput> Inputs = new Dictionary<Guid, ReceivedInput>();
        /// <summary>Commands from pilots whose vessels I simulate, oldest first. The game side takes them out.</summary>
        public readonly Queue<PilotCommand> Commands = new Queue<PilotCommand>();
        /// <summary>Newest live state per vessel (M3). Replaced in place as states arrive.</summary>
        public readonly Dictionary<Guid, ReceivedState> States = new Dictionary<Guid, ReceivedState>();
        // ---- M7
        public readonly Dictionary<string, NationInfo> Nations = new Dictionary<string, NationInfo>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Player name -> nation, for every player the server knows (online or not).</summary>
        public readonly Dictionary<string, string> PlayerNations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<Guid, VesselMetaInfo> VesselMeta = new Dictionary<Guid, VesselMetaInfo>();
        /// <summary>M7 step 2: the space-race board (first nation per milestone), oldest first.</summary>
        public readonly List<RaceFirst> Board = new List<RaceFirst>();
        /// <summary>Counts Progress messages, so the game layer knows when to apply them.</summary>
        public int ProgressVersion { get; private set; }

        /// <summary>M8: my own scenarios as the server keeps them (name -> deflated SCENARIO node), from the last entry.</summary>
        public readonly Dictionary<string, byte[]> MyScenarios = new Dictionary<string, byte[]>();
        public void SendScenario(string name, byte[] data)
        {
            if (!CanSend || !InUniverse || data == null || data.Length > Protocol.MaxScenarioBytes) return;
            _writer.Reset(); _writer.Put((byte)MsgType.PlayerScenario); _writer.Put(name); _writer.Put(data.Length); _writer.Put(data);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>M8 (R7): the newest robotic-part poses per vessel, from its simulator.</summary>
        public readonly Dictionary<Guid, PoseSet> Poses = new Dictionary<Guid, PoseSet>();
        public void SendPoses(PoseSet p)
        {
            if (!CanSend || !InUniverse) return;
            _writer.Reset(); p.Write(_writer); _server.Send(_writer, DeliveryMethod.Sequenced);
        }

        /// <summary>M8 (R3): every astronaut the server knows, by name, with its owner.</summary>
        public readonly Dictionary<string, KerbalInfo> Kerbals = new Dictionary<string, KerbalInfo>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Names that arrived since the game layer last looked (it clears this).</summary>
        public readonly HashSet<string> KerbalsChanged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool KerbalsReceived { get; private set; }
        public string KerbalOwner(string name) { KerbalInfo k; return name != null && Kerbals.TryGetValue(name, out k) ? k.Owner : ""; }
        public void SendKerbals(IList<KerbalInfo> list)
        {
            if (!CanSend || list.Count == 0) return;
            _writer.Reset(); _writer.Put((byte)MsgType.KerbalReport); _writer.Put(list.Count);
            foreach (var k in list) k.Put(_writer);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>M7 step 3: my nation's progression (funds, science, techs ...) as the server holds it.</summary>
        public readonly NationProgress MyProgress = new NationProgress();
        // Starts at tenths of a second since 2026: a restarted game keeps counting up past what the server last processed
        // from this player (the server drops seq <= that, so a message is never counted twice).
        private int _progressSeq = (int)((DateTime.UtcNow - new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds * 10);
        public int SendCurrency(byte kind, double delta, int reason)
        {
            if (!CanSend || !InUniverse) return 0;
            int seq = ++_progressSeq;
            _writer.Reset(); _writer.Put((byte)MsgType.Currency); _writer.Put(seq); _writer.Put(kind); _writer.Put(delta); _writer.Put(reason);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
            return seq;
        }
        /// <summary>limits.md: the server's limits and my usage as of the last Progress (null = an older server: no limits known).</summary>
        public LimitSet Limits;
        public LimitRules.Usage MyUsage;
        public long UsageReceivedUs;
        /// <summary>Removals the server sent because it refused a new vessel of mine (limits.md), for tests.</summary>
        public int RefusedVessels;

        /// <summary>limits.md anti-exploit: my game's part names and tech costs (deflated JSON, ReferenceData), once per entering.</summary>
        public bool SendReference(byte[] deflated)
        {
            if (!CanSend || !InUniverse || deflated == null || deflated.Length == 0 || deflated.Length > ReferenceData.MaxBytes) return false;
            _writer.Reset(); _writer.Put((byte)MsgType.Reference); _writer.Put(deflated.Length); _writer.Put(deflated);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
            return true;
        }

        public int SendTech(string tech, int cost)
        {
            if (!CanSend || !InUniverse) return 0;
            int seq = ++_progressSeq;
            _writer.Reset(); _writer.Put((byte)MsgType.Tech); _writer.Put(seq); _writer.Put(tech ?? ""); _writer.Put(cost);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
            return seq;
        }

        public int SendFacility(string id, float level, double paid)
        {
            if (!CanSend || !InUniverse) return 0;
            int seq = ++_progressSeq;
            _writer.Reset(); _writer.Put((byte)MsgType.Facility); _writer.Put(seq); _writer.Put(id ?? ""); _writer.Put(level); _writer.Put(paid);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
            return seq;
        }

        public void SendAchieved(string path, double ut, byte kind = 0)
        {
            if (!CanSend || !InUniverse) return;
            _writer.Reset(); _writer.Put((byte)MsgType.Achieved); _writer.Put(path ?? ""); _writer.Put(ut); _writer.Put(kind);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }
        /// <summary>My name on this server (the server's answer; it may keep an older label if the one asked for is taken).</summary>
        public string MyName => _myName.Length > 0 ? _myName : (_hello != null ? _hello.PlayerName : "");
        public string NationOfPlayer(string name) { string n; return name != null && PlayerNations.TryGetValue(name, out n) ? n : ""; }
        public string MyNation => NationOfPlayer(MyName);
        public NationInfo NationOfVessel(Guid id) { VesselMetaInfo m; NationInfo n; return VesselMeta.TryGetValue(id, out m) && m.Nation != null && Nations.TryGetValue(m.Nation, out n) ? n : null; }

        // ---- chat (Chat.cs) ----
        public const int ChatKept = 200; // lines per channel, this session only (chat is never saved)
        public readonly List<ChatLine> ChatGlobal = new List<ChatLine>(), ChatNation = new List<ChatLine>();
        /// <summary>Main thread: every chat line (players' and the client's own notices) as it is added.</summary>
        public Action<ChatLine> ChatAdded = delegate { };
        public bool ChatMuted { get; private set; }
        public string ChatMuteText { get; private set; } = "";
        private ChatChannel _chatLast;

        public List<ChatLine> ChatOf(ChatChannel ch) { return ch == ChatChannel.Nation ? ChatNation : ChatGlobal; }

        /// <summary>Sends one line. Returns false (and sends nothing) when it is empty after cleaning or too long.</summary>
        public bool SendChat(ChatChannel ch, string text)
        {
            text = Chat.Clean(text);
            if (!CanSend || text.Length == 0 || text.Length > Chat.MaxChars) return false;
            _chatLast = ch;
            _writer.Reset(); _writer.Put((byte)MsgType.ChatSend); _writer.Put((byte)ch); _writer.Put(text);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
            return true;
        }

        private void AddChat(ChatLine l)
        {
            var list = ChatOf(l.Channel); list.Add(l);
            if (list.Count > ChatKept) list.RemoveAt(0);
            ChatAdded(l);
        }

        private void ChatNote(ChatChannel ch, string text) { AddChat(new ChatLine { Channel = ch, System = true, Text = text }); }

        public void SendNationJoin(string nation, string color, string flag, string password = "")
        {
            if (!CanSend) return;
            _writer.Reset(); _writer.Put((byte)MsgType.NationJoin); _writer.Put(nation ?? ""); _writer.Put(color ?? ""); _writer.Put(flag ?? "");
            _writer.Put(password ?? "");
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }
        /// <summary>Founder only: remove a member from my nation, or set ("" = clear) its join password.</summary>
        public void SendNationManage(NationOp op, string arg)
        {
            if (!CanSend) return;
            _writer.Reset(); _writer.Put((byte)MsgType.NationManage); _writer.Put((byte)op); _writer.Put(arg ?? "");
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }
        /// <summary>M7 step 4: replace a vessel's rules (the server takes it from the owner only).</summary>
        public void SendVesselRules(Guid id, IList<AccessRule> rules)
        {
            if (!CanSend) return;
            _writer.Reset(); _writer.Put((byte)MsgType.VesselRules); Wire.PutGuid(_writer, id); Perm.PutRules(_writer, rules);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }
        /// <summary>A player's access to a vessel. Unknown to the server yet (just launched here): Manage.</summary>
        public Access AccessOf(string player, Guid id)
        {
            VesselMetaInfo m;
            if (!VesselMeta.TryGetValue(id, out m)) return Access.Manage;
            return Perm.LevelOf(player, NationOfPlayer(player), m.Owner, m.Rules, m.Found);
        }
        public Access MyAccess(Guid id) { return AccessOf(MyName, id); }
        /// <summary>May I recover / terminate this vessel (its Recover / Terminate setting, design.md 5d)? The server decides the same way.</summary>
        public bool MayIRemove(Guid id, RemoveKind kind)
        {
            VesselMetaInfo m;
            if (!VesselMeta.TryGetValue(id, out m)) return true;
            return Perm.MayRemove(kind, MyAccess(id), MyNation, NationOfPlayer(m.Owner), m.Rules);
        }
        /// <summary>The vessel's Recover or Terminate setting (defaults when it has none).</summary>
        public RemoveScope ScopeOf(Guid id, RemoveKind kind)
        {
            VesselMetaInfo m; bool known = VesselMeta.TryGetValue(id, out m);
            return Perm.ScopeOf(known ? m.Rules : null,kind == RemoveKind.Terminate ? Perm.TerminateRule : Perm.RecoverRule);
        }
        public string OwnerNameOf(Guid id) { VesselMetaInfo m; return VesselMeta.TryGetValue(id, out m) ? m.Owner : ""; }
        public bool SnapshotPending { get; private set; }
        public bool SnapshotReady { get; private set; }
        public double SnapshotUniverseTime { get; private set; }
        public bool InUniverse { get; private set; }
        public Action<string> Log = delegate { };

        public SessionState State { get; private set; }
        /// <summary>The protocol agreed with the server in the key exchange (design.md 5d version compatibility).</summary>
        public ushort Negotiated { get; private set; } = Protocol.Version;
        public RefuseReason RefuseReason { get; private set; }
        public string StatusText { get; private set; } = "Not connected";
        public int MyId { get; private set; }
        public string ServerName { get; private set; } = "";
        /// <summary>LiteNetLib's own smoothed ping to the server, ms.</summary>
        public int PingMs { get { var p = _server; return p != null ? p.Ping : 0; } }
        /// <summary>Sustained packet loss, percent of packets sent: the lower of the last two ~5 s windows (LiteNetLib counts
        /// resends as loss, so one burst, such as the universe download after a reconnect, is not enough); -1 until measured.</summary>
        public int RecentLossPercent { get; private set; } = -1;
        private long _lossAtSent, _lossAtLost, _lossNextUs; private int _lossPrev = -1, _lossSkip;

        private string _host; private int _port; private HelloInfo _hello;
        // 16: identity and session security (Security.cs, Identity.cs)
        private PlayerIdentity _id; private string _password = ""; private KnownServers _known;
        private SecureLayer _layer; private Handshake.ClientState _kx; private IPEndPoint _serverEp;
        private long _kxNextUs; private int _kxTries; private bool _sendLegacy; private bool _retryWithLegacy;
        private string _myName = "";
        /// <summary>The server's identity fingerprint for this connection ("" before the key exchange).</summary>
        public string ServerFingerprint { get; private set; } = "";
        /// <summary>The server's identity key as verified in the key exchange (null before it). Diagnostics: official check.</summary>
        public byte[] ServerKey { get; private set; }
        /// <summary>True when the server's key differs from the one remembered for this address (connection refused).</summary>
        public bool ServerKeyChanged { get; private set; }
        public SecureLayer Layer => _layer;
        /// <summary>Security tests: send a login signature that does not verify.</summary>
        public bool TestBadSignature;
        /// <summary>Connections made by Reconnect (M6), for the status line.</summary>
        public int Reconnects { get; private set; }
        /// <summary>Dev tests (M6): drop this many incoming vessel removals, as if they were lost.</summary>
        public int TestIgnoreRemoves;

        /// <summary>Connect again with the last address and identity (after a lost connection; M6).</summary>
        public bool Reconnect()
        {
            if (_hello == null || _id == null) return false;
            Reconnects++;
            Connect(_host, _port, _hello, _id, _password, _known);
            return true;
        }

        /// <summary>Dev tests (M6): lose the link without telling the server, like a cable pulled. The server times out.</summary>
        /// <summary>M8 fuzz test: send raw bytes as if they were a message.</summary>
        public void SendRawForTest(byte[] data, bool reliable)
        {
            if (_server != null) _server.Send(data, reliable ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable);
        }
        public void DropForTest()
        {
            var net = _net; _net = null; _server = null;
            if (net != null) net.Stop(false);
            State = SessionState.Disconnected; StatusText = "Connection lost (test)";
            Players.Clear(); ResetUniverse();
            Log(StatusText);
        }

        // M8 test aid: impair what this client receives (LiteNetLib simulation; only active in the plugin build, CONJ_NETSIM).
        private int _simLoss, _simMinMs, _simMaxMs;
        public string NetSim => _simLoss == 0 && _simMaxMs == 0 ? "off" : _simLoss + "% loss, " + _simMinMs + "-" + _simMaxMs + " ms";
        public void SetNetSim(int lossPct, int minMs, int maxMs)
        {
            _simLoss = Math.Max(0, Math.Min(100, lossPct)); _simMinMs = Math.Max(0, minMs); _simMaxMs = Math.Max(_simMinMs, maxMs);
            ApplyNetSim();
            Log?.Invoke("Network simulation: " + NetSim);
        }
        private void ApplyNetSim()
        {
            if (_net == null) return;
            _net.SimulatePacketLoss = _simLoss > 0; _net.SimulationPacketLossChance = _simLoss;
            _net.SimulateLatency = _simMaxMs > 0; _net.SimulationMinLatency = _simMinMs; _net.SimulationMaxLatency = _simMaxMs;
        }

        /// <summary>
        /// 16: connect securely. First a key exchange (unconnected messages), checked against the key remembered for this
        /// address; then LiteNetLib connects through the encrypted layer with a hello signed by the player's key.
        /// </summary>
        /// <summary>Punch-through for a server listed with NAT traversal (serverlist.md): the list URL and the server's listed key.</summary>
        public sealed class PunchPlan { public string ListUrl; public byte[] ServerKey; }
        private PunchPlan _punch; private int _punchStep; // 0 = none/finished, 1 = asking STUN, 2 = asking the list to signal the server
        private IPEndPoint _stunEp; private byte[] _stunTx; private int _stunTries; private long _punchNextUs; private volatile int _punchHttp;
        private volatile string _punchNote = "";
        public string PunchResult { get; private set; } = "";

        public void Connect(string host, int port, HelloInfo hello, PlayerIdentity id, string password, KnownServers known, PunchPlan punch = null)
        {
            _punch = punch; _punchStep = 0; PunchResult = "";
            bool sameTarget = host == _host && port == _port;
            _host = host; _port = port; _hello = hello; _id = id; _password = password ?? ""; _known = known;
            if (!sameTarget) { _sendLegacy = false; ChatGlobal.Clear(); ChatNation.Clear(); } // a reconnect to the same server keeps the chat
            ChatMuted = false; ChatMuteText = ""; // the server says again on join
            Disconnect();
            RefuseReason = RefuseReason.None;
            ServerKeyChanged = false; ServerFingerprint = ""; ServerKey = null; _myName = "";
            Players.Clear();
            Clock.Reset();
            ResetUniverse();
            _sentScene = null;
            _layer = new SecureLayer(false);
            _net = new NetManager(this, _layer) { UnsyncedReceiveEvent = true, AutoRecycle = true, DisconnectTimeout = 10000, UnconnectedMessagesEnabled = true, EnableStatistics = true };
            RecentLossPercent = -1; _lossAtSent = _lossAtLost = 0; _lossNextUs = 0; _lossPrev = -1; _lossSkip = 2;
            ApplyNetSim();
            if (!_net.Start())
            {
                _net = null; State = SessionState.Disconnected; StatusText = "Could not open a UDP socket";
                return;
            }
            try { _serverEp = NetUtils.MakeEndPoint(host, port); }
            catch (Exception e)
            {
                _net.Stop(); _net = null;
                State = SessionState.Disconnected; StatusText = "Bad address '" + host + "': " + e.Message;
                return;
            }
            _kx = Handshake.NewClient(); _kxTries = 0; _kxNextUs = 0;
            State = SessionState.Connecting;
            StatusText = "Connecting to " + host + ":" + port + " ...";
            Log(StatusText);
            if (_punch != null && _punch.ServerKey != null && _punch.ServerKey.Length == 32 && !string.IsNullOrEmpty(_punch.ListUrl) && StartPunch()) return;
            SendKx();
        }

        private bool StartPunch()
        {
            try { _stunEp = Stun.Endpoint(); }
            catch (Exception e) { PunchResult = "no STUN (" + e.Message + ")"; Log("Punch-through skipped: " + PunchResult); return false; }
            _layer.AllowRaw(_stunEp);
            _punchStep = 1; _stunTries = 0; _punchNextUs = 0;
            StatusText = "Opening a path to " + _host + ":" + _port + " ...";
            return true;
        }

        /// <summary>Update(): walk the punch steps; when they end (well or not) the normal key exchange starts.</summary>
        private void PunchUpdate(long now)
        {
            if (_punchStep == 1 && now >= _punchNextUs)
            {
                if (_stunTries >= 3) { EndPunch("STUN did not answer"); return; }
                _stunTries++; _punchNextUs = now + 1000000;
                _net.SendUnconnectedMessage(Stun.Request(out _stunTx), _stunEp);
            }
            else if (_punchStep == 2 && (_punchHttp != 0 || now >= _punchNextUs))
                EndPunch(_punchHttp == 0 ? "the list did not answer" : _punchNote);
        }

        private void EndPunch(string result)
        {
            _punchStep = 0; PunchResult = result; Log("Punch-through: " + result);
            StatusText = "Connecting to " + _host + ":" + _port + " ...";
            SendKx();
        }

        private void OnStunAnswer(byte[] data)
        {
            var mapped = Stun.ParseResponse(data, _stunTx);
            if (mapped == null) return;
            _punchStep = 2; _punchHttp = 0; _punchNextUs = MonoClock.NowUs + 10000000;
            var nonce = Crypto.RandomBytes(16);
            NatPunch.PostAsync(_punch.ListUrl.TrimEnd('/') + "/v1/punch", NatPunch.RequestBody(_punch.ServerKey, mapped, nonce), (status, body) =>
            {
                string first = body.Split('\n')[0]; if (first.Length > 120) first = first.Substring(0, 120);
                _punchNote = status == 200 ? "server signalled (we are " + mapped + ")" : "list refused (" + status + " " + Plain(first) + ")";
                _punchHttp = status == 200 ? 1 : -1;
            });
        }

        private void SendKx()
        {
            if (_net == null || _kx == null) return;
            _kxTries++; _kxNextUs = MonoClock.NowUs + 1000000;
            _net.SendUnconnectedMessage(_kx.Kx1(), _serverEp);
        }

        /// <summary>Text from the server is shown with IMGUI rich text: take out markup and control characters so a server cannot
        /// restyle or fake parts of the window.</summary>
        public static string Plain(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (char c in s) { if (char.IsControl(c)) continue; sb.Append(c == '<' ? '‹' : c == '>' ? '›' : c); }
            return sb.ToString();
        }

        private void Fail(SessionState state, string text)
        {
            State = state; StatusText = text; Log(text);
            _kx = null;
            var net = _net; _net = null; _server = null;
            if (net != null) net.Stop(false);
        }

        /// <summary>The key exchange answer (PollEvents, main thread).</summary>
        private void OnKx(IPEndPoint ep, byte[] data)
        {
            if (_kx == null || _net == null || _layer.ClientSession != null || ep == null || !ep.Equals(_serverEp)) return;
            string err; var keys = Handshake.ClientFinish(_kx, data, out err);
            if (keys == null)
            {
                if (_kx.RetryWith != 0) { Log(err); _kx.Version = _kx.RetryWith; _kx.RetryWith = 0; _kxTries = 0; _kxNextUs = 0; return; }
                if (Handshake.HasMagic(data, Handshake.KxvMagic)) { RefuseReason = RefuseReason.ProtocolMismatch; Fail(SessionState.Refused, "Refused: " + err); }
                else Log("Ignored a bad key-exchange answer: " + err); // could be forged: keep waiting for the real one
                return;
            }
            ServerFingerprint = Crypto.Fingerprint(keys.ServerId);
            ServerKey = keys.ServerId;
            if (_known != null && _known.Check(_host, _port, keys.ServerId) == KnownServers.Result.Changed)
            {
                ServerKeyChanged = true;
                Fail(SessionState.Refused, "Refused: " + _host + ":" + _port + " now has a different identity than last time (now " + ServerFingerprint
                    + ", before " + _known.FingerprintOf(_host, _port) + "). Someone may be in between. If the host says they reinstalled the server, "
                    + "use Forget server key and connect again.");
                return;
            }
            Negotiated = _kx.Version;
            _kx = null;
            _layer.ClientSession = SecureLayer.Session.ForClient(keys);
            var h = _hello;
            if (h.ProtocolVersion == Protocol.Version) h.ProtocolVersion = Negotiated; // (tests send a wrong one on purpose)
            h.PlayerKey = _id.PublicKey;
            h.LoginSig = _id.Sign(Handshake.LoginMessage(keys.Transcript, h.PlayerName));
            if (TestBadSignature) h.LoginSig[0] ^= 1;
            h.PasswordProof = Handshake.PasswordProof(_password, keys.Transcript);
            h.LegacyProof = _sendLegacy && !string.IsNullOrEmpty(_id.LegacySecret)
                ? Handshake.LegacyProof(Hashing.Sha256Hex(_id.LegacySecret), keys.Transcript, h.PlayerName) : new byte[0];
            var w = new NetDataWriter();
            h.Write(w);
            _server = _net.Connect(_serverEp, w);
        }

        public void Disconnect()
        {
            if (_net != null)
            {
                _net.Stop(true);
                _net = null; _server = null;
                if (State == SessionState.Connected || State == SessionState.Connecting)
                {
                    State = SessionState.Idle; StatusText = "Disconnected";
                }
            }
            ResetUniverse();
            Inbound dropped;
            while (_inbox.TryDequeue(out dropped)) { }
        }

        private void ResetUniverse()
        {
            VesselMeta.Clear();
            SnapshotVessels.Clear(); VesselEvents.Clear(); Controllers.Clear(); States.Clear(); Delegates.Clear(); Inputs.Clear(); Commands.Clear(); Custodians.Clear();
            SnapshotPending = false; SnapshotReady = false; InUniverse = false; BubbleTarget = -1;
        }

        private bool CanSend => State == SessionState.Connected && _server != null;

        /// <summary>Ask the server for the universe. Poll SnapshotReady, then call MarkEntered().</summary>
        public void RequestEnter()
        {
            if (!CanSend || SnapshotPending) return;
            ResetUniverse();
            SnapshotPending = true;
            _writer.Reset(); _writer.Put((byte)MsgType.EnterReq);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>The game layer has built the game from the snapshot; live events now apply.</summary>
        public void MarkEntered() { InUniverse = true; SnapshotReady = false; SnapshotVessels.Clear(); }

        public void LeaveUniverse()
        {
            bool tell = CanSend && (InUniverse || SnapshotPending || SnapshotReady);
            ResetUniverse();
            if (!tell) return;
            _writer.Reset(); _writer.Put((byte)MsgType.LeaveUniverse);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        public void SendVessel(VesselBlob v)
        {
            if (!CanSend || !InUniverse || v.Data == null || v.Data.Length > Wire.MaxVesselBytes) return;
            _writer.Reset(); _writer.Put((byte)MsgType.VesselUpdate); Wire.PutVessel(_writer, v);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>M6: the vessels I hold and their changedUT; the server sends what differs from its own.</summary>
        public void SendDigest(List<KeyValuePair<Guid, double>> held)
        {
            if (!CanSend || !InUniverse) return;
            _writer.Reset(); _writer.Put((byte)MsgType.Digest); _writer.Put(held.Count);
            for (int i = 0; i < held.Count; i++) { Wire.PutGuid(_writer, held[i].Key); _writer.Put(held[i].Value); }
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        public void SendVesselRemove(Guid id, RemoveKind kind = RemoveKind.Gone)
        {
            if (!CanSend || !InUniverse) return;
            _writer.Reset(); _writer.Put((byte)MsgType.VesselRemove); Wire.PutGuid(_writer, id); _writer.Put((byte)kind); // trailing byte: older servers ignore it
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>Tell the server which vessel this player is flying (Guid.Empty = none).</summary>
        /// <summary>Ask the pilot of the ship I am aboard to hand it over (they approve or deny).</summary>
        /// <summary>I keep this ship nobody flies (custodian): hand it to player `to`, whose simulation my kerbal is joining.</summary>
        public void SendCustodyTo(Guid id, int to)
        {
            if (!CanSend || !InUniverse || id == Guid.Empty || to <= 0) return;
            _writer.Reset(); _writer.Put((byte)MsgType.CustodyTo); Wire.PutGuid(_writer, id); _writer.Put(to);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        public void SendControlRequest(Guid id)
        {
            if (!CanSend || !InUniverse || id == Guid.Empty) return;
            _writer.Reset(); _writer.Put((byte)MsgType.ControlRequest); Wire.PutGuid(_writer, id);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        public void SendControlAnswer(Guid id, int requester, bool approve)
        {
            if (!CanSend || !InUniverse) return;
            _writer.Reset(); _writer.Put((byte)MsgType.ControlAnswer); Wire.PutGuid(_writer, id); _writer.Put(requester); _writer.Put(approve);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>Control requests for ships I fly, oldest first (UniverseSync shows them).</summary>
        public readonly Queue<ControlAskInfo> ControlAsks = new Queue<ControlAskInfo>();

        // ---- Opt-in diagnostics (protocol 19, Diagnostics.cs). The game layer decides whether the player agreed and the server is official ----
        /// <summary>The server's last answer about diagnostics (0 = none yet this connection), and its value.</summary>
        public DiagResult DiagLast { get; private set; }
        public long DiagValue { get; private set; }
        public int DiagReplies { get; private set; }
        public bool DiagSpoken => CanSend && Negotiated >= Diagnostics.FirstProtocol;
        public bool SendDiag(string kind, byte[] deflated)
        {
            if (!DiagSpoken || deflated == null || deflated.Length == 0 || deflated.Length > Diagnostics.MaxCompressed) return false;
            _writer.Reset(); Diagnostics.WriteUpload(_writer, kind, deflated);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
            return true;
        }
        public bool SendDiagDelete()
        {
            if (!DiagSpoken) return false;
            _writer.Reset(); _writer.Put((byte)MsgType.DiagDelete);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
            return true;
        }

        public void SendControl(Guid id)
        {
            if (!CanSend || !InUniverse) return;
            _writer.Reset(); _writer.Put((byte)MsgType.Control); Wire.PutGuid(_writer, id);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        public void SendTimeReport(double universeTime)
        {
            if (!CanSend || !InUniverse) return;
            _writer.Reset(); _writer.Put((byte)MsgType.TimeReport); _writer.Put(universeTime);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        public void SendState(ref VesselState state)
        {
            if (!CanSend || !InUniverse) return;
            _writer.Reset(); state.Write(_writer);
            _server.Send(_writer, DeliveryMethod.Sequenced);
            _net.TriggerUpdate();
        }

        /// <summary>Ask the server to let another player's machine simulate the vessel I am flying (0 = take it back).</summary>
        /// <summary>Server-decided bubbles: whose PC should simulate my ship (0 = mine; -1 = the server has not said yet).</summary>
        public int BubbleTarget = -1;

        /// <summary>Distances from my ship to the other pilots' ships within 1 km (nearest first, at most 64).</summary>
        public void SendNear(IList<KeyValuePair<Guid, float>> near)
        {
            if (!CanSend || !InUniverse) return;
            int n = Math.Min(64, near.Count);
            _writer.Reset(); _writer.Put((byte)MsgType.Near); _writer.Put((byte)n);
            for (int i = 0; i < n; i++) { Wire.PutGuid(_writer, near[i].Key); _writer.Put(near[i].Value); }
            _server.Send(_writer, DeliveryMethod.Sequenced);
        }

        public void SendDelegate(Guid vessel, int toPlayer)
        {
            if (!CanSend || !InUniverse) return;
            _writer.Reset(); _writer.Put((byte)MsgType.Delegate); Wire.PutGuid(_writer, vessel); _writer.Put(toPlayer);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        public void SendCommand(ref PilotCommand cmd)
        {
            if (!CanSend || !InUniverse) return;
            _writer.Reset(); cmd.Write(_writer);
            _server.Send(_writer, DeliveryMethod.ReliableOrdered);
            _net.TriggerUpdate();
        }

        public void SendInput(ref PilotInput input)
        {
            if (!CanSend || !InUniverse) return;
            _writer.Reset(); input.Write(_writer);
            _server.Send(_writer, DeliveryMethod.Sequenced);
            _net.TriggerUpdate();
        }

        /// <summary>Id of the player simulating this vessel on its pilot's behalf, or 0 when the pilot simulates it.</summary>
        public int DelegateOf(Guid vesselId) { int who; return Delegates.TryGetValue(vesselId, out who) ? who : 0; }

        /// <summary>Vessel nobody flies -> the player whose machine simulates and reports it (0 = free).</summary>
        public readonly Dictionary<Guid, int> Custodians = new Dictionary<Guid, int>();
        public int CustodianOf(Guid vesselId) { int who; return Custodians.TryGetValue(vesselId, out who) ? who : 0; }
        /// <summary>The player a vessel's live state comes from when it is not me: its pilot, else its custodian. 0 = nobody.</summary>
        public int OwnerOf(Guid vesselId) { int who = ControllerOf(vesselId); return who != 0 ? who : CustodianOf(vesselId); }

        /// <summary>Id of the player flying this vessel, or 0.</summary>
        public int ControllerOf(Guid vesselId) { int who; return Controllers.TryGetValue(vesselId, out who) ? who : 0; }

        /// <summary>True when another online player is flying this vessel.</summary>
        public bool ControlledByOther(Guid vesselId)
        {
            int who;
            return Controllers.TryGetValue(vesselId, out who) && who != MyId;
        }

        /// <summary>Reported to the server and shown to other players.</summary>
        public void SetScene(string scene) { _scene = scene ?? ""; }

        private float _perf = -1; private long _nextPerfUs;
        /// <summary>This machine's physics speed score (see BubbleSync.MeasurePerf); sent to the server every 2 s.</summary>
        public void SetPerf(float score) { _perf = score; }

        /// <summary>Server-given simulator preference: lower is better; players the server has not ranked come last.</summary>
        public int SimRankOf(int id) { PlayerInfo p; return Players.TryGetValue(id, out p) ? p.SimRank : int.MaxValue; }

        /// <summary>True when player a should simulate a close approach with player b (a is the faster PC; ties by lower id).</summary>
        public bool SimulatesBefore(int a, int b)
        {
            int ra = SimRankOf(a), rb = SimRankOf(b);
            return ra != rb ? ra < rb : a < b;
        }

        // Loss over the last window: LiteNetLib counts are cumulative, so compare with the previous sample (needs a few packets).
        private void SampleLoss()
        {
            long now = MonoClock.NowUs; var p = _server;
            if (p == null || now < _lossNextUs) return;
            _lossNextUs = now + 5000000;
            long sent = p.Statistics.PacketsSent, lost = p.Statistics.PacketLoss;
            long ds = sent - _lossAtSent, dl = lost - _lossAtLost;
            _lossAtSent = sent; _lossAtLost = lost;
            if (_lossSkip > 0) { _lossSkip--; return; }   // the first windows after (re)connecting hold the handshake and snapshot
            if (ds < 20) return;
            int pct = (int)Math.Min(100, dl * 100 / ds);
            RecentLossPercent = _lossPrev < 0 ? -1 : Math.Min(_lossPrev, pct);
            _lossPrev = pct;
        }

        /// <summary>Call once per frame.</summary>
        public void Update()
        {
            if (_retryWithLegacy) { _retryWithLegacy = false; Connect(_host, _port, _hello, _id, _password, _known, _punch); }
            if (_net == null) return;
            _net.PollEvents();
            if (_net == null) return; // a callback may have torn the session down
            if (_punchStep != 0) { PunchUpdate(MonoClock.NowUs); if (_net == null) return; }
            else if (_kx != null && MonoClock.NowUs >= _kxNextUs)
            {
                if (_kxTries >= 10) { Fail(SessionState.Disconnected, "No answer from server"); return; }
                SendKx();
            }

            Inbound msg;
            while (_inbox.TryDequeue(out msg))
            {
                try { Handle(msg); }
                catch (Exception e) { Log("Bad message from server: " + e.Message); }
            }

            if (State != SessionState.Connected) return;
            SampleLoss();

            long now = MonoClock.NowUs;
            if (now >= _nextTimeReqUs)
            {
                _writer.Reset(); _writer.Put((byte)MsgType.TimeReq); _writer.Put(MonoClock.NowUs);
                _server.Send(_writer, DeliveryMethod.Unreliable);
                _net.TriggerUpdate(); // flush now so the send does not wait for the next logic tick
                if (_burstLeft > 0) { _burstLeft--; _nextTimeReqUs = now + BurstIntervalUs; }
                else _nextTimeReqUs = now + SteadyIntervalUs;
            }

            if (_perf >= 0 && now >= _nextPerfUs)
            {
                _nextPerfUs = now + 2000000;
                _writer.Reset(); _writer.Put((byte)MsgType.Perf); _writer.Put(_perf);
                _server.Send(_writer, DeliveryMethod.ReliableOrdered);
            }
            if (_scene != _sentScene)
            {
                _writer.Reset(); _writer.Put((byte)MsgType.Status); _writer.Put(_scene);
                _server.Send(_writer, DeliveryMethod.ReliableOrdered);
                _sentScene = _scene;
            }
        }

        private void Handle(Inbound msg)
        {
            var r = new NetDataReader(msg.Data);
            var type = (MsgType)r.GetByte();
            switch (type)
            {
                case MsgType.Welcome:
                {
                    MyId = r.GetInt();
                    ServerName = r.GetString(64);
                    int n = r.GetInt();
                    Players.Clear();
                    for (int i = 0; i < n; i++)
                    {
                        var p = new PlayerInfo { Id = r.GetInt(), Name = r.GetString(64), Scene = r.GetString(32), PingMs = r.GetInt() };
                        Players[p.Id] = p;
                    }
                    PlayerInfo me; _myName = Players.TryGetValue(MyId, out me) ? me.Name : "";
                    if (_known != null && _layer != null && _layer.ClientSession != null && _known.Check(_host, _port, _layer.ClientSession.ServerId) == KnownServers.Result.New)
                    { _known.Remember(_host, _port, _layer.ClientSession.ServerId); Log("Remembered the identity of " + _host + ":" + _port + ": " + ServerFingerprint); }
                    _sendLegacy = false;
                    State = SessionState.Connected;
                    StatusText = "Connected to " + ServerName;
                    _burstLeft = BurstSamples; _nextTimeReqUs = 0;
                    Log(StatusText + " as player " + MyId);
                    break;
                }
                case MsgType.PlayerJoined:
                {
                    var p = new PlayerInfo { Id = r.GetInt(), Name = r.GetString(64) };
                    Players[p.Id] = p;
                    break;
                }
                case MsgType.PlayerLeft:
                    Players.Remove(r.GetInt());
                    break;
                case MsgType.Roster:
                {
                    int n = r.GetInt();
                    for (int i = 0; i < n; i++)
                    {
                        int id = r.GetInt(); string scene = r.GetString(32); int ping = r.GetInt(); int rank = r.GetInt(); float perf = r.GetFloat(); double ut = r.GetDouble(); long age = r.GetLong();
                        PlayerInfo p;
                        if (Players.TryGetValue(id, out p)) { p.Scene = scene; p.PingMs = ping; p.SimRank = rank; p.Perf = perf; p.UT = ut; p.UTAgeUs = age; p.UTReceivedUs = Clock.ServerNowUs(); }
                    }
                    break;
                }
                case MsgType.SnapshotBegin:
                    SnapshotVessels.Clear(); VesselEvents.Clear(); MyScenarios.Clear();
                    SnapshotUniverseTime = r.GetDouble();
                    r.GetInt();
                    break;
                case MsgType.SnapshotEnd:
                    if (SnapshotPending) { SnapshotPending = false; SnapshotReady = true; }
                    break;
                case MsgType.VesselUpdate:
                {
                    var v = Wire.GetVessel(r);
                    if (SnapshotPending) SnapshotVessels[v.Id] = v;
                    else if (SnapshotReady) SnapshotVessels[v.Id] = v;          // arrived between snapshot and game start
                    else if (InUniverse) VesselEvents.Enqueue(new VesselEvent { Vessel = v });
                    break;
                }
                case MsgType.VesselRemove:
                {
                    var id = Wire.GetGuid(r);
                    bool refused = r.AvailableBytes >= 1 && r.GetByte() == (byte)RemoveKind.Refused; // limits.md
                    if (refused) RefusedVessels++;
                    if (TestIgnoreRemoves > 0 && InUniverse) { TestIgnoreRemoves--; Log("TEST: ignored removal of " + id); break; }
                    if (SnapshotPending || SnapshotReady) SnapshotVessels.Remove(id);
                    else if (InUniverse) VesselEvents.Enqueue(new VesselEvent { Removed = true, Refused = refused, Vessel = new VesselBlob { Id = id } });
                    break;
                }
                case MsgType.State:
                {
                    if (!InUniverse) break;
                    var st = VesselState.Read(r);
                    if (!st.Sane()) break; // security: a hostile sender's NaN / 1e300 never reaches the game
                    ReceivedState rs;
                    if (!States.TryGetValue(st.Vessel, out rs)) { rs = new ReceivedState(); States[st.Vessel] = rs; }
                    if (rs.Count > 0 && st.UT < rs.State.UT && st.ServerUs < rs.State.ServerUs) break; // older than what we have
                    rs.State = st; rs.ArrivalServerUs = Clock.ToServerUs(msg.ArrivalUs); rs.Count++;
                    break;
                }
                case MsgType.Input:
                {
                    if (!InUniverse) break;
                    var input = PilotInput.Read(r);
                    ReceivedInput ri;
                    if (!Inputs.TryGetValue(input.Vessel, out ri)) { ri = new ReceivedInput(); Inputs[input.Vessel] = ri; }
                    ri.Input = input; ri.ArrivalUs = msg.ArrivalUs; ri.Count++;
                    break;
                }
                case MsgType.Command:
                {
                    if (!InUniverse) break;
                    Commands.Enqueue(PilotCommand.Read(r));
                    break;
                }
                case MsgType.ControlState:
                {
                    Controllers.Clear(); Delegates.Clear();
                    int n = r.GetInt();
                    for (int i = 0; i < n; i++)
                    {
                        var id = Wire.GetGuid(r); Controllers[id] = r.GetInt();
                        int to = r.GetInt(); if (to != 0) Delegates[id] = to;
                    }
                    Custodians.Clear();
                    int m = r.GetInt();
                    for (int i = 0; i < m; i++) { var id = Wire.GetGuid(r); Custodians[id] = r.GetInt(); }
                    break;
                }
                case MsgType.Nations:
                {
                    Nations.Clear(); PlayerNations.Clear();
                    int n = r.GetInt();
                    for (int i = 0; i < n; i++) { var ni = new NationInfo { Name = r.GetString(64), Color = r.GetString(16), Flag = r.GetString(200), Founder = r.GetString(64) }; Nations[ni.Name] = ni; }
                    int m = r.GetInt();
                    for (int i = 0; i < m; i++) { string who = r.GetString(64); PlayerNations[who] = r.GetString(64); }
                    // trailing (nation locks): count, then name + locked per nation; older servers stop before it
                    if (r.AvailableBytes >= 4)
                    {
                        int l = r.GetInt();
                        for (int i = 0; i < l && i < 4096 && r.AvailableBytes > 0; i++) { string nn = r.GetString(64); bool locked = r.GetBool(); NationInfo ni; if (Nations.TryGetValue(nn, out ni)) ni.Locked = locked; }
                    }
                    // trailing block 2 (removed players): count, then name + list of names per nation
                    if (r.AvailableBytes >= 4)
                    {
                        int l = r.GetInt();
                        for (int i = 0; i < l && i < 4096 && r.AvailableBytes > 0; i++)
                        {
                            string nn = r.GetString(64); int b = r.GetInt(); NationInfo ni; Nations.TryGetValue(nn, out ni);
                            for (int k = 0; k < b && k < 4096 && r.AvailableBytes > 0; k++) { string who = r.GetString(64); if (ni != null) ni.Barred.Add(who); }
                        }
                    }
                    break;
                }
                case MsgType.PlayerScenario:
                {
                    string name = r.GetString(64); int n = r.GetInt();
                    if (n < 0 || n > Protocol.MaxScenarioBytes || n > r.AvailableBytes) break;
                    var b = new byte[n]; r.GetBytes(b, n); MyScenarios[name] = b;
                    break;
                }
                case MsgType.Poses:
                {
                    if (!InUniverse) break;
                    var ps = new PoseSet(); if (!ps.Read(r)) break;
                    PoseSet have;
                    if (Poses.TryGetValue(ps.Vessel, out have) && ps.UT < have.UT) break;
                    ps.Count = have != null ? have.Count + 1 : 1; Poses[ps.Vessel] = ps;
                    break;
                }
                case MsgType.Kerbals:
                {
                    bool full = r.GetBool(); int n = r.GetInt();
                    if (full) Kerbals.Clear();
                    for (int i = 0; i < n && i < 100000; i++)
                    {
                        var k = KerbalInfo.Get(r); if (k == null) break;
                        if (k.Removed) Kerbals.Remove(k.Name); else Kerbals[k.Name] = k;
                        KerbalsChanged.Add(k.Name);
                    }
                    KerbalsReceived = true;
                    break;
                }
                case MsgType.Progress:
                {
                    var p = MyProgress;
                    p.Mode = r.GetString(16); p.Funds = r.GetDouble(); p.Science = r.GetFloat(); p.Reputation = r.GetFloat(); p.AckSeq = r.GetInt();
                    p.Techs.Clear(); int n = r.GetInt(); for (int i = 0; i < n; i++) p.Techs.Add(r.GetString(64));
                    p.Progress.Clear(); n = r.GetInt(); for (int i = 0; i < n; i++) p.Progress.Add(r.GetString(130));
                    p.Facilities.Clear();
                    if (r.AvailableBytes >= 4) { n = r.GetInt(); for (int i = 0; i < n && i < 64; i++) { string id = r.GetString(80); p.Facilities[id] = r.GetFloat(); } }
                    var lim = LimitSet.Read(r); // limits.md: trailing, absent from older servers
                    if (lim != null && r.AvailableBytes >= 20)
                    {
                        Limits = lim;
                        MyUsage = new LimitRules.Usage { Vessels = r.GetInt(), Parts = r.GetInt(), TotalParts = r.GetInt(), LaunchesInWindow = r.GetInt(), WaitSeconds = r.GetInt() };
                        UsageReceivedUs = Clock.ServerNowUs();
                    }
                    p.Received = true; ProgressVersion++;
                    break;
                }
                case MsgType.BubbleTarget: BubbleTarget = r.GetInt(); break;
                case MsgType.Board:
                {
                    Board.Clear();
                    int n = r.GetInt();
                    for (int i = 0; i < n; i++) Board.Add(new RaceFirst { Path = r.GetString(120), Nation = r.GetString(64), Player = r.GetString(64), UtcTicks = r.GetLong(), UT = r.GetDouble() });
                    break;
                }
                case MsgType.VesselMeta:
                {
                    int n = r.GetInt();
                    for (int i = 0; i < n; i++)
                    {
                        var id = Wire.GetGuid(r); var m = new VesselMetaInfo { Owner = r.GetString(64), Nation = r.GetString(64) };
                        m.Rules = Perm.GetRules(r);
                        int f = r.GetInt(); m.Found = new List<string>();
                        for (int k = 0; k < f && k < 256; k++) m.Found.Add(r.GetString(64));
                        VesselMeta[id] = m;
                    }
                    break;
                }
                case MsgType.Chat: AddChat(ChatLine.Read(r)); break;
                case MsgType.ChatNotice:
                {
                    var why = (ChatRefusal)r.GetByte(); int sec = r.GetInt();
                    ChatNote(_chatLast, Chat.RefusalText(why, sec));
                    break;
                }
                case MsgType.ControlAsk:
                {
                    var a = new ControlAskInfo { Vessel = Wire.GetGuid(r), From = r.GetInt(), Name = Plain(r.GetString(64)) };
                    if (ControlAsks.Count < 8) ControlAsks.Enqueue(a);
                    break;
                }
                case MsgType.DiagReply:
                {
                    var res = (DiagResult)r.GetByte(); long v = r.GetLong();
                    DiagLast = res; DiagValue = v; DiagReplies++;
                    break;
                }
                case MsgType.ChatState:
                {
                    bool muted = r.GetBool(); int sec = r.GetInt(); string reason = Plain(r.GetString(200));
                    string t = muted ? "You are muted on this server" + (sec > 0 ? " for " + Chat.Minutes(sec) : "") + (reason.Length > 0 ? " (" + reason + ")" : "") + "."
                                     : "You can chat again.";
                    if (muted != ChatMuted || muted) { ChatMuteText = muted ? t : ""; ChatMuted = muted; ChatNote(ChatChannel.Global, t); }
                    break;
                }
                case MsgType.Feed:
                {
                    string line = r.GetString(200);
                    var kind = r.AvailableBytes >= 1 ? (FeedKind)r.GetByte() : FeedKind.Event;
                    if ((byte)kind > (byte)FeedKind.NationRefused) kind = FeedKind.Event;
                    line = Plain(line); Feed.Add(line);
                    if (Feed.Count > MaxFeedLines) Feed.RemoveAt(0);
                    Log("Feed: " + line);
                    FeedAdded(line, kind);
                    break;
                }
            }
        }

        // ---- LiteNetLib callbacks ----

        // Network thread (UnsyncedReceiveEvent). Keep it tiny.
        void INetEventListener.OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
        {
            long arrival = MonoClock.NowUs;
            if (reader.AvailableBytes < 1) return;
            if (reader.PeekByte() == (byte)MsgType.TimeRep)
            {
                if (reader.AvailableBytes < 25) return;
                reader.GetByte();
                long t0 = reader.GetLong(), t1 = reader.GetLong(), t2 = reader.GetLong();
                Clock.AddSample(t0, t1, t2, arrival);
                return;
            }
            _inbox.Enqueue(new Inbound { ArrivalUs = arrival, Data = reader.GetRemainingBytes() });
        }

        // The callbacks below run inside PollEvents, i.e. on the caller's thread.
        void INetEventListener.OnPeerConnected(NetPeer peer) { }

        void INetEventListener.OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            if (info.Reason == DisconnectReason.ConnectionRejected)
            {
                State = SessionState.Refused;
                RefuseReason = RefuseReason.BadRequest;
                StatusText = "Refused by server";
                try
                {
                    if (info.AdditionalData != null && info.AdditionalData.AvailableBytes > 0)
                    {
                        RefuseReason = (RefuseReason)info.AdditionalData.GetByte();
                        StatusText = "Refused: " + Plain(info.AdditionalData.GetString(300));
                        // 16: the server knows this name from an older version: prove it once with the old secret, then never again.
                        if (RefuseReason == RefuseReason.LegacyProof && !_sendLegacy && _id != null && !string.IsNullOrEmpty(_id.LegacySecret))
                        {
                            // Still connecting: the retry starts on the next Update, so whoever waits on this join (Enter Universe)
                            // must not see a refusal in between, or the player is left on the main menu after the move.
                            _sendLegacy = true; _retryWithLegacy = true; State = SessionState.Connecting;
                            StatusText = "Moving your account on this server to your identity key ...";
                        }
                    }
                }
                catch (Exception) { }
            }
            else
            {
                bool wasConnecting = State == SessionState.Connecting;
                State = SessionState.Disconnected;
                StatusText = wasConnecting ? "No answer from server (" + info.Reason + ")" : "Connection lost (" + info.Reason + ")";
            }
            Log(StatusText);
            Players.Clear();
            ResetUniverse();
            var net = _net; _net = null; _server = null;
            if (net != null) net.Stop(false);
        }

        void INetEventListener.OnNetworkError(IPEndPoint endPoint, SocketError error) { Log("Socket error: " + error); }
        void INetEventListener.OnNetworkReceiveUnconnected(IPEndPoint ep, NetPacketReader reader, UnconnectedMessageType type)
        {
            if (type != UnconnectedMessageType.BasicMessage || reader.AvailableBytes > 512) return;
            var data = reader.GetRemainingBytes();
            if (_punchStep == 1 && _stunEp != null && ep != null && ep.Address.Equals(_stunEp.Address) && ep.Port == _stunEp.Port && Stun.LooksLikeStun(data, 0, data.Length)) { OnStunAnswer(data); return; }
            if (NatPunch.IsPacket(data)) return; // the server opening its side of the path
            OnKx(ep, data);
        }
        void INetEventListener.OnNetworkLatencyUpdate(NetPeer peer, int latency) { }
        void INetEventListener.OnConnectionRequest(ConnectionRequest request) { request.Reject(); }
    }
}
