using System;
using System.IO;
using System.Linq;
using Conjunction.Shared;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// 16: "Your identity" in the Conjunction window (Options). The key pair lives in the user profile (PlayerIdentity.Folder),
    /// never in the KSP install. Rule (2026-12-06): nothing security-sensitive is shown in game or written to KSP.log,
    /// so the panel can be streamed: no key, no file paths (they hold the Windows user name), only a shortened fingerprint.
    /// Export writes into the "exports" folder and Import reads the "import" folder; the player handles the files in the file
    /// system (Open folder). Draw() is plain IMGUI so any tab can host it.
    /// </summary>
    public sealed class IdentityPanel
    {
        private readonly Func<string> _profile;
        private PlayerIdentity _id;
        private string _loadError = "";
        private string _exportPassword = "", _importPassword = "", _status = "";
        public bool ShowReminder { get; private set; }

        public IdentityPanel(Func<string> profile) { _profile = profile; }

        public PlayerIdentity Identity { get { if (_id == null && _loadError.Length == 0) Load(); return _id; } }
        public string LoadError => _loadError;

        /// <summary>Exception text can hold paths (and so the user name): show and log only what kind of failure it was.</summary>
        private static string Safe(Exception e)
        {
            if (e is UnauthorizedAccessException) return "no permission to use the identity folder";
            if (e is IOException) return "the identity file could not be read or written";
            return "an unexpected error (" + e.GetType().Name + ")";
        }

        /// <summary>Load or create; moves a protocol-15 secret out of the KSP install into the identity (for one-time account moves).</summary>
        public void Load(string legacySecretFromSettings = null)
        {
            if (ClientPaths.DataDeleted) return;
            try
            {
                bool created;
                _id = PlayerIdentity.LoadOrCreate(_profile(), out created);
                if (!string.IsNullOrEmpty(legacySecretFromSettings) && string.IsNullOrEmpty(_id.LegacySecret))
                { _id.LegacySecret = legacySecretFromSettings; _id.Save(); }
                Debug.Log("[Conjunction] " + (created ? "Made a new player identity " : "Player identity ") + _id.ShortFingerprint);
                ShowReminder = !_id.BackupReminded;
                _loadError = "";
            }
            catch (Exception e) { _id = null; _loadError = "Your identity could not be loaded: " + Safe(e) + "."; Debug.LogError("[Conjunction] " + _loadError); }
        }

        /// <summary>Privacy: the files were deleted. Drop the key from memory; nothing loads or saves until KSP restarts.</summary>
        public void Forget()
        {
            _id = null; ShowReminder = false; _status = "";
            _loadError = "Deleted from this PC. Quit KSP: the next start makes a new identity (or import a backup then).";
        }

        public void DrawReminder()
        {
            if (!ShowReminder || _id == null) return;
            GUILayout.Label("<color=orange>Back up your identity: it is who you are on every server. Lose it and your vessels and "
                + "astronauts there cannot be yours again.</color>");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Export a backup now")) Export();
            if (GUILayout.Button("Later")) Dismiss();
            GUILayout.EndHorizontal();
        }

        private void Dismiss() { ShowReminder = false; if (_id != null) { _id.BackupReminded = true; TrySave(); } }

        private void TrySave() { try { _id.Save(); } catch (Exception e) { _status = "Could not save: " + Safe(e) + "."; } }

        public void Draw(bool connected)
        {
            if (_id == null)
            {
                GUILayout.Label("<color=red>" + (_loadError.Length > 0 ? _loadError : "No identity loaded.") + "</color>");
                if (!ClientPaths.DataDeleted && GUILayout.Button("Try again")) { _loadError = ""; Load(); }
                return;
            }
            GUILayout.Label("Fingerprint: " + _id.ShortFingerprint);
            GUILayout.Label("Kept in your user profile, outside the KSP folder. It is never shown here: use Open folder.");
            GUILayout.Label("<color=orange>" + PlayerIdentity.Warning + "</color>");

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open folder")) OpenFolder(PlayerIdentity.Folder());
            if (GUILayout.Button("Export")) Export();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal(); GUILayout.Label("Export password (optional)", GUILayout.Width(170));
            _exportPassword = GUILayout.PasswordField(_exportPassword, '*', 64); GUILayout.EndHorizontal();

            GUILayout.Space(4);
            GUI.enabled = !connected;
            GUILayout.Label("Import: put one identity file (.cjid) in the \"import\" folder, then press Import. "
                + "It replaces this identity; the old one is kept in the identity folder.");
            GUILayout.BeginHorizontal(); GUILayout.Label("File password", GUILayout.Width(170));
            _importPassword = GUILayout.PasswordField(_importPassword, '*', 64); GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open import folder")) OpenFolder(PlayerIdentity.ImportFolder());
            if (GUILayout.Button(connected ? "Import (disconnect first)" : "Import")) Import();
            GUILayout.EndHorizontal();
            GUI.enabled = true;
            if (_status.Length > 0) GUILayout.Label(_status);
        }

        private void Export()
        {
            try
            {
                string dir = PlayerIdentity.ExportFolder();
                Directory.CreateDirectory(dir);
                string name = "conjunction-identity-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".cjid";
                _id.Export(Path.Combine(dir, name), _exportPassword);
                _status = "Saved " + name + " in the \"exports\" folder" + (_exportPassword.Length > 0 ? " (password protected)" : " (NOT password protected: keep it private)")
                    + ". Copy it somewhere safe, such as a USB stick.";
                _exportPassword = "";
                Dismiss();
                Debug.Log("[Conjunction] Identity exported");
            }
            catch (Exception e) { _status = "Export failed: " + Safe(e) + "."; Debug.LogError("[Conjunction] Identity export failed: " + Safe(e)); }
        }

        private void Import()
        {
            string err = null; PlayerIdentity id = null;
            try
            {
                string dir = PlayerIdentity.ImportFolder();
                Directory.CreateDirectory(dir);
                var files = new DirectoryInfo(dir).GetFiles("*.cjid");
                if (files.Length == 0) err = "the \"import\" folder has no .cjid file";
                else if (files.Length > 1) err = "the \"import\" folder has " + files.Length + " .cjid files: leave only the one to use";
                else id = PlayerIdentity.Import(files[0].FullName, _importPassword, _profile(), out err);
            }
            catch (Exception e) { err = Safe(e); }
            _importPassword = "";
            if (id == null) { _status = "Import failed: " + err + "."; Debug.Log("[Conjunction] Identity import failed"); return; }
            _id = id; ShowReminder = false;
            _status = "Imported identity " + id.ShortFingerprint + ". You can now delete the file from the \"import\" folder.";
            Debug.Log("[Conjunction] Identity imported: " + id.ShortFingerprint);
        }

        private void OpenFolder(string dir)
        {
            try { Directory.CreateDirectory(dir); Application.OpenURL("file://" + dir.Replace('\\', '/')); }
            catch (Exception e) { _status = "Could not open the folder: " + Safe(e) + "."; }
        }
    }
}
