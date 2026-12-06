using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Conjunction.Server
{
    public sealed class ServerConfig
    {
        public string ServerName { get; set; } = "Conjunction server";
        public int Port { get; set; } = Shared.Protocol.DefaultPort;
        public int MaxPlayers { get; set; } = 8;
        /// <summary>"refuse" (default), "warn" or "off": what to do when a player's part list differs.</summary>
        public string PartsCheck { get; set; } = "refuse";
        /// <summary>R6: copy universe.json + vessels/ to backups/ this often while anyone is in the universe (0 = never).</summary>
        public int BackupMinutes { get; set; } = 10;
        /// <summary>R6: how many backups to keep (oldest deleted first).</summary>
        public int BackupKeep { get; set; } = 12;
        /// <summary>M8: a client sending this many malformed messages is disconnected (0 = never).</summary>
        public int MaxBadMessages { get; set; } = 200;
        /// <summary>security: players must type this to join ("" = open server). Set it whenever the address is public (playit.gg).</summary>
        public string Password { get; set; } = "";
        /// <summary>M7: "career" (default), "science" or "sandbox". Progression is per nation.</summary>
        public string GameMode { get; set; } = "career";
        public double StartFunds { get; set; } = 25000;
        public float StartScience { get; set; } = 0;
        public float StartReputation { get; set; } = 0;

        // M10 web admin (webadmin.md). Its own TCP port; never the UDP game port, never tunnelled by playit.gg.
        /// <summary>Serve the admin page at all.</summary>
        public bool AdminEnabled { get; set; } = true;
        /// <summary>Address the admin page listens on. 127.0.0.1 (default) = this machine only; reach it remotely through an SSH
        /// tunnel, or set a private address such as the machine's Tailscale IP. Never 0.0.0.0 on a machine with a public address.</summary>
        public string AdminBind { get; set; } = "127.0.0.1";
        public int AdminPort { get; set; } = 7655;
        /// <summary>Type a new admin password here and restart: the server hashes it into AdminPasswordHash and blanks this field.
        /// Empty and no hash yet = a random one is made and printed on the console once.</summary>
        public string AdminPassword { get; set; } = "";
        public string AdminPasswordHash { get; set; } = "";
        /// <summary>Extra host names the page answers to (for example a Tailscale MagicDNS name). localhost and AdminBind always work.</summary>
        public List<string> AdminHosts { get; set; } = new List<string>();
        /// <summary>A kicked player cannot rejoin for this long (their game reconnects by itself otherwise).</summary>
        public int KickMinutes { get; set; } = 5;
    }

    /// <summary>M10: a banned player. The name and the player's secret (hashed) are both refused, so a new name does not get around it.</summary>
    public sealed class BanRecord
    {
        public string Name { get; set; } = "";
        public string SecretHash { get; set; } = "";
        public string Reason { get; set; } = "";
        public DateTime Utc { get; set; }
        /// <summary>DateTime.MaxValue = permanent; otherwise a kick that runs out.</summary>
        public DateTime UntilUtc { get; set; } = DateTime.MaxValue;
    }

    public sealed class BanList { public List<BanRecord> Bans { get; set; } = new List<BanRecord>(); }

    public sealed class KnownPlayer
    {
        public string SecretHash { get; set; } = "";
        public DateTime FirstSeenUtc { get; set; }
        public DateTime LastSeenUtc { get; set; }
        /// <summary>Universe time this player had reached when last seen (they may have warped ahead).</summary>
        public double UniverseTime { get; set; }
        /// <summary>M7: the nation this player belongs to ("" = none yet).</summary>
        public string Nation { get; set; } = "";
        /// <summary>M8: this player's own stock scenarios (Protocol.PlayerScenarios), deflated ConfigNode text, opaque.</summary>
        public Dictionary<string, byte[]> Scenarios { get; set; } = new Dictionary<string, byte[]>();
    }

    public sealed class RaceFirstRecord
    {
        public string Path { get; set; } = ""; public string Nation { get; set; } = ""; public string Player { get; set; } = "";
        public DateTime Utc { get; set; } public double UT { get; set; }
    }

    /// <summary>M7: a nation as the server stores it (the name is the key in Universe.Nations).</summary>
    public sealed class Nation
    {
        public string Color { get; set; } = "#ffffff";
        public string Flag { get; set; } = "";
        public string Founder { get; set; } = "";
        public DateTime FoundedUtc { get; set; }
        // M7 step 3: progression (career / science). Funds etc. change by deltas only, so concurrent spends add up (R4).
        public double Funds { get; set; } = double.NaN;  // NaN = not started: taken from the config start values
        public float Science { get; set; }
        public float Reputation { get; set; }
        public List<string> Techs { get; set; } = new List<string>();
        public List<string> Progress { get; set; } = new List<string>();
    }

    /// <summary>Everything the server persists. Grows with each milestone.</summary>
    /// <summary>M8 (R3): one astronaut. Node is the client's deflated ProtoCrewMember ConfigNode, kept opaque.</summary>
    public sealed class KerbalRecord
    {
        public string Owner { get; set; } = "";
        public byte Status { get; set; }
        public byte[] Node { get; set; } = new byte[0];
        public DateTime ChangedUtc { get; set; }
    }

    public sealed class Universe
    {
        public int FormatVersion { get; set; } = 1;
        // The reference install: taken from the first player who ever joins. Everyone must match it.
        public string KspVersion { get; set; } = "";
        public string Dlc { get; set; } = "";
        public int PartCount { get; set; }
        public string PartsHash { get; set; } = "";
        public Dictionary<string, KnownPlayer> Players { get; set; } = new Dictionary<string, KnownPlayer>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The common universe clock, seconds. Runs in real time only while someone is in the universe (R1).</summary>
        public double CommonTime { get; set; }

        /// <summary>M7: nations by name (case-insensitive).</summary>
        /// <summary>M7: the space-race board, first nation per stock milestone path, in the order they happened.</summary>
        public List<RaceFirstRecord> Firsts { get; set; } = new List<RaceFirstRecord>();

        public Dictionary<string, Nation> Nations { get; set; } = new Dictionary<string, Nation>(StringComparer.OrdinalIgnoreCase);

        /// <summary>M8 (R3): every astronaut by name, each owned by one player.</summary>
        public Dictionary<string, KerbalRecord> Kerbals { get; set; } = new Dictionary<string, KerbalRecord>(StringComparer.OrdinalIgnoreCase);

        public bool HasReference => KspVersion.Length > 0;
    }

    public static class Store
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }; // Nation.Funds starts as NaN

        public static T Load<T>(string path) where T : new()
        {
            if (!File.Exists(path)) return new T();
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), Options) ?? new T();
        }

        /// <summary>Write to a temp file and swap, so a crash mid-write cannot corrupt the save.</summary>
        public static void Save<T>(string path, T value)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options), new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
    }
}
