using System;
using System.Collections.Generic;
using Conjunction.Shared;
using LiteNetLib;

namespace Conjunction.Server
{
    /// <summary>
    /// Nation management for the server admin (webadmin.md "Nations"): rename, colour, merge, delete, move or remove a player.
    /// A nation is known by its name everywhere (Universe.Nations key, players, vessels and their grants and finds, the race
    /// board), so each change rewrites every reference, then tells clients: nations, vessel meta, board, progress, and any
    /// vessel a player now may or may not see. No data format change. Main thread only.
    /// </summary>
    public partial class ServerHost
    {
        /// <summary>The stored name of a real nation (not a solo "~player" progress), any case.</summary>
        private string NationKeyOf(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0 || name.StartsWith("~")) return null;
            foreach (var k in Universe.Nations.Keys) if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) return k;
            return null;
        }

        private static string BadNationName(string name)
        {
            if (!Hashing.IsValidName(name)) return "Nation names are 1-" + Protocol.MaxNameLength + " characters: letters, digits, space, _ and -.";
            return null;
        }

        /// <summary>Rename a nation. A change of case only is allowed. Null on success, else why not.</summary>
        public string RenameNation(string from, string to, string by)
        {
            string key = NationKeyOf(from);
            if (key == null) return "No nation called " + from;
            to = (to ?? "").Trim();
            string bad = BadNationName(to); if (bad != null) return bad;
            string other = NationKeyOf(to);
            if (other != null && other != key) return "There is already a nation called " + other + ". Merge them instead.";
            if (to == key) return null;
            var before = VisibleNow();
            var n = Universe.Nations[key];
            Universe.Nations.Remove(key); Universe.Nations[to] = n;
            var changed = Repoint(key, to);
            Log(by + " renamed the nation " + key + " to " + to);
            SendFeed("The nation " + key + " is now called " + to, FeedKind.Nation);
            AfterNationChange(before, changed, null);
            return null;
        }

        /// <summary>Change a nation's colour (#rrggbb).</summary>
        public string SetNationColor(string name, string color, string by)
        {
            string key = NationKeyOf(name);
            if (key == null) return "No nation called " + name;
            string col = NationInfo.NormalizeColor(color);
            if (col == null) return "That colour is not valid: use #rrggbb.";
            col = col.ToLowerInvariant(); Universe.Nations[key].Color = col;
            Log(by + " set the colour of " + key + " to " + col);
            SaveUniverse(); SendNations(null);
            return null;
        }

        /// <summary>Merge one nation into another: its members, vessels, grants, finds and firsts move over. The target keeps its
        /// funds, science and reputation; research, milestones and buildings are combined (the best of both).</summary>
        public string MergeNation(string from, string into, string by)
        {
            string a = NationKeyOf(from), b = NationKeyOf(into);
            if (a == null) return "No nation called " + from;
            if (b == null) return "No nation called " + into;
            if (a == b) return "Pick two different nations.";
            var before = VisibleNow();
            var na = Universe.Nations[a]; var nb = Universe.Nations[b];
            foreach (var t in na.Techs) if (!nb.Techs.Contains(t)) nb.Techs.Add(t);
            foreach (var p in na.Progress) if (!nb.Progress.Contains(p)) nb.Progress.Add(p);
            foreach (var f in na.Facilities) { float l; if (!nb.Facilities.TryGetValue(f.Key, out l) || f.Value > l) nb.Facilities[f.Key] = f.Value; }
            var moved = MembersOf(a);
            Universe.Nations.Remove(a);
            var changed = Repoint(a, b);
            Log(by + " merged the nation " + a + " into " + b + " (" + moved.Count + " member(s))");
            SendFeed("The nation " + a + " has joined " + b, FeedKind.Nation);
            AfterNationChange(before, changed, b);
            return null;
        }

        /// <summary>Delete a nation. Its members stay on the server without a nation (they can found or join one in game) and
        /// play on their own progress; its vessels keep their owners; its firsts stay on the board under the player's name.</summary>
        public string DeleteNation(string name, string by)
        {
            string key = NationKeyOf(name);
            if (key == null) return "No nation called " + name;
            var before = VisibleNow();
            var members = MembersOf(key);
            Universe.Nations.Remove(key);
            var changed = Repoint(key, "");
            Log(by + " deleted the nation " + key + " (" + members.Count + " member(s) now without a nation)");
            SendFeed("The nation " + key + " was disbanded by the server admin", FeedKind.Nation);
            AfterNationChange(before, changed, null, members);
            return null;
        }

        /// <summary>Admin: move a player into an existing nation, or out of their nation when nation is empty.</summary>
        public string AdminSetPlayerNation(string player, string nation, string by)
        {
            KnownPlayer k; string stored = null;
            if (player != null) foreach (var kv in Universe.Players) if (string.Equals(kv.Key, player.Trim(), StringComparison.OrdinalIgnoreCase)) { stored = kv.Key; break; }
            if (stored == null || !Universe.Players.TryGetValue(stored, out k)) return "Unknown player " + player;
            var before = VisibleNow();
            nation = (nation ?? "").Trim();
            if (nation.Length == 0)
            {
                if ((k.Nation ?? "").Length == 0) return stored + " has no nation.";
                string was = k.Nation; k.Nation = "";
                Log(by + " removed " + stored + " from " + was);
                SendFeed(stored + " left " + was, FeedKind.Nation);
                SaveUniverse(); SendNations(null);
            }
            else
            {
                string key = NationKeyOf(nation);
                if (key == null) return "No nation called " + nation;
                if (string.Equals(k.Nation, key, StringComparison.OrdinalIgnoreCase)) return stored + " is already in " + key + ".";
                Universe.Nations[key].Barred?.RemoveAll(x => string.Equals(x, stored, StringComparison.OrdinalIgnoreCase));
                string why = JoinNation(stored, key, null, null, true);
                if (why != null) return why;
                Log(by + " moved " + stored + " to " + key);
            }
            AfterNationChange(before, null, null, new List<string> { stored });
            return null;
        }

        // ---------------------------------------------------------------- founder controls (in game)

        /// <summary>One nation password hashed or checked per player per this long: PBKDF2 is slow on purpose, and guesses must be.</summary>
        public static long NationPwGapUs = 2000000;

        /// <summary>A player's NationJoin: found (an optional password locks the new nation) or join (a locked nation needs it).</summary>
        private string PlayerJoinNation(Conn c, string name, string color, string flag, string pw)
        {
            pw = pw ?? "";
            if (NationOf(c.Name).Length > 0) return JoinNation(c.Name, name, color, flag, false); // refused: already in one
            string key = NationKeyOf(name);
            if (key != null && IsBarred(Universe.Nations[key], c.Name)) return "You were removed from " + key + ". Only its founder can let you back in.";
            bool locked = key != null && !string.IsNullOrEmpty(Universe.Nations[key].JoinHash);
            if (locked || (key == null && pw.Length > 0))
            {
                long now = MonoClock.NowUs;
                if (now - c.NationPwUs < NationPwGapUs) return "Wait a moment before trying again.";
                c.NationPwUs = now;
            }
            if (key == null && pw.Length > 0 && pw.Length < 4) return "A nation password needs at least 4 characters.";
            if (locked && !WebAdmin.CheckPassword(pw, Universe.Nations[key].JoinHash))
            {
                Log(c.Name + " gave a wrong password for " + key);
                return pw.Length == 0 ? key + " is locked. Ask its founder for the password." : "Wrong password for " + key + ".";
            }
            string why = JoinNation(c.Name, key ?? name, color, flag, false);
            if (why == null && key == null && pw.Length > 0)
            {
                string k2 = NationKeyOf(name);
                if (k2 != null) { Universe.Nations[k2].JoinHash = WebAdmin.HashPassword(pw); SaveUniverse(); SendNations(null); }
            }
            return why;
        }

        /// <summary>The founder of the player's nation: remove a member, or lock / open joining. Null on success, else why not.</summary>
        private string FounderManage(Conn c, NationOp op, string arg)
        {
            string key = NationKeyOf(NationOf(c.Name));
            if (key == null) return "You are not in a nation.";
            var n = Universe.Nations[key];
            if (!string.Equals(n.Founder, c.Name, StringComparison.OrdinalIgnoreCase)) return "Only the founder of " + key + " (" + n.Founder + ") can do that.";
            switch (op)
            {
                case NationOp.Kick:
                {
                    string who = null;
                    foreach (var m in MembersOf(key)) if (string.Equals(m, (arg ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) who = m;
                    if (who == null) return (arg ?? "") + " is not in " + key + ".";
                    if (string.Equals(who, c.Name, StringComparison.OrdinalIgnoreCase)) return "You cannot remove yourself.";
                    var before = VisibleNow();
                    Universe.Players[who].Nation = "";
                    if (n.Barred == null) n.Barred = new List<string>();
                    if (!IsBarred(n, who)) n.Barred.Add(who);
                    Log(c.Name + " removed " + who + " from " + key);
                    SendFeed(who + " was removed from " + key + " by its founder", FeedKind.Nation);
                    AfterNationChange(before, null, null, new List<string> { who });
                    return null;
                }
                case NationOp.SetPassword:
                {
                    string pw = arg ?? "";
                    if (pw.Length > 0 && pw.Length < 4) return "A nation password needs at least 4 characters.";
                    if (pw.Length > 0)
                    {
                        long now = MonoClock.NowUs;
                        if (now - c.NationPwUs < NationPwGapUs) return "Wait a moment before trying again.";
                        c.NationPwUs = now;
                    }
                    n.JoinHash = pw.Length == 0 ? "" : WebAdmin.HashPassword(pw);
                    Log(c.Name + (pw.Length == 0 ? " opened " + key + " to everyone" : " locked " + key + " with a password"));
                    SaveUniverse(); SendNations(null);
                    SendFeedTo(c, pw.Length == 0 ? key + " is open: anyone can join." : key + " is locked: new members need the password.", FeedKind.Nation);
                    return null;
                }
                case NationOp.Rename:
                {
                    string to = (arg ?? "").Trim();
                    if (NationKeyOf(to) == key && to != key) return RenameNation(key, to, c.Name); // a change of case
                    string bad = BadNationName(to) ?? BlockedNationName(to); if (bad != null) return bad;
                    return RenameNation(key, to, c.Name);
                }
                case NationOp.Color: return SetNationColor(key, arg, c.Name);
                case NationOp.Transfer:
                {
                    string who = null;
                    foreach (var m in MembersOf(key)) if (string.Equals(m, (arg ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) who = m;
                    if (who == null) return (arg ?? "") + " is not in " + key + ".";
                    if (string.Equals(who, c.Name, StringComparison.OrdinalIgnoreCase)) return "You already lead " + key + ".";
                    n.Founder = who;
                    Log(c.Name + " handed " + key + " to " + who);
                    SendFeed(who + " now leads " + key, FeedKind.Nation);
                    SaveUniverse(); SendNations(null);
                    return null;
                }
                case NationOp.LetBack:
                {
                    int gone = n.Barred == null ? 0 : n.Barred.RemoveAll(x => string.Equals(x, (arg ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
                    if (gone == 0) return (arg ?? "") + " was not removed from " + key + ".";
                    Log(c.Name + " let " + arg + " back into " + key);
                    SaveUniverse(); SendNations(null);
                    SendFeedTo(c, (arg ?? "").Trim() + " can join " + key + " again.", FeedKind.Nation);
                    return null;
                }
                default: return "Unknown nation action.";
            }
        }

        private static bool IsBarred(Nation n, string player)
        {
            if (n.Barred != null) foreach (var b in n.Barred) if (string.Equals(b, player, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Admin: open a locked nation to everyone (the password itself is never readable, only its hash is kept).</summary>
        public string AdminUnlockNation(string name, string by)
        {
            string key = NationKeyOf(name);
            if (key == null) return "No nation called " + name;
            if (string.IsNullOrEmpty(Universe.Nations[key].JoinHash)) return key + " is not locked.";
            Universe.Nations[key].JoinHash = "";
            Log(by + " opened " + key + " to everyone");
            SaveUniverse(); SendNations(null);
            return null;
        }

        private List<string> MembersOf(string nation)
        {
            var l = new List<string>();
            foreach (var p in Universe.Players) if (string.Equals(p.Value.Nation, nation, StringComparison.OrdinalIgnoreCase)) l.Add(p.Key);
            return l;
        }

        /// <summary>Every reference to nation `from` now names `to` ("" = no nation: grants and finds for it are dropped).
        /// Returns the vessels whose meta changed.</summary>
        private HashSet<Guid> Repoint(string from, string to)
        {
            Func<string, bool> isFrom = s => string.Equals(s, from, StringComparison.OrdinalIgnoreCase);
            foreach (var p in Universe.Players.Values) if (isFrom(p.Nation)) p.Nation = to;
            foreach (var f in Universe.Firsts) if (isFrom(f.Nation)) f.Nation = to;
            var changedIds = new HashSet<Guid>();
            foreach (var kv in _vessels)
            {
                var rec = kv.Value; bool changed = false;
                if (isFrom(rec.Nation)) { rec.Nation = to; changed = true; }
                var rules = new List<AccessRule>();
                foreach (var r0 in rec.Rules)
                {
                    var r = r0;
                    if (r.Kind == 1 && isFrom(r.Name)) { changed = true; if (to.Length == 0) continue; r.Name = to; }
                    // a merge can leave two grants for the target nation: keep the higher one
                    int dup = r.Kind == 1 ? rules.FindIndex(x => x.Kind == 1 && string.Equals(x.Name, r.Name, StringComparison.OrdinalIgnoreCase)) : -1;
                    if (dup >= 0) { if (r.Level > rules[dup].Level) { var x = rules[dup]; x.Level = r.Level; rules[dup] = x; } continue; }
                    rules.Add(r);
                }
                rec.Rules = rules;
                var found = new List<string>();
                foreach (var f in rec.Found)
                {
                    string g = f;
                    if (isFrom(f)) { changed = true; if (to.Length == 0) continue; g = to; }
                    if (!found.Exists(x => string.Equals(x, g, StringComparison.OrdinalIgnoreCase))) found.Add(g);
                }
                rec.Found = found;
                if (changed) { rec.Dirty = true; changedIds.Add(kv.Key); }
            }
            return changedIds;
        }

        /// <summary>For each player in the universe, the vessels they may see now.</summary>
        private Dictionary<int, HashSet<Guid>> VisibleNow()
        {
            var d = new Dictionary<int, HashSet<Guid>>();
            foreach (var c in _conns.Values)
            {
                if (!c.InUniverse) continue;
                var s = new HashSet<Guid>(); foreach (var kv in _vessels) if (Visible(c, kv.Value)) s.Add(kv.Key);
                d[c.Id] = s;
            }
            return d;
        }

        /// <summary>Save and tell everyone: nations, meta of every vessel, board, vessels gained or lost from view, and new
        /// progress for players whose nation changed (`progressNation` members too: a merge adds research).</summary>
        private void AfterNationChange(Dictionary<int, HashSet<Guid>> before, HashSet<Guid> changed, string progressNation, List<string> movedPlayers = null)
        {
            SaveUniverse();
            SendNations(null);
            if (changed != null) foreach (var id in changed) SendMeta(null, id, _vessels[id]);
            SendBoard(null);
            foreach (var o in _conns.Values)
            {
                if (!o.InUniverse) continue;
                HashSet<Guid> saw; before.TryGetValue(o.Id, out saw);
                foreach (var kv in _vessels)
                {
                    bool sees = Visible(o, kv.Value), had = saw != null && saw.Contains(kv.Key);
                    if (sees && !had) { _writer.Reset(); _writer.Put((byte)MsgType.VesselUpdate); Wire.PutVessel(_writer, kv.Value.Blob); o.Peer.Send(_writer, DeliveryMethod.ReliableOrdered); }
                    else if (!sees && had) { _writer.Reset(); _writer.Put((byte)MsgType.VesselRemove); Wire.PutGuid(_writer, kv.Key); o.Peer.Send(_writer, DeliveryMethod.ReliableOrdered); }
                }
                bool moved = false;
                if (movedPlayers != null) foreach (var p in movedPlayers) if (string.Equals(p, o.Name, StringComparison.OrdinalIgnoreCase)) moved = true;
                if (moved || (progressNation != null && string.Equals(NationOf(o.Name), progressNation, StringComparison.OrdinalIgnoreCase))) SendProgress(o);
            }
        }
    }
}
