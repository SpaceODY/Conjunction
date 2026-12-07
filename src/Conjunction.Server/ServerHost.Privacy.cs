using System;
using System.Collections.Generic;
using Conjunction.Shared;

namespace Conjunction.Server
{
    /// <summary>
    /// "Forget player" (webadmin.md, Privacy): on request the host removes one player's personal data from the live server:
    /// the player record (name, identity check value and key, last address, machine fingerprint, progress), and the name
    /// wherever the universe still holds it. Their vessels and astronauts stay in the game but belong to nobody who can
    /// claim them, so a newcomer taking the free name inherits nothing. Opt-in diagnostics they sent are deleted too.
    /// Bans, logs and backups are not edited (the page says so).
    /// </summary>
    public partial class ServerHost
    {
        /// <summary>Owner of whatever a forgotten player left behind. Not a valid player name, so nobody can ever claim it.</summary>
        public const string ForgottenOwner = "(former player)";

        /// <summary>Main thread. Null on success, else why not.</summary>
        public string ForgetPlayer(string name, string by)
        {
            name = (name ?? "").Trim();
            KnownPlayer k;
            if (name.Length == 0 || !Universe.Players.TryGetValue(name, out k)) return "No player called " + Clip(name) + " is known here";
            if (OnlineByName(name) != null) return name + " is online. Kick them first, then forget them";
            string real = name; foreach (var key in Universe.Players.Keys) if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) { real = key; break; }
            Universe.Players.Remove(real);
            int diag = DeleteDiagnostics(k.PublicKey); // opt-in diagnostics filed under their key

            int vessels = 0, kerbals = 0;
            string finder = "~" + real;
            foreach (var kv in _vessels)
            {
                var rec = kv.Value; bool changed = false;
                if (string.Equals(rec.Owner, real, StringComparison.OrdinalIgnoreCase)) { rec.Owner = ForgottenOwner; changed = true; vessels++; }
                if (rec.Rules.RemoveAll(r => r.Kind == 2 && string.Equals(r.Name, real, StringComparison.OrdinalIgnoreCase)) > 0) changed = true;
                if (rec.Found.RemoveAll(f => string.Equals(f, finder, StringComparison.OrdinalIgnoreCase)) > 0) changed = true;
                if (changed) { rec.Dirty = true; SendMeta(null, kv.Key, rec); }
            }
            foreach (var kr in Universe.Kerbals.Values)
                if (string.Equals(kr.Owner, real, StringComparison.OrdinalIgnoreCase)) { kr.Owner = ForgottenOwner; kerbals++; }
            foreach (var n in Universe.Nations.Values)
            {
                if (string.Equals(n.Founder, real, StringComparison.OrdinalIgnoreCase)) n.Founder = ForgottenOwner;
                n.Barred?.RemoveAll(b => string.Equals(b, real, StringComparison.OrdinalIgnoreCase));
            }
            foreach (var f in Universe.Firsts)
                if (string.Equals(f.Player, real, StringComparison.OrdinalIgnoreCase)) f.Player = ForgottenOwner;
            SaveUniverse();
            Log(by + " forgot a player's personal data (" + vessels + " vessel(s) and " + kerbals + " astronaut(s) kept, now owned by nobody" + (diag > 0 ? "; " + diag + " diagnostics file(s) deleted" : "") + ")");
            return null;
        }
    }
}
