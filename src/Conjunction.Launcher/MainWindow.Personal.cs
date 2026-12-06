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
                Name = m.Imported ? m.Id.Substring(Manifest.ImportPrefix.Length) : (_catalog?.FirstOrDefault(c => c.Id.Equals(m.Id, StringComparison.OrdinalIgnoreCase))?.Name ?? m.Id),
                Detail = m.Imported ? "imported by you, " + m.Version : m.Version + ", from CKAN",
            }).ToList();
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
                return new ModRow
                {
                    Id = i.Id, Name = i.Name, Detail = (i.Abstract.Length > 0 ? i.Abstract : i.Id) + "  " + System.Text.RegularExpressions.Regex.Replace(i.Version, "^[0-9]+:", ""), // epoch is CKAN's, not the mod's
                    Action = mine ? "Added" : hand ? "Installed" : "Add", CanAdd = !mine && !hand && !_modsBusy,
                };
            }).ToList();
            ModResults.ItemsSource = hits;
            ModSearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!_modsBusy && _modsConfirm == null)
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
            ImportFolderBtn.IsEnabled = ImportZipBtn.IsEnabled = !busy;
            ModsClose.IsEnabled = !busy || _modsConfirm != null;
            ShowResults();
        }

        private async void PersonalAdd_Click(object sender, RoutedEventArgs e)
        {
            string id = (sender as Button)?.Tag as string;
            if (id == null || _modsBusy || KspRunning()) { if (KspRunning()) ModsStatus.Text = "Close KSP first, then add mods."; return; }
            var inst = NewInstaller();
            // nothing is downloaded until the player has seen every mod, version and the site it comes from
            inst.Confirm = plan =>
            {
                var tcs = new TaskCompletionSource<bool>();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    long total = plan.Install.Sum(m => m.Size);
                    var hosts = plan.Install.Select(m => { Uri u; return Uri.TryCreate(m.Urls.FirstOrDefault() ?? "", UriKind.Absolute, out u) ? u.Host : "?"; }).Distinct().ToList();
                    var extra = plan.Install.Where(m => !m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Select(m => m.Id).ToList();
                    ModsStatus.Text = "Install " + string.Join(", ", plan.Install.Where(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Select(m => m.ToString()))
                        + (extra.Count > 0 ? " with " + Names(extra) : "") + (total > 0 ? ", " + (total / 1048576.0).ToString("0.0") + " MB" : "")
                        + ". Source: CKAN's open mod index, downloaded from " + Names(hosts) + " and checked against CKAN's published checksum.";
                    ModsConfirm.Visibility = Visibility.Visible; ModsClose.Content = "Cancel"; ModsClose.IsEnabled = true;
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
            try { err = await inst.InstallPersonal(new[] { id }, _installed); }
            catch (Exception ex) { err = "Install failed: " + ex.Message; }
            ModsDone(err, err != null && err.StartsWith("Cancelled"));
        }

        private void ModsConfirm_Click(object sender, RoutedEventArgs e) { _modsConfirm?.TrySetResult(true); }

        private void PersonalRemove_Click(object sender, RoutedEventArgs e)
        {
            string id = (sender as Button)?.Tag as string;
            if (id == null || _modsBusy) return;
            if (KspRunning()) { ModsStatus.Text = "Close KSP first, then remove mods."; return; }
            string err;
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
            List<string> got = null;
            string err;
            try { err = await Task.Run(() => inst.Import(source, out got)); }
            catch (Exception ex) { err = "Import failed: " + ex.Message; }
            ModsDone(err ?? "Imported " + string.Join(", ", got) + ". It stays on this PC only: the launcher never uploads or shares it.", err == null);
        }

        private void ModsDone(string message, bool ok = false)
        {
            _modsConfirm = null;
            ModsConfirm.Visibility = Visibility.Collapsed; ModsClose.Content = "Close";
            SetBusy(false);
            ScanInstall();
            ShowMine(); ShowResults();
            if (message != null) { ModsStatus.Text = message; ModsStatus.Foreground = B(ok ? "Muted" : "Bad"); }
            else { ModsStatus.Text = "Done. Your mods stay installed on every server."; ModsStatus.Foreground = B("Muted"); }
        }

        private void ModsClose_Click(object sender, RoutedEventArgs e)
        {
            if (_modsConfirm != null) { _modsConfirm.TrySetResult(false); return; }
            if (_modsBusy) return;
            ModsStatus.Foreground = B("Muted");
            ModsOverlay.Visibility = Visibility.Collapsed;
        }
    }
}
