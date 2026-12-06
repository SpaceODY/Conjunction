using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using Conjunction.Shared;

namespace Conjunction.Launcher
{
    /// <summary>One row of the server list. Name/Address/Password are saved; the rest is live status.</summary>
    public sealed class ServerItem : INotifyPropertyChanged
    {
        public string Name { get; set; } = "";
        public string Address { get; set; } = "";
        public string Password { get; set; } = "";

        // Streamer-safe: addresses stay hidden on screen until the player presses Show addresses.
        public static bool ShowAddresses;
        public string Title => Name.Length > 0 ? Name : ShowAddresses ? Address : "Unnamed server";
        private string _line2 = "", _summary = "";
        public string Line2 => Mask(_line2);
        public string Players { get; private set; } = "";
        public string PingText { get; private set; } = "";
        /// <summary>Short status word on the right ("Offline", "Password", "Update needed"); empty when all is normal.</summary>
        public string Tag { get; private set; } = "";
        public Brush TagBrush { get; private set; } = Brushes.Gray;
        /// <summary>Signal bars for the round trip (Theme.md "Server status"): lit bars use the text colour, unlit the hairline.</summary>
        public Brush Bar1 { get; private set; } = Unlit;
        public Brush Bar2 { get; private set; } = Unlit;
        public Brush Bar3 { get; private set; } = Unlit;
        public Brush Bar4 { get; private set; } = Unlit;
        public double RowOpacity { get; private set; } = 1;
        public ServerPing.Status Status { get; private set; }

        public string Summary => Mask(_summary);

        /// <summary>The text with this server's address (and its host name alone) replaced, unless addresses are shown.</summary>
        public string Mask(string text)
        {
            if (ShowAddresses || string.IsNullOrEmpty(text) || Address.Length == 0) return text ?? "";
            text = text.Replace(Address, "address hidden");
            int c = Address.LastIndexOf(':'); string host = c > 0 && Address.IndexOf(':') == c ? Address.Substring(0, c) : Address;
            return host.Length > 0 ? text.Replace(host, "address hidden") : text;
        }
        public void Remask() { Changed(nameof(Title)); Changed(nameof(Line2)); StatusChanged?.Invoke(); }
        /// <summary>Paid expansions the server's modpack lists ("Needs Making History"); empty when none or not known yet.</summary>
        public string Needs { get; private set; } = "";
        public Brush NeedsBrush { get; private set; } = Brushes.Gray;
        public string NeedsLong { get; private set; } = "";
        public DateTime PackCheckedUtc = DateTime.MinValue;
        public List<string> NeedDlc = new List<string>(); // CKAN ids, e.g. MakingHistory-DLC
        public void SetNeeds(string shortText, string longText, Brush brush)
        {
            Needs = shortText ?? ""; NeedsLong = longText ?? ""; NeedsBrush = brush ?? Brushes.Gray;
            StatusChanged?.Invoke();
            Changed(nameof(Needs)); Changed(nameof(NeedsBrush));
        }
        public event Action StatusChanged;

        public static Brush Lit = Brushes.White, Unlit = Brushes.Gray;
        public static int BarsFor(int ms) { return ms < 0 ? 0 : ms < 60 ? 4 : ms < 120 ? 3 : ms < 250 ? 2 : 1; }

        /// <summary>ms &lt; 0: no answer (no bars). dim: the server is unreachable, so the whole row steps back.</summary>
        public void SetStatus(string line2, string summary, ServerPing.Status st = null, int ms = -1, string tag = "", Brush tagBrush = null, bool dim = false)
        {
            _line2 = line2 ?? ""; _summary = summary ?? ""; Status = st; Tag = tag ?? ""; TagBrush = tagBrush ?? Brushes.Gray;
            Players = st != null ? st.Players + "/" + st.MaxPlayers + " players" : "";
            PingText = st != null && ms >= 0 ? ms + " ms" : "";
            int n = st != null ? BarsFor(ms) : 0;
            Bar1 = n >= 1 ? Lit : Unlit; Bar2 = n >= 2 ? Lit : Unlit; Bar3 = n >= 3 ? Lit : Unlit; Bar4 = n >= 4 ? Lit : Unlit;
            RowOpacity = dim ? 0.55 : 1;
            StatusChanged?.Invoke();
            foreach (var p in new[] { nameof(Line2), nameof(Players), nameof(PingText), nameof(Tag), nameof(TagBrush), nameof(Bar1), nameof(Bar2), nameof(Bar3), nameof(Bar4), nameof(RowOpacity) }) Changed(p);
        }
        public void Refresh() { Changed(nameof(Title)); }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Changed(string p) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p)); }
    }

    /// <summary>ConjunctionLauncher.json beside the exe: player name, KSP folder, servers (passwords stay on this PC).</summary>
    internal sealed class Settings
    {
        public string PlayerName = "", KspDir = "";
        public bool CloseOnLaunch = true;
        public int PrivacySeen;   // version of the privacy notice the player confirmed (0: never; shown before anything else)
        public bool SetupDone;    // first-run setup finished (a KSP just for Conjunction chosen and prepared)
        public readonly List<ServerItem> Servers = new List<ServerItem>();

        public static string PathFor(string exeDir) { return Path.Combine(exeDir, "ConjunctionLauncher.json"); }

        public static Settings Load(string path)
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(path)) return s;
                var root = MiniJson.Parse(File.ReadAllText(path));
                s.PlayerName = MiniJson.Str(root, "playerName") ?? "";
                s.KspDir = MiniJson.Str(root, "kspDir") ?? "";
                s.CloseOnLaunch = (MiniJson.Str(root, "closeOnLaunch") ?? "true") == "true";
                int.TryParse(MiniJson.Str(root, "privacySeen") ?? "0", out s.PrivacySeen);
                s.SetupDone = MiniJson.Str(root, "setupDone") == "true";
                var list = MiniJson.Arr(root, "servers");
                if (list != null)
                    foreach (var o in list)
                    {
                        var it = new ServerItem { Name = MiniJson.Str(o, "name") ?? "", Address = MiniJson.Str(o, "address") ?? "", Password = MiniJson.Str(o, "password") ?? "" };
                        if (it.Address.Length > 0) s.Servers.Add(it);
                    }
            }
            catch (Exception) { /* unreadable: start fresh, the old file is overwritten on the next save */ }
            return s;
        }

        public void Save(string path)
        {
            var list = new List<object>();
            foreach (var it in Servers)
                list.Add(new Dictionary<string, object> { { "name", it.Name }, { "address", it.Address }, { "password", it.Password } });
            var root = new Dictionary<string, object>
            {
                { "playerName", PlayerName }, { "kspDir", KspDir }, { "closeOnLaunch", CloseOnLaunch },
                { "privacySeen", PrivacySeen }, { "setupDone", SetupDone }, { "servers", list },
            };
            File.WriteAllText(path, MiniJson.Write(root));
        }
    }
}
