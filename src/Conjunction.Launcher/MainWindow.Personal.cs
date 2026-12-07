using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Conjunction.Shared;
using Conjunction.Launcher.Sync;

namespace Conjunction.Launcher
{
    /// <summary>
    /// Personal mods: the player's own visual and sound mods, kept on every server (launcher.md "Personal mods").
    /// Any CKAN mod can be added, popular visual mods are suggested first, and mods the player already has (paid packs)
    /// come in through Import. The launcher never decides what a server allows: the server checks on join.
    /// </summary>
    public partial class MainWindow
    {
        private sealed class ModRow
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public string Detail { get; set; }
            public string Action { get; set; }
            public bool CanAdd { get; set; }
            /// <summary>"Add 0.11.1": pins the version a mod was tested on when CKAN offers a newer one ("id@version").</summary>
            public string Alt { get; set; }
            public string AltTag { get; set; }
            public Visibility AltShown => Alt == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private List<PersonalMods.Item> _catalog; private DateTime _catalogTime;
        private bool _modsBusy;
        private TaskCompletionSource<bool> _modsConfirm;

        private string MetaArchive => Path.Combine(Manifest.DataDir(_kspDir), "ckan-meta.tar.gz");

        private void Personal_Click(object sender, RoutedEventArgs e) { OpenPersonal(); }

        private async void OpenPersonal()
        {
            if (_installed == null) { JoinFail("Choose your Conjunction KSP folder first (Change folder, bottom left)."); return; }
            ModsOverlay.Visibility = Visibility.Visible;
            ModsConfirm.Visibility = Visibility.Collapsed;
            ShowMine();
            if (_catalog != null && File.Exists(MetaArchive) && File.GetLastWriteTimeUtc(MetaArchive) == _catalogTime) { ShowResults(); return; }
            ModResults.ItemsSource = null;
            ModsStatus.Text = "Reading CKAN's mod list …";
            if (_http == null) _http = ModInstaller.NewHttp(Version());
            string err = await CkanMeta.Refresh(_http, MetaArchive, l => Dispatcher.BeginInvoke(new Action(() => ModsStatus.Text = l)));
            if (err != null && !File.Exists(MetaArchive)) { ModsStatus.Text = err; return; }
            string ksp = _installed.KspVersion, archive = MetaArchive;
            try
            {
                _catalog = await Task.Run(() => PersonalMods.Catalog(archive, ksp));
                _catalogTime = File.GetLastWriteTimeUtc(archive);
            }
            catch (Exception ex) { ModsStatus.Text = "Could not read CKAN's mod list: " + ex.Message; return; }
            ModsStatus.Text = "";
            ShowResults();
        }

