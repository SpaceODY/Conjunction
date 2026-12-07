using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Conjunction.Server
{
    public sealed class ServerConfig
    {
        /// <summary>Fields this build does not know (written by a newer build): kept as they are on save (docs/compatibility.md).</summary>
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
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
        /// <summary>Most ships in one contact bubble (simulated by one PC). Larger groups split into bubbles side by side.</summary>
        public int BubbleMax { get; set; } = 8;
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
        /// Empty and no hash yet = the default "admin"; the page suggests changing it at sign-in (suggested, never forced).</summary>
        public string AdminPassword { get; set; } = "";
        public string AdminPasswordHash { get; set; } = "";
        /// <summary>True while the admin password is still the default "admin".</summary>
        public bool AdminPasswordDefault { get; set; }
        /// <summary>The owner chose Skip on the "change your password" prompt: stop asking.</summary>
        public bool AdminPasswordSkipped { get; set; }
        /// <summary>The host has read the web admin's privacy notice (shown once at the first sign-in; About keeps it).</summary>
        public bool PrivacyNoticeSeen { get; set; }
        /// <summary>Extra host names the page answers to (for example a Tailscale MagicDNS name). localhost and AdminBind always work.</summary>
        public List<string> AdminHosts { get; set; } = new List<string>();
        /// <summary>Chat: extra words this server refuses (whole words; letters look-alikes and repeats are caught too). A line
        /// with one is not sent, and a player name with one cannot join. The built-in swear filter only hides words.</summary>
        public List<string> ChatBlocklist { get; set; } = new List<string>();
        /// <summary>A kicked player cannot rejoin for this long (their game reconnects by itself otherwise).</summary>
        public int KickMinutes { get; set; } = 5;
        /// <summary>Ask GitHub every 6 hours whether a newer Conjunction release (or pre-release) is out. Sends nothing but the request.</summary>
        public bool UpdateCheck { get; set; } = true;
        /// <summary>Let the admin page install a release itself (download, SHA-256 check, self-test, backup, swap, restart). Off by default.</summary>
        public bool AllowUpgrade { get; set; } = false;
        /// <summary>Admin page wallpaper: "" = this release's photo, a gallery id, or "custom" (the uploaded image).</summary>
        public string AdminWallpaper { get; set; } = "";
        /// <summary>Random, made at first use: machine bans store HMAC(MachineSalt, client hash), so they mean nothing on another server.</summary>
        public string MachineSalt { get; set; } = "";

        // Public server list (serverlist.md). Off by default: nothing about this server is sent anywhere unless Public is true.
        /// <summary>Show this server in the launcher's public server list.</summary>
        public bool Public { get; set; } = false;
        /// <summary>Required when Public: the address players connect to, e.g. your playit.gg address ("name.ply.gg") or a domain.
        /// "auto" = publish the internet address the list sees (your home IP: only for a port-forwarded server).</summary>
        public string PublicAddress { get; set; } = "";
        /// <summary>The port players connect to (playit.gg gives its own). 0 = the server's UDP port.</summary>
        public int PublicPort { get; set; } = 0;
        public string ListUrl { get; set; } = Shared.PublicList.DefaultUrl;

        // Anti-spam limits and quick anti-exploit checks (limits.md). -1 = auto: strict when Public is on, generous when not. 0 = no limit.
        /// <summary>Most parts a vessel may have when it is launched (docking may grow a station past it later).</summary>
        public int MaxPartsPerVessel { get; set; } = -1;
        /// <summary>Most vessels one player may own (debris, kerbals on EVA, flags and asteroids not counted).</summary>
        public int MaxVesselsPerPlayer { get; set; } = -1;
        /// <summary>Most parts in all of one player's vessels together (debris not counted).</summary>
        public int MaxPartsPerPlayer { get; set; } = -1;
        /// <summary>Most parts on the whole server, debris included. New debris over it is not kept.</summary>
        public int MaxPartsTotal { get; set; } = -1;
        /// <summary>Launches one player may make per LaunchWindowSeconds.</summary>
        public int MaxLaunches { get; set; } = -1;
        public int LaunchWindowSeconds { get; set; } = -1;
        /// <summary>Debris nobody has loaded (flying near it) is removed after this many minutes.</summary>
        public int DebrisMinutes { get; set; } = -1;
        /// <summary>Terrain detail every player uses while connected: auto (= High, KSP's default), Low, Default, High, or any
        /// (each player's own; landed vessels may then sit a few cm apart between players).</summary>
        public string TerrainDetail { get; set; } = "auto";
        /// <summary>"auto" (SpaceODY's mod compatibility default: off), "off": colliders that mods add to the ground (Parallax
        /// rocks and the like) are turned off for every player; "on" only when every player runs the same such mod and settings.</summary>
        public string ModTerrainColliders { get; set; } = "auto";
        /// <summary>Ships other players are flying are solid (default). false: players pass through each other's flown ships
        /// (no bumps, and no shared physics from a bump); empty and base-anchored ships stay solid; docking still works.</summary>
        public bool VesselCollisions { get; set; } = true;
        /// <summary>"auto" (on when Public), "on" or "off": refuse vessels with parts the server's part list lacks, research
        /// only with the science paid, flag impossible position jumps to the admin.</summary>
        public string AntiExploit { get; set; } = "auto";

        // Opt-in player diagnostics (diagnostics.md, PRIVACY.md). Off by default. Games send diagnostics only to servers on
        // SpaceODY's signed official list, so turning this on anywhere else stores nothing: it is for the official demo server.
        /// <summary>Keep diagnostics that players chose to send (official servers only).</summary>
        public bool Diagnostics { get; set; } = false;
        /// <summary>Diagnostics are deleted after this many days (at most 30).</summary>
        public int DiagnosticsDays { get; set; } = Shared.Diagnostics.RetentionDays;
        /// <summary>Largest the diagnostics folder may grow (MB); uploads are refused beyond it.</summary>
        public long DiagnosticsMaxMB { get; set; } = Shared.Diagnostics.DefaultStoreMB;
    }

    /// <summary>
    /// M10: a ban or a timed kick. Any one of its keys matching refuses the join:
    /// - identity: the name (ByName) and the player's identity keys ("key:&lt;base64 Ed25519 public key&gt;" from protocol 16; "secret:&lt;sha256&gt;" for protocol-15 players),
    /// - Addresses: IPs or CIDR ranges ("203.0.113.7", "203.0.113.0/24", IPv6 too),
    /// - Machines: client-reported machine hashes, salted again with this server's MachineSalt (a deterrent, can be spoofed).
    /// </summary>
    public sealed class BanRecord
    {
        /// <summary>Fields this build does not know (written by a newer build): kept as they are on save (docs/compatibility.md).</summary>
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public bool ByName { get; set; } = true;
        /// <summary>Old files only (read and moved into Identities as "secret:...").</summary>
        public string SecretHash { get; set; } = "";
        public List<string> Identities { get; set; } = new List<string>();
        public List<string> Addresses { get; set; } = new List<string>();
        public List<string> Machines { get; set; } = new List<string>();
        public string Reason { get; set; } = "";
        public string By { get; set; } = "";
        public DateTime Utc { get; set; }
        /// <summary>DateTime.MaxValue = until lifted; otherwise it runs out (timed ban or kick).</summary>
        public DateTime UntilUtc { get; set; } = DateTime.MaxValue;
        public bool IsKick { get; set; }
    }

    /// <summary>One line of the ban history (bans, kicks, lifts and expiries), newest last.</summary>
    public sealed class BanEvent
    {
        /// <summary>Fields this build does not know (written by a newer build): kept as they are on save (docs/compatibility.md).</summary>
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
        public DateTime Utc { get; set; }
        public string Action { get; set; } = "";
        public string Name { get; set; } = "";
        public string Detail { get; set; } = "";
        public string By { get; set; } = "";
    }

    public sealed class BanList
    {
        /// <summary>Fields this build does not know (written by a newer build): kept as they are on save (docs/compatibility.md).</summary>
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
        public List<BanRecord> Bans { get; set; } = new List<BanRecord>();
        public List<BanEvent> History { get; set; } = new List<BanEvent>();
    }

    public sealed class KnownPlayer
    {
        /// <summary>Fields this build does not know (written by a newer build): kept as they are on save (docs/compatibility.md).</summary>
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
        /// <summary>16: the player's Ed25519 public key (base64). This is the player; the dictionary key is only their label.</summary>
        public string PublicKey { get; set; } = "";
        /// <summary>Protocol 15 and older: SHA-256 of the player's secret. Cleared when the account moves to a key.</summary>
        public string SecretHash { get; set; } = "";
        public DateTime FirstSeenUtc { get; set; }
        public DateTime LastSeenUtc { get; set; }
        /// <summary>Universe time this player had reached when last seen (they may have warped ahead).</summary>
        public double UniverseTime { get; set; }
        /// <summary>M7: the nation this player belongs to ("" = none yet).</summary>
        public string Nation { get; set; } = "";
        /// <summary>M8: this player's own stock scenarios (Protocol.PlayerScenarios), deflated ConfigNode text, opaque.</summary>
        public Dictionary<string, byte[]> Scenarios { get; set; } = new Dictionary<string, byte[]>();
        /// <summary>For bans: the address they last joined from, and their machine hash salted with this server's MachineSalt.</summary>
        public string LastAddress { get; set; } = "";
        public string Machine { get; set; } = "";
    }

    public sealed class RaceFirstRecord
    {
        /// <summary>Fields this build does not know (written by a newer build): kept as they are on save (docs/compatibility.md).</summary>
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
        public string Path { get; set; } = ""; public string Nation { get; set; } = ""; public string Player { get; set; } = "";
        public DateTime Utc { get; set; } public double UT { get; set; }
    }

    /// <summary>M7: a nation as the server stores it (the name is the key in Universe.Nations).</summary>
    public sealed class Nation
    {
        /// <summary>Fields this build does not know (written by a newer build): kept as they are on save (docs/compatibility.md).</summary>
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
        public string Color { get; set; } = "#ffffff";
        public string Flag { get; set; } = "";
        public string Founder { get; set; } = "";
        public DateTime FoundedUtc { get; set; }
        /// <summary>Join password set by the founder, PBKDF2 hash only ("" = anyone may join). Added after 0.12.1-b (default = open).</summary>
        public string JoinHash { get; set; } = "";
        /// <summary>Players the founder removed: they cannot join again until the founder (or the admin) lets them back in.</summary>
        public List<string> Barred { get; set; } = new List<string>();
        // M7 step 3: progression (career / science). Funds etc. change by deltas only, so concurrent spends add up (R4).
        public double Funds { get; set; } = double.NaN;  // NaN = not started: taken from the config start values
        public float Science { get; set; }
        public float Reputation { get; set; }
        public List<string> Techs { get; set; } = new List<string>();
        public List<string> Progress { get; set; } = new List<string>();
        // Space Center buildings: id ("SpaceCenter/AstronautComplex") -> normalised level 0..1, shared by the nation.
        public Dictionary<string, float> Facilities { get; set; } = new Dictionary<string, float>();
    }

    /// <summary>Everything the server persists. Grows with each milestone.</summary>
    /// <summary>M8 (R3): one astronaut. Node is the client's deflated ProtoCrewMember ConfigNode, kept opaque.</summary>
    public sealed class KerbalRecord
    {
        /// <summary>Fields this build does not know (written by a newer build): kept as they are on save (docs/compatibility.md).</summary>
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
        public string Owner { get; set; } = "";
        public byte Status { get; set; }
        public byte[] Node { get; set; } = new byte[0];
        public DateTime ChangedUtc { get; set; }
    }

    public sealed class Universe
    {
        /// <summary>Fields this build does not know (written by a newer build): kept as they are on save (docs/compatibility.md).</summary>
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; }
        public int FormatVersion { get; set; } = 1;
        // The reference install: taken from the first player who ever joins. Everyone must match it.
        public string KspVersion { get; set; } = "";
        public string Dlc { get; set; } = "";
        public int PartCount { get; set; }
        public string PartsHash { get; set; } = "";
        /// <summary>Anti-exploit (limits.md): the reference install's part names (hash = PartsHash) and tech costs, from the first
        /// player whose game matches it (MsgType.Reference). Empty = not known yet: those checks wait.</summary>
        public List<string> PartNames { get; set; } = new List<string>();
        public Dictionary<string, int> TechCosts { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);
        public Dictionary<string, KnownPlayer> Players { get; set; } = new Dictionary<string, KnownPlayer>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The common universe clock, seconds. Runs in real time only while someone is in the universe (R1).</summary>
        public double CommonTime { get; set; }

        /// <summary>M10: the difficulty preset and the owner's changes (Game settings tab), applied by every client.</summary>
        public GameSettingsState GameSettings { get; set; } = new GameSettingsState();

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
