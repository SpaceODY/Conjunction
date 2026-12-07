using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using Conjunction.Shared;
using LiteNetLib;

namespace Conjunction.Server
{
    /// <summary>
    /// Protocol 16 security: the server's own identity key, the key exchange that starts every session, the player's
    /// login by signature, accounts keyed by public key (the name is a label), and moving protocol-15 accounts over.
    /// </summary>
    public sealed partial class ServerHost
    {
        private SecureLayer _layer;
        private byte[] _serverSeed, _serverPub;
        public string ServerFingerprint => Crypto.Fingerprint(_serverPub);
        public byte[] ServerPublicKey => (byte[])_serverPub?.Clone();
        public SecureLayer Layer => _layer;
        private string ServerKeyPath => Path.Combine(_dir, "server-identity.key");

        // Key exchanges cost the server two curve operations: limit them per source address and in total.
        private readonly Dictionary<IPAddress, (long windowUs, int count)> _kxByIp = new Dictionary<IPAddress, (long, int)>();
        private long _kxWindowUs; private int _kxCount; public long KxRefused;
        public static int KxPerIpPerSecond = 8, KxPerSecond = 200;
        private long _nextPruneUs;

        /// <summary>Load or make the server's Ed25519 key (players pin it on first connect, like SSH host keys).</summary>
        private void LoadServerIdentity()
        {
            if (File.Exists(ServerKeyPath))
            {
                string err; var id = PlayerIdentity.Parse(File.ReadAllText(ServerKeyPath, Encoding.UTF8), null, out err);
                if (id == null) throw new InvalidDataException(ServerKeyPath + ": " + err + ". Restore it from a backup; deleting it makes a new server identity and every player will be warned.");
                _serverPub = id.PublicKey; _serverSeed = id.ExportSeedForServer();
                return;
            }
            var fresh = PlayerIdentity.Create();
            File.WriteAllText(ServerKeyPath, fresh.Serialize(null).Replace("Conjunction player identity", "Conjunction SERVER identity"), new UTF8Encoding(false));
            PlayerIdentity.RestrictToOwner(ServerKeyPath);
            _serverPub = fresh.PublicKey; _serverSeed = fresh.ExportSeedForServer();
            Log("Made a new server identity (" + ServerKeyPath + "). Back it up with the universe: if it changes, every player is warned.");
        }

        // New accounts (a name and key this server has never seen): a total, and a rate per source address. Players behind a
        // tunnel (playit.gg) all arrive from this machine's own address, so loopback only counts toward the total.
        public static int MaxAccounts = 5000, NewAccountsPerAddressPerHour = 10;
        private readonly Dictionary<IPAddress, (long sinceUs, int n)> _newAccounts = new Dictionary<IPAddress, (long, int)>();

        private string NewAccountRefused(IPAddress ip, long now)
        {
            if (Universe.Players.Count >= MaxAccounts)
                return "This server has reached its limit of " + MaxAccounts + " player accounts. Ask the host to remove unused ones (Forget player).";
            (long sinceUs, int n) e;
            if (ip != null && ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip != null && !IPAddress.IsLoopback(ip) && _newAccounts.TryGetValue(ip, out e) && now - e.sinceUs <= 3600000000L && e.n >= NewAccountsPerAddressPerHour)
                return "Too many new players joined from your address in the last hour. Try again later.";
            return null;
        }

        private void NoteNewAccount(IPAddress ip, long now)
        {
            if (ip != null && ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip == null || IPAddress.IsLoopback(ip)) return;
            if (_newAccounts.Count > 4096) _newAccounts.Clear();
            (long sinceUs, int n) e;
            if (!_newAccounts.TryGetValue(ip, out e) || now - e.sinceUs > 3600000000L) e = (now, 0);
            e.n++; _newAccounts[ip] = e;
        }

