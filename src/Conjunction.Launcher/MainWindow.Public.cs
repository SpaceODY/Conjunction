using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Conjunction.Shared;

namespace Conjunction.Launcher
{
    /// <summary>
    /// The server list's three tabs (launcher.md): Public (the signed public list, serverlist.md), Saved (the player's own),
    /// Recent (the last servers joined, added on each launch). The public list is hostile input: every row is signature-checked
    /// by PublicList.ParseList, and a row is shown only after its address proves it holds the listed key (ListingProof).
    /// Servers behind a home router (punch) cannot be proved from here until the path is opened, so they are shown from the
    /// signed listing and opened on demand. The key goes into the launch ticket, so the game pins it.
    /// </summary>
    public partial class MainWindow
    {
        private enum Tab { Public, Saved, Recent }
        private Tab _tab = Tab.Saved;
        private readonly ObservableCollection<ServerItem> _recent = new ObservableCollection<ServerItem>();
        private readonly ObservableCollection<ServerItem> _public = new ObservableCollection<ServerItem>();
        private ObservableCollection<ServerItem> Current => _tab == Tab.Public ? _public : _tab == Tab.Recent ? _recent : _items;

        private void Hook(ServerItem it) { it.StatusChanged += () => { if (Selected == it) UpdateHero(); if (it.Official) UpdateDemoCard(); }; }

        private void InitTabs()
        {
            _tab = _items.Count > 0 ? Tab.Saved : Tab.Public;
            (_tab == Tab.Saved ? TabSaved : TabPublic).IsChecked = true;
            ShowTab();
        }

        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (_settings == null) return; // during InitializeComponent
            _tab = sender == TabPublic ? Tab.Public : sender == TabRecent ? Tab.Recent : Tab.Saved;
            ShowTab();
            RefreshAll();
        }

        /// <summary>Selects the Saved tab (after adding a server, and for dev --join rows).</summary>
        private void ShowSaved() { if (_tab != Tab.Saved) TabSaved.IsChecked = true; }

        private void ShowTab()
        {
            if (List == null) return;
            List.ItemsSource = Current;
            UpdateDemoCard();
            UpdateButtons();
        }

        private void UpdateCounts()
        {
            PublicCount.Text = _public.Count > 0 ? "  " + _public.Count : "";
            SavedCount.Text = _items.Count > 0 ? "  " + _items.Count : "";
            RecentCount.Text = _recent.Count > 0 ? "  " + _recent.Count : "";
        }

        private string EmptyText()
        {
            switch (_tab)
            {
                case Tab.Public:
                    if (_publicDown) return "Public server list unavailable right now. Direct connect and your saved servers still work.";
                    if (_publicFetchedUtc == DateTime.MinValue || _proving > 0) return "Looking for public servers …";
                    return "No public servers are online right now. Servers appear here when their host turns on Public in the server settings.";
                case Tab.Recent: return "Servers you join show up here, so you can find them again.";
                default: return "No servers yet. Choose Add server and type the address your host gave you, for example a playit.gg address.";
            }
        }

        // ---------------- Saved / Recent ----------------

        private bool IsSaved(ServerItem it)
        {
            return _items.Any(s => string.Equals(s.Address, it.Address, StringComparison.OrdinalIgnoreCase));
        }

        private void SaveServer_Click(object sender, RoutedEventArgs e)
        {
            var it = Selected; if (it == null || IsSaved(it)) return;
            var copy = it.CopyForList();
            Track(copy); Save();
            ApplyOfficial();
            UpdateButtons();
        }

        /// <summary>After a launch: put the server at the top of Recent (one row per address), keep the newest few.</summary>
        private void AddRecent(ServerItem it)
        {
            var old = _recent.FirstOrDefault(r => string.Equals(r.Address, it.Address, StringComparison.OrdinalIgnoreCase));
            if (old != null) _recent.Remove(old);
            var r2 = it.CopyForList();
            if (r2.Key.Length == 0 && old != null) { r2.Key = old.Key; r2.Punch = old.Punch; }
            r2.LastJoinedUnix = LaunchTicket.NowUnix();
            Hook(r2);
            _recent.Insert(0, r2);
            while (_recent.Count > Settings.MaxRecent) _recent.RemoveAt(_recent.Count - 1);
            if (r2.Name.Length == 0 && it.Status != null) r2.Name = WordFilter.Default.MaskText(it.Status.Name ?? "");
            UpdateCounts();
            ApplyOfficial();
        }

        // ---------------- Public ----------------

        private static HttpClient _listHttp;
        private DateTime _publicFetchedUtc = DateTime.MinValue;
        private bool _publicBusy, _publicDown;
        private int _proving;

