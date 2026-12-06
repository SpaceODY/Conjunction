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

        public string Title => Name.Length > 0 ? Name : Address;
        public string Line2 { get; private set; } = "";
        public string Right { get; private set; } = "";
        public Brush Dot { get; private set; } = Brushes.Gray;
        public ServerPing.Status Status { get; private set; }

        public string Summary { get; private set; } = "";
        public event Action StatusChanged;

        public void SetStatus(string line2, string right, Brush dot, string summary, ServerPing.Status st = null)
        {
            Line2 = line2; Right = right; Dot = dot; Status = st; Summary = summary;
            StatusChanged?.Invoke();
            Changed(nameof(Line2)); Changed(nameof(Right)); Changed(nameof(Dot));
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
                { "playerName", PlayerName }, { "kspDir", KspDir }, { "closeOnLaunch", CloseOnLaunch }, { "servers", list },
            };
            File.WriteAllText(path, MiniJson.Write(root));
        }
    }
}