        private void PruneSessions(long now)
        {
            if (now < _nextPruneUs) return;
            _nextPruneUs = now + 5000000;
            _layer.Prune(now);
            if (_kxByIp.Count > 4096) _kxByIp.Clear();
        }

        private bool KxAllowed(IPAddress ip, long now)
        {
            if (now - _kxWindowUs > 1000000) { _kxWindowUs = now; _kxCount = 0; }
            if (++_kxCount > KxPerSecond) return false;
            (long windowUs, int count) e;
            if (!_kxByIp.TryGetValue(ip, out e) || now - e.windowUs > 1000000) e = (now, 0);
            e.count++; _kxByIp[ip] = e;
            return e.count <= KxPerIpPerSecond;
        }

        /// <summary>A key-exchange request (main thread, PollEvents). Answered in the clear; the answer is smaller than the request.</summary>
        private void OnKeyExchange(IPEndPoint ep, byte[] data)
        {
            if (!Handshake.HasMagic(data, Handshake.Kx1Magic)) return;
            if (!KxAllowed(ep.Address, MonoClock.NowUs)) { KxRefused++; return; }
            Handshake.Keys keys;
            var reply = Handshake.ServerRespond(data, _serverSeed, _serverPub, out keys);
            if (reply == null) return;
            if (keys != null && !_layer.AddPending(ep, SecureLayer.Session.ForServer(keys))) { KxRefused++; return; }
            _net.SendUnconnectedMessage(reply, ep);
        }

        // ---------------------------------------------------------------- accounts

        /// <summary>What Validate decided about who is joining; applied in OnPeerConnected.</summary>
        private sealed class Admission
        {
            public string Key = "";        // base64 public key
            public string Name = "";       // the account name they join under
            public string RenameTo;        // they asked for a free new label
            public bool BindKey;           // first login with a key (new account, or a protocol-15 account moved over)
            public string Note;            // told to the player after joining
        }

        public static string KeyText(byte[] key) { return Convert.ToBase64String(key); }

        private string AccountOf(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            foreach (var kv in Universe.Players) if (kv.Value.PublicKey == key) return kv.Key;
            return null;
        }