        private void ShowMine()
        {
            Manifest man;
            try { man = Manifest.Load(_kspDir); } catch (Exception) { man = new Manifest(); }
            var rows = man.Mods.Values.Where(m => m.Personal).OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).Select(m => new ModRow
            {
                Id = m.Id,
                Name = m.Imported ? m.Folder : (_catalog?.FirstOrDefault(c => c.Id.Equals(m.Id, StringComparison.OrdinalIgnoreCase))?.Name ?? m.Id),
                Detail = m.Dropped ? "from your Personal GameData" : m.Imported ? "imported by you, " + m.Version : m.Version + ", from CKAN",
            }).ToList();
            // folders dropped into Personal GameData since the last launch: copied in when you press Play
            try
            {
                if (Directory.Exists(PersonalDir))
                    foreach (var d in Directory.GetDirectories(PersonalDir).Select(Path.GetFileName))
                        if (!rows.Any(r => r.Id.Equals(Manifest.DropPrefix + d, StringComparison.OrdinalIgnoreCase)))
                            rows.Add(new ModRow { Id = Manifest.DropPrefix + d, Name = d, Detail = "in your Personal GameData, copied in when you press Play" });
            }
            catch (Exception) { }
            rows = rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
            MineList.ItemsSource = rows;
            MineEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowResults()
        {
            if (_catalog == null) return;
            var have = new HashSet<string>(_installed?.Mods.Select(m => m.Id) ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            Manifest man; try { man = Manifest.Load(_kspDir); } catch (Exception) { man = new Manifest(); }
            string q = ModSearch.Text;
            var hits = PersonalMods.Search(_catalog, q).Take(60).Select(i =>
            {
                bool mine = man.Mods.TryGetValue(i.Id, out var en) && en.Personal;
                bool hand = have.Contains(i.Id) && !man.Mods.ContainsKey(i.Id);
                _picked.TryGetValue(i.Id, out var picked);
                string note = PersonalMods.TestNote(i.Id, i.Version), older = PersonalMods.OlderTested(i.Id, i.Version);
                return new ModRow
                {
                    Alt = older != null && !mine && !hand && (picked == null || picked.Contains("@")) ? (picked != null ? "Picked " + older + " (undo)" : "Add " + older) : null, AltTag = older != null ? i.Id + "@" + older : null,
                    Id = i.Id, Name = i.Name, Detail = (i.Author.Length > 0 ? "by " + i.Author + ". " : "") + (i.Abstract.Length > 0 ? i.Abstract : i.Id) + "  " + System.Text.RegularExpressions.Regex.Replace(i.Version, "^[0-9]+:", "") // epoch is CKAN's, not the mod's
                        + (note.Length > 0 ? "  " + note : ""),
                    Action = mine ? "Added" : hand ? "Installed" : picked == null ? "Add" : picked.Contains("@") ? "Add newest" : "Picked (undo)", CanAdd = !mine && !hand && !_modsBusy,
                };
            }).ToList();
            ModResults.ItemsSource = hits;
            ModSearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!_modsBusy && _modsConfirm == null && _picked.Count > 0) ShowPicked();
            else if (!_modsBusy && _modsConfirm == null)
                ModsStatus.Text = q.Length == 0 ? "Popular visual mods. Search to find any other mod in CKAN." : hits.Count == 0 ? "No mod in CKAN matches that for KSP " + _installed.KspVersion + "." : "";
        }

        private void ModSearch_TextChanged(object sender, TextChangedEventArgs e) { ShowResults(); }

        private ModInstaller NewInstaller()
        {
            if (_http == null) _http = ModInstaller.NewHttp(Version());
            return new ModInstaller(_kspDir, _http, l => Dispatcher.BeginInvoke(new Action(() => { if (_modsConfirm == null) ModsStatus.Text = l; })));
        }

        private void SetBusy(bool busy)
        {
            _modsBusy = busy;
            ImportFolderBtn.IsEnabled = ImportZipBtn.IsEnabled = OpenDropBtn.IsEnabled = !busy;
            ModsClose.IsEnabled = !busy || _modsConfirm != null;
            if (busy) ModsInstall.Visibility = Visibility.Collapsed;
            ShowResults();
        }

        // mods picked in the list, installed together with one Install (playtest feedback 2026-12-07): id -> "id" or "id@version"
        private readonly Dictionary<string, string> _picked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private void PersonalAdd_Click(object sender, RoutedEventArgs e)
        {
            string pick = (sender as Button)?.Tag as string;
            if (pick == null || _modsBusy) return;
            string id = pick.IndexOf('@') > 0 ? pick.Substring(0, pick.IndexOf('@')) : pick;
            if (_picked.TryGetValue(id, out var was) && was == pick) _picked.Remove(id); else _picked[id] = pick;
            ShowResults();
        }

        /// <summary>The Install button and the line naming what is picked.</summary>
        private void ShowPicked()
        {
            bool show = _picked.Count > 0 && !_modsBusy && _modsConfirm == null;
            ModsInstall.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ModsInstall.Content = _picked.Count == 1 ? "Install 1 mod" : "Install " + _picked.Count + " mods";
            if (show) { ModsStatus.Text = "Picked: " + Names(_picked.Select(kv => (_catalog?.FirstOrDefault(c => c.Id.Equals(kv.Key, StringComparison.OrdinalIgnoreCase))?.Name ?? kv.Key) + (kv.Value.Contains("@") ? " " + kv.Value.Substring(kv.Value.IndexOf('@') + 1) : "")).ToList()) + ". Pick more, or press Install."; ModsStatus.Foreground = B("Muted"); }
        }

