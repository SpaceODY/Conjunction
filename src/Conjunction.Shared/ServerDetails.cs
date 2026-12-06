using System;
using System.Collections.Generic;
using System.Linq;

namespace Conjunction.Shared
{
    /// <summary>
    /// The launcher's expanded server row (launcher.md "Server details"): what a player can build there, in plain words, before
    /// joining. Built from the ping reply (game mode + limits since 0.11; older servers send neither: "Not reported"), the
    /// server's modpack and, for public rows not answered yet, the signed listing. Plain .NET so the tests can check the wording.
    /// </summary>
    public static class ServerDetails
    {
        public sealed class Line { public string Label { get; set; } = ""; public string Value { get; set; } = ""; public bool Muted { get; set; } public string Hint { get; set; } public override string ToString() => Label + ": " + Value; }

        public const string NotReported = "Not reported", Unknown = "Not known yet";
        private static readonly string[] Base = { "Conjunction", "Harmony2", "ModuleManager" };

        /// <param name="st">Last ping reply, or null (not answered yet / offline).</param>
        /// <param name="pack">Server modpack if fetched, else null.</param>
        /// <param name="listing">Signed public-list record, or null for a saved / recent server.</param>
        public static List<Line> Describe(ServerPing.Status st, ModPack pack, PublicList.Entry listing)
        {
            var o = new List<Line>();
            string mode = st != null && !string.IsNullOrEmpty(st.GameMode) ? st.GameMode : listing?.Mode;
            Add(o, "Game mode", !string.IsNullOrEmpty(mode) ? Title(mode) : st == null ? Unknown : NotReported);
            Add(o, "Version", VersionText(st, listing));
            Add(o, "Mods", ModsText(pack, listing));

            var l = st?.Limits;
            string none = st == null ? Unknown : NotReported; // no answer yet vs an older server that does not send limits
            Add(o, "Parts per vessel", l == null ? none : Count(l.PartsPerVessel, "part"), "Biggest craft you can launch here.");
            Add(o, "Vessels per player", l == null ? none : Count(l.VesselsPerPlayer, "vessel"), "Debris, flags, deployed science and kerbals on EVA do not count.");
            Add(o, "Parts per player", l == null ? none : Count(l.PartsPerPlayer, "part"), "All your vessels together, debris not counted.");
            Add(o, "Server part budget", l == null ? none : Count(l.PartsTotal, "part"), "Every vessel on the server together, debris included. When it is full, new launches are refused.");
            Add(o, "Launch rate", l == null ? none : l.Launches > 0 ? Count(l.Launches, "launch") + " per " + Duration(l.LaunchWindowSeconds) : "No limit", "Launches per player.");
            Add(o, "Debris cleanup", l == null ? none : l.DebrisMinutes > 0 ? "After " + Duration(l.DebrisMinutes * 60) + " unloaded" : "Off", "Debris nobody has loaded is removed after this long. Off: debris stays.");
            Add(o, "Anti-exploit", l == null ? none : l.AntiExploit ? "On" : "Off", "On: parts the server does not know and research nobody paid for are refused.");
            Add(o, "Terrain detail", l == null ? none : l.TerrainDetail > 0 ? l.TerrainPreset + " (set by server)" : "Your own setting", "Everyone uses the same terrain detail so landed vessels sit at the same height for all players.");
            return o;
        }

        private static void Add(List<Line> o, string label, string value, string hint = null)
        {
            o.Add(new Line { Label = label, Value = value, Muted = value == NotReported || value == Unknown,
                Hint = value == NotReported ? "This server runs an older Conjunction that does not report it." : value == Unknown ? "The server has not answered yet." : hint });
        }

        private static string VersionText(ServerPing.Status st, PublicList.Entry listing)
        {
            if (st == null)
                return listing != null && !string.IsNullOrEmpty(listing.Version) ? listing.Version + " (protocol " + listing.Protocol + ")" : Unknown;
            string proto = st.MinProtocol != 0 && st.MinProtocol != st.Protocol ? "protocol " + st.MinProtocol + " to " + st.Protocol : "protocol " + st.Protocol;
            bool match = Protocol.Common(st.MinProtocol, st.Protocol) != 0;
            return (string.IsNullOrEmpty(st.ModVersion) ? "?" : st.ModVersion) + " (" + proto + ")" +
                   (match ? ", matches yours" : ", you have " + Protocol.ModVersion);
        }

        /// <summary>"Stock (no extra mods)" or "3 mods: A, B, C" (+ "; needs Breaking Ground"). Conjunction, Harmony and ModuleManager are on every server.</summary>
        public static string ModsText(ModPack pack, PublicList.Entry listing)
        {
            List<string> extra, dlc = new List<string>();
            if (pack != null)
            {
                extra = new List<string>();
                foreach (var d in pack.Depends)
                {
                    if (ModCompat.IsDlc(d.Id)) { dlc.Add(ModCompat.FindDlc(d.Id).Name); continue; }
                    if (Base.Contains(d.Id, StringComparer.OrdinalIgnoreCase)) continue;
                    extra.Add(d.Id);
                }
            }
            else if (listing != null) extra = listing.Mods.Where(m => !Base.Contains(m, StringComparer.OrdinalIgnoreCase) && !ModCompat.IsDlc(m)).ToList();
            else return Unknown;
            extra = extra.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string s = extra.Count == 0 ? "Stock (no extra mods)"
                : Count(extra.Count, "mod") + ": " + string.Join(", ", extra.Take(4)) + (extra.Count > 4 ? " +" + (extra.Count - 4) + " more" : "");
            if (dlc.Count > 0) s += "; needs " + string.Join(" and ", dlc.Distinct());
            return s;
        }

        public static string Count(int n, string noun) => n <= 0 ? "No limit" : n + " " + noun + (n == 1 ? "" : noun.EndsWith("h") ? "es" : "s");

        public static string Duration(int seconds)
        {
            if (seconds <= 0) return "0 s";
            if (seconds % 3600 == 0) return seconds / 3600 + " h";
            if (seconds % 60 == 0) return seconds / 60 + " min";
            return seconds < 120 ? seconds + " s" : (seconds / 60) + " min " + (seconds % 60) + " s";
        }

        private static string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}