        /// <summary>Identity part of Validate: signature, password proof, account. Null = fine.</summary>
        private string ValidateIdentity(HelloInfo h, IPEndPoint from, Admission a, out RefuseReason reason)
        {
            reason = RefuseReason.BadIdentity;
            var session = _layer.ActiveFor(from);
            if (session == null) return "No secure session. Update Conjunction and try again.";
            if (!Crypto.EdVerify(h.PlayerKey, Handshake.LoginMessage(session.Transcript, h.PlayerName), h.LoginSig))
                return "Your identity could not be checked (bad signature).";
            a.Key = KeyText(h.PlayerKey);

            reason = RefuseReason.WrongPassword;
            if (!string.IsNullOrEmpty(Config.Password) && !Crypto.FixedTimeEquals(h.PasswordProof, Handshake.PasswordProof(Config.Password, session.Transcript)))
                return h.PasswordProof.Length == 0 ? "This server needs a password: enter it in the Conjunction launcher." : "Wrong server password: check it in the Conjunction launcher.";

            reason = RefuseReason.BadName;
            if (!Hashing.IsValidName(h.PlayerName))
                return "Player names are 1-" + Protocol.MaxNameLength + " characters: letters, digits, space, _ and -.";
            string blocked = BlockedName(h.PlayerName);
            if (blocked != null) return blocked;

            string account = AccountOf(a.Key);
            // A protocol-15 account under this name: the proof is keyed by its stored hash (the secret never travels).
            KnownPlayer byName; string legacyHash = "";
            if (account == null && h.LegacyProof.Length == 32 && Universe.Players.TryGetValue(h.PlayerName, out byName)
                && !string.IsNullOrEmpty(byName.SecretHash)
                && Crypto.FixedTimeEquals(h.LegacyProof, Handshake.LegacyProof(byName.SecretHash, session.Transcript, h.PlayerName)))
                legacyHash = byName.SecretHash;
            reason = RefuseReason.Banned;
            string barred = BarredBecause(account ?? h.PlayerName, legacyHash, from?.Address, SaltMachine(h.Machine), a.Key);
            if (barred != null) return barred;

            KnownPlayer known;
            if (account != null)
            {
                a.Name = account;
                if (!string.Equals(h.PlayerName, account, StringComparison.Ordinal))
                {
                    bool free = !Universe.Players.TryGetValue(h.PlayerName, out known) || string.Equals(h.PlayerName, account, StringComparison.OrdinalIgnoreCase);
                    if (free && OnlineByName(h.PlayerName) == null) a.RenameTo = h.PlayerName;
                    else a.Note = "The name '" + h.PlayerName + "' belongs to another player here: you are still " + account + ".";
                }
            }
            else if (Universe.Players.TryGetValue(h.PlayerName, out known))
            {
                a.Name = h.PlayerName; a.BindKey = true;
                if (!string.IsNullOrEmpty(known.PublicKey))
                {
                    reason = RefuseReason.WrongSecret;
                    return "The name '" + h.PlayerName + "' belongs to another player on this server. Pick a different name.";
                }
                if (!string.IsNullOrEmpty(known.SecretHash) && legacyHash.Length == 0)
                {
                    reason = RefuseReason.LegacyProof;
                    return h.LegacyProof.Length == 0
                        ? "This server knows '" + h.PlayerName + "' from Conjunction 0.10 or older. Your game proves it is you once with the old secret."
                        : "'" + h.PlayerName + "' was made by another copy of Conjunction 0.10 (the old secret does not match). Ask the host to release the name, or pick another.";
                }
            }
            else
            {
                // security: a new account. Bounded in total and per source address, so strangers on a server without a
                // password cannot grow the universe file without end by joining under new names and keys.
                reason = RefuseReason.ServerFull;
                string full = NewAccountRefused(from?.Address, MonoClock.NowUs);
                if (full != null) return full;
                a.Name = h.PlayerName; a.BindKey = true;
            }

            reason = RefuseReason.NameInUse;
            foreach (var c in _conns.Values)
                if (string.Equals(c.Name, a.Name, StringComparison.OrdinalIgnoreCase) && c.Key != a.Key)
                    return "A player named '" + c.Name + "' is already online.";
            reason = RefuseReason.None;
            return null;
        }

        /// <summary>Apply an admission (main thread, OnPeerConnected): bind the key, rename, or make the account.</summary>
        private KnownPlayer ApplyAdmission(Conn c, Admission a)
        {
            KnownPlayer known;
            if (!Universe.Players.TryGetValue(a.Name, out known))
            {
                known = new KnownPlayer { PublicKey = a.Key, FirstSeenUtc = DateTime.UtcNow };
                Universe.Players[a.Name] = known;
                NoteNewAccount(c.Peer?.Address, MonoClock.NowUs);
                Log("New player " + a.Name + " (key " + ShortKey(a.Key) + ")");
            }
            else if (a.BindKey && string.IsNullOrEmpty(known.PublicKey))
            {
                bool moved = !string.IsNullOrEmpty(known.SecretHash);
                // No ban rewrite needed: a ban holding this account's "secret:" identity already refused the join (Validate).
                known.PublicKey = a.Key; known.SecretHash = "";
                Log((moved ? "Moved " + a.Name + "'s account from the old secret to key " : "Bound released name " + a.Name + " to key ") + ShortKey(a.Key));
            }
            if (a.RenameTo != null)
            {
                string old = a.Name;
                RenameAccount(old, a.RenameTo);
                c.Name = a.RenameTo;
                a.Note = "You were " + old + " here; now " + a.RenameTo + ".";
                known = Universe.Players[a.RenameTo];
            }
            return known;
        }