        private async void ModsInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_picked.Count == 0 || _modsBusy) return;
            if (KspRunning()) { ModsStatus.Text = "Close KSP first, then add mods."; return; }
            var picks = _picked.Values.ToList();
            var ids = new HashSet<string>(_picked.Keys, StringComparer.OrdinalIgnoreCase);
            var inst = NewInstaller();
            // nothing is downloaded until the player has seen every mod, version and the site it comes from
            inst.Confirm = plan =>
            {
                var tcs = new TaskCompletionSource<bool>();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    long total = plan.Install.Sum(m => m.Size);
                    var hosts = plan.Install.Select(m => { Uri u; return Uri.TryCreate(m.Urls.FirstOrDefault() ?? "", UriKind.Absolute, out u) ? u.Host : "?"; }).Distinct().ToList();
                    var main = plan.Install.Where(m => ids.Contains(m.Id)).ToList();
                    var extra = plan.Install.Where(m => !ids.Contains(m.Id)).Select(m => m.Id).ToList();
                    bool untested = ids.Any(id => !PersonalMods.Curated(id) && ModCompat.TestedVersion(id) == null);
                    var notes = main.Select(m => PersonalMods.TestNote(m.Id, m.Version)).Where(n => n.Length > 0).ToList();
                    string head = (untested ? CustomModWarning + "\n\n" : "") + (main.Count == 1 && notes.Count == 1 ? notes[0] + "\n\n" : "");
                    ModsStatus.Text = head + "Install " + Names(main.Select(m => m.ToString()).ToList())
                        + (extra.Count > 0 ? " with " + Names(extra) : "") + (total > 0 ? ", " + (total / 1048576.0).ToString("0.0") + " MB" : "")
                        + ". Source: CKAN's open mod index, downloaded from " + Names(hosts) + " and checked against CKAN's published checksum.";
                    ModsConfirm.Visibility = Visibility.Visible; ModsInstall.Visibility = Visibility.Collapsed; ModsClose.Content = "Cancel"; ModsClose.IsEnabled = true;
                    _modsConfirm = tcs;
                }));
                return tcs.Task.ContinueWith(t =>
                {
                    Dispatcher.BeginInvoke(new Action(() => { _modsConfirm = null; ModsConfirm.Visibility = Visibility.Collapsed; ModsClose.Content = "Close"; ModsClose.IsEnabled = !t.Result; }));
                    return t.Result;
                });
            };
            SetBusy(true);
            string err;
            try { err = await inst.InstallPersonal(picks, _installed); }
            catch (Exception ex) { err = "Install failed: " + ex.Message; }
            bool cancelled = err != null && err.StartsWith("Cancelled");
            if (err == null) _picked.Clear();
            ModsDone(err, cancelled);
        }

        /// <summary>Shown before adding any mod that is not on the tested quick list.</summary>
        public const string CustomModWarning = "Not on Conjunction's tested list. Only add mods that are purely visual or audio: ones that do not change vessels, parts, saves, physics or the universe. "
            + "Mods that do can be refused by a server, flagged by its anti-exploit checks, or make your vessels behave differently for other players. Servers never get this mod from you, and other players do not need it.";

        private void ModsConfirm_Click(object sender, RoutedEventArgs e) { _modsConfirm?.TrySetResult(true); }

        private void PersonalRemove_Click(object sender, RoutedEventArgs e)
        {
            string id = (sender as Button)?.Tag as string;
            if (id == null || _modsBusy) return;
            if (KspRunning()) { ModsStatus.Text = "Close KSP first, then remove mods."; return; }
            string err;
            if (id.StartsWith(Manifest.DropPrefix, StringComparison.OrdinalIgnoreCase)) { RemoveDropped(id.Substring(Manifest.DropPrefix.Length)); return; }
            try { err = NewInstaller().RemovePersonal(id); } catch (Exception ex) { err = "Could not remove it: " + ex.Message; }
            ModsDone(err ?? "Removed. Settings you changed in it are kept, and come back if you add it again.", err == null);
        }

        private void ImportFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var d = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Choose the mod you already have: its GameData folder, the folder holding GameData, or the mod's own folder.",
                ShowNewFolderButton = false,
            })
                if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) Import(d.SelectedPath);
        }

        private void ImportZip_Click(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "Choose the mod's .zip (one you already have)", Filter = "Zip|*.zip", CheckFileExists = true };
            if (d.ShowDialog(this) == true) Import(d.FileName);
        }

        private async void Import(string source)
        {
            if (_modsBusy) return;
            if (KspRunning()) { ModsStatus.Text = "Close KSP first, then import."; return; }
            SetBusy(true);
            var inst = NewInstaller();
            List<string> got = null; var notes = new List<string>();
            string err, drop = PersonalDir;
            try
            {
                err = await Task.Run(() => inst.ImportToPersonal(source, drop, out got, notes));
                if (err == null) err = await Task.Run(() => inst.MirrorPersonal(drop, notes));
            }
            catch (Exception ex) { err = "Import failed: " + ex.Message; }
            ModsDone(err ?? "Imported " + string.Join(", ", got) + " into your Personal GameData. It stays on this PC only: the launcher never uploads or shares it."
                         + (notes.Count > 0 ? " " + string.Join(" ", notes) : ""), err == null);
        }

        private void RemoveDropped(string folder)
        {
            string drop = PersonalDir, src = Path.Combine(drop, folder);
            string aside = Path.Combine(Path.GetDirectoryName(drop), ModInstaller.PersonalFolderName + " (removed)");
            Ask("Remove " + folder, "Move " + folder + " out of your Personal GameData? It goes to \"" + Path.GetFileName(aside) + "\" beside it, so you can put it back. Settings you changed in game are kept.", "Remove", "Cancel", async () =>
            {
                SetBusy(true);
                string err = null; var notes = new List<string>();
                try
                {
                    if (Directory.Exists(src))
                    {
                        Directory.CreateDirectory(aside);
                        string to = Path.Combine(aside, folder);
                        if (Directory.Exists(to)) to += " " + DateTime.Now.ToString("yyyy-MM-dd HHmmss");
                        Directory.Move(src, to);
                    }
                    var inst = NewInstaller();
                    err = await Task.Run(() => inst.MirrorPersonal(drop, notes));
                }
                catch (Exception ex) { err = "Could not remove it: " + ex.Message; }
                ModsDone(err ?? "Removed " + folder + " from your Personal GameData and from the game.", err == null);
            });
        }

        private void OpenDrop_Click(object sender, RoutedEventArgs e)
        {
            string dir = PersonalDir;
            try { Directory.CreateDirectory(dir); } catch (Exception ex) { ModsStatus.Text = "Could not make the folder: " + ex.Message; return; }
            if (DevKsp) { DevLog("open Personal GameData: " + dir); ModsStatus.Text = dir; return; } // dev runs never open windows
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true }); } catch (Exception) { }
            ModsStatus.Text = "Drop mod folders in there, the way they sit in KSP's GameData. They are copied into the game each time you press Play.";
        }

        private void PersonalHow_Click(object sender, RoutedEventArgs e)
        {
            Tell("Your own mods",
                "Your own mods go with you to every server. Click Open Personal GameData and drop mod folders in, the way they sit in KSP's GameData. "
                + "Each time you press Play, the launcher copies them into your game after it sets up the server's mods.\n\n"
                + "Bought a mod? Download the zip yourself from where you got it (for example Blackrack's volumetric clouds from his Patreon), then click Import zip. "
                + "Conjunction never downloads, uploads or shares your files: they stay on this PC.\n\n"
                + "What belongs here: visuals and sound, such as clouds, atmospheres, plumes, textures and sound packs. Other players never see them. "
                + "Servers can refuse a mod that changes how parts behave, and craft that use parts the server does not have.\n\n"
                + "If a server uses the same mod, its version is used while you play there and yours comes back afterwards. "
                + "To remove a mod, click Remove or delete its folder. Settings you changed in game are kept.\n\n"
                + "Modded installs aren't guaranteed to work. Expect bugs and continue at your own risk.");
        }

        private void ModsDone(string message, bool ok = false)
        {
            _modsConfirm = null;
            ModsConfirm.Visibility = Visibility.Collapsed; ModsClose.Content = "Close";
            SetBusy(false);
            ScanInstall();
            ShowMine(); ShowResults();
            ShowPicked();
            if (message != null) { ModsStatus.Text = message; ModsStatus.Foreground = B(ok ? "Muted" : "Bad"); }
            else { ModsStatus.Text = "Done. Your mods stay installed on every server."; ModsStatus.Foreground = B("Muted"); }
        }

        private void ModsClose_Click(object sender, RoutedEventArgs e)
        {
            if (_modsConfirm != null) { _modsConfirm.TrySetResult(false); return; }
            if (_modsBusy) return;
            ModsStatus.Foreground = B("Muted");
            _picked.Clear(); ModsInstall.Visibility = Visibility.Collapsed;
            ModsOverlay.Visibility = Visibility.Collapsed;
        }
    }
}
