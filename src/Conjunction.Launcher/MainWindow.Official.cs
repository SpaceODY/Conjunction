using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using Conjunction.Shared;

namespace Conjunction.Launcher
{
    /// <summary>
    /// SpaceODY's official servers (OfficialServers): the signed list from the repo and the list service, newest valid copy wins.
    /// A row whose identity key is on it gets the Official badge (the key is proved by the public list's ListingProof and pinned
    /// on join, so a copied name or address gets nothing). While the list names a server, a demo card sits above the server
    /// list; a signed empty list (demo retired), no list or an expired one hides it. Fetched after the privacy notice, every 10 min.
    /// </summary>
    public partial class MainWindow
    {
        private OfficialServers.List _official;
        private DateTime _officialFetchedUtc = DateTime.MinValue;
        private bool _officialBusy;
        private string _officialText; // the signed text of _official: copied into GameData for the game's diagnostics check

        private IEnumerable<string> OfficialSources()
        {
            // CONJ_LIST_URL (dev tests) points the list service elsewhere and leaves GitHub out
            bool dev = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CONJ_LIST_URL"));
            if (!dev) yield return OfficialServers.Sources[0];
            yield return ListUrl + "/v1/official";
        }

        private async void FetchOfficial()
        {
            if (_officialBusy || _settings == null || _settings.PrivacySeen == 0) return; // nothing is sent before the privacy notice
            if (DateTime.UtcNow - _officialFetchedUtc < TimeSpan.FromMinutes(10)) return;
            _officialBusy = true;
            var texts = await Task.WhenAll(OfficialSources().Select(GetOfficial));
            _officialBusy = false;
            _officialFetchedUtc = DateTime.UtcNow;
            var l = OfficialServers.ParseNewest(texts, LaunchTicket.NowUnix());
            // none valid this time (offline): keep what we had unless it has expired since
            if (l != null || (_official != null && LaunchTicket.NowUnix() > _official.Expires))
            {
                _official = l; _officialText = null;
                if (l != null) foreach (var t in texts) { string err; var p = t == null ? null : OfficialServers.Parse(t, LaunchTicket.NowUnix(), out err); if (p != null && p.Issued == l.Issued) { _officialText = t; break; } }
            }
            ApplyOfficial();
            // the card needs the demo's row from the public list, even while another tab is shown
            if (_official != null && _official.Servers.Count > 0 && DemoRow() == null) RefreshPublic(_tab == Tab.Public);
        }

        private static async Task<string> GetOfficial(string url)
        {
            try
            {
                using (var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) })
                {
                    h.DefaultRequestHeaders.UserAgent.ParseAdd("ConjunctionLauncher/" + Protocol.ModVersion);
                    using (var r = await h.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        if (!r.IsSuccessStatusCode) return null;
                        var b = await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        return b.Length <= OfficialServers.MaxBytes ? System.Text.Encoding.UTF8.GetString(b) : null;
                    }
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>Before KSP starts: the signed list goes to GameData/Conjunction/PluginData, where the game checks it (signature,
        /// expiry) before it ever sends opt-in diagnostics (Diagnostics.MaySendTo). No list known: an older copy stays, or none.</summary>
        private void WriteOfficialForGame()
        {
            if (string.IsNullOrEmpty(_officialText) || string.IsNullOrEmpty(_kspDir)) return;
            try { var p = Diagnostics.OfficialFileIn(_kspDir); System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)); System.IO.File.WriteAllText(p, _officialText); }
            catch (Exception) { }
        }

        private bool IsOfficial(ServerItem it) => _official != null && it.Key.Length > 0 && _official.IsOfficial(it.Key);

        /// <summary>Badges on every list, official rows first on Public, and the demo card. Called after each list change.</summary>
        private void ApplyOfficial()
        {
            foreach (var it in _items.Concat(_recent).Concat(_public)) it.Official = IsOfficial(it);
            for (int i = 0, top = 0; i < _public.Count; i++)
                if (_public[i].Official) { if (i != top) _public.Move(i, top); top++; }
            UpdateDemoCard();
        }

        private ServerItem DemoRow() => _public.FirstOrDefault(p => p.Official);

        private void UpdateDemoCard()
        {
            if (DemoCard == null) return;
            // on the Public tab the official row itself leads the list, badge and all: the card would only repeat it
            if (_official == null || _official.Servers.Count == 0 || _tab == Tab.Public) { DemoCard.Visibility = Visibility.Collapsed; return; }
            DemoCard.Visibility = Visibility.Visible;
            var row = DemoRow();
            DemoTitle.Text = row != null ? _official.Servers[row.Key] : _official.Servers.Values.First();
            if (row == null)
            {
                DemoLine.Text = _publicFetchedUtc == DateTime.MinValue || _publicBusy || _proving > 0 ? "Run by SpaceODY, open to everyone. Looking for it on the public list …"
                                                                       : "Run by SpaceODY, open to everyone. Not online right now: try again later.";
                DemoBtn.IsEnabled = false; DemoBtn.Content = "Offline";
                return;
            }
            var st = row.Status;
            DemoLine.Text = "Run by SpaceODY, open to everyone. " + (st != null ? st.Players + " of " + st.MaxPlayers + " players online."
                : row.Listing != null ? row.Listing.Players + " of " + row.Listing.Max + " players online." : "Try Conjunction without hosting anything.");
            DemoBtn.IsEnabled = true; DemoBtn.Content = "Show server";
        }

        /// <summary>The card's button: the Public tab with the official server selected and its details open.</summary>
        private void Demo_Click(object sender, RoutedEventArgs e)
        {
            if (_tab != Tab.Public) TabPublic.IsChecked = true;
            var row = DemoRow(); if (row == null) return;
            List.SelectedItem = row; List.ScrollIntoView(row);
        }
    }
}