        public static string ShortKey(string key)
        {
            try { return Crypto.Fingerprint(Convert.FromBase64String(key)).Substring(0, 9); } catch (Exception) { return "?"; }
        }

        /// <summary>
        /// Change a player's label everywhere it is used as a reference: the account, vessels (owner, grants, finds),
        /// astronauts, nations, the space-race board and bans. Then everyone online gets the new view.
        /// </summary>
        public string RenameAccount(string from, string to)
        {
            KnownPlayer kp;
            if (!Universe.Players.TryGetValue(from, out kp)) return "No player called " + from;
            if (!Hashing.IsValidName(to)) return "Not a valid player name";
            KnownPlayer other;
            if (Universe.Players.TryGetValue(to, out other) && other != kp) return "The name " + to + " is taken";
            string actual = null; foreach (var k in Universe.Players.Keys) if (string.Equals(k, from, StringComparison.OrdinalIgnoreCase)) actual = k;
            Universe.Players.Remove(actual); Universe.Players[to] = kp;

            Func<string, bool> isOld = s => string.Equals(s, actual, StringComparison.OrdinalIgnoreCase);
            foreach (var v in _vessels.Values)
            {
                bool changed = false;
                if (isOld(v.Owner)) { v.Owner = to; changed = true; }
                for (int i = 0; i < v.Rules.Count; i++)
                    if (v.Rules[i].Kind == 2 && isOld(v.Rules[i].Name)) { var r = v.Rules[i]; r.Name = to; v.Rules[i] = r; changed = true; }
                for (int i = 0; i < v.Found.Count; i++) if (string.Equals(v.Found[i], "~" + actual, StringComparison.OrdinalIgnoreCase)) { v.Found[i] = "~" + to; changed = true; }
                if (changed) v.Dirty = true;
            }
            foreach (var k in Universe.Kerbals.Values) if (isOld(k.Owner)) k.Owner = to;
            foreach (var n in Universe.Nations.Values) { if (isOld(n.Founder)) n.Founder = to; if (n.Barred != null) for (int i = 0; i < n.Barred.Count; i++) if (isOld(n.Barred[i])) n.Barred[i] = to; }
            foreach (var f in Universe.Firsts) if (isOld(f.Player)) f.Player = to;
            bool bans = false; foreach (var b in Bans.Bans) if (isOld(b.Name)) { b.Name = to; bans = true; }
            if (bans) SaveBans();
            _universeDirty = true; SaveUniverse();
            Log("Renamed player " + actual + " -> " + to);
            foreach (var oc in _conns.Values)
            {
                if (isOld(oc.Name)) oc.Name = to;
                SendNations(oc); SendBoard(oc); if (oc.InUniverse) SendAllMeta(oc);
            }
            return null;
        }

        /// <summary>
        /// Admin: free a name whose owner lost their key (or their old secret). The next player to join with that name
        /// takes the account, its vessels and astronauts. Use only when you know who that will be.
        /// </summary>
        public string ReleaseName(string name)
        {
            KnownPlayer kp;
            if (!Universe.Players.TryGetValue(name, out kp)) return "No player called " + name;
            if (OnlineByName(name) != null) return name + " is online";
            kp.PublicKey = ""; kp.SecretHash = "";
            _universeDirty = true; SaveUniverse();
            Log("Released " + name + ": the next player who joins with this name takes the account");
            return null;
        }

        public IEnumerable<string> IdentityLines()
        {
            yield return "Server identity: " + ServerFingerprint + " (" + ServerKeyPath + ")";
            foreach (var kv in Universe.Players)
            {
                string state = !string.IsNullOrEmpty(kv.Value.PublicKey) ? "key " + ShortKey(kv.Value.PublicKey)
                    : !string.IsNullOrEmpty(kv.Value.SecretHash) ? "old secret (moves to a key at next join)" : "released";
                yield return kv.Key + ": " + state;
            }
        }
    }
}
