using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>One method per tab of the Conjunction window.</summary>
    public partial class ConjunctionAddon
    {
        // ---------- Connect ----------

        // Dev only (VisibleTabs). No host, port or password on screen: they stay in settings.cfg (security display rule, ui.md).
        private void DrawConnect()
        {
            bool busy = _session.State == SessionState.Connecting;
            UiStyle.Section("Dev connect");
            UiStyle.Hint("Dev connect: uses the server in settings" + (_profile.Length > 0 ? "-" + _profile : "") + ".cfg in " + ClientPaths.Display);
            GUI.enabled = !busy;
            Field("Your name", ref _name, Protocol.MaxNameLength);
            GUI.enabled = true;
            GUILayout.Space(6);
            if (!Requirements.Ok) GUILayout.Label(UiStyle.C(UiStyle.Bad, "Missing required mod(s): " + Requirements.Missing + ". Install them in GameData, then restart KSP."), UiStyle.Banner);
            if (_session.State == SessionState.Refused) GUILayout.Label(UiStyle.C(UiStyle.Bad, UiSafe(_session.StatusText)), UiStyle.Banner);
            if (_host.Trim().Length == 0) UiStyle.Hint("No server set in the settings file.");
            if (busy)
            {
                if (GUILayout.Button("Cancel", GUILayout.Height(28))) _session.Disconnect();
            }
            else
            {
                GUI.enabled = Requirements.Ok && Hashing.IsValidName(_name.Trim()) && _host.Trim().Length > 0;
                if (GUILayout.Button("Connect", GUILayout.Height(28))) Connect();
                GUI.enabled = true;
                if (!Hashing.IsValidName(_name.Trim())) UiStyle.Hint("Pick a name: letters, digits, spaces, - and _.");
            }
        }

        private static void Field(string label, ref string value, int max)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(90));
            value = GUILayout.TextField(value, max);
            GUILayout.EndHorizontal();
        }

        // ---------- Players ----------

        private void DrawPlayers()
        {
            if (InMenu)
            {
                UiStyle.Section(_session.ServerName.Length > 0 ? "Connected to " + UiSafe(_session.ServerName) : "Connected");
                GUI.enabled = !_session.SnapshotPending && !_session.SnapshotReady;
                if (GUILayout.Button(_session.SnapshotPending ? "Loading universe ..." : "Enter universe", GUILayout.Height(30))) _session.RequestEnter();
                GUI.enabled = true;
                if (GUILayout.Button("Disconnect")) _session.Disconnect();
            }

            if (GUILayout.Button(_chatUnread > 0 ? "Chat (" + _chatUnread + " new)" : "Chat  (" + _chatKey + ")")) ToggleChat();
            UiStyle.Section("Players online");
            GUILayout.BeginHorizontal();
            GUILayout.Label(UiStyle.C(UiStyle.Dim, "Name"), UiStyle.Cell, GUILayout.Width(130));
            GUILayout.Label(UiStyle.C(UiStyle.Dim, "Nation"), UiStyle.Cell, GUILayout.Width(110));
            GUILayout.Label(UiStyle.C(UiStyle.Dim, "Where"), UiStyle.Cell, GUILayout.Width(80));
            GUILayout.Label(UiStyle.C(UiStyle.Dim, "Time"), UiStyle.Cell, GUILayout.Width(100));
            GUILayout.EndHorizontal();

            bool inGame = HighLogic.CurrentGame != null && _universe.Active;
            foreach (var p in _session.Players.Values)
            {
                bool me = p.Id == _session.MyId;
                string nation = _session.NationOfPlayer(p.Name);
                double gap = inGame && !me && p.UT > 0 ? p.UT - Planetarium.GetUniversalTime() : 0;
                GUILayout.BeginHorizontal();
                GUILayout.Label((me ? UiStyle.B(p.Name) + UiStyle.C(UiStyle.Dim, " (you)") : p.Name), UiStyle.Cell, GUILayout.Width(130));
                GUILayout.Label(nation.Length > 0 ? NationView.Tag(nation) : UiStyle.C(UiStyle.Dim, "none yet"), UiStyle.Cell, GUILayout.Width(110));
                GUILayout.Label(SceneName(p.Scene), UiStyle.Cell, GUILayout.Width(80));
                GUILayout.Label(GapText(me, gap), UiStyle.Cell, GUILayout.Width(100));
                GUILayout.FlexibleSpace();
                if (!me && gap > Ghosts.GroupGapS && GUILayout.Button("Sync", GUILayout.Width(56)))
                {
                    int pid = p.Id; string who = p.Name;
                    Confirm("Sync to " + who, "Jump forward " + KSPUtil.PrintTime(gap, 3, false) + " to " + who + "'s time?\n\nTheir vessels stop being ghosts and you can meet them. Time only moves forward: you cannot come back.",
                        "Jump forward", () => ScreenMessages.PostScreenMessage("Conjunction: " + UiSafe(_universe.SyncTo(pid)), 5f, ScreenMessageStyle.UPPER_CENTER));
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.Space(6);
            UiStyle.Hint("Players more than 2 minutes ahead of you show as \"ahead\"; their changed vessels are ghosts for you until you Sync. Players behind you see yours as ghosts.");
        }

        private static string GapText(bool me, double gap)
        {
            if (me) return UiStyle.C(UiStyle.Dim, "—");
            if (Math.Abs(gap) <= Ghosts.GroupGapS) return UiStyle.C(UiStyle.Good, "same time");
            string t = KSPUtil.PrintTime(Math.Abs(gap), 2, false);
            return gap > 0 ? UiStyle.C(UiStyle.Warn, t + " ahead") : UiStyle.C(UiStyle.Dim, t + " behind");
        }

        private static string SceneName(string scene)
        {
            switch (scene)
            {
                case "MAINMENU": return "Main menu";
                case "SPACECENTER": return "KSC";
                case "EDITOR": return "Editor";
                case "FLIGHT": return "Flight";
                case "TRACKSTATION": return "Tracking";
                default: return scene ?? "";
            }
        }

        // ---------- Vessel ----------

        private static readonly Access[] Levels = { Access.None, Access.Track, Access.Interact, Access.Fly };
        private static string LevelName(Access a)
        {
            switch (a)
            {
                case Access.None: return "Hidden";
                case Access.Track: return "Can see";
                case Access.Interact: return "Dock / board";
                case Access.Fly: return "Can fly";
                default: return "Manage";
            }
        }

        private void DrawVessel()
        {
            var v = SelectedVessel();
            if (v == null) { UiStyle.Hint("Select a vessel."); return; }
            VesselMetaInfo meta;
            bool known = _session.VesselMeta.TryGetValue(v.id, out meta);
            UiStyle.Section(v.GetDisplayName());
            if (!known) { UiStyle.Hint("Not on the server yet (just launched). You own it."); return; }
            string nation = meta.Nation ?? "";
            GUILayout.Label("Owner: " + UiStyle.B(meta.Owner) + (nation.Length > 0 ? "   Nation: " + NationView.Tag(nation) : ""));
            bool mine = string.Equals(meta.Owner, _session.MyName, StringComparison.OrdinalIgnoreCase);
            if (!mine)
            {
                GUILayout.Label("Your access: " + UiStyle.B(LevelName(_session.MyAccess(v.id))));
                UiStyle.Hint("Only the owner can change who may use this vessel.");
                return;
            }

            UiStyle.Section("Who may use it");
            UiStyle.Hint("Hidden: not shown (found anyway within 2.5 km).  Can see: tracked on the map.  Dock / board: dock, board, transfer crew.  Can fly: take the controls.  A nation row overrides Everyone.");
            var rules = meta.Rules ?? new List<AccessRule>();
            AccessRow(v.id, rules, 0, "", "Everyone");
            foreach (var n in _session.Nations.Values) AccessRow(v.id, rules, 1, n.Name, NationView.Tag(n.Name));
        }

        private void AccessRow(Guid id, List<AccessRule> rules, byte kind, string name, string label)
        {
            int at = rules.FindIndex(r => r.Kind == kind && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, UiStyle.Cell, GUILayout.Width(120));
            if (kind != 0 && GUILayout.Toggle(at < 0, "default", UiStyle.Tab, GUILayout.Width(64)) && at >= 0) SetRule(id, rules, at, kind, name, null);
            foreach (var lv in Levels)
            {
                bool on = at >= 0 && rules[at].Level == lv;
                if (GUILayout.Toggle(on, LevelName(lv), on ? UiStyle.TabOn : UiStyle.Tab) && !on) SetRule(id, rules, at, kind, name, lv);
            }
            GUILayout.EndHorizontal();
        }

        private void SetRule(Guid id, List<AccessRule> rules, int at, byte kind, string name, Access? level)
        {
            var next = new List<AccessRule>(rules);
            if (level == null) { if (at >= 0) next.RemoveAt(at); }
            else if (at >= 0) next[at] = new AccessRule { Kind = kind, Name = name, Level = level.Value };
            else next.Add(new AccessRule { Kind = kind, Name = name, Level = level.Value });
            _session.SendVesselRules(id, next);
        }

        // ---------- Nation ----------

        private string _newNation = ""; private int _newColor;
        private void DrawNation()
        {
            string mine = _session.MyNation;
            if (mine.Length > 0)
            {
                NationInfo n; _session.Nations.TryGetValue(mine, out n);
                UiStyle.Section(NationView.Tag(mine));
                if (n != null) GUILayout.Label("Founded by " + n.Founder);
                var members = new List<string>();
                foreach (var kv in _session.PlayerNations) if (string.Equals(kv.Value, mine, StringComparison.OrdinalIgnoreCase)) members.Add(Online(kv.Key) ? UiStyle.C(UiStyle.Good, kv.Key) : kv.Key);
                GUILayout.Label("Members: " + string.Join(", ", members.ToArray()), UiStyle.Small);
                int firsts = 0; foreach (var f in _session.Board) if (string.Equals(f.Nation, mine, StringComparison.OrdinalIgnoreCase)) firsts++;
                GUILayout.Label("Space-race firsts: " + firsts + " of " + _session.Board.Count);
                UiStyle.Section("Other nations");
                foreach (var o in _session.Nations.Values) if (!string.Equals(o.Name, mine, StringComparison.OrdinalIgnoreCase)) GUILayout.Label("  " + NationView.Tag(o.Name) + UiStyle.C(UiStyle.Dim, "  founded by " + o.Founder));
                return;
            }

            GUILayout.Label(UiStyle.C(UiStyle.Warn, "Choose your nation. This is permanent: you cannot change it later."), UiStyle.Banner);
            if (_session.Nations.Count > 0)
            {
                UiStyle.Section("Join a nation");
                foreach (var n in _session.Nations.Values)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(NationView.Tag(n.Name) + UiStyle.C(UiStyle.Dim, "  founded by " + n.Founder), UiStyle.Cell);
                    GUILayout.FlexibleSpace();
                    string nm = n.Name;
                    if (GUILayout.Button("Join", GUILayout.Width(60)))
                        Confirm("Join " + nm, "Join " + nm + "? You share its career, funds and science, and you cannot change nation later.", "Join", () => _session.SendNationJoin(nm, "", ""));
                    GUILayout.EndHorizontal();
                }
            }
            UiStyle.Section("Found a new nation");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Name", GUILayout.Width(50));
            _newNation = GUILayout.TextField(_newNation, Protocol.MaxNameLength);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Colour", GUILayout.Width(50));
            var pal = NationInfo.Palette;
            for (int i = 0; i < pal.Length; i++)
                if (GUILayout.Toggle(_newColor == i, UiStyle.C(pal[i], "■"), UiStyle.Swatch, GUILayout.Width(30), GUILayout.Height(26))) _newColor = i;
            GUILayout.EndHorizontal();
            string name = _newNation.Trim(); string col = pal[_newColor % pal.Length];
            GUI.enabled = Hashing.IsValidName(name) && !_session.Nations.ContainsKey(name);
            if (GUILayout.Button("Found " + (name.Length > 0 ? UiStyle.C(col, name) : "nation"), GUILayout.Height(26)))
                Confirm("Found " + name, "Found the nation " + name + "? You join it, and you cannot change nation later.", "Found", () => _session.SendNationJoin(name, col, ""));
            GUI.enabled = true;
        }

        private bool Online(string name) { foreach (var p in _session.Players.Values) if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return true; return false; }

        // ---------- Race ----------

        private bool _raceMine;
        private void DrawRace()
        {
            UiStyle.Section("Space race — firsts (" + _session.Board.Count + ")");
            if (_session.MyNation.Length > 0)
            {
                GUILayout.BeginHorizontal();
                _raceMine = GUILayout.Toggle(_raceMine, "Only my nation");
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
            if (_session.Board.Count == 0) { UiStyle.Hint("No firsts yet. The first nation to reach a milestone (first launch, first orbit, first Mun landing ...) takes it."); return; }
            // grouped by body, in the order the firsts were taken
            var groups = new List<string>(); var byBody = new Dictionary<string, List<RaceFirst>>();
            foreach (var f in _session.Board)
            {
                if (_raceMine && !string.Equals(f.Nation, _session.MyNation, StringComparison.OrdinalIgnoreCase)) continue;
                int i = f.Path.IndexOf('/'); string body = i > 0 ? f.Path.Substring(0, i) : "General";
                if (!byBody.ContainsKey(body)) { byBody[body] = new List<RaceFirst>(); groups.Add(body); }
                byBody[body].Add(f);
            }
            foreach (var g in groups)
            {
                GUILayout.Label(UiStyle.B(g), UiStyle.Cell);
                foreach (var f in byBody[g])
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("   " + RaceFirst.Title(f.Path), UiStyle.Cell, GUILayout.Width(230));
                    GUILayout.Label(f.Nation.Length > 0 ? NationView.Tag(f.Nation) : "-", UiStyle.Cell, GUILayout.Width(110));
                    GUILayout.Label(UiStyle.C(UiStyle.Dim, f.Player), UiStyle.Cell);
                    GUILayout.EndHorizontal();
                }
            }
        }

        // ---------- Mods ----------

        private void DrawMods()
        {
            UiStyle.Section("Required by Conjunction");
            GUILayout.Label((Requirements.HasHarmony ? UiStyle.C(UiStyle.Good, "✓") : UiStyle.C(UiStyle.Bad, "✗")) + "  Harmony (000_Harmony)");
            GUILayout.Label((Requirements.HasModuleManager ? UiStyle.C(UiStyle.Good, "✓") : UiStyle.C(UiStyle.Bad, "✗")) + "  ModuleManager");
            if (!Requirements.Ok) UiStyle.Hint("Install the missing mod(s) in GameData and restart KSP. Conjunction will not connect without them.");
            UiStyle.Section("This install");
            var dlc = new List<string>();
            if (Expansions.ExpansionsLoader.IsExpansionInstalled("MakingHistory")) dlc.Add("Making History");
            if (Expansions.ExpansionsLoader.IsExpansionInstalled("Serenity")) dlc.Add("Breaking Ground");
            GUILayout.Label("KSP " + Versioning.GetVersionString() + "   DLC: " + (dlc.Count > 0 ? string.Join(", ", dlc.ToArray()) : "none"));
            if (_install != null) GUILayout.Label(_install.PartCount + " parts   fingerprint " + _install.PartsHash.Substring(0, 12), UiStyle.Small);
            UiStyle.Hint("The server checks that your parts match its own when you join. Per-mod checks (verified, unverified, newer than verified, blocked) will show here with mod sync.");
        }

        // ---------- Log ----------

        private void DrawLog()
        {
            if (_session.Feed.Count != _logSeen) { _logSeen = _session.Feed.Count; _scroll.y = float.MaxValue; }
            if (_session.Feed.Count == 0) UiStyle.Hint("Joins, syncs and space-race firsts appear here.");
            for (int i = 0; i < _session.Feed.Count; i++) GUILayout.Label(UiSafe(_session.Feed[i]), UiStyle.Small);
            GUILayout.Space(8);
            DrawReportIssue();
        }

        // ---------- Options ----------

        private void DrawOptions()
        {
            UiStyle.Section("Window");
            GUILayout.BeginHorizontal();
            GUILayout.Label("Size " + (_scaleMul * 100).ToString("F0") + "%   (follows the game's UI scale)", GUILayout.Width(300));
            if (GUILayout.Button("−", GUILayout.Width(30))) { _scaleMul = Mathf.Max(0.7f, _scaleMul - 0.1f); SaveUi(); }
            if (GUILayout.Button("+", GUILayout.Width(30))) { _scaleMul = Mathf.Min(1.6f, _scaleMul + 0.1f); SaveUi(); }
            GUILayout.EndHorizontal();
            bool s = GUILayout.Toggle(_showStrip, " Status strip at the top of the screen (connection, close approach)");
            bool d = GUILayout.Toggle(_showDiag, " Diagnostics tab (for testing)");
            if (s != _showStrip || d != _showDiag) { _showStrip = s; _showDiag = d; SaveUi(); }
            UiStyle.Hint("F8 or the toolbar button opens and closes this window.");
            // 16: identity (IdentityPanel shows nothing sensitive: short fingerprint, no paths; files only via Open folder).
            if (_identity != null)
            {
                UiStyle.Section("Your identity");
                _identity.DrawReminder();
                _identity.Draw(_session.State == SessionState.Connected || _session.State == SessionState.Connecting);
                if (_session.ServerFingerprint.Length > 0 && _session.State == SessionState.Connected)
                    GUILayout.Label("Server identity: " + _session.ServerFingerprint, UiStyle.Small);
                if (_session.ServerKeyChanged && GUILayout.Button("Forget this server's key (only if the host says they reinstalled)"))
                {
                    int p; if (int.TryParse(_port, out p) && _knownServers != null) _knownServers.Forget(_host.Trim(), p);
                }
            }
            DrawPrivacy();
            if (_session.State == SessionState.Connected && !InMenu)
            {
                UiStyle.Section("Connection");
                if (GUILayout.Button("Disconnect")) Confirm("Disconnect", "Leave the server? Nothing you do after this is saved to the shared universe.", "Disconnect", () => _session.Disconnect());
            }
        }

        // ---------- Diagnostics ----------

        private void DrawDiagnostics()
        {
            var c = _session.Clock;
            UiStyle.Section("Clock");
            GUILayout.Label((c.Synced ? "synced" : "syncing") + "   rtt " + (c.BestRttUs / 1000.0).ToString("F1") + " ms   noise " + (c.SpreadUs / 1000.0).ToString("F1") + " ms   n=" + c.SampleCount, UiStyle.Small);
            UiStyle.Section("Simulator ranking");
            foreach (var p in _session.Players.Values) GUILayout.Label(UiSafe(p.Name) + "   rank " + (p.SimRank == int.MaxValue ? "-" : p.SimRank.ToString()) + "   perf " + p.Perf.ToString("F1") + "   ping " + p.PingMs + " ms", UiStyle.Small);
            UiStyle.Section("Bubble");
            if (_universe.Bubble.OverlayLines.Count == 0) UiStyle.Hint("No other vessels in physics range.");
            foreach (var line in _universe.Bubble.OverlayLines) GUILayout.Label(UiSafe(line), UiStyle.Small);
            if (_universe.Active) GUILayout.Label("UT " + Planetarium.GetUniversalTime().ToString("F0") + "   vessels " + (FlightGlobals.fetch != null ? FlightGlobals.Vessels.Count : 0), UiStyle.Small);
        }
    }
}
