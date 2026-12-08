using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using LiteNetLib.Utils;

// Compiled into both the KSP plugin (net472) and the server (net8.0). No Unity or KSP types here.
namespace Conjunction.Shared
{
    public static class Protocol
    {
        public const ushort Version = 20; // 16: key-pair identity, encrypted sessions (Security.cs); 17: facilities, bubbles; 18: chat; 19: opt-in diagnostics (Diagnostics.cs); 20: same build only (SameBuild)
        public const string ModVersion = "0.13.1-b"; // "-b" = beta: the b comes off for the official release (a release sorts after its beta)
        public const int ControlAskSeconds = 30; // a control request not answered within this is dropped
        /// <summary>Oldest protocol this build still speaks (design.md 5d version compatibility, docs/compatibility.md). Equal to
        /// Version until an older message set is kept alive for a release; raise it when an old set is dropped.</summary>
        public const ushort MinVersion = 20; // 20 = 0.13.1-b: no mixed versions from here on (SameBuild)
        public static bool Speaks(int v) { return v >= MinVersion && v <= Version; }
        /// <summary>Server, client and launcher are one set: a player joins only a server of the exact same Conjunction version
        /// (docs/compatibility.md; playtest feedback 2026-12-08, while in beta and maybe for good).</summary>
        public static bool SameBuild(string modVersion) => modVersion == ModVersion;
        /// <summary>The highest protocol both sides speak, or 0 when the ranges do not overlap.</summary>
        public static ushort Common(int theirMin, int theirMax)
        {
            if (theirMin <= 0 || theirMin > theirMax) theirMin = theirMax; // an old peer that only says its version
            int hi = Math.Min(theirMax, Version), lo = Math.Max(theirMin, MinVersion);
            return hi >= lo ? (ushort)hi : (ushort)0;
        }
        public const string StockKspOnly = "Conjunction requires stock KSP 1.12.5; KSP Retooled isn't supported";
        /// <summary>Only stock KSP 1.12.5 (the client also requires Unity 2019.4). Retooled reports "1.13" or similar.</summary>
        public static bool StockKspVersion(string v) => v == "1.12.5" || (v != null && v.StartsWith("1.12.5.", System.StringComparison.Ordinal));
        /// <summary>M8: stock scenarios that belong to one player's game and must survive re-entry (built fresh each time).
        /// DeployedScience: Breaking Ground clusters, which report science in the background.</summary>
        public static readonly string[] PlayerScenarios = { "DeployedScience" };
        public const int MaxScenarioBytes = 512 * 1024;
        public const int DefaultPort = 7654;
        public const int MaxNameLength = 24;
    }

