using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Conjunction.Shared;

namespace Conjunction.Launcher
{
    /// <summary>
    /// Where Conjunction keeps the player's data (launcher.md "Your data"; KSP forum rule: no files outside the KSP folder
    /// without the player's opt-in). "user": launcher settings in %APPDATA%\Conjunction, cache in %LOCALAPPDATA%\Conjunction,
    /// and the plugin's identity key and files in %APPDATA%\Conjunction too. "ksp": all of it in the KSP folder's
    /// GameData/Conjunction/PluginData (launcher.json, cache/, UserData/), marked by PluginData/storage.cfg so the plugin follows.
    /// Moving never overwrites: a file already at the destination is kept and the old one left where it was.
    /// </summary>
    public partial class MainWindow
    {
        private static string UserCacheParent => Path.Combine(DevUserFolder("CONJ_LOCALAPPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Conjunction");

        /// <summary>The player's Personal GameData (launcher.md "Personal GameData"): beside the launcher's settings, so it follows the storage choice.</summary>
        private string PersonalDir => Path.Combine(_settings != null && _settings.Storage == "ksp" && IsKspDir(_kspDir) ? UserData.PluginData(_kspDir) : AppDataDir(), Sync.ModInstaller.PersonalFolderName);

        private void UpdateCacheRoot()
        {
            Sync.LocalCache.DefaultRoot = _settings != null && _settings.Storage == "ksp" && IsKspDir(_kspDir) ? Path.Combine(UserData.PluginData(_kspDir), "cache") : Path.Combine(UserCacheParent, "cache");
        }

        /// <summary>The Start menu shortcut's arguments: the KSP folder when the data lives there (the launcher finds it that way).</summary>
        private string ShortcutArgs() { return _settings.Storage == "ksp" && IsKspDir(_kspDir) ? "--ksp \"" + _kspDir + "\"" : ""; }

        private string WhereText()
        {
            return _settings.Storage == "ksp"
                ? "Everything Conjunction keeps on this PC is inside your KSP folder, in GameData\\Conjunction\\PluginData: the launcher's settings and server list, your Personal GameData, its download cache, and in game your identity key and settings. Deleting that KSP folder deletes them too."
                : "The launcher keeps its settings, server list and your Personal GameData in %APPDATA%\\Conjunction and its download cache in %LOCALAPPDATA%\\Conjunction. In game, Conjunction keeps your identity key and settings in %APPDATA%\\Conjunction too, so they survive reinstalling KSP.";
        }

        private void ShowDataSection()
        {
            DataWhere.Text = WhereText();
            DataMoveBtn.Content = _settings.Storage == "ksp" ? "Move to my user folder" : "Move into the KSP folder";
            DataMoveBtn.IsEnabled = IsKspDir(_kspDir);
        }

        private void DataMove_Click(object sender, RoutedEventArgs e)
        {
            string to = _settings.Storage == "ksp" ? "user" : "ksp";
            string what = to == "ksp" ? "into this KSP folder (GameData\\Conjunction\\PluginData)" : "to your Windows user folder (%APPDATA%\\Conjunction)";
            Ask("Move your data", "Move your Conjunction data " + what + "? This includes your identity key. Nothing is deleted or overwritten.", "Move", "Cancel", () =>
            {
                string err = SetStorage(to);
                if (err != null) Tell("Your data was not moved", err);
                ShowDataSection();
            });
        }

        private void DataOpen_Click(object sender, RoutedEventArgs e)
        {
            string dir = _settings.Storage == "ksp" && IsKspDir(_kspDir) ? UserData.PluginData(_kspDir) : AppDataDir();
            try { if (Directory.Exists(dir)) Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true }); } catch (Exception) { }
        }

        /// <summary>Switches where the data lives and moves what is already there. Null on success, else why not (nothing changed).</summary>
        private string SetStorage(string to)
        {
            string from = _settings.Storage;
            if (to == "ksp" && !IsKspDir(_kspDir)) { _settings.Storage = "ksp"; return null; } // first run: written once setup has a KSP folder
            if (from == to || from.Length == 0 && to == "user") { _settings.Storage = to; Save(); return null; }
            if (KspRunning()) return "KSP from this folder is running. Quit it first: it uses your identity key.";
            try
            {
                string pd = UserData.PluginData(_kspDir), kspBase = UserData.KspBase(_kspDir), app = AppDataDir();
                string appJson = Path.Combine(app, "launcher.json"), kspJson = KspSettingsPath(_kspDir);
                if (to == "ksp")
                {
                    UserData.SetInKsp(_kspDir, true);
                    if (File.Exists(appJson)) File.Delete(appJson); // rewritten below at its new place by Save
                    UserData.MoveData(app, kspBase);
                    UserData.MoveTree(Path.Combine(UserCacheParent, "cache"), Path.Combine(pd, "cache"));
                    UserData.MoveTree(Path.Combine(app, Sync.ModInstaller.PersonalFolderName), Path.Combine(pd, Sync.ModInstaller.PersonalFolderName));
                    try { if (Directory.Exists(UserCacheParent) && Directory.GetFileSystemEntries(UserCacheParent).Length == 0) Directory.Delete(UserCacheParent); } catch (Exception) { }
                }
                else
                {
                    UserData.SetInKsp(_kspDir, false);
                    if (File.Exists(kspJson)) File.Delete(kspJson);
                    UserData.MoveData(kspBase, app);
                    UserData.MoveTree(Path.Combine(pd, "cache"), Path.Combine(UserCacheParent, "cache"));
                    UserData.MoveTree(Path.Combine(pd, Sync.ModInstaller.PersonalFolderName), Path.Combine(app, Sync.ModInstaller.PersonalFolderName));
                    _settingsPath = Path.Combine(app, "launcher.json");
                }
            }
            catch (Exception ex) { return "Could not move your data: " + ex.Message; }
            _settings.Storage = to;
            Save();
            SelfInstall.UpdateShortcut(ShortcutArgs());
            return null;
        }
    }
}
