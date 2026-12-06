using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Conjunction.Shared;

namespace Conjunction.Server
{
    /// <summary>What the owner asks to ban (web admin or console). Identity is the default; IP and machine are opt-in.</summary>
    public sealed class BanRequest
    {
        public string Name = "", Reason = "", By = "console";
        public bool Identity = true, Ip, Machine;
        /// <summary>IP or CIDR to ban; "" = the player's last known address.</summary>
        public string Address = "";
        /// <summary>0 = until lifted.</summary>
        public int Minutes;
        public bool Kick;
    }

    /// <summary>
    /// M10 bans (webadmin.md "Bans"). A ban can key on the identity (name + identity keys), on IPs / CIDR ranges, on the
    /// machine (client-reported hash, salted per server), or any mix. Every change goes to the history. Main thread only.
    /// </summary>
    public sealed partial class ServerHost
    {
        private BanList _bans;
        private string BansPath => Path.Combine(_dir, "bans.json");
        private const int MaxHistory = 500;

        private BanList Bans
        {
            get
            {
                if (_bans == null)
                {
                    try { _bans = Store.Load<BanList>(BansPath); }
                    catch (Exception e) { Log("ERROR reading bans.json (" + e.Message + "): starting with no bans"); _bans = new BanList(); }
                    bool changed = false;
                    foreach (var b in _bans.Bans)
                    {
                        // Files from before ban types: one secret hash, no id.
                        if (b.SecretHash.Length > 0) { AddOnce(b.Identities, "secret:" + b.SecretHash); b.SecretHash = ""; changed = true; }
                        if (b.Id.Length == 0) { b.Id = NewBanId(); changed = true; }
                    }
                    if (changed) SaveBans();
                }
                return _bans;
            }
        }

        private void SaveBans()
        {
            try { Store.Save(BansPath, Bans); } catch (Exception e) { Log("ERROR saving bans.json: " + e.Message); }
        }

        private static void AddOnce(List<string> list, string v) { if (v.Length > 0 && !list.Contains(v)) list.Add(v); }
        private static string NewBanId() { var b = new byte[4]; RandomNumberGenerator.Fill(b); return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

        private void History(string action, string name, string detail, string by)
        {
            Bans.History.Add(new BanEvent { Utc = DateTime.UtcNow, Action = action, Name = name, Detail = detail, By = by });
            if (Bans.History.Count > MaxHistory) Bans.History.RemoveRange(0, Bans.History.Count - MaxHistory);
        }

        /// <summary>Ban identity of a protocol-15 player: the hash of their old secret.</summary>
        public static string IdentityOf(string secretHash) => string.IsNullOrEmpty(secretHash) ? "" : "secret:" + secretHash;

        /// <summary>16: ban identity of a player's Ed25519 public key (base64, as KnownPlayer.PublicKey).</summary>
        public static string KeyIdentity(string publicKey) => string.IsNullOrEmpty(publicKey) ? "" : "key:" + publicKey;

        /// <summary>HMAC of the client's machine hash with this server's salt: the stored value means nothing elsewhere.</summary>
        public string SaltMachine(string clientHash)
        {
            if (string.IsNullOrEmpty(clientHash)) return "";
            if (string.IsNullOrEmpty(Config.MachineSalt))
            {
                var b = new byte[32]; RandomNumberGenerator.Fill(b);
                Config.MachineSalt = Convert.ToBase64String(b);
                SaveConfig();
            }
            using (var h = new HMACSHA256(Encoding.UTF8.GetBytes(Config.MachineSalt)))
                return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(clientHash))).Replace("-", "").ToLowerInvariant();
        }

        private void ExpireBans()
        {
            var now = DateTime.UtcNow;
            var gone = Bans.Bans.Where(b => b.UntilUtc <= now).ToList();
            if (gone.Count == 0) return;
            foreach (var b in gone) { Bans.Bans.Remove(b); History(b.IsKick ? "kick ended" : "ban ran out", b.Name, "", "server"); }
            SaveBans();
        }

