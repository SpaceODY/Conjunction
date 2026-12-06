using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using LiteNetLib.Layers;
using LiteNetLib.Utils;
using ChaCha20Poly1305 = Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math.EC.Rfc7748;
using Org.BouncyCastle.Math.EC.Rfc8032;

// Compiled into both the KSP plugin (net472) and the server. No Unity or KSP types here.
// Design and threat model: docs/dev/security.md (public) and docs/conjunction/identity.md (workspace).
namespace Conjunction.Shared
{
    /// <summary>Small wrappers over the vendored BouncyCastle primitives and the system hash functions.</summary>
    public static class Crypto
    {
        private static readonly RandomNumberGenerator Rng = RandomNumberGenerator.Create();

        public static byte[] RandomBytes(int n) { var b = new byte[n]; lock (Rng) Rng.GetBytes(b); return b; }

        public static byte[] Sha256(byte[] data) { using (var h = SHA256.Create()) return h.ComputeHash(data); }

        public static byte[] HmacSha256(byte[] key, byte[] data) { using (var h = new HMACSHA256(key)) return h.ComputeHash(data); }

        /// <summary>RFC 5869 HKDF-SHA256.</summary>
        public static byte[] Hkdf(byte[] ikm, byte[] salt, string info, int length) { return Hkdf(ikm, salt, Encoding.UTF8.GetBytes(info), length); }

        public static byte[] Hkdf(byte[] ikm, byte[] salt, byte[] inf, int length)
        {
            byte[] prk = HmacSha256(salt == null || salt.Length == 0 ? new byte[32] : salt, ikm);
            var okm = new byte[length]; var t = new byte[0]; int pos = 0;
            for (byte i = 1; pos < length; i++)
            {
                var block = new byte[t.Length + inf.Length + 1];
                Buffer.BlockCopy(t, 0, block, 0, t.Length); Buffer.BlockCopy(inf, 0, block, t.Length, inf.Length); block[block.Length - 1] = i;
                t = HmacSha256(prk, block);
                int n = Math.Min(t.Length, length - pos); Buffer.BlockCopy(t, 0, okm, pos, n); pos += n;
            }
            return okm;
        }

        /// <summary>PBKDF2-HMAC-SHA256 (Rfc2898DeriveBytes with SHA-256 is missing from Unity's Mono).</summary>
        public static byte[] Pbkdf2(byte[] password, byte[] salt, int iterations, int length)
        {
            var result = new byte[length];
            using (var h = new HMACSHA256(password))
            {
                int blocks = (length + 31) / 32;
                for (int b = 1; b <= blocks; b++)
                {
                    var s = new byte[salt.Length + 4]; Buffer.BlockCopy(salt, 0, s, 0, salt.Length);
                    s[salt.Length] = (byte)(b >> 24); s[salt.Length + 1] = (byte)(b >> 16); s[salt.Length + 2] = (byte)(b >> 8); s[salt.Length + 3] = (byte)b;
                    byte[] u = h.ComputeHash(s), t = (byte[])u.Clone();
                    for (int i = 1; i < iterations; i++) { u = h.ComputeHash(u); for (int j = 0; j < 32; j++) t[j] ^= u[j]; }
                    Buffer.BlockCopy(t, 0, result, (b - 1) * 32, Math.Min(32, length - (b - 1) * 32));
                }
            }
            return result;
        }

