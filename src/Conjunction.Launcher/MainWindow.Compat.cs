using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Conjunction.Shared;

namespace Conjunction.Launcher
{
    /// <summary>
    /// SpaceODY's mod compatibility data (ModCompatData): the built-in copy or the cached newer one at start, then the repo's
    /// copy once the privacy notice was seen. A newer signed copy replaces the quick list, tested versions and blocklist
    /// without a new launcher. While the repo is private the fetch gets a 404 and the built-in copy stays.
    /// </summary>
    public partial class MainWindow
    {
        private string CompatCache => Path.Combine(Sync.LocalCache.DefaultRoot, ModCompatData.CacheName);
        private bool _compatFetched;

        private void LoadCompat()
        {
            try { ModCompatData.LoadLocal(CompatCache); } catch (Exception) { }
        }

        private async void FetchCompat()
        {
            if (_compatFetched || _settings == null || _settings.PrivacySeen == 0) return; // nothing is sent before the privacy notice
            _compatFetched = true;
            string text = await Task.Run(async () =>
            {
                try
                {
                    using (var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) })
                    {
                        h.DefaultRequestHeaders.UserAgent.ParseAdd("ConjunctionLauncher/" + Protocol.ModVersion);
                        using (var r = await h.GetAsync(ModCompatData.RepoUrl).ConfigureAwait(false))
                        {
                            if (!r.IsSuccessStatusCode) return null;
                            var b = await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            return b.Length <= ModCompatData.MaxBytes ? System.Text.Encoding.UTF8.GetString(b) : null;
                        }
                    }
                }
                catch (Exception) { return null; }
            });
            if (text != null && ModCompatData.Offer(text, CompatCache) && _catalog != null) ShowResults();
        }
    }
}