    public enum MsgType : byte
    {
        Welcome = 1,     // S->C reliable
        TimeReq = 2,     // C->S unreliable
        TimeRep = 3,     // S->C unreliable
        PlayerJoined = 4,// S->C reliable
        PlayerLeft = 5,  // S->C reliable
        Status = 6,      // C->S reliable (own scene)
        Roster = 7,      // S->C reliable (scene + ping of everyone, periodic)
        Feed = 8,        // S->C reliable: line, then (2026-12-06, optional) a FeedKind byte; older peers stop after the line
        // ---- M2: universe ---- (all reliable-ordered)
        EnterReq = 10,      // C->S  ask for the universe snapshot
        SnapshotBegin = 11, // S->C  universe time (double), vessel count
        SnapshotEnd = 12,   // S->C
        LeaveUniverse = 13, // C->S  back at the main menu
        VesselUpdate = 14,  // both  guid, name, opaque blob (compressed ConfigNode text; the server never parses it)
        VesselRemove = 15,  // both  guid
        Control = 16,       // C->S  guid of the vessel being flown, or Guid.Empty for none
        ControlState = 17,  // S->C  full map vessel guid -> player id
        TimeReport = 18,    // C->S  this player's universe time (double)
        // ---- M3: live state ---- (unreliable, sequenced)
        State = 20,         // both  VesselState of the vessel a player is flying; relayed untouched
        // ---- M4: one simulation for close approach ----
        Delegate = 21,      // C->S  reliable: "player N simulates the vessel I fly" (0 = I simulate it myself again)
        Input = 22,         // C->S->simulator, unreliable sequenced: the pilot's controls for a delegated vessel
        Command = 23,       // C->S->simulator, reliable ordered: staging or a part button pressed by the pilot of a delegated vessel
        Perf = 24,          // C->S reliable: physics speed score (float), sent every 2 s in flight. Server ranks simulators (Roster).
        // ---- M6: desync detection ----
        Digest = 25,        // C->S reliable: the vessels this client holds, (guid, changedUT) each. Server answers with the
                            // VesselUpdate / VesselRemove messages that make the client's set equal to its own.
        // ---- M7: nations ----
        NationJoin = 26,    // C->S reliable: nation name, colour "#rrggbb", flag url, [join password]. Founds it if new (the password locks it). Only while in no nation.
        Nations = 27,       // S->C reliable: all nations (name, colour, flag, founder) and every known player's nation
        VesselMeta = 28,    // S->C reliable: n x (guid, owner player, owner's nation at launch)
        Achieved = 29,      // C->S reliable: a stock progress milestone: path ("Mun/Landing"), UT, kind (0 completed, 1 reached)
        Board = 30,         // S->C reliable: the space-race board, n x (path, nation, player, utc ticks, UT): first per path
        // ---- M7 step 3: progression per nation ----
        Currency = 31,      // C->S reliable: seq, kind (0 funds, 1 science, 2 reputation), delta (double), reason (int)
        Tech = 32,          // C->S reliable: seq, tech id, science cost. A node the nation already has is refunded.
        Progress = 33,      // S->C reliable: mode, funds, science, reputation, my last processed seq, techs, progress paths
        // ---- M7 step 4: vessel permissions (design.md 5a) ----
        VesselRules = 34,   // C->S reliable: guid, rules (Perm.PutRules). Owner only; answered with VesselMeta to everyone.
        // ---- M8: astronauts per player (design.md 5a, R3) ----
        Kerbals = 35,       // S->C reliable: full (bool), n x KerbalInfo. Full on entering; then only the changed ones.
        KerbalReport = 36,  // C->S reliable: n x KerbalInfo (Owner ignored). New name = claimed for the sender; else owner only.
        // ---- M8: Breaking Ground robotics (R7) ----
        Poses = 37,         // both, sequenced: PoseSet. From whoever may send State for that vessel; relayed untouched.
        PlayerScenario = 38, // both reliable: name, deflated SCENARIO node. A player's own game state kept by the server
                            // (Protocol.PlayerScenarios); sent back on entering.
        Facility = 50,      // C->S reliable: seq, facility id ("SpaceCenter/AstronautComplex"), new level (0..1), funds paid.
                            // The nation keeps the highest level; an upgrade it already has is refunded. Sent back in Progress.
        // ---- Server-decided bubbles (2026-12-06, BubblePlanner) ----
        Near = 51,          // C->S sequenced: n (byte, <= 64) x (guid, float metres): other pilots' ships within 1 km of mine
        BubbleTarget = 52,  // S->C reliable: player id whose PC should simulate my ship (0 = my own)
        // ---- Chat (2026-12-06, Chat.cs): never carries an address; the server keeps no chat on disk ----
        ChatSend = 53,      // C->S reliable: channel (ChatChannel), text (<= Chat.MaxChars after Chat.Clean)
        Chat = 54,          // S->C reliable: ChatLine (channel, from id, name, nation, text, filter spans)
        ChatNotice = 55,    // S->C reliable: ChatRefusal, seconds (mute time left, else 0): why my line was not passed on
        ChatState = 56,     // S->C reliable: muted (bool), seconds left (-1 = until unmuted), reason. On join and on every change.
        // ---- Control hand-over by request (2026-12-06). New types only: an older peer ignores them (no answer = times out) ----
        ControlRequest = 57, // C->S reliable: vessel. "Let me fly the ship I am aboard" (its pilot is asked)
        ControlAsk = 58,     // S->C reliable: vessel, requester id, requester name. To the pilot: approve or deny within ControlAskSeconds
        ControlAnswer = 59,  // C->S reliable: vessel, requester id, approve (bool)
        // ---- M10: game settings from the web admin (GameSettings.cs) ----
        GameSettings = 39,   // S->C reliable: preset, wantSchema, n x (node, field, value). In the snapshot and on every change.
        SettingsSchema = 40, // C->S reliable: int length + deflated JSON (SettingsSchema), only when asked
        // ---- Opt-in diagnostics (protocol 19, Diagnostics.cs). Sent only when both sides agreed 19 or later ----
        DiagUpload = 61,     // C->S reliable: format, kind ("log"/"trace"), int length + deflated scrubbed text. Official servers only
        DiagDelete = 62,     // C->S reliable: delete everything this player's identity key sent here
        DiagReply = 63,      // S->C reliable: DiagResult, long value
        NationManage = 64,   // C->S reliable: byte op (NationOp), string arg. Founder only: remove a member, join password, rename, colour, hand over, let back in
        CustodyTo = 65,      // C->S reliable: vessel, int player. The custodian of a ship nobody flies hands it to the PC simulating the bubble its pilot's kerbal joins; older servers ignore it
        Reference = 60       // C->S reliable: int length + deflated JSON {partsHash, parts[], techs{id:cost}} once per entering (limits.md anti-exploit); older servers ignore it
    }

