using System;
using System.Collections.Generic;
using System.Globalization;
using LiteNetLib.Utils;

namespace Conjunction.Shared
{
    /// <summary>
    /// The universe's gameplay settings (webadmin.md "Game settings tab"): the KSP difficulty preset plus the owner's changes,
    /// as "node.field" -> invariant text. node = Difficulty | Career | a CustomParameterNode's full type name
    /// (GameParameters+AdvancedParams, CommNet.CommNetParams, a mod's type); field = the C# field name.
    /// The server decides them; every client applies them on entering and whenever they change, and keeps them locked.
    /// </summary>
    public static class GameSettings
    {
        public static readonly string[] Presets = { "Easy", "Normal", "Moderate", "Hard", "Custom" };
        public const int MaxValues = 2000;
        public const int MaxSchemaBytes = 256 * 1024;

        /// <summary>GameParameters.GameMode flags (Assembly-CSharp 1.12.5).</summary>
        public const int ModeSandbox = 1, ModeScience = 2, ModeCareer = 4, ModeAny = 15;

        public static int ModeFlag(string gameMode) =>
            gameMode == "career" ? ModeCareer : gameMode == "science" ? ModeScience : ModeSandbox;

        /// <summary>Key = node + "." + field. A node's type name may hold dots itself, so split at the last one.</summary>
        public static string Key(string node, string field) => node + "." + field;
        public static bool Split(string key, out string node, out string field)
        {
            int i = (key ?? "").LastIndexOf('.');
            node = i > 0 ? key.Substring(0, i) : ""; field = i > 0 ? key.Substring(i + 1) : "";
            return i > 0 && i < key.Length - 1;
        }

        /// <summary>S->C: MsgType.GameSettings.</summary>
        public static void Write(NetDataWriter w, string preset, bool wantSchema, IDictionary<string, string> values)
        {
            w.Put((byte)MsgType.GameSettings);
            w.Put(preset ?? "Normal"); w.Put(wantSchema);
            w.Put((ushort)Math.Min(values?.Count ?? 0, MaxValues));
            int n = 0;
            if (values != null)
                foreach (var kv in values)
                {
                    if (n++ >= MaxValues) break;
                    string node, field; Split(kv.Key, out node, out field);
                    w.Put(node); w.Put(field); w.Put(kv.Value ?? "");
                }
        }

        public static Dictionary<string, string> Read(NetDataReader r, out string preset, out bool wantSchema)
        {
            preset = r.GetString(64); wantSchema = r.GetBool();
            int n = r.GetUShort();
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < n && i < MaxValues; i++) { string node = r.GetString(200), field = r.GetString(100); d[Key(node, field)] = r.GetString(200); }
            return d;
        }

        public static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        public static bool TryNum(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v);
    }

    /// <summary>
    /// C->S MsgType.SettingsSchema: int length + deflated UTF-8 JSON, written by the client from what its KSP has loaded:
    /// { "nodes": [ { "type", "title", "section", "order", "mode" (GameMode flags), "fields": [ { "name", "kind" (bool | int |
    /// float | string | enum), "title", "tip", "min", "max", "step" (stepSize or stepCount), "log" (logBase, 0 = linear),
    /// "percent", "newGameOnly", "mode", "options" (enum values), "defaults": { "Easy/career": "…", … } } ] } ] }
    /// Defaults are given for every preset x mode (sandbox, science, career) from GameParameters.GetDefaultParameters, for the
    /// Difficulty and Career nodes too, so the page can show real numbers. The server keeps the newest per modpack.
    /// </summary>
    public sealed class SettingsSchema
    {
        public sealed class Field
        {
            public string Name = "", Kind = "bool", Title = "", Tip = "";
            public double Min, Max, Step, Log;
            public bool Percent, NewGameOnly;
            public int Mode = GameSettings.ModeAny;
            public List<string> Options = new List<string>();
            public Dictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        }
        public sealed class Node
        {
            public string Type = "", Title = "", Section = "";
            public int Order, Mode = GameSettings.ModeAny;
            public List<Field> Fields = new List<Field>();
        }
        public List<Node> Nodes = new List<Node>();

        public static SettingsSchema FromJson(string json)
        {
            var s = new SettingsSchema();
            var root = MiniJson.Parse(json);
            var nodes = MiniJson.Arr(root, "nodes");
            if (nodes == null) return s;
            foreach (var no in nodes)
            {
                var n = new Node { Type = MiniJson.Str(no, "type") ?? "", Title = MiniJson.Str(no, "title") ?? "", Section = MiniJson.Str(no, "section") ?? "",
                    Order = (int)NumOf(no, "order", 0), Mode = (int)NumOf(no, "mode", GameSettings.ModeAny) };
                var fs = MiniJson.Arr(no, "fields");
                if (fs != null)
                    foreach (var fo in fs)
                    {
                        var f = new Field { Name = MiniJson.Str(fo, "name") ?? "", Kind = MiniJson.Str(fo, "kind") ?? "bool", Title = MiniJson.Str(fo, "title") ?? "",
                            Tip = MiniJson.Str(fo, "tip") ?? "", Min = NumOf(fo, "min", 0), Max = NumOf(fo, "max", 0), Step = NumOf(fo, "step", 0), Log = NumOf(fo, "log", 0),
                            Percent = BoolOf(fo, "percent"), NewGameOnly = BoolOf(fo, "newGameOnly"), Mode = (int)NumOf(fo, "mode", GameSettings.ModeAny) };
                        var opts = MiniJson.Arr(fo, "options"); if (opts != null) foreach (var o in opts) if (o is string) f.Options.Add((string)o);
                        var defs = MiniJson.Obj(fo, "defaults"); if (defs != null) foreach (var kv in defs) if (kv.Value != null) f.Defaults[kv.Key] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                        n.Fields.Add(f);
                    }
                s.Nodes.Add(n);
            }
            return s;
        }

        public string ToJson()
        {
            var nodes = new List<object>();
            foreach (var n in Nodes)
            {
                var fields = new List<object>();
                foreach (var f in n.Fields)
                {
                    var defs = new Dictionary<string, object>(); foreach (var kv in f.Defaults) defs[kv.Key] = kv.Value;
                    fields.Add(new Dictionary<string, object> { { "name", f.Name }, { "kind", f.Kind }, { "title", f.Title }, { "tip", f.Tip }, { "min", f.Min }, { "max", f.Max },
                        { "step", f.Step }, { "log", f.Log }, { "percent", f.Percent }, { "newGameOnly", f.NewGameOnly }, { "mode", f.Mode }, { "options", new List<object>(f.Options) }, { "defaults", defs } });
                }
                nodes.Add(new Dictionary<string, object> { { "type", n.Type }, { "title", n.Title }, { "section", n.Section }, { "order", n.Order }, { "mode", n.Mode }, { "fields", fields } });
            }
            return MiniJson.Write(new Dictionary<string, object> { { "nodes", nodes } });
        }

        private static double NumOf(object o, string k, double fallback)
        {
            var d = o as Dictionary<string, object>; object v;
            if (d == null || !d.TryGetValue(k, out v) || v == null) return fallback;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch (Exception) { return fallback; }
        }
        private static bool BoolOf(object o, string k) { var d = o as Dictionary<string, object>; object v; return d != null && d.TryGetValue(k, out v) && v is bool && (bool)v; }
    }
}
