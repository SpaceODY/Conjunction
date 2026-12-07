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
            if (_session.MyNation.Length == 0 && GUILayout.Button(UiStyle.C(UiStyle.Warn, "Choose your nation ..."), GUILayout.Height(26))) NationChoice.Open();
            UiStyle.Section("Players online");
            GUILayout.BeginHorizontal();
            GUILayout.Label(UiStyle.C(UiStyle.Dim, "Name"), UiStyle.Cell, GUILayout.Width(120));
            GUILayout.Label(UiStyle.C(UiStyle.Dim, "Nation"), UiStyle.Cell, GUILayout.Width(105));
            GUILayout.Label(UiStyle.C(UiStyle.Dim, "Where"), UiStyle.Cell, GUILayout.Width(70));
            GUILayout.Label(UiStyle.C(UiStyle.Dim, "Time"), UiStyle.Cell, GUILayout.MinWidth(100), GUILayout.ExpandWidth(true));
            GUILayout.Label(UiStyle.C(UiStyle.Dim, "Ping"), UiStyle.Cell, GUILayout.Width(50));
            GUILayout.EndHorizontal();

            bool inGame = HighLogic.CurrentGame != null && _universe.Active;
            foreach (var p in _session.Players.Values)
            {
                bool me = p.Id == _session.MyId;
                string nation = _session.NationOfPlayer(p.Name);
                double gap = inGame && !me && p.UT > 0 ? p.UT - Planetarium.GetUniversalTime() : 0;
                GUILayout.BeginHorizontal();
                GUILayout.Label((me ? UiStyle.B(p.Name) + UiStyle.C(UiStyle.Dim, " (you)") : p.Name), UiStyle.Cell, GUILayout.Width(120));
                GUILayout.Label(nation.Length > 0 ? NationView.Tag(nation) : UiStyle.C(UiStyle.Dim, "none yet"), UiStyle.Cell, GUILayout.Width(105));
                GUILayout.Label(SceneName(p.Scene), UiStyle.Cell, GUILayout.Width(70));
                GUILayout.Label(GapText(me, gap), UiStyle.Cell, GUILayout.MinWidth(100), GUILayout.ExpandWidth(true));
                int ms = me ? _session.PingMs : p.PingMs;
                GUILayout.Label(UiStyle.C(ms > PoorPingMs ? UiStyle.Warn : UiStyle.Dim, ms + " ms"), UiStyle.Cell, GUILayout.Width(50));
                GUILayout.EndHorizontal();
            }
            GUILayout.Space(6);
            UiStyle.Hint("Players more than 2 minutes ahead of you show as \"ahead\"; their changed vessels are ghosts for you until you Sync (the button beside the time-warp arrows). Players behind you see yours as ghosts. Your nation: the Nation tab.");
        }

        // ---------- Nation ----------

        // The same nation controls as the Administration building panel, here so they work in sandbox and science too
        // (those modes have no Administration building) and in flight or the Tracking Station.
        private void DrawNation()
        {
            string mine = _session.MyNation;
            if (mine.Length == 0)
            {
                string removedFrom = NationChoice.RemovedFrom();
                if (removedFrom != null) UiStyle.Hint("The founder of " + removedFrom + " removed you from it.");
                UiStyle.Section("You have not chosen a nation yet");
                UiStyle.Hint("Found your own or join one. " + NationChoice.Shares() + " The choice is permanent.");
                if (GUILayout.Button(UiStyle.C(UiStyle.Warn, "Choose your nation ..."), GUILayout.Height(28))) ChooseNation();
            }
            else
            {
                NationInfo n; _session.Nations.TryGetValue(mine, out n);
                UiStyle.Section(UiStyle.B(NationView.Tag(mine)));
                if (n != null)
                {
                    GUILayout.Label(UiStyle.C(UiStyle.Dim, "Founded by ") + UiSafe(n.Founder), UiStyle.SmallLine);
                    GUILayout.Label(n.Locked ? "Locked" + UiStyle.C(UiStyle.Dim, ": joining needs the founder's password") : "Open" + UiStyle.C(UiStyle.Dim, ": anyone can join"), UiStyle.SmallLine);
                }
                GUILayout.Label(UiStyle.C(UiStyle.Dim, "Space race: ") + Firsts(mine) + " of " + _session.Board.Count + " firsts taken", UiStyle.SmallLine);
                if (NationManage.IsFounder && GUILayout.Button("Manage my nation ...", GUILayout.Height(28))) ManageNation();
                UiStyle.Section("Members");
                foreach (var m in NationMembers(mine))
                    GUILayout.Label("  " + UiSafe(m) + (n != null && string.Equals(n.Founder, m, StringComparison.OrdinalIgnoreCase) ? UiStyle.C(UiStyle.Dim, "  founder") : "")
                        + (IsOnline(m) ? UiStyle.C(UiStyle.Dim, "  online") : ""), UiStyle.SmallLine);
            }
            UiStyle.Section(mine.Length > 0 ? "Other nations" : "Nations");
            int others = 0;
            foreach (var o in _session.Nations.Values)
            {
                if (string.Equals(o.Name, mine, StringComparison.OrdinalIgnoreCase)) continue;
                others++;
                int c = NationMembers(o.Name).Count;
                GUILayout.Label("  " + NationView.Tag(o.Name) + UiStyle.C(UiStyle.Dim, "  " + c + (c == 1 ? " member" : " members") + (o.Locked ? ", password" : "")), UiStyle.SmallLine);
            }
            if (others == 0) UiStyle.Hint("  none yet");
        }

        // The Nation tab's buttons (also what the harness calls: `conjui call ChooseNation` / `ManageNation`).
        private void ChooseNation() { NationChoice.Open(); }
        private void ManageNation() { NationManage.Open(); }

        private List<string> NationMembers(string nation)
        {
            var l = new List<string>();
            foreach (var kv in _session.PlayerNations) if (string.Equals(kv.Value, nation, StringComparison.OrdinalIgnoreCase)) l.Add(kv.Key);
            l.Sort(StringComparer.OrdinalIgnoreCase);
            return l;
        }

        private bool IsOnline(string name)
        {
            foreach (var p in _session.Players.Values) if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private int Firsts(string nation)
        {
            int c = 0;
            foreach (var f in _session.Board) if (string.Equals(f.Nation, nation, StringComparison.OrdinalIgnoreCase)) c++;
            return c;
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
            if (InMenu) DrawReportIssue(); // in game it is in KSP's Esc menu (EscReport)
            else UiStyle.Hint("Report an issue: Esc menu → Report an Issue...");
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
            bool s = GUILayout.Toggle(_showStrip, " Status strip at the top of the screen (poor connection, close approach)");
            bool ap = GUILayout.Toggle(_alwaysPing, " Always show ping in flight (otherwise only when the connection is poor)");
            bool d = GUILayout.Toggle(_showDiag, " Diagnostics tab (for testing)");
            bool tr = GUILayout.Toggle(Trace.On, " Detailed trace for bug reports (who simulates each ship, positions, jumps; added to Report an issue)");
            if (s != _showStrip || ap != _alwaysPing || d != _showDiag || tr != Trace.On) { _showStrip = s; _alwaysPing = ap; _showDiag = d; if (tr != Trace.On) { Trace.On = tr; Trace.Reset(); } SaveUi(); }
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
            DrawDiagnosticsOption();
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
