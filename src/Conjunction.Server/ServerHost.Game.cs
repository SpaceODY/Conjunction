using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Conjunction.Shared;
using LiteNetLib;

namespace Conjunction.Server
{
    /// <summary>Saved in universe.json: the difficulty preset the universe starts from, and the owner's changes to it.</summary>
    public sealed class GameSettingsState
    {
        /// <summary>Fields this build does not know (written by a newer build): kept as they are on save (docs/compatibility.md).</summary>
        [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement> Extra { get; set; }
        public string Preset { get; set; } = "Normal";
        public Dictionary<string, string> Values { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// M10 Game settings tab (webadmin.md): KSP's new-game difficulty screen on the admin page. The stock settings are built
    /// in (fields and ranges as Assembly-CSharp 1.12.5 declares them; wording is our own). Each setting's default for every
    /// preset, and every mod's settings, come from a player's game (MsgType.SettingsSchema), cached per published mod list.
    /// The server sends the result to every player on entering and on every change; the client applies and locks it.
    /// </summary>
    public sealed partial class ServerHost
    {
        private static SettingsSchema.Field F(string name, string kind, string title, string tip, double min = 0, double max = 0, double step = 0, double log = 0, bool pct = false, int mode = GameSettings.ModeAny, bool newOnly = false) =>
            new SettingsSchema.Field { Name = name, Kind = kind, Title = title, Tip = tip, Min = min, Max = max, Step = step, Log = log, Percent = pct, Mode = mode, NewGameOnly = newOnly };

        private const int Career = GameSettings.ModeCareer, CareerScience = GameSettings.ModeCareer | GameSettings.ModeScience;

        /// <summary>The stock settings, in the order the page shows them. Section "basic" | "advanced" | "commnet". Basic ranges and
        /// steps: DifficultyOptionsMenu IL (read 2026-12-06, not yet confirmed in game); the others: the fields' UI attributes.</summary>
        public static readonly List<SettingsSchema.Node> StockSettings = new List<SettingsSchema.Node>
        {
            new SettingsSchema.Node { Type = "Career", Title = "Rewards and penalties", Section = "basic", Order = 0, Mode = CareerScience, Fields = {
                F("FundsGainMultiplier", "float", "Funds rewards", "How much contracts and milestones pay.", 0.1, 10, 0.1, 0, true, Career),
                F("ScienceGainMultiplier", "float", "Science rewards", "How much science experiments and recoveries give.", 0.1, 10, 0.1, 0, true, CareerScience),
                F("RepGainMultiplier", "float", "Reputation rewards", "How much reputation successes give.", 0.1, 10, 0.1, 0, true, Career),
                F("FundsLossMultiplier", "float", "Funds penalties", "How much failed contracts cost.", 0.1, 10, 0.1, 0, true, Career),
                F("RepLossMultiplier", "float", "Reputation penalties", "How much reputation failures and lost crew cost.", 0.1, 10, 0.1, 0, true, Career),
                F("RepLossDeclined", "float", "Decline penalty", "Reputation lost for declining a contract.", 0, 10, 1, 0, false, Career),
            } },
            new SettingsSchema.Node { Type = "Difficulty", Title = "Game rules", Section = "basic", Order = 1, Fields = {
                F("MissingCrewsRespawn", "bool", "Missing crews come back", "Lost astronauts return to the roster after a while."),
                F("RespawnTimer", "float", "Time until they come back (s)", "Seconds of game time before a lost astronaut returns (3600 = 1 hour).", 3600, 360000, 3600),
                F("IndestructibleFacilities", "bool", "Indestructible facilities", "Buildings at the space center cannot be damaged."),
                F("ReentryHeatScale", "float", "Re-entry heating", "How hot re-entry gets.", 0, 1.2, 0.1, 0, true),
                F("ResourceAbundance", "float", "Resource abundance", "How rich ore and other resources are.", 0.1, 1.2, 0.1, 0, true),
                F("EnableCommNet", "bool", "CommNet", "Probes need a connection to be controlled and to send science."),
                F("AllowStockVessels", "bool", "Stock vessels", "The craft that come with the game can be built."),
                F("AllowOtherLaunchSites", "bool", "Other launch sites", "Launch sites besides the pad and runway (Making History)."),
                F("persistKerbalInventories", "bool", "Astronauts keep their inventory", "Items an astronaut carries stay with them between flights."),
                F("AutoHireCrews", "bool", "Hire crews for free", "New vessels get crew without paying to hire them."),
                F("BypassEntryPurchaseAfterResearch", "bool", "Researched parts are free", "Locked by Conjunction: a node your nation researched brings its parts."),
            } },
            new SettingsSchema.Node { Type = "GameParameters+AdvancedParams", Title = "Advanced", Section = "advanced", Order = 2, Fields = {
                F("EnableKerbalExperience", "bool", "Astronaut experience", "Astronauts gain experience and level up, which unlocks their skills."),
                F("ImmediateLevelUp", "bool", "Level up at once", "Astronauts level up as soon as they earn the experience, without returning to Kerbin."),
                F("AllowNegativeCurrency", "bool", "Allow negative funds", "Spending can go below zero.", mode: 14),
                F("PressurePartLimits", "bool", "Parts break under pressure", "Parts are destroyed above their pressure limit."),
                F("GPartLimits", "bool", "Parts break under G forces", "Parts are destroyed above their G limit."),
                F("GKerbalLimits", "bool", "Astronauts pass out under G forces", "Astronauts black out and can be lost above their G tolerance."),
                F("KerbalGToleranceMult", "float", "Astronaut G tolerance", "How much G force astronauts withstand.", 0.01, 10, 10, 10),
                F("ResourceTransferObeyCrossfeed", "bool", "Fuel transfer follows crossfeed", "Manual fuel transfer only between connected tanks."),
                F("ActionGroupsAlways", "bool", "Action groups from the start", "All action groups work before the VAB and SPH are upgraded. Only for a new universe.", mode: 12, newOnly: true),
                F("BuildingImpactDamageMult", "float", "Building damage", "How much damage crashing into buildings does.", 0.01, 1, 10, 10),
                F("PartUpgradesInSandbox", "bool", "Part upgrades in sandbox", "Parts get their upgrades in sandbox games.", mode: 1),
                F("PartUpgradesInCareer", "bool", "Part upgrades", "Parts get upgrades as technology is researched.", mode: 6),
                F("EnableFullSASInSandbox", "bool", "Full SAS for everyone", "Every SAS mode without a trained pilot.", mode: 3),
            } },
            new SettingsSchema.Node { Type = "CommNet.CommNetParams", Title = "CommNet", Section = "commnet", Order = 3, Fields = {
                F("requireSignalForControl", "bool", "Control needs a signal", "Without a connection, probes cannot be controlled at all."),
                F("plasmaBlackout", "bool", "Re-entry blackout", "Re-entry plasma cuts the connection."),
                F("rangeModifier", "float", "Range", "How far antennas reach.", 0.1, 100, 100, 10),
                F("DSNModifier", "float", "Ground station power", "How strong the space center's antennas are.", 0, 100, 100, 10),
                F("occlusionMultiplierVac", "float", "Occlusion in vacuum", "How much planets block signals outside atmospheres.", 0, 1.1, 23),
                F("occlusionMultiplierAtm", "float", "Occlusion in atmosphere", "How much atmospheres block signals.", 0, 1.1, 23),
                F("enableGroundStations", "bool", "Extra ground stations", "Antennas around Kerbin besides the space center."),
            } },
        };

        /// <summary>Settings Conjunction decides; the page shows them locked.</summary>
        public static readonly Dictionary<string, (string value, string why)> LockedSettings = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            { "Difficulty.BypassEntryPurchaseAfterResearch", ("true", "A node your nation researched arrives with its parts: no second purchase.") },
            { "Difficulty.IndestructibleFacilities", ("true", "Always on with Conjunction: every player shares the space center, so nobody can damage it or has to repair it.") },
        };

        public string SchemaPath => Path.Combine(_dir, "settings-schema.json");
        private SettingsSchema _schema; private string _schemaPack; private bool _schemaLoaded;

        /// <summary>Settings reported by a player's game (defaults per preset, mod settings), for the published mod list.</summary>
        public SettingsSchema ReportedSchema
        {
            get
            {
                if (!_schemaLoaded)
                {
                    _schemaLoaded = true;
                    try
                    {
                        if (File.Exists(SchemaPath))
                        {
                            var o = MiniJson.Parse(File.ReadAllText(SchemaPath));
                            _schemaPack = MiniJson.Str(o, "modpack") ?? "";
                            _schema = SettingsSchema.FromJson(MiniJson.Str(o, "schema") ?? "{}");
                        }
                    }
                    catch (Exception e) { Log("settings-schema.json unreadable (" + e.Message + "): asking the next player again"); _schema = null; }
                }
                return _schema != null && _schemaPack == ModPackIdentity ? _schema : null;
            }
        }

        /// <summary>Which mod list the reported settings belong to (they change with the mods).</summary>
        public string ModPackIdentity => ModPackPublished && ModPack != null ? Hashing.Sha256Hex(File.ReadAllText(ModPackPath)).Substring(0, 16) : "stock";

        public GameSettingsState Game => Universe.GameSettings ?? (Universe.GameSettings = new GameSettingsState());

        /// <summary>Stock nodes first, then every other node a player's game reported (mods). Mission-builder nodes are left out.</summary>
        public List<SettingsSchema.Node> AllSettings()
        {
            var list = new List<SettingsSchema.Node>(StockSettings);
            var rep = ReportedSchema;
            if (rep != null)
                foreach (var n in rep.Nodes.OrderBy(x => x.Section, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Order))
                    if (!StockSettings.Any(s => s.Type == n.Type) && !n.Type.StartsWith("Expansions.Missions.", StringComparison.Ordinal) && n.Fields.Count > 0)
                        list.Add(n);
            return list;
        }

        /// <summary>KSP's own stock values per preset x mode, built in (webadmin/game-defaults.json, read from the game):
        /// "node.field" -> "Preset/mode" -> value. Lets the page show real numbers before anyone has joined.</summary>
        public static readonly Dictionary<string, Dictionary<string, string>> BuiltInDefaults = LoadBuiltInDefaults();

        private static Dictionary<string, Dictionary<string, string>> LoadBuiltInDefaults()
        {
            var d = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            try
            {
                using (var s = typeof(ServerHost).Assembly.GetManifestResourceStream("webadmin/game-defaults.json"))
                using (var r = new StreamReader(s))
                {
                    var vals = MiniJson.Obj(MiniJson.Parse(r.ReadToEnd()), "values");
                    if (vals != null)
                        foreach (var kv in vals)
                        {
                            var per = kv.Value as Dictionary<string, object>; if (per == null) continue;
                            var m = d[kv.Key] = new Dictionary<string, string>(StringComparer.Ordinal);
                            foreach (var pv in per) if (pv.Value != null) m[pv.Key] = pv.Value is bool b ? (b ? "true" : "false") : Convert.ToString(pv.Value, CultureInfo.InvariantCulture);
                        }
                }
            }
            catch (Exception) { /* no table: the page waits for a player's report */ }
            return d;
        }

        /// <summary>This field's default under the universe's preset and mode: a player's report first (it knows mods), then
        /// the built-in stock table; null when neither knows.</summary>
        public string DefaultOf(string node, string field)
        {
            string at = Game.Preset + "/" + (Config.GameMode ?? "career"), v = null;
            var f = ReportedSchema?.Nodes.FirstOrDefault(n => n.Type == node)?.Fields.FirstOrDefault(x => x.Name == field);
            if (f != null && f.Defaults.TryGetValue(at, out v)) return v;
            Dictionary<string, string> per;
            return BuiltInDefaults.TryGetValue(GameSettings.Key(node, field), out per) && per.TryGetValue(at, out v) ? v : null;
        }

        public object AdminGame()
        {
            int mode = GameSettings.ModeFlag(Config.GameMode);
            var nodes = new List<object>();
            foreach (var n in AllSettings())
            {
                if ((n.Mode & mode) == 0) continue;
                var fields = new List<object>();
                foreach (var f in n.Fields)
                {
                    if ((f.Mode & mode) == 0 || f.Kind == "string" && string.IsNullOrEmpty(f.Title)) continue; // spacers
                    string key = GameSettings.Key(n.Type, f.Name), v; (string value, string why) lk;
                    bool locked = LockedSettings.TryGetValue(key, out lk);
                    Game.Values.TryGetValue(key, out v);
                    fields.Add(new
                    {
                        key, name = f.Name, kind = f.Kind, title = string.IsNullOrEmpty(f.Title) ? f.Name : f.Title, tip = f.Tip, min = f.Min, max = f.Max, step = f.Step, log = f.Log,
                        percent = f.Percent, newGameOnly = f.NewGameOnly, options = f.Options, value = locked ? lk.value : v, @default = DefaultOf(n.Type, f.Name),
                        locked, lockedWhy = locked ? lk.why : ""
                    });
                }
                if (fields.Count > 0)
                    nodes.Add(new { type = n.Type, title = string.IsNullOrEmpty(n.Title) ? n.Type : n.Title, section = StockSettings.Contains(n) ? n.Section : "mod", modSection = StockSettings.Contains(n) ? "" : n.Section, fields });
            }
            return new
            {
                mode = Config.GameMode, preset = Game.Preset, presets = GameSettings.Presets.Where(p => p != "Custom").ToList(), changed = Game.Values.Count, nodes,
                start = new { funds = Config.StartFunds, science = Config.StartScience, reputation = Config.StartReputation },
                startDefaults = new { funds = DefaultOf("Career", "StartingFunds"), science = DefaultOf("Career", "StartingScience"), reputation = DefaultOf("Career", "StartingReputation") },
                reported = ReportedSchema != null, modsListed = ModPackPublished
            };
        }

        /// <summary>Main thread. Replaces the preset and the owner's changes (null value = back to the preset's default). Null or why not.</summary>
        public string SetGameSettings(string preset, IDictionary<string, string> values, string by)
        {
            if (Array.IndexOf(GameSettings.Presets, preset) < 0 || preset == "Custom") return "Preset: Easy, Normal, Moderate or Hard";
            if (values != null && values.Count > GameSettings.MaxValues) return "Too many settings";
            var all = AllSettings();
            var clean = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in values ?? new Dictionary<string, string>())
            {
                if (kv.Value == null || LockedSettings.ContainsKey(kv.Key)) continue;
                string node, field;
                if (!GameSettings.Split(kv.Key, out node, out field)) return "\"" + Clip(kv.Key) + "\" is not a setting";
                var f = all.FirstOrDefault(n => n.Type == node)?.Fields.FirstOrDefault(x => x.Name == field);
                if (f == null) return "\"" + Clip(kv.Key) + "\" is not a setting this server knows";
                string why = CheckValue(f, kv.Value, out string v);
                if (why != null) return (string.IsNullOrEmpty(f.Title) ? f.Name : f.Title) + ": " + why;
                clean[kv.Key] = v;
            }
            Game.Preset = preset; Game.Values = clean; _universeDirty = true;
            Log("Game settings: " + preset + ", " + clean.Count + " changed (" + Clean(by) + ")");
            foreach (var c in _conns.Values) if (c.InUniverse) SendGameSettings(c);
            return null;
        }

        private static string CheckValue(SettingsSchema.Field f, string text, out string value)
        {
            value = (text ?? "").Trim();
            switch (f.Kind)
            {
                case "bool":
                    if (value.Equals("true", StringComparison.OrdinalIgnoreCase)) { value = "true"; return null; }
                    if (value.Equals("false", StringComparison.OrdinalIgnoreCase)) { value = "false"; return null; }
                    return "on or off";
                case "int":
                case "float":
                    double d;
                    if (!GameSettings.TryNum(value, out d)) return "a number";
                    if (f.Max > f.Min && (d < f.Min - 1e-9 || d > f.Max + 1e-9)) return "between " + GameSettings.Num(f.Min) + " and " + GameSettings.Num(f.Max);
                    if (f.Kind == "int") { if (d != Math.Floor(d)) return "a whole number"; value = ((long)d).ToString(CultureInfo.InvariantCulture); }
                    else value = GameSettings.Num(d);
                    return null;
                case "enum":
                    if (!f.Options.Contains(value)) return "one of " + string.Join(", ", f.Options);
                    return null;
                default:
                    return value.Length > 200 ? "200 characters at most" : null;
            }
        }

        /// <summary>To one player: the preset, every change and the locked values; asks for the schema when none is cached.</summary>
        private void SendGameSettings(Conn c)
        {
            var values = new Dictionary<string, string>(Game.Values, StringComparer.Ordinal);
            foreach (var l in LockedSettings) values[l.Key] = l.Value.value;
            _writer.Reset();
            GameSettings.Write(_writer, Game.Preset, ReportedSchema == null, values);
            c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>A player's game reported its settings (defaults and mod settings). Kept for this mod list.</summary>
        private void OnSettingsSchema(Conn c, byte[] data)
        {
            if (ReportedSchema != null) return;
            SettingsSchema s;
            try { s = SettingsSchema.FromJson(ModPack.Decompress(data, GameSettings.MaxSchemaBytes * 4)); }
            catch (Exception e) { Log("Game settings: " + c.Name + " sent settings that could not be read (" + e.Message + ")"); return; }
            if (s.Nodes.Count == 0 || s.Nodes.Count > 200 || s.Nodes.Sum(n => n.Fields.Count) > GameSettings.MaxValues) return;
            _schema = s; _schemaPack = ModPackIdentity; _schemaLoaded = true;
            try { File.WriteAllText(SchemaPath, MiniJson.Write(new Dictionary<string, object> { { "modpack", _schemaPack }, { "from", c.Name }, { "utc", DateTime.UtcNow.ToString("o") }, { "schema", s.ToJson() } })); }
            catch (Exception e) { Log("Game settings: could not save settings-schema.json (" + e.Message + ")"); }
            Log("Game settings: " + s.Nodes.Count + " setting groups reported by " + c.Name + "'s game");
        }
    }
}
