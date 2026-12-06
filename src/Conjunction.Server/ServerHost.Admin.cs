using System;
using System.Collections.Generic;
using System.IO;
using Conjunction.Shared;
using LiteNetLib;

namespace Conjunction.Server
{
    /// <summary>
    /// M10: what the web admin (and the console) may do. Main thread only, like everything in ServerHost. Returns plain
    /// objects for JSON. No new powers over players' games: the same actions the console has, plus kick/ban and edits of
    /// what the server already stores (grants, config).
    /// </summary>
    public sealed partial class ServerHost
    {
        private BanList _bans;
        private string BansPath => Path.Combine(_dir, "bans.json");
        public string DataDir => _dir;
        public readonly DateTime StartedUtc = DateTime.UtcNow;

        private BanList Bans
        {
            get
            {
                if (_bans == null)
                {
                    try { _bans = Store.Load<BanList>(BansPath); }
                    catch (Exception e) { Log("ERROR reading bans.json (" + e.Message + "): starting with no bans"); _bans = new BanList(); }
                }
                return _bans;
            }
        }

        private void SaveBans()
        {
            try { Store.Save(BansPath, Bans); } catch (Exception e) { Log("ERROR saving bans.json: " + e.Message); }
        }

        /// <summary>Why this player may not join right now, or null.</summary>
        private string BarredBecause(string name, string secretHash)
        {
            var now = DateTime.UtcNow;
            if (Bans.Bans.RemoveAll(b => b.UntilUtc <= now) > 0) SaveBans();
            foreach (var b in Bans.Bans)
            {
                bool match = string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)
                    || (b.SecretHash.Length > 0 && b.SecretHash == secretHash);
                if (!match) continue;
                string why = b.Reason.Length > 0 ? " Reason: " + b.Reason : "";
                if (b.UntilUtc == DateTime.MaxValue) return "You are banned from this server." + why;
                int min = (int)Math.Ceiling((b.UntilUtc - now).TotalMinutes);
                return "You were kicked by the server admin. You can rejoin in " + min + " min." + why;
            }
            return null;
        }

        private Conn OnlineByName(string name)
        {
            foreach (var c in _conns.Values) if (string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) return c;
            return null;
        }

        /// <summary>Disconnect a player and keep them out for KickMinutes (their game would reconnect at once otherwise).</summary>
        public string Kick(string name, string reason, int minutes = -1)
        {
            var c = OnlineByName(name);
            if (c == null) return "No player called " + name + " is online";
            if (minutes < 0) minutes = Config.KickMinutes;
            reason = Clean(reason);
            if (minutes > 0) Bar(c.Name, reason, DateTime.UtcNow.AddMinutes(minutes));
            SendFeedTo(c, "Kicked by the server admin" + (reason.Length > 0 ? ": " + reason : ""));
            c.Peer.Disconnect();
            Log("Kicked " + c.Name + (minutes > 0 ? " for " + minutes + " min" : "") + (reason.Length > 0 ? " (" + reason + ")" : ""));
            return null;
        }

        /// <summary>Ban by name (known or not). Also bars the player's secret, so renaming does not get around it.</summary>
        public string Ban(string name, string reason)
        {
            name = (name ?? "").Trim();
            if (!Hashing.IsValidName(name)) return "Not a valid player name";
            reason = Clean(reason);
            Bar(name, reason, DateTime.MaxValue);
            var c = OnlineByName(name);
            if (c != null) { SendFeedTo(c, "Banned by the server admin" + (reason.Length > 0 ? ": " + reason : "")); c.Peer.Disconnect(); }
            Log("Banned " + name + (reason.Length > 0 ? " (" + reason + ")" : ""));
            return null;
        }