        public static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int d = 0; for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i];
            return d == 0;
        }

        public static byte[] Concat(params byte[][] parts)
        {
            int n = 0; foreach (var p in parts) n += p.Length;
            var r = new byte[n]; int o = 0;
            foreach (var p in parts) { Buffer.BlockCopy(p, 0, r, o, p.Length); o += p.Length; }
            return r;
        }

        public static byte[] Utf8(string s) { return Encoding.UTF8.GetBytes(s ?? ""); }

        // ---- Ed25519 (RFC 8032): identities ----
        public const int KeySize = 32, SigSize = 64;
        public static byte[] EdPublicKey(byte[] seed) { var pk = new byte[KeySize]; Ed25519.GeneratePublicKey(seed, 0, pk, 0); return pk; }
        public static byte[] EdSign(byte[] seed, byte[] msg) { var s = new byte[SigSize]; Ed25519.Sign(seed, 0, msg, 0, msg.Length, s, 0); return s; }
        public static bool EdVerify(byte[] pub, byte[] msg, byte[] sig)
        {
            if (pub == null || pub.Length != KeySize || sig == null || sig.Length != SigSize || msg == null) return false;
            try { return Ed25519.Verify(sig, 0, pub, 0, msg, 0, msg.Length); } catch (Exception) { return false; }
        }

        // ---- X25519 (RFC 7748): one key exchange per session ----
        public static byte[] XPublicKey(byte[] priv) { var p = new byte[KeySize]; X25519.GeneratePublicKey(priv, 0, p, 0); return p; }
        /// <summary>Null when the peer sent a low-order point (all-zero shared secret).</summary>
        public static byte[] XAgree(byte[] priv, byte[] peerPub)
        {
            if (peerPub == null || peerPub.Length != KeySize) return null;
            var r = new byte[KeySize];
            return X25519.CalculateAgreement(priv, 0, peerPub, 0, r, 0) ? r : null;
        }

        // ---- ChaCha20-Poly1305 (RFC 8439), one-shot (files) ----
        public static byte[] Seal(byte[] key, byte[] nonce12, byte[] plain, byte[] aad)
        {
            var c = new ChaCha20Poly1305(); c.Init(true, new AeadParameters(new KeyParameter(key), 128, nonce12, aad));
            var o = new byte[plain.Length + 16]; int n = c.ProcessBytes(plain, 0, plain.Length, o, 0); c.DoFinal(o, n);
            return o;
        }
        /// <summary>Null when the data was changed or the key is wrong.</summary>
        public static byte[] Open(byte[] key, byte[] nonce12, byte[] sealedData, byte[] aad)
        {
            if (sealedData == null || sealedData.Length < 16) return null;
            try
            {
                var c = new ChaCha20Poly1305(); c.Init(false, new AeadParameters(new KeyParameter(key), 128, nonce12, aad));
                var o = new byte[sealedData.Length - 16]; int n = c.ProcessBytes(sealedData, 0, sealedData.Length, o, 0); c.DoFinal(o, n);
                return o;
            }
            catch (Exception) { return null; }
        }

        /// <summary>What people compare by eye: 32 hex digits of SHA-256(public key) in groups of four.</summary>
        public static string Fingerprint(byte[] pub)
        {
            if (pub == null) return "";
            var h = Sha256(pub); var sb = new StringBuilder();
            for (int i = 0; i < 16; i++) { if (i > 0 && i % 2 == 0) sb.Append('-'); sb.Append(h[i].ToString("x2")); }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Session set-up, before LiteNetLib connects (unconnected messages, sent in the clear):
    ///   C->S  KX1: "CJX1", protocol, client X25519 ephemeral, client random, padding to 256 bytes (no amplification)
    ///   S->C  KX2: "CJX2", protocol, server X25519 ephemeral, server random, server Ed25519 identity, signature over the transcript
    ///   S->C  KXV: "CJXV", server protocol, server mod version (protocol differs: nothing else is answered)
    /// Both sides derive one key per direction from the X25519 secret and the transcript hash. From then on SecureLayer seals every
    /// packet between the two endpoints, including LiteNetLib's own connect request. The player's login signature and the
    /// password proof are both bound to the transcript hash, which includes the server's identity: neither can be replayed
    /// on another server or another session.
    /// </summary>
    public static class Handshake
    {
        public const int Kx1Size = 256;
        public static readonly byte[] Kx1Magic = { (byte)'C', (byte)'J', (byte)'X', (byte)'1' };
        public static readonly byte[] Kx2Magic = { (byte)'C', (byte)'J', (byte)'X', (byte)'2' };
        public static readonly byte[] KxvMagic = { (byte)'C', (byte)'J', (byte)'X', (byte)'V' };

        public static bool HasMagic(byte[] d, byte[] magic)
        {
            if (d == null || d.Length < 4) return false;
            for (int i = 0; i < 4; i++) if (d[i] != magic[i]) return false;
            return true;
        }

        public sealed class ClientState
        {
            public byte[] EphPriv, EphPub, Rand;
            /// <summary>The protocol asked for: ours, or the server's when it is older and we still speak it.</summary>
            public ushort Version = Protocol.Version;
            /// <summary>Set by ClientFinish when the server refused Version but both speak RetryWith: send KX1 again with it.</summary>
            public ushort RetryWith;
            public byte[] Kx1()
            {
                var w = new NetDataWriter(); w.Put(Kx1Magic); w.Put(Version); w.Put(EphPub); w.Put(Rand);
                var d = new byte[Kx1Size]; Buffer.BlockCopy(w.Data, 0, d, 0, w.Length); return d;
            }
        }

        public static ClientState NewClient()
        {
            var s = new ClientState { EphPriv = Crypto.RandomBytes(32), Rand = Crypto.RandomBytes(32) };
            s.EphPub = Crypto.XPublicKey(s.EphPriv);
            return s;
        }

        public static byte[] Transcript(ushort version, byte[] cEph, byte[] cRand, byte[] sEph, byte[] sRand, byte[] serverId)
        {
            var v = new[] { (byte)(version >> 8), (byte)version };
            return Crypto.Sha256(Crypto.Concat(Crypto.Utf8("conjunction-kx-v1\0"), v, cEph, cRand, sEph, sRand, serverId));
        }

        public sealed class Keys { public byte[] C2S, S2C, Transcript, ServerId; }

        private static Keys Derive(byte[] shared, byte[] th, byte[] serverId)
        {
            return new Keys { C2S = Crypto.Hkdf(shared, th, "conjunction c2s v1", 32), S2C = Crypto.Hkdf(shared, th, "conjunction s2c v1", 32), Transcript = th, ServerId = serverId };
        }

        /// <summary>Server: answer a KX1. Null reply = drop silently (malformed or bad point). versionReply set instead when protocols differ.</summary>
        public static byte[] ServerRespond(byte[] kx1, byte[] serverSeed, byte[] serverPub, out Keys keys)
        {
            keys = null;
            if (kx1 == null || kx1.Length != Kx1Size || !HasMagic(kx1, Kx1Magic)) return null;
            var r = new NetDataReader(kx1, 4, kx1.Length - 4);
            ushort ver = r.GetUShort();
            if (!Protocol.Speaks(ver))
            {
                // our range (max, mod, then min: older clients read only the first two)
                var v = new NetDataWriter(); v.Put(KxvMagic); v.Put(Protocol.Version); v.Put(Protocol.ModVersion); v.Put(Protocol.MinVersion);
                return v.CopyData();
            }
            var cEph = new byte[32]; r.GetBytes(cEph, 32); var cRand = new byte[32]; r.GetBytes(cRand, 32);
            var ePriv = Crypto.RandomBytes(32); var ePub = Crypto.XPublicKey(ePriv); var sRand = Crypto.RandomBytes(32);
            var shared = Crypto.XAgree(ePriv, cEph);
            if (shared == null) return null;
            var th = Transcript(ver, cEph, cRand, ePub, sRand, serverPub);
            keys = Derive(shared, th, serverPub);
            var w = new NetDataWriter(); w.Put(Kx2Magic); w.Put(ver); w.Put(ePub); w.Put(sRand); w.Put(serverPub); w.Put(Crypto.EdSign(serverSeed, th));
            return w.CopyData();
        }

        /// <summary>Client: check a KX2. Null and an error text when it is not genuine.</summary>
        public static Keys ClientFinish(ClientState s, byte[] kx2, out string error)
        {
            error = null;
            if (kx2 != null && HasMagic(kx2, KxvMagic) && kx2.Length >= 6)
            {
                var vr = new NetDataReader(kx2, 4, kx2.Length - 4);
                ushort sv = vr.GetUShort(); string mod = "?"; ushort smin = 0;
                try { mod = vr.GetString(32); if (vr.AvailableBytes >= 2) smin = vr.GetUShort(); } catch (Exception) { }
                // Both speak an older protocol: ask again with it (once, and only downwards).
                ushort common = Protocol.Common(smin, sv);
                if (common != 0 && common < s.Version) { s.RetryWith = common; error = "Server speaks protocol " + common + "; asking again with it."; return null; }
                error = "This server uses Conjunction protocol " + sv + " (mod " + Clean(mod) + "), you have protocol " + Protocol.Version + " (mod " + Protocol.ModVersion + "). Install the same Conjunction version as the server.";
                return null;
            }
            if (kx2 == null || kx2.Length != 4 + 2 + 32 + 32 + 32 + 64 || !HasMagic(kx2, Kx2Magic)) { error = "Malformed answer from the server."; return null; }
            var r = new NetDataReader(kx2, 4, kx2.Length - 4);
            ushort ver = r.GetUShort();
            if (ver != s.Version) { error = "Server answered with protocol " + ver + "."; return null; }
            byte[] sEph = new byte[32], sRand = new byte[32], sId = new byte[32], sig = new byte[64];
            r.GetBytes(sEph, 32); r.GetBytes(sRand, 32); r.GetBytes(sId, 32); r.GetBytes(sig, 64);
            var th = Transcript(ver, s.EphPub, s.Rand, sEph, sRand, sId);
            if (!Crypto.EdVerify(sId, th, sig)) { error = "The server's identity signature is not valid."; return null; }
            var shared = Crypto.XAgree(s.EphPriv, sEph);
            if (shared == null) { error = "The server sent an invalid key."; return null; }
            return Derive(shared, th, sId);
        }

        private static string Clean(string s) { var sb = new StringBuilder(); foreach (char c in s ?? "") if (!char.IsControl(c)) sb.Append(c); return sb.ToString(); }

        /// <summary>What the player signs: proves they hold the key, for this server and this session only.</summary>
        public static byte[] LoginMessage(byte[] transcript, string playerName)
        {
            return Crypto.Concat(Crypto.Utf8("conjunction-login-v1\0"), transcript, Crypto.Utf8(playerName));
        }

        /// <summary>Proof of the server password for this session. The password, and anything replayable, never travels.</summary>
        public static byte[] PasswordProof(string password, byte[] transcript)
        {
            if (string.IsNullOrEmpty(password)) return new byte[0];
            var k = Crypto.Sha256(Crypto.Utf8("conjunction-password:" + password));
            return Crypto.HmacSha256(k, Crypto.Concat(Crypto.Utf8("conjunction-password-proof-v1\0"), transcript));
        }

        /// <summary>Proof of a protocol-15 secret for this session, to move an old account to the key. Keyed by the hash the
        /// server already stores (Hashing.Sha256Hex(secret)), so the raw secret never leaves the PC and the proof is useless
        /// on any other server or session. secretHash empty = no proof.</summary>
        public static byte[] LegacyProof(string secretHash, byte[] transcript, string playerName)
        {
            if (string.IsNullOrEmpty(secretHash)) return new byte[0];
            return Crypto.HmacSha256(Crypto.Utf8("conjunction-legacy:" + secretHash),
                Crypto.Concat(Crypto.Utf8("conjunction-legacy-proof-v1\0"), transcript, Crypto.Utf8(playerName)));
        }
    }

    /// <summary>
    /// LiteNetLib packet layer: seals every packet with ChaCha20-Poly1305 once a session key exists for that endpoint.
    /// Wire: [0xC5][counter, 8 bytes LE][ciphertext][tag 16]; nonce = 4 zero bytes + counter; the header is authenticated.
    /// Without a session only key-exchange messages pass, marked [0xC0] and in the clear. Everything else is dropped, so an
    /// endpoint that has not completed the key exchange cannot reach LiteNetLib (no connect, no ping) at all.
    /// Replays are refused with a 1024-packet sliding window per direction.
    /// </summary>
    public sealed class SecureLayer : PacketLayerBase
    {
        public const int Overhead = 1 + 8 + 16;
        private const byte MarkClear = 0xC0, MarkSealed = 0xC5;
        private const byte PropUnconnected = 8; // LiteNetLib PacketProperty.UnconnectedMessage (internal enum)
        public static int MaxSessions = 4096, MaxPending = 1024;
        public static long PendingLifetimeUs = 30000000, IdleLifetimeUs = 120000000;

        public sealed class Session
        {
            internal readonly byte[] TxKey, RxKey; internal ulong TxNext = 1; internal readonly Replay Window = new Replay();
            public readonly byte[] Transcript, ServerId; internal long LastRxUs, CreatedUs;
            internal Session(byte[] tx, byte[] rx, byte[] th, byte[] sid) { TxKey = tx; RxKey = rx; Transcript = th; ServerId = sid; CreatedUs = LastRxUs = MonoClock.NowUs; }
            public static Session ForClient(Handshake.Keys k) { return new Session(k.C2S, k.S2C, k.Transcript, k.ServerId); }
            public static Session ForServer(Handshake.Keys k) { return new Session(k.S2C, k.C2S, k.Transcript, k.ServerId); }
        }

        internal sealed class Replay
        {
            private const int Bits = 1024;
            private readonly ulong[] _map = new ulong[Bits / 64]; private ulong _top;
            public bool Fresh(ulong n)
            {
                if (n == 0) return false;
                if (n > _top) return true;
                if (_top - n >= Bits - 64) return false; // the oldest word's slot is shared with the newest one
                return (_map[(n / 64) % (Bits / 64)] & (1UL << (int)(n % 64))) == 0;
            }
            public void Mark(ulong n)
            {
                if (n > _top)
                {
                    ulong oldW = _top / 64, newW = n / 64;
                    if (newW - oldW >= (ulong)_map.Length) Array.Clear(_map, 0, _map.Length);
                    else for (ulong w = oldW + 1; w <= newW; w++) _map[w % (ulong)_map.Length] = 0;
                    _top = n;
                }
                _map[(n / 64) % (ulong)_map.Length] |= 1UL << (int)(n % 64);
            }
        }

        private sealed class Entry { public Session Active, Pending; }

        private readonly bool _server;
        private readonly object _lock = new object();
        private Session _client;                                                            // client: the one server
        // server: per endpoint. LiteNetLib passes a NetPeer (an IPEndPoint subclass with its own hash) once connected, so
        // compare address and port only.
        private readonly Dictionary<IPEndPoint, Entry> _byEp = new Dictionary<IPEndPoint, Entry>(new EpComparer());
        private sealed class EpComparer : IEqualityComparer<IPEndPoint>
        {
            public bool Equals(IPEndPoint a, IPEndPoint b) { return a != null && b != null && a.Port == b.Port && a.Address.Equals(b.Address); }
            public int GetHashCode(IPEndPoint e) { return e.Address.GetHashCode() ^ (e.Port * 397); }
        }
        public long Sealed, Opened, DroppedClear, DroppedBad, DroppedReplay;

        public SecureLayer(bool server) : base(Overhead) { _server = server; }

        /// <summary>Client: the session to the server (null until the key exchange finished).</summary>
        public Session ClientSession { get { lock (_lock) return _client; } set { lock (_lock) _client = value; } }

        /// <summary>Server: a finished key exchange. It becomes the endpoint's session with the first packet that opens with it.</summary>
        public bool AddPending(IPEndPoint ep, Session s)
        {
            lock (_lock)
            {
                Entry e;
                if (!_byEp.TryGetValue(ep, out e))
                {
                    if (_byEp.Count >= MaxSessions || CountPending() >= MaxPending) return false;
                    e = new Entry(); _byEp[new IPEndPoint(ep.Address, ep.Port)] = e;
                }
                e.Pending = s;
                return true;
            }
        }

        private int CountPending() { int n = 0; foreach (var e in _byEp.Values) if (e.Pending != null) n++; return n; }

        /// <summary>Server: the session a connected or connecting endpoint uses (its transcript binds the login).</summary>
        public Session ActiveFor(IPEndPoint ep) { lock (_lock) { Entry e; return _byEp.TryGetValue(ep, out e) ? e.Active : null; } }

        public void Forget(IPEndPoint ep) { lock (_lock) _byEp.Remove(ep); }

        public int SessionCount { get { lock (_lock) return _byEp.Count; } }

        /// <summary>Server: drop key exchanges never used and sessions silent for a long time. Call from the main loop.</summary>
        public void Prune(long nowUs)
        {
            lock (_lock)
            {
                List<IPEndPoint> dead = null;
                foreach (var kv in _byEp)
                {
                    var e = kv.Value;
                    if (e.Pending != null && nowUs - e.Pending.CreatedUs > PendingLifetimeUs) e.Pending = null;
                    if (e.Active != null && nowUs - e.Active.LastRxUs > IdleLifetimeUs) e.Active = null;
                    if (e.Active == null && e.Pending == null) (dead ?? (dead = new List<IPEndPoint>())).Add(kv.Key);
                }
                if (dead != null) foreach (var d in dead) _byEp.Remove(d);
            }
        }

        // ---- raw STUN pass-through (NatPunch.cs): only to and from endpoints registered here, only STUN-shaped datagrams.
        private readonly HashSet<IPEndPoint> _raw = new HashSet<IPEndPoint>(new EpComparer());
        /// <summary>Let STUN traffic to/from this endpoint bypass the layer (sent raw, delivered as an unconnected message).</summary>
        public void AllowRaw(IPEndPoint ep) { lock (_lock) _raw.Add(ep); }
        public long RawIn, RawOut;

        public override void ProcessInboundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int length)
        {
            if (length < 2) { length = 0; return; }
            if (length >= Stun.HeaderSize && length < data.Length && Stun.LooksLikeStun(data, 0, length))
            {
                bool raw; lock (_lock) raw = endPoint != null && _raw.Contains(endPoint);
                if (!raw) { DroppedBad++; length = 0; return; }
                Buffer.BlockCopy(data, 0, data, 1, length); data[0] = PropUnconnected; length += 1; RawIn++;
                return;
            }
            if (data[0] == MarkClear)
            {
                // Only unconnected messages (the key exchange) may arrive in the clear, and only while there is no session.
                bool ok = (data[1] & 0x1F) == PropUnconnected;
                if (ok) lock (_lock) ok = _server ? true : _client == null;
                if (!ok) { DroppedClear++; length = 0; return; }
                Buffer.BlockCopy(data, 1, data, 0, length - 1); length -= 1;
                return;
            }
            if (data[0] != MarkSealed || length < Overhead + 1) { DroppedBad++; length = 0; return; }
            ulong n = BitConverter.ToUInt64(data, 1);
            if (!BitConverter.IsLittleEndian) n = Swap(n);
            lock (_lock)
            {
                Entry e = null; Session s;
                if (_server) { if (!_byEp.TryGetValue(endPoint, out e)) { DroppedBad++; length = 0; return; } s = e.Active; }
                else s = _client;
                byte[] plain = null;
                if (s != null && s.Window.Fresh(n)) plain = Open(s, data, length, n);
                else if (s != null && !s.Window.Fresh(n) && e?.Pending == null) { DroppedReplay++; length = 0; return; }
                if (plain == null && e != null && e.Pending != null && e.Pending.Window.Fresh(n))
                {
                    plain = Open(e.Pending, data, length, n);
                    if (plain != null) { e.Active = e.Pending; e.Pending = null; s = e.Active; }
                }
                if (plain == null) { DroppedBad++; length = 0; return; }
                s.Window.Mark(n); s.LastRxUs = MonoClock.NowUs; Opened++;
                Buffer.BlockCopy(plain, 0, data, 0, plain.Length); length = plain.Length;
            }
        }

        private static byte[] Open(Session s, byte[] data, int length, ulong n)
        {
            try
            {
                var c = new ChaCha20Poly1305();
                c.Init(false, new AeadParameters(new KeyParameter(s.RxKey), 128, Nonce(n), Header(data)));
                var o = new byte[length - 9 - 16];
                int k = c.ProcessBytes(data, 9, length - 9, o, 0); c.DoFinal(o, k);
                return o;
            }
            catch (Exception) { return null; }
        }

        public override void ProcessOutBoundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int offset, ref int length)
        {
            if (length > Stun.HeaderSize && (data[offset] & 0x1F) == PropUnconnected && Stun.LooksLikeStun(data, offset + 1, length - 1))
            {
                bool raw; lock (_lock) raw = endPoint != null && _raw.Contains(endPoint);
                if (raw) { Buffer.BlockCopy(data, offset + 1, data, offset, length - 1); length -= 1; RawOut++; return; }
            }
            Session s;
            lock (_lock)
            {
                if (_server) { Entry e; s = endPoint != null && _byEp.TryGetValue(endPoint, out e) ? e.Active : null; }
                else s = _client;
                if (s == null || IsKeyExchange(data, offset, length))
                {
                    // In the clear: the key exchange always (the peer has no session yet, even if a stale one is still held here
                    // for that endpoint), and LiteNetLib's answers to endpoints without a session, which the far side drops.
                    Buffer.BlockCopy(data, offset, data, offset + 1, length); data[offset] = MarkClear; length += 1;
                    return;
                }
                ulong n = s.TxNext++;
                var plain = new byte[length]; Buffer.BlockCopy(data, offset, plain, 0, length);
                data[offset] = MarkSealed;
                ulong le = BitConverter.IsLittleEndian ? n : Swap(n);
                var nb = BitConverter.GetBytes(le); Buffer.BlockCopy(nb, 0, data, offset + 1, 8);
                var hdr = new byte[9]; Buffer.BlockCopy(data, offset, hdr, 0, 9);
                var c = new ChaCha20Poly1305();
                c.Init(true, new AeadParameters(new KeyParameter(s.TxKey), 128, Nonce(n), hdr));
                int k = c.ProcessBytes(plain, 0, plain.Length, data, offset + 9);
                k += c.DoFinal(data, offset + 9 + k);
                length = 9 + k; Sealed++;
            }
        }

        private static bool IsKeyExchange(byte[] d, int o, int len)
        {
            return len >= 5 && (d[o] & 0x1F) == PropUnconnected && d[o + 1] == (byte)'C' && d[o + 2] == (byte)'J' && d[o + 3] == (byte)'X';
        }

        private static byte[] Header(byte[] data) { var h = new byte[9]; Buffer.BlockCopy(data, 0, h, 0, 9); return h; }
        private static byte[] Nonce(ulong n) { var b = new byte[12]; for (int i = 0; i < 8; i++) b[4 + i] = (byte)(n >> (8 * i)); return b; }
        private static ulong Swap(ulong v) { ulong r = 0; for (int i = 0; i < 8; i++) { r = (r << 8) | (v & 0xFF); v >>= 8; } return r; }
    }
}