        /// <summary>Fetches the public list (at most every 30 s), checks it, proves each new address, pings the shown ones.
        /// Off the Public tab (pingAll false) only the official rows are pinged, for the demo card.</summary>
        private async void RefreshPublic(bool pingAll = true)
        {
            if (_publicBusy || _settings.PrivacySeen == 0) return; // nothing is sent anywhere before the privacy notice
            if (DateTime.UtcNow - _publicFetchedUtc < TimeSpan.FromSeconds(30)) { foreach (var it in _public) if (pingAll || it.Official) Ping(it); return; }
            _publicBusy = true;
            string text = await FetchList();
            _publicBusy = false;
            _publicFetchedUtc = DateTime.UtcNow;
            _publicDown = text == null;
            if (text == null) { UpdateButtons(); return; }

            int dropped;
            var entries = PublicList.ParseList(text, LaunchTicket.NowUnix(), out dropped);
            var keys = entries.Select(x => x.KeyB64).ToList();
            foreach (var gone in _public.Where(p => !keys.Contains(p.Key)).ToList()) _public.Remove(gone);
            foreach (var en in entries.Take(200)) // a list far longer than any real one is not worth 1000 proofs
            {
                var have = _public.FirstOrDefault(p => p.Key == en.KeyB64);
                string addr = LaunchTicket.FormatAddress(en.Host, en.Port);
                if (have != null && string.Equals(have.Address, addr, StringComparison.OrdinalIgnoreCase)) { have.Listing = en; if (pingAll || have.Official) Ping(have); continue; }
                if (have != null) _public.Remove(have); // moved: prove the new address
                var it = new ServerItem { Name = WordFilter.Default.MaskText(en.Name ?? ""), Address = addr, Key = en.KeyB64, Punch = en.Punch, Listing = en };
                Hook(it);
                if (en.Punch) { _public.Add(it); ShowListed(it); continue; }
                Prove(it, en);
            }
            ApplyOfficial();
            UpdateButtons();
        }

        private async void Prove(ServerItem it, PublicList.Entry en)
        {
            _proving++;
            System.Net.IPEndPoint ep = null;
            try { ep = await ServerNet.Resolve(en.Host, en.Port); } catch (Exception) { }
            if (ep == null) { _proving--; UpdateDemoCard(); UpdateButtons(); return; }
            _net.Prove(ep, en.Key, ok =>
            {
                _proving--;
                if (ok && !_public.Any(p => p.Key == it.Key)) { _public.Add(it); ApplyOfficial(); Ping(it); }
                else UpdateDemoCard();
                UpdateButtons();
            });
        }

        /// <summary>A punch row before its path is open: what the signed listing says, nothing sent to it yet.</summary>
        private void ShowListed(ServerItem it)
        {
            var en = it.Listing; if (en == null) return;
            string mode = en.Mode.Length > 0 ? char.ToUpperInvariant(en.Mode[0]) + en.Mode.Substring(1) : "";
            it.SetStatus(mode + ", " + en.Players + " of " + en.Max + " players, behind a home router",
                         "Listed with " + en.Players + " of " + en.Max + " players. Hosted behind a home router: select it to open the connection.",
                         tag: en.Password ? "Password" : "", tagBrush: B("Muted"));
        }

        /// <summary>Opens the path to a punch server (once per 20 s), then runs next. Shows why when it cannot.</summary>
        private void OpenPath(ServerItem it, Action<string> next)
        {
            if (!it.Punch) { next(null); return; }
            if (DateTime.UtcNow - it.PunchedUtc < TimeSpan.FromSeconds(20)) { next(null); return; }
            byte[] key; try { key = Convert.FromBase64String(it.Key); } catch (Exception) { next("This server's key is damaged."); return; }
            it.SetStatus(it.Address, "Opening the connection through your router …", tag: "Connecting", tagBrush: B("Muted"));
            _net.Punch(key, err =>
            {
                if (err == null) it.PunchedUtc = DateTime.UtcNow;
                next(err);
            });
        }

        /// <summary>The public list. CONJ_LIST_URL (dev tests only) points it elsewhere: https, or http on this PC.</summary>
        private static string ListUrl
        {
            get
            {
                string dev = Environment.GetEnvironmentVariable("CONJ_LIST_URL");
                if (!string.IsNullOrEmpty(dev) && (dev.StartsWith("https://") || dev.StartsWith("http://127.0.0.1"))) return dev.TrimEnd('/');
                return PublicList.DefaultUrl;
            }
        }

        /// <summary>Retry under the "unavailable" note: fetch the list again now.</summary>
        private void RetryPublic_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            _publicDown = false; _publicFetchedUtc = DateTime.MinValue;
            UpdateButtons(); RefreshPublic();
        }

        private static async Task<string> FetchList()
        {
            try
            {
                if (_listHttp == null)
                {
                    System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                    _listHttp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
                    _listHttp.DefaultRequestHeaders.UserAgent.ParseAdd("ConjunctionLauncher/" + Protocol.ModVersion);
                }
                using (var resp = await _listHttp.GetAsync(ListUrl + "/v1/servers", HttpCompletionOption.ResponseHeadersRead))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    using (var s = await resp.Content.ReadAsStreamAsync())
                    {
                        var buf = new byte[PublicList.MaxListBytes + 1]; int n = 0, k;
                        while (n < buf.Length && (k = await s.ReadAsync(buf, n, buf.Length - n)) > 0) n += k;
                        if (n > PublicList.MaxListBytes) return null; // too big: hostile or broken, not parsed
                        return new System.Text.UTF8Encoding(false, true).GetString(buf, 0, n);
                    }
                }
            }
            catch (Exception) { return null; }
        }
    }
}