    /// <summary>
    /// A pilot's controls for a vessel that another player's machine is simulating (M4). Axes are the raw stick/RCS
    /// values; Groups is the on/off state of the action groups (KSPActionGroup bits), not key presses, so a lost
    /// packet cannot leave a toggle out of step.
    /// </summary>
    public struct PilotInput
    {
        public Guid Vessel;
        public float Pitch, Yaw, Roll, X, Y, Z, Throttle, WheelSteer, WheelThrottle;
        public uint Groups;
        public byte SasMode;
        public double UT;        // pilot's game time when sampled: the simulator has no other way to see the guest's clock
        public long ServerUs;    // pilot's estimate of server time when sampled (for latency)
        public uint EvaKeys;     // EVA kerbal: held EVA key bindings (bit order in EvaSync)
        public float EvaFx, EvaFy, EvaFz, EvaUx, EvaUy, EvaUz; // EVA kerbal: pilot's camera forward / up in the kerbal's own axes

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.Input); Wire.PutGuid(w, Vessel);
            w.Put(Pitch); w.Put(Yaw); w.Put(Roll); w.Put(X); w.Put(Y); w.Put(Z); w.Put(Throttle); w.Put(WheelSteer); w.Put(WheelThrottle);
            w.Put(Groups); w.Put(SasMode); w.Put(UT); w.Put(ServerUs);
            w.Put(EvaKeys); w.Put(EvaFx); w.Put(EvaFy); w.Put(EvaFz); w.Put(EvaUx); w.Put(EvaUy); w.Put(EvaUz);
        }

        public static PilotInput Read(NetDataReader r)
        {
            var i = new PilotInput { Vessel = Wire.GetGuid(r) };
            i.Pitch = r.GetFloat(); i.Yaw = r.GetFloat(); i.Roll = r.GetFloat(); i.X = r.GetFloat(); i.Y = r.GetFloat(); i.Z = r.GetFloat();
            i.Throttle = r.GetFloat(); i.WheelSteer = r.GetFloat(); i.WheelThrottle = r.GetFloat();
            i.Groups = r.GetUInt(); i.SasMode = r.GetByte(); i.UT = r.GetDouble(); i.ServerUs = r.GetLong();
            i.EvaKeys = r.GetUInt(); i.EvaFx = r.GetFloat(); i.EvaFy = r.GetFloat(); i.EvaFz = r.GetFloat();
            i.EvaUx = r.GetFloat(); i.EvaUy = r.GetFloat(); i.EvaUz = r.GetFloat();
            return i;
        }
    }

    /// <summary>One discrete act of the pilot of a delegated vessel: staging, or a button in a part's right-click window.</summary>
    public struct PilotCommand
    {
        public const byte Stage = 1, PartEvent = 2, Eva = 3, CrewMove = 4, FieldSet = 5; // FieldSet: Part, Module, Name = "field=value" (invariant culture); // CrewMove: Part = from, Module = (int)destination flightID, Name = crew; // Eva: Part = hatch part, Module = airlock index (-1 = default), Name = crew name
        public Guid Vessel;
        public byte Kind;
        public uint Part;     // Part.flightID
        public int Module;    // index in Part.Modules, -1 = an event of the part itself
        public string Name;   // BaseEvent.name
        public int From;      // player id of the sender; written by the server, never trusted from a client

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.Command); Wire.PutGuid(w, Vessel); w.Put(Kind); w.Put(Part); w.Put(Module); w.Put(Name ?? ""); w.Put(From);
        }

        public static PilotCommand Read(NetDataReader r)
        {
            var c = new PilotCommand { Vessel = Wire.GetGuid(r) };
            c.Kind = r.GetByte(); c.Part = r.GetUInt(); c.Module = r.GetInt(); c.Name = r.GetString(64); c.From = r.GetInt();
            return c;
        }
    }

    public sealed class ReceivedInput
    {
        public PilotInput Input;
        public long ArrivalUs; // local monotonic clock
        public int Count;
    }

    /// <summary>
    /// Live state of a flown vessel, sent every physics step while another player is near, less often otherwise.
    /// Two descriptions travel together:
    ///  - absolute: enough to place the vessel on its own (orbit state, or position on the surface);
    ///  - relative: position/velocity relative to an "anchor" vessel as the SENDER sees it (optional).
    /// Near other players the relative one is used, so a clock error between two machines costs
    /// (relative speed x error) instead of (orbital speed x error). See docs/conjunction/bubble.md.
    /// Vectors are plain doubles in one of two axis systems, chosen by the Surface flag:
    ///  - orbital: the game's fixed inertial frame (same on every client, independent of universe time);
    ///  - surface: axes fixed to the body (so two craft on a runway agree even if their clocks differ).
    /// </summary>
    public struct VesselState
    {
        public const byte FlagSurface = 1, FlagLanded = 2, FlagSplashed = 4, FlagHasAnchor = 8, FlagEngines = 16, FlagLaunching = 32, FlagKerbal = 64; // 32: in its launch bubble (LaunchBubble); 64: kerbal pose. Older peers ignore both
        public const int MaxEngines = 48, MaxKerbal = 512;

        public Guid Vessel;
        public long ServerUs;      // sender's estimate of server time when sampled (for latency)
        public double UT;          // sender's universe time when sampled (simulation time: jitter-free)
        public byte Flags;
        public short Body;
        public double Px, Py, Pz;  // orbital: CoM relative to body, fixed frame.  surface: lat, lon, alt of the root part
        public double Vx, Vy, Vz;  // orbital: orbital velocity, fixed frame.      surface: surface velocity, body axes
        public float Fx, Fy, Fz;   // root part forward, in the axis system
        public float Ux, Uy, Uz;   // root part up
        public Guid Anchor;        // only with FlagHasAnchor
        public double Rx, Ry, Rz;  // root - anchor root, in the axis system
        public float RVx, RVy, RVz;// velocity - anchor velocity
        public byte[] Engines;     // only with FlagEngines: per running engine part, flightID (uint, little-endian) + output 0..255
        public byte[] Kerbal;      // only with FlagKerbal: an EVA kerbal's pose (client KerbalPose: animation, helmet, lamp, jetpack, FSM state)

        public bool Surface => (Flags & FlagSurface) != 0;
        public bool HasAnchor => (Flags & FlagHasAnchor) != 0;

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.State); Wire.PutGuid(w, Vessel); w.Put(ServerUs); w.Put(UT); w.Put(Flags); w.Put(Body);
            w.Put(Px); w.Put(Py); w.Put(Pz); w.Put(Vx); w.Put(Vy); w.Put(Vz);
            w.Put(Fx); w.Put(Fy); w.Put(Fz); w.Put(Ux); w.Put(Uy); w.Put(Uz);
            if (HasAnchor) { Wire.PutGuid(w, Anchor); w.Put(Rx); w.Put(Ry); w.Put(Rz); w.Put(RVx); w.Put(RVy); w.Put(RVz); }
            if ((Flags & FlagEngines) != 0) w.PutBytesWithLength(Engines ?? new byte[0]);
            if ((Flags & FlagKerbal) != 0) w.PutBytesWithLength(Kerbal ?? new byte[0]);
        }

        /// <summary>Security: finite and physically possible numbers only (a NaN or 1e300 position would break every receiver).</summary>
        public bool Sane()
        {
            if (!Fin(UT) || !Fin(Px) || !Fin(Py) || !Fin(Pz) || !Fin(Vx) || !Fin(Vy) || !Fin(Vz)) return false;
            if (!Fin(Fx) || !Fin(Fy) || !Fin(Fz) || !Fin(Ux) || !Fin(Uy) || !Fin(Uz)) return false;
            double f = Fx * Fx + Fy * Fy + Fz * Fz, u = Ux * Ux + Uy * Uy + Uz * Uz;
            if (f < 0.25 || f > 4 || u < 0.25 || u > 4) return false;   // unit vectors, with slack
            if (Vx * Vx + Vy * Vy + Vz * Vz > 1e12) return false;        // 1000 km/s
            if (Surface) { if (Math.Abs(Px) > 90.5 || Math.Abs(Py) > 1e6 || Math.Abs(Pz) > 1e9) return false; }
            else if (Px * Px + Py * Py + Pz * Pz > 1e28) return false;   // 1e14 m: beyond any stock orbit
            if (HasAnchor && (!Fin(Rx) || !Fin(Ry) || !Fin(Rz) || !Fin(RVx) || !Fin(RVy) || !Fin(RVz)
                || Rx * Rx + Ry * Ry + Rz * Rz > 1e14 || RVx * RVx + RVy * RVy + RVz * RVz > 1e12)) return false;
            return true;
        }
        private static bool Fin(double x) => !double.IsNaN(x) && !double.IsInfinity(x);

        /// <summary>Reads everything after the message-type byte.</summary>
        public static VesselState Read(NetDataReader r)
        {
            var s = new VesselState();
            s.Vessel = Wire.GetGuid(r); s.ServerUs = r.GetLong(); s.UT = r.GetDouble(); s.Flags = r.GetByte(); s.Body = r.GetShort();
            s.Px = r.GetDouble(); s.Py = r.GetDouble(); s.Pz = r.GetDouble(); s.Vx = r.GetDouble(); s.Vy = r.GetDouble(); s.Vz = r.GetDouble();
            s.Fx = r.GetFloat(); s.Fy = r.GetFloat(); s.Fz = r.GetFloat(); s.Ux = r.GetFloat(); s.Uy = r.GetFloat(); s.Uz = r.GetFloat();
            if (s.HasAnchor) { s.Anchor = Wire.GetGuid(r); s.Rx = r.GetDouble(); s.Ry = r.GetDouble(); s.Rz = r.GetDouble(); s.RVx = r.GetFloat(); s.RVy = r.GetFloat(); s.RVz = r.GetFloat(); }
            // Engine output (0.10.1; older clients stop reading before it). Bounded: never more than MaxEngines entries.
            if ((s.Flags & FlagEngines) != 0 && r.AvailableBytes >= 2) { var e = r.GetBytesWithLength(); if (e.Length % 5 == 0 && e.Length <= MaxEngines * 5) s.Engines = e; }
            // Kerbal pose (0.13; after the engines, so older clients stop before it). Parsed by the client, bounded here.
            if ((s.Flags & FlagKerbal) != 0 && r.AvailableBytes >= 2) { var k = r.GetBytesWithLength(); if (k.Length <= MaxKerbal) s.Kerbal = k; }
            return s;
        }
    }

    /// <summary>A received state plus when it arrived on this machine (server-time estimate, microseconds).</summary>
    public sealed class ReceivedState
    {
        public VesselState State;
        public long ArrivalServerUs;
        public int Count;          // how many states have arrived for this vessel so far
    }

    public sealed class VesselBlob
    {
        public Guid Id;
        public string Name = "";
        public byte[] Data;
        public double ChangedUT;   // universe time of the last change (M5, design.md 4.1): later than my UT = a ghost to me
    }

    public struct VesselEvent
    {
        public bool Removed;
        public VesselBlob Vessel; // Data is null when Removed
        public bool Refused;      // removed because the server refused it as a new vessel (limits): recover it if I fly it
    }

    public static class Wire
    {
        public const int MaxVesselBytes = 4 * 1024 * 1024;
        /// <summary>Security: no compressed payload (vessel, kerbal, scenario) may inflate beyond this; a
        /// 4 MB DEFLATE bomb would otherwise expand to about 4 GB on the server and on every player.</summary>
        public const int MaxInflatedBytes = 32 * 1024 * 1024;

        public static void PutGuid(NetDataWriter w, Guid g) { w.Put(g.ToByteArray()); }
        public static Guid GetGuid(NetDataReader r) { var b = new byte[16]; r.GetBytes(b, 16); return new Guid(b); }

        // LiteNetLib's PutBytesWithLength stores the length in 16 bits, so vessels over 64 KB would be cut. Use int32.
        /// <summary>Seconds of universe time two players may differ and still count as "the same time" for changedUT.</summary>
        public const double GhostToleranceS = 5;
        public static void PutVessel(NetDataWriter w, VesselBlob v) { PutGuid(w, v.Id); w.Put(v.Name ?? "", 128); w.Put(v.ChangedUT); w.Put(v.Data.Length); w.Put(v.Data); }
        public static VesselBlob GetVessel(NetDataReader r)
        {
            var v = new VesselBlob { Id = GetGuid(r), Name = r.GetString(128), ChangedUT = r.GetDouble() };
            int n = r.GetInt();
            if (n < 0 || n > MaxVesselBytes || n > r.AvailableBytes) throw new InvalidOperationException("bad vessel length " + n);
            v.Data = new byte[n];
            r.GetBytes(v.Data, n);
            return v;
        }
    }

    public enum RefuseReason : byte
    {
        None = 0,
        BadRequest = 1,
        ProtocolMismatch = 2,
        KspVersionMismatch = 3,
        DlcMismatch = 4,
        PartsMismatch = 5,
        BadName = 6,
        NameInUse = 7,
        WrongSecret = 8,
        ServerFull = 9,
        WrongPassword = 10,
        /// <summary>Kicked (for a while) or banned by the server admin. Same wire format: older clients show the text.</summary>
        Banned = 11,
        /// <summary>16: the name has an account from Conjunction 0.10 or older; send the old secret once to move it to your key.</summary>
        LegacyProof = 12,
        /// <summary>16: the login signature did not verify, or there was no secure session.</summary>
        BadIdentity = 13
    }

    /// <summary>Monotonic microsecond clock. Never use wall-clock time for sync.</summary>
    public static class MonoClock
    {
        private static readonly double UsPerTick = 1000000.0 / Stopwatch.Frequency;
        public static long NowUs => (long)(Stopwatch.GetTimestamp() * UsPerTick);
    }

    public sealed class HelloInfo
    {
        public ushort ProtocolVersion = Protocol.Version;
        public string ModVersion = Protocol.ModVersion;
        public string KspVersion = "";
        public string Dlc = "";          // sorted, comma separated
        public int PartCount;
        public string PartsHash = "";    // sha256 of the sorted post-ModuleManager part names
        public string PlayerName = "";   // 16: a label; the player IS PlayerKey
        public byte[] PlayerKey = new byte[Crypto.KeySize];   // 16: Ed25519 public key
        public byte[] LoginSig = new byte[Crypto.SigSize];    // 16: Sign(Handshake.LoginMessage(session transcript, PlayerName))
        public byte[] PasswordProof = new byte[0];            // 16: Handshake.PasswordProof(password, transcript); empty = none typed
        public byte[] LegacyProof = new byte[0]; // 16: Handshake.LegacyProof, only after a LegacyProof refusal (moves a protocol-15 account); the old secret never travels
        /// <summary>Machine bans: Hashing.MachineHash of the game's device id, never the raw id. Optional and trailing.
        /// Client-reported: a deterrent, not proof.</summary>
        public string Machine = "";

        public void Write(NetDataWriter w)
        {
            w.Put(ProtocolVersion); w.Put(ModVersion); w.Put(KspVersion); w.Put(Dlc);
            w.Put(PartCount); w.Put(PartsHash); w.Put(PlayerName);
            w.Put(PlayerKey, 0, Crypto.KeySize); w.Put(LoginSig, 0, Crypto.SigSize);
            w.Put((byte)PasswordProof.Length); w.Put(PasswordProof); w.Put((byte)LegacyProof.Length); w.Put(LegacyProof); w.Put(Machine ?? "");
        }

        public static HelloInfo Read(NetDataReader r)
        {
            var h = new HelloInfo();
            h.ProtocolVersion = r.GetUShort();
            // Anything after the version may change between protocol versions, so stop here on mismatch.
            if (!Protocol.Speaks(h.ProtocolVersion)) return h;
            h.ModVersion = r.GetString(32); h.KspVersion = r.GetString(32); h.Dlc = r.GetString(256);
            h.PartCount = r.GetInt(); h.PartsHash = r.GetString(80);
            h.PlayerName = r.GetString(64);
            if (r.AvailableBytes < Crypto.KeySize + Crypto.SigSize + 1) throw new FormatException("short hello");
            r.GetBytes(h.PlayerKey, Crypto.KeySize); r.GetBytes(h.LoginSig, Crypto.SigSize);
            int pl = r.GetByte(); if (pl != 0 && pl != 32) throw new FormatException("bad proof");
            if (r.AvailableBytes < pl) throw new FormatException("short hello");
            h.PasswordProof = new byte[pl]; r.GetBytes(h.PasswordProof, pl);
            if (r.AvailableBytes < 1) throw new FormatException("short hello");
            int ll = r.GetByte(); if (ll != 0 && ll != 32) throw new FormatException("bad legacy proof");
            if (r.AvailableBytes < ll) throw new FormatException("short hello");
            h.LegacyProof = new byte[ll]; r.GetBytes(h.LegacyProof, ll);
            if (r.AvailableBytes > 0) h.Machine = r.GetString(80);
            return h;
        }
    }

    /// <summary>M7: a nation (team). Progression, permissions and the space race are per nation.</summary>
    /// <summary>NationManage operations (founder only).</summary>
    public enum NationOp : byte { Kick = 0, SetPassword = 1, Rename = 2, Color = 3, Transfer = 4, LetBack = 5 }

    public sealed class NationInfo
    {
        public string Name = "", Color = "#ffffff", Flag = "", Founder = "";
        /// <summary>Joining needs the password the founder set (Nations trailing block; older servers: always false).</summary>
        public bool Locked;
        /// <summary>Players the founder removed, who may not join again until let back in (Nations trailing block 2).</summary>
        public List<string> Barred = new List<string>();
        public const int MaxPasswordLength = 64;
        /// <summary>The 8 colours offered when founding a nation.</summary>
        public static readonly string[] Palette = { "#e6194b", "#3cb44b", "#ffe119", "#4363d8", "#f58231", "#911eb4", "#46f0f0", "#f032e6" };
        /// <summary>
        /// A founder's colour as stored: "#rrggbb" lower case, from "#rgb", "#rrggbb" or "rrggbb" (spaces trimmed), lifted toward
        /// white just enough to be readable on KSP's dark UI (UiLayout.TextColor, luminance &gt;= 0.5). Null for anything else.
        /// The server stores this; the client's picker shows the same value so what you pick is what everyone sees.
        /// </summary>
        public static string NormalizeColor(string c)
        {
            c = (c ?? "").Trim();
            if (c.StartsWith("#")) c = c.Substring(1);
            if (c.Length == 3) c = new string(new[] { c[0], c[0], c[1], c[1], c[2], c[2] });
            if (c.Length != 6) return null;
            for (int i = 0; i < 6; i++) if (!Uri.IsHexDigit(c[i])) return null;
            return UiLayout.TextColor("#" + c.ToLowerInvariant());
        }

        public static bool IsValidColor(string c)
        {
            if (c == null || c.Length != 7 || c[0] != '#') return false;
            for (int i = 1; i < 7; i++) if (Uri.IsHexDigit(c[i]) == false) return false;
            return true;
        }
    }

    /// <summary>M7 step 2: a space-race first (the first nation to complete a stock progress milestone).</summary>
    public sealed class RaceFirst
    {
        public string Path = "", Nation = "", Player = ""; public long UtcTicks; public double UT;
        /// <summary>"Kerbin/Orbit" -> "Orbit (Kerbin)"; "FirstLaunch" stays.</summary>
        public static string Title(string path)
        {
            int i = path.LastIndexOf('/');
            return i < 0 ? path : path.Substring(i + 1) + " (" + path.Substring(0, i).Replace("/", " > ") + ")";
        }
    }

    /// <summary>M7 step 3: the progression of my nation as the server holds it.</summary>
    public sealed class NationProgress
    {
        public string Mode = "sandbox"; // sandbox | science | career (server config)
        public double Funds; public float Science, Reputation;
        public int AckSeq;               // my Currency/Tech messages up to this seq are included
        public readonly List<string> Techs = new List<string>();
        public readonly List<string> Progress = new List<string>(); // "c:Kerbin/Orbit" completed, "r:Kerbin" reached
        public readonly Dictionary<string, float> Facilities = new Dictionary<string, float>(); // id -> normalised level (0..1)
        public bool Received;
    }

    /// <summary>M7: who launched a vessel and for which nation (kept by the server).</summary>
    public struct VesselMetaInfo { public string Owner, Nation; public List<AccessRule> Rules; public List<string> Found; }

    /// <summary>
    /// M8 (R7): how the robotic parts of a vessel stand, from its simulator. Kind 0: a part's pose relative to the vessel's
    /// root part; kind 1: a servo's moving mesh, relative to its own parent transform. A puppet is packed (rigid), so its
    /// hinges and rotors would otherwise stay frozen at the angle of the last full vessel update.
    /// </summary>
    public struct PartPose { public uint Part; public byte Kind; public float Px, Py, Pz, Rx, Ry, Rz, Rw; }

    public sealed class PoseSet
    {
        public const int MaxPoses = 400;
        public Guid Vessel; public double UT; public int Count; public readonly List<PartPose> Poses = new List<PartPose>();

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.Poses); Wire.PutGuid(w, Vessel); w.Put(UT);
            int n = Math.Min(Poses.Count, MaxPoses); w.Put((ushort)n);
            for (int i = 0; i < n; i++) { var p = Poses[i]; w.Put(p.Part); w.Put(p.Kind); w.Put(p.Px); w.Put(p.Py); w.Put(p.Pz); w.Put(p.Rx); w.Put(p.Ry); w.Put(p.Rz); w.Put(p.Rw); }
        }

        /// <summary>Reads after the type byte. False when malformed.</summary>
        public bool Read(NetDataReader r)
        {
            Vessel = Wire.GetGuid(r); UT = r.GetDouble(); int n = r.GetUShort(); Poses.Clear();
            if (n > MaxPoses || r.AvailableBytes < n * 33) return false;
            for (int i = 0; i < n; i++)
                Poses.Add(new PartPose { Part = r.GetUInt(), Kind = r.GetByte(), Px = r.GetFloat(), Py = r.GetFloat(), Pz = r.GetFloat(), Rx = r.GetFloat(), Ry = r.GetFloat(), Rz = r.GetFloat(), Rw = r.GetFloat() });
            return true;
        }
    }

    /// <summary>
    /// M8 (design.md 5a, R3): one astronaut as the server keeps it. Node is the kerbal's ConfigNode text (ProtoCrewMember.Save),
    /// deflated by the client; the server never reads it. Status is the KSP RosterStatus (0 Available, 1 Assigned, 2 Dead,
    /// 3 Missing); Removed = sacked / gone from the roster.
    /// </summary>
    public sealed class KerbalInfo
    {
        public const int MaxNodeBytes = 64 * 1024;
        public string Name = "", Owner = ""; public byte Status; public bool Removed; public byte[] Node = new byte[0];

        public void Put(NetDataWriter w) { w.Put(Name); w.Put(Owner); w.Put(Status); w.Put(Removed); var b = Node ?? new byte[0]; w.Put(b.Length); w.Put(b); }

        /// <summary>Null when malformed.</summary>
        public static KerbalInfo Get(NetDataReader r)
        {
            var k = new KerbalInfo { Name = r.GetString(64), Owner = r.GetString(64), Status = r.GetByte(), Removed = r.GetBool() };
            int n = r.GetInt();
            if (n < 0 || n > MaxNodeBytes || n > r.AvailableBytes) return null;
            k.Node = new byte[n]; r.GetBytes(k.Node, n);
            return k.Name.Trim().Length == 0 || k.Status > 3 ? null : k;
        }
    }

    /// <summary>M7 step 4 (design.md 5a): access levels, each including the ones before it.</summary>
    public enum Access : byte { None = 0, Track = 1, Interact = 2, Fly = 3, Manage = 4 }

    /// <summary>One grant: Kind 0 everyone, 1 a nation, 2 a player. Kind 3 / 4 are not grants but the vessel's Recover /
    /// Terminate setting (Perm.RecoverRule / TerminateRule): Level holds a RemoveScope. Older peers drop kinds above 2.</summary>
    public struct AccessRule
    {
        public byte Kind; public string Name; public Access Level;
        public override string ToString() { if (Kind == Perm.RecoverRule || Kind == Perm.TerminateRule) return (Kind == Perm.RecoverRule ? "recover=" : "terminate=") + (RemoveScope)(byte)Level; return (Kind == 0 ? "everyone" : (Kind == 1 ? "nation:" : "player:") + Name) + "=" + Level; }
    }

    /// <summary>Who besides the owner (and Manage holders) may recover / terminate a vessel (2026-12-06).</summary>
    public enum RemoveScope : byte { OnlyMe = 0, MyNation = 1, Anyone = 2 }

    /// <summary>Why a vessel left the universe (VesselRemove's optional trailing byte).</summary>
    public enum RemoveKind : byte { Gone = 0, Recover = 1, Terminate = 2, Refused = 3 } // Refused: S->C only (trailing byte of VesselRemove): the server did not take this new vessel (limits.md)

    /// <summary>What a Feed line is, so the client can put it where it belongs (ui.md "Notices"): Event = joins/leaves (log only),
    /// Notice = something for me (refund, found vessel, admission note), Achievement = a space-race first, Nation = a nation founded / joined,
    /// Alert = kick, ban, join warning, Server = the admin's own notice. Lines without the byte (older server) read as Event.</summary>
    /// <summary>NationRefused (6): the server refused my NationJoin (bad/taken/blocked name, bad colour); the client keeps the
    /// nation popup open and shows the reason. Older clients read kinds they do not know as Event (log only).</summary>
    public enum FeedKind : byte { Event = 0, Notice = 1, Achievement = 2, Nation = 3, Alert = 4, Server = 5, NationRefused = 6 }

    /// <summary>Who may do what with a vessel. The same code decides on the server (enforcement) and the client (UI, Harmony).</summary>
    public static class Perm
    {
        public const int MaxRules = 32;
        public const byte RecoverRule = 3, TerminateRule = 4;
        public const RemoveScope RecoverDefault = RemoveScope.MyNation, TerminateDefault = RemoveScope.OnlyMe;

        /// <summary>The vessel's Recover (RecoverRule) or Terminate (TerminateRule) setting; the default when it has none.</summary>
        public static RemoveScope ScopeOf(IList<AccessRule> rules, byte kind)
        {
            if (rules != null) foreach (var r in rules) if (r.Kind == kind && (byte)r.Level <= (byte)RemoveScope.Anyone) return (RemoveScope)(byte)r.Level;
            return kind == RecoverRule ? RecoverDefault : TerminateDefault;
        }

        /// <summary>Set the vessel's Recover / Terminate setting in its rule list.</summary>
        public static void SetScope(List<AccessRule> rules, byte kind, RemoveScope scope)
        {
            rules.RemoveAll(r => r.Kind == kind);
            rules.Add(new AccessRule { Kind = kind, Name = "", Level = (Access)(byte)scope });
        }

        /// <summary>
        /// May this player recover / terminate the vessel? The owner and Manage holders always; otherwise the vessel's setting:
        /// Anyone, or My nation (the owner's nation; a player without a nation has none). Any other removal needs Manage.
        /// </summary>
        public static bool MayRemove(RemoveKind kind, Access level, string playerNation, string ownerNation, IList<AccessRule> rules)
        {
            if (level >= Access.Manage) return true;
            if (kind == RemoveKind.Gone) return false;
            var s = ScopeOf(rules, kind == RemoveKind.Recover ? RecoverRule : TerminateRule);
            if (s == RemoveScope.Anyone) return true;
            return s == RemoveScope.MyNation && !string.IsNullOrEmpty(ownerNation) && string.Equals(playerNation, ownerNation, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A new vessel: its owner's nation Fly, everyone else Track (design.md 5a).</summary>
        public static List<AccessRule> Defaults(string ownerNation)
        {
            var l = new List<AccessRule>();
            if (!string.IsNullOrEmpty(ownerNation)) l.Add(new AccessRule { Kind = 1, Name = ownerNation, Level = Access.Fly });
            l.Add(new AccessRule { Kind = 0, Name = "", Level = Access.Track });
            return l;
        }

        /// <summary>
        /// The owner always has Manage. Otherwise the most specific rule wins: player, then the player's nation, then everyone.
        /// A nation (or a player without one: "~name") that found the vessel up close keeps at least Track.
        /// </summary>
        public static Access LevelOf(string player, string playerNation, string owner, IList<AccessRule> rules, ICollection<string> found)
        {
            if (string.IsNullOrEmpty(owner) || string.Equals(player, owner, StringComparison.OrdinalIgnoreCase)) return Access.Manage;
            Access? byPlayer = null, byNation = null, byAll = null;
            if (rules != null)
                foreach (var r in rules)
                {
                    if (r.Kind == 2 && string.Equals(r.Name, player, StringComparison.OrdinalIgnoreCase)) byPlayer = r.Level;
                    else if (r.Kind == 1 && !string.IsNullOrEmpty(playerNation) && string.Equals(r.Name, playerNation, StringComparison.OrdinalIgnoreCase)) byNation = r.Level;
                    else if (r.Kind == 0) byAll = r.Level;
                }
            Access a = byPlayer ?? byNation ?? byAll ?? Access.None;
            if (a < Access.Track && found != null)
                foreach (var f in found)
                    if (string.Equals(f, FinderKey(player, playerNation), StringComparison.OrdinalIgnoreCase)) { a = Access.Track; break; }
            return a;
        }

        public static string FinderKey(string player, string nation) { return string.IsNullOrEmpty(nation) ? "~" + player : nation; }

        public static void PutRules(NetDataWriter w, IList<AccessRule> rules)
        {
            int n = rules == null ? 0 : Math.Min(rules.Count, MaxRules);
            w.Put(n);
            for (int i = 0; i < n; i++) { w.Put(rules[i].Kind); w.Put(rules[i].Name ?? ""); w.Put((byte)rules[i].Level); }
        }

        public static List<AccessRule> GetRules(NetDataReader r)
        {
            int n = r.GetInt(); var l = new List<AccessRule>();
            if (n < 0 || n > MaxRules) return l;
            for (int i = 0; i < n; i++)
            {
                byte k = r.GetByte(); string name = r.GetString(64); byte lv = r.GetByte();
                if (k == RecoverRule || k == TerminateRule) { if (lv <= (byte)RemoveScope.Anyone) { l.RemoveAll(x => x.Kind == k); l.Add(new AccessRule { Kind = k, Name = "", Level = (Access)lv }); } continue; }
                if (k > 2 || lv > (byte)Access.Manage || (k != 0 && name.Length == 0)) continue;
                l.Add(new AccessRule { Kind = k, Name = k == 0 ? "" : name, Level = (Access)lv });
            }
            return l;
        }

        public static bool TryParseLevel(string s, out Access a)
        {
            foreach (Access x in Enum.GetValues(typeof(Access))) if (string.Equals(x.ToString(), s, StringComparison.OrdinalIgnoreCase)) { a = x; return true; }
            a = Access.None; return false;
        }
    }

    /// <summary>A control request for the pilot to answer (MsgType.ControlAsk).</summary>
    public struct ControlAskInfo { public Guid Vessel; public int From; public string Name; }

    public sealed class PlayerInfo
    {
        public int Id;
        public string Name = "";
        public string Scene = "";
        public int PingMs;
        public int SimRank = int.MaxValue; // from the server: lower = preferred simulator in a close approach (fastest PC)
        public float Perf = -1;            // that player's last reported physics speed score
        public double UT;                  // that player's universe time as last reported (0 = not yet)
        public long UTAgeUs = -1;          // how old that report was when the roster left the server (-1 = unknown)
        public long UTReceivedUs;          // server-clock time the roster arrived here

        /// <summary>Best guess of that player's universe time now, assuming they run at normal speed since the report.</summary>
        public double UTNow(long serverNowUs)
        {
            if (UT <= 0) return 0;
            long age = (UTAgeUs >= 0 ? UTAgeUs : 0) + (serverNowUs - UTReceivedUs);
            return UT + Math.Max(0, age) / 1e6;
        }
    }

    public static class Hashing
    {
        /// <summary>What a client sends for machine bans: a hash of the device id with a Conjunction prefix, so the raw
        /// hardware id never leaves the PC. The server hashes it again with its own salt before storing it. "" if unknown.</summary>
        public static string MachineHash(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId) || deviceId == "n/a") return "";
            return Sha256Hex("conjunction-machine-v1:" + deviceId);
        }

        public static string Sha256Hex(string text)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var sb = new StringBuilder(bytes.Length * 2);
                for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>Order-independent hash of a part-name list.</summary>
        public static string PartsHash(IEnumerable<string> partNames)
        {
            var list = new List<string>(partNames);
            list.Sort(StringComparer.Ordinal);
            return Sha256Hex(string.Join("\n", list.ToArray()));
        }

        public static bool IsValidName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > Protocol.MaxNameLength) return false;
            if (name[0] == ' ' || name[name.Length - 1] == ' ') return false;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == ' ' || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }
    }
}