        /// <summary>Why this join must be refused, or null. address and machine (salted) may be null.</summary>
        private string BarredBecause(string name, string secretHash, IPAddress address = null, string machine = null, string publicKey = null)
        {
            ExpireBans();
            var now = DateTime.UtcNow;
            string identity = IdentityOf(secretHash), keyId = KeyIdentity(publicKey);
            foreach (var b in Bans.Bans)
            {
                bool match = (b.ByName && string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase))
                    || (identity.Length > 0 && b.Identities.Contains(identity))
                    || (keyId.Length > 0 && b.Identities.Contains(keyId))
                    || (address != null && b.Addresses.Any(r => IpRule.Matches(r, address)))
                    || (!string.IsNullOrEmpty(machine) && b.Machines.Contains(machine));
                if (!match) continue;
                string why = b.Reason.Length > 0 ? " Reason: " + b.Reason : "";
                if (b.UntilUtc == DateTime.MaxValue) return "You are banned from this server." + why;
                int min = (int)Math.Ceiling((b.UntilUtc - now).TotalMinutes);
                string left = min >= 60 * 48 ? Math.Ceiling(min / 1440.0) + " days" : min >= 120 ? Math.Ceiling(min / 60.0) + " hours" : min + " min";
                return (b.IsKick ? "You were kicked by the server admin. You can rejoin in " : "You are banned from this server for another ") + left + "." + why;
            }
            return null;
        }

        /// <summary>Ban by name with the identity key (the console's "ban").</summary>
        public string Ban(string name, string reason) => Ban(new BanRequest { Name = name, Reason = reason });

        public string Ban(BanRequest r)
        {
            string name = (r.Name ?? "").Trim();
            if (!Hashing.IsValidName(name)) return "Not a valid player name";
            if (!r.Identity && !r.Ip && !r.Machine) return "Pick at least one way to ban: identity, IP address or machine";
            if (r.Minutes < 0 || r.Minutes > 60 * 24 * 366) return "A timed ban is 1 minute to a year; 0 means until lifted";
            KnownPlayer k; Universe.Players.TryGetValue(name, out k);
            var online = OnlineByName(name);

            var rec = new BanRecord
            {
                Id = NewBanId(), Name = name, ByName = r.Identity, Reason = Clean(r.Reason), By = Clean(r.By), Utc = DateTime.UtcNow,
                UntilUtc = r.Minutes > 0 ? DateTime.UtcNow.AddMinutes(r.Minutes) : DateTime.MaxValue, IsKick = r.Kick
            };
            if (r.Identity && k != null) { AddOnce(rec.Identities, KeyIdentity(k.PublicKey)); AddOnce(rec.Identities, IdentityOf(k.SecretHash)); }
            if (r.Ip)
            {
                string a = (r.Address ?? "").Trim();
                if (a.Length == 0) a = online != null ? IpRule.Normal(online.Peer.Address) : k?.LastAddress ?? "";
                if (a.Length == 0) return "No address is known for " + name + ": type one";
                string bad = IpRule.Check(a);
                if (bad != null) return bad;
                AddOnce(rec.Addresses, a);
            }
            if (r.Machine)
            {
                string m = online != null ? SaltMachine(online.Hello.Machine) : k?.Machine ?? "";
                if (m.Length == 0) return name + "'s game has not sent a machine id (it needs Conjunction 0.10.1 or newer): ban the identity or IP instead";
                AddOnce(rec.Machines, m);
            }

            // One record per name: a new ban replaces the old one (keys are merged so nothing is lifted by accident).
            var old = Bans.Bans.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
            if (old != null)
            {
                if (!old.IsKick && rec.IsKick) return null; // a kick never shortens a ban
                foreach (var v in old.Identities) AddOnce(rec.Identities, v);
                if (!rec.IsKick) { foreach (var v in old.Addresses) AddOnce(rec.Addresses, v); foreach (var v in old.Machines) AddOnce(rec.Machines, v); rec.ByName |= old.ByName && !old.IsKick; }
                Bans.Bans.Remove(old);
            }
            Bans.Bans.Add(rec);
            History(rec.IsKick ? "kick" : "ban", name, Describe(rec), rec.By);
            SaveBans();

            // Everyone online it now matches leaves (an IP or machine ban can catch other names too).
            foreach (var c in _conns.Values.ToList())
            {
                bool hit = string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)
                    || rec.Addresses.Any(x => IpRule.Matches(x, c.Peer.Address)) || (rec.Machines.Count > 0 && rec.Machines.Contains(SaltMachine(c.Hello.Machine)));
                if (!hit) continue;
                SendFeedTo(c, (rec.IsKick ? "Kicked" : "Banned") + " by the server admin" + (rec.Reason.Length > 0 ? ": " + rec.Reason : ""), FeedKind.Alert);
                c.Peer.Disconnect();
            }
            if (!rec.IsKick) Log("Banned " + name + " (" + Describe(rec) + ")" + (rec.Reason.Length > 0 ? ": " + rec.Reason : ""));
            return null;
        }

        private static string Describe(BanRecord b)
        {
            var parts = new List<string>();
            if (b.ByName || b.Identities.Count > 0) parts.Add("identity");
            if (b.Addresses.Count > 0) parts.Add("IP " + string.Join(", ", b.Addresses));
            if (b.Machines.Count > 0) parts.Add("machine");
            string until = b.UntilUtc == DateTime.MaxValue ? "until lifted" : "until " + b.UntilUtc.ToString("yyyy-MM-dd HH:mm") + " UTC";
            return string.Join(" + ", parts) + ", " + until;
        }

        /// <summary>Lift by ban id or by name.</summary>
        public string Unban(string nameOrId, string by = "console")
        {
            nameOrId = (nameOrId ?? "").Trim();
            var gone = Bans.Bans.Where(b => b.Id == nameOrId || string.Equals(b.Name, nameOrId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (gone.Count == 0) return "No ban or kick for " + nameOrId;
            foreach (var b in gone) { Bans.Bans.Remove(b); History("lifted", b.Name, Describe(b), Clean(by)); Log("Unbanned " + b.Name); }
            SaveBans();
            return null;
        }

        public IEnumerable<string> BanLines()
        {
            ExpireBans();
            var now = DateTime.UtcNow;
            foreach (var b in Bans.Bans)
                yield return b.Name + (b.IsKick ? " kicked, " + Math.Ceiling((b.UntilUtc - now).TotalMinutes) + " min left" : " banned (" + Describe(b) + ")")
                    + (b.Reason.Length > 0 ? ": " + b.Reason : "");
        }

        private void Bar(string name, string reason, DateTime until, string by = "console")
        {
            Ban(new BanRequest { Name = name, Reason = reason, Minutes = Math.Max(1, (int)Math.Ceiling((until - DateTime.UtcNow).TotalMinutes)), Kick = true, By = by });
        }

        /// <summary>Remember where a player joins from and their salted machine hash (for bans of players who are offline).</summary>
        private void NoteJoin(KnownPlayer k, IPAddress address, string clientMachine)
        {
            k.LastAddress = IpRule.Normal(address);
            string m = SaltMachine(clientMachine);
            if (m.Length > 0) k.Machine = m;
        }

        /// <summary>For the admin page: what kind of address this is, so an IP ban that would hit everyone is caught.</summary>
        public string AddressKind(string address)
        {
            IPAddress a;
            if (string.IsNullOrEmpty(address) || !IPAddress.TryParse(address, out a)) return "";
            if (IPAddress.IsLoopback(a)) return "tunnel";
            int shared = Universe.Players.Values.Count(p => p.LastAddress == address);
            if (shared > 1) return "shared";
            return IpRule.IsPrivate(a) ? "local" : "public";
        }

        public object AdminBans()
        {
            ExpireBans();
            var list = Bans.Bans.Select(b => (object)new
            {
                id = b.Id, name = b.Name, reason = b.Reason, since = b.Utc, by = b.By, kick = b.IsKick,
                until = b.UntilUtc == DateTime.MaxValue ? (DateTime?)null : b.UntilUtc,
                identity = b.ByName || b.Identities.Count > 0, addresses = b.Addresses, machine = b.Machines.Count > 0
            }).ToList();
            var history = Enumerable.Reverse(Bans.History).Take(50).Select(e => (object)new { utc = e.Utc, action = e.Action, name = e.Name, detail = e.Detail, by = e.By }).ToList();
            return new { bans = list, history };
        }
    }

    /// <summary>IP and CIDR rules for bans.</summary>
    public static class IpRule
    {
        public static string Normal(IPAddress a) => a == null ? "" : (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToString();

        public static bool IsPrivate(IPAddress a)
        {
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            if (a.AddressFamily == AddressFamily.InterNetworkV6) return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || (a.GetAddressBytes()[0] & 0xFE) == 0xFC;
            var b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || (b[0] == 169 && b[1] == 254);
        }

        /// <summary>Null when the rule is usable, otherwise why not.</summary>
        public static string Check(string rule)
        {
            IPAddress net; int bits;
            if (!Parse(rule, out net, out bits)) return "\"" + rule + "\" is not an IP address or range (like 203.0.113.7 or 203.0.113.0/24)";
            if (IPAddress.IsLoopback(net))
                return "That is this machine's own address: players who come in through a tunnel such as playit.gg all arrive from it, so this would ban everyone. Ban the identity or machine instead.";
            int min = net.AddressFamily == AddressFamily.InterNetwork ? 8 : 32;
            if (bits < min) return "That range is too wide (at least /" + min + ")";
            return null;
        }

        public static bool Parse(string rule, out IPAddress net, out int bits)
        {
            net = null; bits = 0;
            string addr = rule; int slash = rule.IndexOf('/');
            if (slash >= 0) addr = rule.Substring(0, slash);
            if (!IPAddress.TryParse(addr, out net)) return false;
            if (net.IsIPv4MappedToIPv6) net = net.MapToIPv4();
            int max = net.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            bits = max;
            if (slash >= 0 && (!int.TryParse(rule.Substring(slash + 1), out bits) || bits < 0 || bits > max)) return false;
            return true;
        }

        public static bool Matches(string rule, IPAddress a)
        {
            IPAddress net; int bits;
            if (a == null || !Parse(rule, out net, out bits)) return false;
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            if (a.AddressFamily != net.AddressFamily) return false;
            byte[] x = a.GetAddressBytes(), y = net.GetAddressBytes();
            for (int i = 0; i < x.Length && bits > 0; i++, bits -= 8)
            {
                int mask = bits >= 8 ? 0xFF : (0xFF << (8 - bits)) & 0xFF;
                if ((x[i] & mask) != (y[i] & mask)) return false;
            }
            return true;
        }
    }
}