        public string Unban(string name)
        {
            int n = Bans.Bans.RemoveAll(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
            if (n == 0) return "No ban or kick for " + name;
            SaveBans();
            Log("Unbanned " + name);
            return null;
        }

        public IEnumerable<string> BanLines()
        {
            var now = DateTime.UtcNow;
            foreach (var b in Bans.Bans)
                if (b.UntilUtc > now)
                    yield return b.Name + (b.UntilUtc == DateTime.MaxValue ? " banned" : " kicked, " + Math.Ceiling((b.UntilUtc - now).TotalMinutes) + " min left")
                        + (b.Reason.Length > 0 ? " (" + b.Reason + ")" : "");
        }

        private void Bar(string name, string reason, DateTime until)
        {
            KnownPlayer k;
            string secret = Universe.Players.TryGetValue(name, out k) ? k.SecretHash ?? "" : "";
            Bans.Bans.RemoveAll(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
            Bans.Bans.Add(new BanRecord { Name = name, SecretHash = secret, Reason = reason, Utc = DateTime.UtcNow, UntilUtc = until });
            SaveBans();
        }

        private static string Clean(string s)
        {
            s = (s ?? "").Trim();
            var sb = new System.Text.StringBuilder();
            foreach (char ch in s) if (!char.IsControl(ch)) sb.Append(ch);
            return sb.Length > 200 ? sb.ToString(0, 200) : sb.ToString();
        }

        // ---------------------------------------------------------------- views

        public object AdminStatus()
        {
            int backups = Directory.Exists(BackupDir) ? Directory.GetDirectories(BackupDir).Length : 0;
            return new
            {
                name = Config.ServerName, mod = Protocol.ModVersion, protocol = (int)Protocol.Version, udpPort = Port,
                players = _conns.Count, maxPlayers = Config.MaxPlayers, inUniverse = InUniverseCount, vessels = _vessels.Count,
                knownPlayers = Universe.Players.Count, nations = CountNations(), commonTime = Universe.CommonTime,
                uptimeSeconds = (long)(DateTime.UtcNow - StartedUtc).TotalSeconds, gameMode = Config.GameMode,
                passwordSet = !string.IsNullOrEmpty(Config.Password), backups,
                reference = Universe.HasReference ? "KSP " + Universe.KspVersion + ", DLC [" + Universe.Dlc + "], " + Universe.PartCount + " parts" : "",
                counters = new
                {
                    statesRelayed = StatesRelayed, dropped = Dropped, badMessages = BadMessages, digests = Digests, repairs = Repairs,
                    permRefusals = PermRefusals, kerbalRefusals = KerbalRefusals, finds = Finds
                }
            };
        }

        private int CountNations() { int n = 0; foreach (var k in Universe.Nations.Keys) if (!k.StartsWith("~")) n++; return n; }

        public object AdminPlayers()
        {
            var online = new List<object>();
            foreach (var c in _conns.Values)
            {
                KnownPlayer kp; Universe.Players.TryGetValue(c.Name, out kp);
                online.Add(new
                {
                    id = c.Id, name = c.Name, scene = c.Scene, ping = c.Peer.Ping, inUniverse = c.InUniverse, nation = NationOf(c.Name),
                    flying = c.Controlling != Guid.Empty ? NameOf(c.Controlling) : "", universeTime = kp != null ? kp.UniverseTime : 0,
                    simRank = _simOrder.IndexOf(c.Id), perf = c.Perf, address = c.Peer.Address.ToString()
                });
            }
            var known = new List<object>();
            foreach (var kv in Universe.Players)
                known.Add(new
                {
                    name = kv.Key, nation = kv.Value.Nation ?? "", firstSeen = kv.Value.FirstSeenUtc, lastSeen = kv.Value.LastSeenUtc,
                    universeTime = kv.Value.UniverseTime, online = OnlineByName(kv.Key) != null, vessels = OwnedBy(kv.Key)
                });
            var now = DateTime.UtcNow;
            var bans = new List<object>();
            foreach (var b in Bans.Bans)
                if (b.UntilUtc > now)
                    bans.Add(new { name = b.Name, reason = b.Reason, since = b.Utc, until = b.UntilUtc == DateTime.MaxValue ? (DateTime?)null : b.UntilUtc });
            return new { online, known, bans, kickMinutes = Config.KickMinutes };
        }

        public object AdminNations()
        {
            var list = new List<object>();
            foreach (var kv in Universe.Nations)
            {
                if (kv.Key.StartsWith("~")) continue;
                var members = new List<string>();
                foreach (var p in Universe.Players) if (string.Equals(p.Value.Nation, kv.Key, StringComparison.OrdinalIgnoreCase)) members.Add(p.Key);
                var n = kv.Value;
                list.Add(new
                {
                    name = kv.Key, color = n.Color, founder = n.Founder, founded = n.FoundedUtc, members,
                    funds = double.IsNaN(n.Funds) ? (double?)null : n.Funds, science = n.Science, reputation = n.Reputation,
                    techs = n.Techs.Count, progress = n.Progress.Count
                });
            }
            var firsts = new List<object>();
            foreach (var f in Universe.Firsts) firsts.Add(new { path = f.Path, nation = f.Nation, player = f.Player, utc = f.Utc, ut = f.UT });
            return new { nations = list, firsts };
        }

        public object AdminVessels()
        {
            var list = new List<object>();
            int i = 1;
            foreach (var v in SortedVessels())
            {
                string info; try { info = VesselTools.Describe(VesselTools.Decode(v.Blob.Data)); } catch (Exception e) { info = "unreadable: " + e.Message; }
                var pilot = ControllerOf(v.Blob.Id);
                var rules = new List<object>();
                foreach (var r in v.Rules) rules.Add(new { kind = (int)r.Kind, name = r.Name ?? "", level = (int)r.Level });
                list.Add(new
                {
                    number = i++, id = v.Blob.Id.ToString("N"), name = v.Blob.Name, owner = v.Owner, nation = v.Nation, info,
                    flownBy = pilot != null ? pilot.Name : "", custodian = v.Custodian != 0 && ById(v.Custodian) != null ? ById(v.Custodian).Name : "",
                    rules, found = v.Found
                });
            }
            return new { vessels = list, levels = Enum.GetNames(typeof(Access)) };
        }

        private VesselRecord ByIdText(string id, out string why)
        {
            Guid g; VesselRecord rec; why = null;
            if (!Guid.TryParse(id ?? "", out g) || !_vessels.TryGetValue(g, out rec)) { why = "No such vessel"; return null; }
            return rec;
        }

        public string AdminRemoveById(string id)
        {
            string why; var v = ByIdText(id, out why); if (v == null) return why;
            if (ControllerOf(v.Blob.Id) != null) return "That vessel is being flown right now";
            if (v.Dirty) FlushVessels(); // its file must exist, or there is nothing to restore later
            _vessels.Remove(v.Blob.Id); _deletedVessels.Add(v.Blob.Id); _gone.Add(v.Blob.Id);
            _writer.Reset(); _writer.Put((byte)MsgType.VesselRemove); Wire.PutGuid(_writer, v.Blob.Id);
            RelayToUniverse(null);
            Log("Removed '" + v.Blob.Name + "' (kept in vessels/removed)");
            return null;
        }

        /// <summary>Replace a vessel's grants (kind 0 everyone, 1 nation, 2 player; level None..Manage). The owner always keeps Manage.</summary>
        public string AdminSetRules(string id, List<AccessRule> rules)
        {
            string why; var v = ByIdText(id, out why); if (v == null) return why;
            if (rules.Count > 32) return "Too many rules (32 at most)";
            foreach (var r in rules)
            {
                if (r.Kind > 2 || (byte)r.Level > (byte)Access.Manage) return "Bad rule";
                if (r.Kind != 0 && !Hashing.IsValidName(r.Name ?? "")) return "Bad name in a rule: " + r.Name;
            }
            ApplyRules(v.Blob.Id, v, rules, "Admin");
            return null;
        }

        public string AdminResetRules(string id)
        {
            string why; var v = ByIdText(id, out why); if (v == null) return why;
            ApplyRules(v.Blob.Id, v, Perm.Defaults(v.Nation), "Admin");
            return null;
        }

        private string RemovedDir => Path.Combine(VesselDir, "removed");

        public object AdminRemovedVessels()
        {
            var list = new List<object>();
            if (Directory.Exists(RemovedDir))
            {
                var files = Directory.GetFiles(RemovedDir, "*.vessel");
                Array.Sort(files, StringComparer.Ordinal); Array.Reverse(files);
                foreach (var f in files)
                {
                    var fi = new FileInfo(f);
                    string file = fi.Name, name = "", owner = "";
                    if (fi.Length > 0) { try { using (var br = new BinaryReader(File.OpenRead(f))) { name = br.ReadString(); owner = br.ReadString(); } } catch (Exception) { name = "(unreadable)"; } }
                    list.Add(new { file, name, owner, removed = fi.LastWriteTimeUtc, restorable = fi.Length > 0 });
                    if (list.Count >= 300) break;
                }
            }
            return new { removed = list };
        }

        /// <summary>Put a removed vessel back (from vessels/removed). The file moves to vessels/removed/restored.</summary>
        public string AdminRestore(string file)
        {
            file = Path.GetFileName(file ?? "");
            if (!file.EndsWith(".vessel") || file.Length < 39) return "Bad file name";
            string path = Path.Combine(RemovedDir, file);
            if (!File.Exists(path) || new FileInfo(path).Length == 0) return "Nothing to restore in " + file;
            Guid id; if (!Guid.TryParseExact(file.Substring(0, 32), "N", out id)) return "Bad file name";
            if (_vessels.ContainsKey(id)) return "That vessel is in the universe already";
            VesselRecord rec;
            try { rec = ReadVesselFile(path, id); } catch (Exception e) { return "Unreadable: " + e.Message; }
            _gone.Remove(id);
            rec.Dirty = true; _vessels[id] = rec;
            try
            {
                string done = Path.Combine(RemovedDir, "restored"); Directory.CreateDirectory(done);
                File.Move(path, Path.Combine(done, file), true);
            }
            catch (Exception e) { Log("Restored vessel file could not be moved aside: " + e.Message); }
            SendMeta(null, id, rec);
            _writer.Reset(); _writer.Put((byte)MsgType.VesselUpdate); Wire.PutVessel(_writer, rec.Blob);
            RelayVisible(null, rec);
            Log("Restored '" + rec.Blob.Name + "' from vessels/removed");
            return null;
        }

        public object AdminBackups()
        {
            var list = new List<object>();
            if (Directory.Exists(BackupDir))
            {
                var dirs = Directory.GetDirectories(BackupDir); Array.Sort(dirs, StringComparer.Ordinal); Array.Reverse(dirs);
                foreach (var d in dirs)
                {
                    int vessels = Directory.Exists(Path.Combine(d, "vessels")) ? Directory.GetFiles(Path.Combine(d, "vessels")).Length : 0;
                    list.Add(new { name = Path.GetFileName(d), vessels, made = Directory.GetCreationTimeUtc(d) });
                }
            }
            return new { backups = list, everyMinutes = Config.BackupMinutes, keep = Config.BackupKeep };
        }

        /// <summary>Write config.json now (the web admin's settings page). Fields read at start need a restart.</summary>
        public void SaveConfig() { Store.Save(ConfigPath, Config); }
    }
}
