using System;
using System.Collections.Generic;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Options → "Privacy and your data" (legal audit 1c, KSP forum add-on rules): what Conjunction keeps on this PC and where,
    /// report retention, and "Delete my local Conjunction data". Streamer-safe: folders only in %APPDATA%\Conjunction\... form
    /// (or the KSP-folder form when the launcher's storage choice says so), never the expanded path, never a secret value.
    /// </summary>
    public partial class ConjunctionAddon
    {
        private bool _privOpen, _privExports, _privReports;
        private List<LocalData.Item> _privItems;
        private float _privAt = -10f;
        private int _reportsKeepDays; // ui.cfg reportsKeepDays: 0 = keep, else delete report zips older than this at start
        private static readonly int[] KeepChoices = { 0, 30, 7 };

        private void DrawPrivacy()
        {
            UiStyle.Section("Privacy and your data");
            if (GUILayout.Button(_privOpen ? "Hide" : "Show what Conjunction keeps on this PC", GUILayout.Height(24))) { _privOpen = !_privOpen; _privAt = -10f; }
            if (!_privOpen) return;
            if (ClientPaths.DataDeleted)
            {
                GUILayout.Label(UiStyle.C(UiStyle.Warn, "Your local Conjunction data was deleted. Quit KSP now: nothing is saved until you do, and the next start makes a new identity."));
                return;
            }
            if (_privItems == null || Time.realtimeSinceStartup - _privAt > 3f)
            {
                _privItems = LocalData.Inventory(ClientPaths.Places(_profile));
                _privAt = Time.realtimeSinceStartup;
            }
            UiStyle.Hint("Conjunction has no accounts and sends nothing to SpaceODY unless you turn on diagnostics below (official server only). Servers you join keep their own copy of your name, identity key, IP address and what you build: ask the host to remove it (Forget player).");
            foreach (var it in _privItems)
            {
                string state = it.Exists ? UiStyle.C(UiStyle.Good, it.Files > 1 ? it.Files + " files, " + LocalData.Size(it.Bytes) : LocalData.Size(it.Bytes)) : UiStyle.C(UiStyle.Dim, "none");
                GUILayout.Label(UiStyle.B(it.What) + "   " + state, UiStyle.Small);
                GUILayout.Label("   " + it.Where + (it.Note.Length > 0 ? "   · " + it.Note : ""), UiStyle.Muted);
            }

            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Keep issue reports: " + KeepText(_reportsKeepDays), UiStyle.Small, GUILayout.Width(300));
            if (GUILayout.Button("Change", GUILayout.Width(80)))
            {
                int i = Array.IndexOf(KeepChoices, _reportsKeepDays);
                _reportsKeepDays = KeepChoices[(i + 1) % KeepChoices.Length];
                SaveUi(); PruneReports(); _privAt = -10f;
            }
            GUILayout.EndHorizontal();
            UiStyle.Hint("The server password from the launcher is used for this session only and is not saved here.");

            GUILayout.Space(6);
            _privExports = GUILayout.Toggle(_privExports, " Also delete my identity backups (exports folder)");
            _privReports = GUILayout.Toggle(_privReports, " Also delete my issue reports");
            if (GUILayout.Button("Delete my local Conjunction data …", GUILayout.Height(26))) ConfirmDelete();
        }

        private static string KeepText(int days) { return days <= 0 ? "until I delete them" : days + " days, then deleted at start"; }

        private void PruneReports()
        {
            int n = LocalData.PruneReports(ClientPaths.File("reports"), _reportsKeepDays, DateTime.UtcNow);
            if (n > 0) Debug.Log("[Conjunction] Deleted " + n + " issue report(s) older than " + _reportsKeepDays + " days");
        }

        private void ConfirmDelete()
        {
            var p = ClientPaths.Places(_profile);
            int backups = 0;
            foreach (var it in LocalData.Inventory(p)) if (it.What.StartsWith("Identity backups")) backups = it.Files;
            string what = "your identity key, known server keys, settings, window layout and chat choices"
                + (_profile.Length > 0 ? " for profile " + _profile : "")
                + (_privExports ? ", your identity backups" : "") + (_privReports ? ", your issue reports" : "") + ".";
            string backupLine = _privExports || backups == 0
                ? "You will have NO backup of your identity."
                : "You keep " + backups + " exported backup file(s) in " + LocalData.Join(p.BaseShown, "exports") + ".";
            string text = "This deletes from this PC: " + what + "\n\n"
                + "Your identity cannot be recovered without an exported backup. Without one you are a new player on every server and "
                + "cannot get your vessels and astronauts back. " + backupLine + "\n\n"
                + "Servers keep what they already have about you; ask each host to use Forget player.\n\n"
                + (_session.State == SessionState.Connected || _session.State == SessionState.Connecting ? "You will be disconnected first. " : "")
                + "Quit KSP afterwards: nothing is saved until you do.";
            Confirm("Delete my local Conjunction data", text, "Delete", DeleteLocalData);
        }

        private void DeleteLocalData()
        {
            if (_session.State == SessionState.Connected || _session.State == SessionState.Connecting) _session.Disconnect();
            ClientPaths.DataDeleted = true; // before deleting: nothing may write the files back
            var errors = new List<string>();
            var done = LocalData.Delete(ClientPaths.Places(_profile), _privExports, _privReports, errors);
            if (_identity != null) _identity.Forget();
            _knownServers = null;
            Debug.Log("[Conjunction] Local data deleted on request: " + done.Count + " item(s)" + (errors.Count > 0 ? ", " + errors.Count + " failed" : ""));
            Popup("Conjunction: local data deleted",
                (done.Count > 0 ? "Deleted: " + string.Join(", ", done.ToArray()) + "." : "There was nothing to delete.")
                + (errors.Count > 0 ? "\n\nCould not delete: " + string.Join(", ", errors.ToArray()) + ". Close KSP and the launcher, then delete them by hand." : "")
                + "\n\nQuit KSP now.");
            _privAt = -10f;
        }
    }
}
