using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Opt-in diagnostics (Shared/Diagnostics.cs, diagnostics.md, PRIVACY.md). Off until the player says yes. Asked once, the
    /// first time they are connected to one of SpaceODY's official servers (key verified in the key exchange, on the signed
    /// list the launcher left in PluginData). While on and connected to such a server: every few minutes, Conjunction's own
    /// new KSP.log lines and the new detailed-trace lines, scrubbed here like "Report an issue" (names, addresses, paths,
    /// passwords), are sent; the server scrubs again. Any other server: nothing is ever sent. Options → Privacy: turn it
    /// off, and delete what was sent (done at once when connected to the official server, else queued for the next join).
    /// ui.cfg: sendDiagnostics (0 not asked, 1 yes, 2 no), diagDeletePending.
    /// </summary>
    public partial class ConjunctionAddon
    {
        private int _diagChoice;
        private bool _diagDeletePending, _diagAskedThisRun, _diagServerOff, _diagWasEligible;
        private OfficialServers.List _diagList; private float _diagListAt = -1000f;
        private float _diagNextSend; private int _diagReplySeen, _diagUploads;
        private long _diagLogPos, _diagTraceSeq;
        private string _diagStatus = "";
        /// <summary>Dev tests only, set by reflection (KerbalHarness `conjui set _diagTestSigner <key>`): read the official list with
        /// this throwaway signer instead of SpaceODY's keys. Empty in every real game; logged loudly when used.</summary>
        private string _diagTestSigner = "";
        // The test signer counts only with the dev-only KerbalHarness loaded, which no release ships (publish rules).
        private static bool HarnessLoaded()
        {
            foreach (var a in AssemblyLoader.loadedAssemblies) if (a != null && a.name == "KerbalHarness") return true;
            return false;
        }

        private bool DiagEligible()
        {
            if (_session.State != SessionState.Connected || !_session.DiagSpoken || _session.ServerKey == null) return false;
            if (Time.realtimeSinceStartup - _diagListAt > 600f)
            {
                _diagListAt = Time.realtimeSinceStartup;
                try { string p = Diagnostics.OfficialFileIn(KSPUtil.ApplicationRootPath); string[] signers = null;
                      if (_diagTestSigner.Length > 0 && HarnessLoaded()) { signers = new[] { _diagTestSigner }; Debug.LogWarning("[Conjunction] Diagnostics: TEST signer in use (dev test only)"); }
                      _diagList = File.Exists(p) ? Diagnostics.ReadOfficial(File.ReadAllText(p), LaunchTicket.NowUnix(), signers) : null; }
                catch (Exception) { _diagList = null; }
            }
            return Diagnostics.MaySendTo(_session.ServerKey, _diagList, LaunchTicket.NowUnix());
        }

        /// <summary>Every frame from Update (guarded).</summary>
        private void DiagUpdate()
        {
            bool ok = DiagEligible();
            if (ok != _diagWasEligible)
            {
                _diagWasEligible = ok; _diagServerOff = false; _diagReplySeen = _session.DiagReplies;
                _diagNextSend = Time.realtimeSinceStartup + 60f; // the first batch a minute after joining
                if (ok && _diagDeletePending) _session.SendDiagDelete();
                if (ok && _diagChoice == 0 && !_diagAskedThisRun && !ClientPaths.DataDeleted) { _diagAskedThisRun = true; AskDiagnostics(); }
            }
            Trace.ForDiagnostics = ok && _diagChoice == 1;
            if (!ok) return;

            if (_session.DiagReplies != _diagReplySeen)
            {
                _diagReplySeen = _session.DiagReplies;
                var r = _session.DiagLast; long v = _session.DiagValue;
                _diagStatus = Diagnostics.ResultText(r, v);
                if (r == DiagResult.Deleted) { _diagDeletePending = false; SaveUi(); Say.Show(_diagStatus, 6f); }
                else if (r == DiagResult.Off) _diagServerOff = true;
                else if (r == DiagResult.Limited) _diagNextSend = Time.realtimeSinceStartup + Mathf.Clamp(v, 30, 86400);
                if (r != DiagResult.Stored) Debug.Log("[Conjunction] " + _diagStatus);
            }

            if (_diagChoice != 1 || _diagServerOff || Time.realtimeSinceStartup < _diagNextSend) return;
            _diagNextSend = Time.realtimeSinceStartup + Diagnostics.ClientSendEverySeconds;
            SendDiagnosticsNow();
        }

        private void SendDiagnosticsNow()
        {
            var secrets = Secrets();
            string head = "Conjunction " + Protocol.ModVersion + " (protocol " + _session.Negotiated + "), KSP " + Versioning.GetVersionString() + ", upload " + (++_diagUploads) + " this run";
            var log = Diagnostics.OwnLines(NewKspLogLines(), Diagnostics.ClientMaxLinesPerUpload);
            if (log.Count > 0) SendDiagPart(Diagnostics.KindLog, head, log, secrets);
            Trace.Flush();
            var tr = Trace.Since(ref _diagTraceSeq);
            if (tr.Count > Diagnostics.ClientMaxLinesPerUpload) tr.RemoveRange(0, tr.Count - Diagnostics.ClientMaxLinesPerUpload);
            if (tr.Count > 0) SendDiagPart(Diagnostics.KindTrace, head, tr, secrets);
        }

        // Newest lines that fit one upload; scrubbed before packing.
        private void SendDiagPart(string kind, string head, List<string> lines, List<KeyValuePair<string, string>> secrets)
        {
            int from = 0;
            while (from < lines.Count)
            {
                string text = IssueReport.Scrub(head + "\n" + string.Join("\n", lines.GetRange(from, lines.Count - from).ToArray()), secrets);
                byte[] packed = text.Length <= Diagnostics.MaxText ? Diagnostics.Pack(text) : null;
                if (packed != null && packed.Length <= Diagnostics.MaxCompressed) { if (_session.SendDiag(kind, packed)) KeepSentCopy(kind, text); return; }
                from += Math.Max(1, (lines.Count - from) / 2); // too big: keep the newer half
            }
        }

        // Forum add-on rules: the player can review what was sent. A copy of each upload, exactly as sent, in reports/
        // (deleted with "Also delete my issue reports"); the newest 2 MB plus one older file.
        private static void KeepSentCopy(string kind, string text)
        {
            if (ClientPaths.DataDeleted) return;
            try
            {
                string dir = ClientPaths.File("reports"); Directory.CreateDirectory(dir);
                string p = Path.Combine(dir, SentFile), old = p + ".old";
                var fi = new FileInfo(p);
                if (fi.Exists && fi.Length > 2L * 1024 * 1024) { if (File.Exists(old)) File.Delete(old); File.Move(p, old); }
                File.AppendAllText(p, "===== " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + " UTC, " + kind + " =====\n" + text + "\n");
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Could not keep a copy of the diagnostics sent: " + e.Message); }
        }
        private const string SentFile = "diagnostics-sent.log";

        // KSP.log lines written since the last call (the file starts over each run). KSP keeps it open: read it shared.
        private List<string> NewKspLogLines()
        {
            var lines = new List<string>();
            try
            {
                string path = Path.Combine(KSPUtil.ApplicationRootPath, "KSP.log");
                if (!File.Exists(path)) return lines;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    if (_diagLogPos > len) _diagLogPos = 0;
                    if (len - _diagLogPos > 8L * 1024 * 1024) _diagLogPos = len - 8L * 1024 * 1024;
                    fs.Seek(_diagLogPos, SeekOrigin.Begin);
                    var buf = new byte[len - _diagLogPos]; int got = 0, n;
                    while (got < buf.Length && (n = fs.Read(buf, got, buf.Length - got)) > 0) got += n;
                    int end = Array.LastIndexOf(buf, (byte)'\n', Math.Max(0, got - 1));
                    if (got == 0 || end < 0) return lines;
                    _diagLogPos += end + 1;
                    foreach (var l in Encoding.UTF8.GetString(buf, 0, end).Split('\n')) lines.Add(l.TrimEnd('\r'));
                }
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Diagnostics could not read KSP.log: " + e.Message); }
            return lines;
        }

        private const string DiagWhat = "Conjunction's own lines from KSP.log and its detailed trace (ship positions, who simulates each ship, connection numbers), "
            + "with names, addresses, paths and passwords removed on your PC. No other mods' logs, no full KSP.log, no saves, no hardware details.";

        private void AskDiagnostics()
        {
            PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new MultiOptionDialog("ConjunctionDiagnostics",
                    "You are on SpaceODY's official server. Would you like to help fix bugs by sending diagnostics while you play here?\n\n"
                    + "What is sent: " + DiagWhat + "\n\n"
                    + "Only to SpaceODY's official servers, never to other servers. Kept for " + Diagnostics.RetentionDays + " days, then deleted. "
                    + "Turn it off or delete what was sent at any time under Options, Privacy and your data. Nothing is sent unless you say yes.",
                    "Conjunction: help fix bugs?", HighLogic.UISkin, 420f,
                    new DialogGUIButton("Yes, send diagnostics", () => SetDiagChoice(1), true),
                    new DialogGUIButton("No thanks", () => SetDiagChoice(2), true)),
                false, HighLogic.UISkin);
        }

        private void SetDiagChoice(int c)
        {
            _diagChoice = c; SaveUi();
            Debug.Log("[Conjunction] Diagnostics " + (c == 1 ? "turned on" : "turned off") + " by the player");
            if (c == 1) _diagNextSend = Time.realtimeSinceStartup + 10f;
        }

        /// <summary>Options → Privacy and your data.</summary>
        private void DrawDiagnosticsOption()
        {
            GUILayout.Space(6);
            UiStyle.Section("Diagnostics for SpaceODY (optional)");
            bool on = _diagChoice == 1;
            bool t = GUILayout.Toggle(on, " Send diagnostics while I play on SpaceODY's official server");
            if (t != on)
            {
                if (t) SetDiagChoice(1);
                else PopupDialog.SpawnPopupDialog(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                    new MultiOptionDialog("ConjunctionDiagnosticsOff", "Stop sending diagnostics? You can also delete what was already sent (otherwise it is deleted after "
                        + Diagnostics.RetentionDays + " days).", "Diagnostics", HighLogic.UISkin, 380f,
                        new DialogGUIButton("Turn off", () => SetDiagChoice(2), true),
                        new DialogGUIButton("Turn off and delete", () => { SetDiagChoice(2); RequestDiagDelete(); }, true),
                        new DialogGUIButton("Cancel", () => { }, true)),
                    false, HighLogic.UISkin);
            }
            UiStyle.Hint(DiagWhat + " Never sent to any other server. Kept " + Diagnostics.RetentionDays + " days.");
            var id = _identity != null && _identity.Identity != null ? Diagnostics.IdFor(_identity.Identity.PublicKey) : "";
            if (id.Length > 0) GUILayout.Label("Your diagnostics id (quote it in a bug report): " + id, UiStyle.Small);
            if (_diagWasEligible && _diagStatus.Length > 0) GUILayout.Label(_diagStatus, UiStyle.Muted);
            if (_diagDeletePending) GUILayout.Label(UiStyle.C(UiStyle.Warn, "Deletion asked: done the next time you join the official server."), UiStyle.Small);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Show what was sent", GUILayout.Height(24)))
            {
                string dir = ClientPaths.File("reports");
                if (File.Exists(Path.Combine(dir, SentFile))) Application.OpenURL(new Uri(dir).AbsoluteUri);
                else Say.Show("Nothing has been sent from this PC.", 4f);
            }
            if (GUILayout.Button("Delete the diagnostics I sent …", GUILayout.Height(24)))
                Confirm("Delete my diagnostics", "This asks SpaceODY's official server to delete every diagnostics file filed under your identity."
                    + (_diagWasEligible ? "" : "\n\nYou are not connected to it now: it is done the next time you join it."), "Delete", RequestDiagDelete);
            GUILayout.EndHorizontal();
        }

        private void RequestDiagDelete()
        {
            if (_diagWasEligible && _session.SendDiagDelete()) { _diagDeletePending = true; _diagStatus = "Deleting…"; }
            else { _diagDeletePending = true; Say.Show("Your diagnostics will be deleted the next time you join the official server.", 6f); }
            SaveUi();
        }
    }
}
