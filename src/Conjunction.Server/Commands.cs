using System;
using System.Collections.Generic;

namespace Conjunction.Server
{
    /// <summary>
    /// The server's console commands, shared by the console, commands.txt and the web admin. Main thread only.
    /// The command word is matched case-insensitively; arguments keep their case.
    /// </summary>
    public static class Commands
    {
        public const string Help = "Commands: players, vessels, kick <player> [reason], ban <player> [reason], unban <player>, bans, " +
            "nation <player> <nation>, nation-leave <player>, nation-rename <old> > <new>, nation-merge <from> > <into>, nation-color <nation> #rrggbb, nation-delete <nation>, nation-unlock <nation>, remove <n>, backup, repairs, race-reset, wipe-vessels, kerbals, limits, clone <n>, nudge <n>, reset-reference, " +
            "admin-password <new>, identities, rename <player> <new name>, release <player>, mute <player> [minutes] [reason], unmute <player>, chat, notice <text>, stop";

        /// <summary>Run one command line. Returns false for stop / exit / quit (the caller stops the server).</summary>
        public static bool Run(ServerHost host, string line, Action<string> say)
        {
            line = (line ?? "").Trim();
            if (line.Length == 0) return true;
            int sp = line.IndexOf(' ');
            string cmd = (sp < 0 ? line : line.Substring(0, sp)).ToLowerInvariant();
            string rest = sp < 0 ? "" : line.Substring(sp + 1).Trim();
            switch (cmd)
            {
                case "stop": case "exit": case "quit": return false;
                case "players": { int n = 0; foreach (var p in host.DescribePlayers()) { say("  " + p); n++; } say("  " + n + " online"); break; }
                case "reset-reference": host.ResetReference(); break;
                case "limits":
                {
                    // limits.md: what is in force, usage, hits since start and the last 15 events
                    say("  " + host.Limits);
                    foreach (var kv in host.LimitCounts) say("  " + kv.Key + ": " + kv.Value);
                    var ev = host.LimitEvents; for (int i = Math.Max(0, ev.Count - 15); i < ev.Count; i++) say("  " + ev[i].Utc.ToString("HH:mm:ss") + " [" + ev[i].Kind + "] " + ev[i].Player + ": " + ev[i].Text);
                    break;
                }
                case "vessels": { int n = 0; foreach (var v in host.DescribeVessels()) { say("  " + v); n++; } say("  " + n + " vessels"); break; }
                case "nation":
                {
                    // nation <player> <nation>: move a player to an existing nation (names are matched case-insensitively)
                    var parts = rest.Split(new[] { ' ' }, 2);
                    say(parts.Length < 2 ? "  nation <player> <nation>" : "  " + (host.AdminSetPlayerNation(parts[0], parts[1], "console") ?? "moved"));
                    break;
                }
                case "nation-leave": say("  " + (rest.Length == 0 ? "nation-leave <player>" : host.AdminSetPlayerNation(rest, "", "console") ?? "done")); break;
                case "nation-unlock": say("  " + (rest.Length == 0 ? "nation-unlock <nation>" : host.AdminUnlockNation(rest, "console") ?? "done")); break;
                case "nation-delete": say("  " + (rest.Length == 0 ? "nation-delete <nation>" : host.DeleteNation(rest, "console") ?? "deleted")); break;
                case "nation-rename": case "nation-merge":
                {
                    // nation-rename <old> > <new>, nation-merge <from> > <into>: names may hold spaces, so ">" separates them
                    int gt = rest.IndexOf('>');
                    if (gt < 0) { say("  " + cmd + (cmd == "nation-rename" ? " <old name> > <new name>" : " <from> > <into>")); break; }
                    string x = rest.Substring(0, gt).Trim(), y = rest.Substring(gt + 1).Trim();
                    say("  " + ((cmd == "nation-rename" ? host.RenameNation(x, y, "console") : host.MergeNation(x, y, "console")) ?? "done"));
                    break;
                }
                case "nation-color":
                {
                    int sp2 = rest.LastIndexOf(' ');
                    say("  " + (sp2 < 0 ? "nation-color <nation> #rrggbb" : host.SetNationColor(rest.Substring(0, sp2), rest.Substring(sp2 + 1), "console") ?? "done"));
                    break;
                }
                case "kick": case "ban":
                {
                    var parts = rest.Split(new[] { ' ' }, 2);
                    if (parts[0].Length == 0) { say("  " + cmd + " <player> [reason]"); break; }
                    string reason = parts.Length > 1 ? parts[1] : "";
                    say("  " + ((cmd == "kick" ? host.Kick(parts[0], reason) : host.Ban(parts[0], reason)) ?? "done"));
                    break;
                }
                case "mute":
                {
                    // mute <player> [minutes] [reason]: 0 or no minutes = until unmute (or a server restart)
                    var parts = rest.Split(new[] { ' ' }, 3);
                    if (parts[0].Length == 0) { say("  mute <player> [minutes] [reason]"); break; }
                    int min = 0; string reason = "";
                    if (parts.Length > 1 && !int.TryParse(parts[1], out min)) reason = string.Join(" ", parts, 1, parts.Length - 1);
                    else if (parts.Length > 2) reason = parts[2];
                    say("  " + (host.ChatMutePlayer(parts[0], Math.Max(0, min), reason) ?? "muted"));
                    break;
                }
                case "notice": say("  " + (host.AdminNotice(rest) ?? "sent to every player")); break;
                case "unmute": say("  " + (rest.Length == 0 ? "unmute <player>" : host.ChatUnmutePlayer(rest) ?? "unmuted")); break;
                case "chat": { int n = 0; foreach (var l in host.ChatLinesForConsole()) { say("  " + l); n++; } say("  " + n + " lines (memory only, last " + Shared.Chat.RecentKept + ")"); break; }
                case "identities": foreach (var l in host.IdentityLines()) say("  " + l); break;
                case "rename":
                {
                    var parts = rest.Split(new[] { ' ' }, 2);
                    say(parts.Length < 2 ? "  rename <player> <new name>" : "  " + (host.RenameAccount(parts[0], parts[1].Trim()) ?? "renamed"));
                    break;
                }
                case "release": say("  " + (rest.Length == 0 ? "release <player>" : host.ReleaseName(rest) ?? "released: the next player to join with this name takes the account")); break;
                case "unban": say("  " + (rest.Length == 0 ? "unban <player>" : host.Unban(rest) ?? "done")); break;
                case "bans": { int n = 0; foreach (var b in host.BanLines()) { say("  " + b); n++; } say("  " + n + " bans/kicks"); break; }
                case "kerbals": { int n = 0; foreach (var k in host.KerbalLines()) { say("  " + k); n++; } say("  " + n + " astronauts, " + host.KerbalRefusals + " refused reports"); break; }
                case "race-reset": say("  " + host.RaceReset() + " nations reset, board cleared"); break;
                case "backup": say("  " + (host.Backup() ?? "backup FAILED")); break;
                case "repairs": say("  digests " + host.Digests + ", repairs " + host.Repairs); break;
                case "collisions": // server setting VesselCollisions (Key settings): on / off, applied to every player at once
                    if (rest == "on" || rest == "off") { host.Config.VesselCollisions = rest == "on"; host.SaveConfig(); host.LimitsChanged(); }
                    say("  vessel collisions " + (host.Config.VesselCollisions ? "on" : "off (players pass through ships other players fly)")); break;
                case "wipe-vessels": say("  removed " + host.AdminRemoveAll() + " vessels"); break;
                case "admin-password":
                {
                    string why = WebAdmin.SetPassword(host, rest);
                    say("  " + (why ?? "admin password changed; everyone signed in to the web admin is signed out"));
                    break;
                }
                case "clone": case "nudge": case "remove":
                {
                    int number;
                    if (!int.TryParse(rest, out number)) say("Give the number from 'vessels', e.g. " + cmd + " 1");
                    else if (cmd == "clone") host.DebugClone(number);
                    else if (cmd == "nudge") host.DebugNudge(number);
                    else host.AdminRemove(number);
                    break;
                }
                default: say(Help); break;
            }
            return true;
        }
    }
}
