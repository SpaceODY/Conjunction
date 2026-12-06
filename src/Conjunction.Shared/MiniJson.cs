using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Conjunction.Shared
{
    /// <summary>
    /// Small JSON reader/writer for CKAN files (.ckan modpacks, registry.json) and the launcher's settings.
    /// net472 has no System.Text.Json; this keeps the plugin, launcher and server on one parser.
    /// Objects read as Dictionary&lt;string, object&gt;, arrays as List&lt;object&gt;, numbers as double.
    /// </summary>
    public static class MiniJson
    {
        public static object Parse(string text)
        {
            int i = 0;
            var v = Value(text, ref i, 0);
            Ws(text, ref i);
            if (i != text.Length) throw new FormatException("JSON: trailing text at " + i);
            return v;
        }

        public static Dictionary<string, object> Obj(object o, string key)
        {
            var d = o as Dictionary<string, object>; object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }
        public static List<object> Arr(object o, string key)
        {
            var d = o as Dictionary<string, object>; object v;
            return d != null && d.TryGetValue(key, out v) ? v as List<object> : null;
        }
        public static string Str(object o, string key)
        {
            var d = o as Dictionary<string, object>; object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return null;
            if (v is double) return ((double)v).ToString(CultureInfo.InvariantCulture);
            return v as string ?? (v is bool ? ((bool)v ? "true" : "false") : null);
        }

        private static object Value(string s, ref int i, int depth)
        {
            if (depth > 64) throw new FormatException("JSON: nested too deep");
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("JSON: unexpected end");
            char c = s[i];
            if (c == '{')
            {
                i++; var d = new Dictionary<string, object>();
                Ws(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                while (true)
                {
                    Ws(s, ref i);
                    string k = String(s, ref i);
                    Ws(s, ref i); Expect(s, ref i, ':');
                    d[k] = Value(s, ref i, depth + 1);
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, '}'); return d;
                }
            }
            if (c == '[')
            {
                i++; var a = new List<object>();
                Ws(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return a; }
                while (true)
                {
                    a.Add(Value(s, ref i, depth + 1));
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, ']'); return a;
                }
            }
            if (c == '"') return String(s, ref i);
            if (Word(s, ref i, "true")) return true;
            if (Word(s, ref i, "false")) return false;
            if (Word(s, ref i, "null")) return null;
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            double n;
            if (i == st || !double.TryParse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture, out n))
                throw new FormatException("JSON: bad value at " + st);
            return n;
        }

        private static string String(string s, ref int i)
        {
            Expect(s, ref i, '"');
            var b = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new FormatException("JSON: unterminated string");
                char c = s[i++];
                if (c == '"') return b.ToString();
                if (c != '\\') { b.Append(c); continue; }
                if (i >= s.Length) throw new FormatException("JSON: bad escape");
                char e = s[i++];
                switch (e)
                {
                    case 'n': b.Append('\n'); break;
                    case 'r': b.Append('\r'); break;
                    case 't': b.Append('\t'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("JSON: bad \\u escape");
                        b.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); i += 4; break;
                    default: b.Append(e); break;
                }
            }
        }

        private static bool Word(string s, ref int i, string w)
        {
            if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) return false;
            i += w.Length; return true;
        }
        private static void Expect(string s, ref int i, char c)
        {
            if (i >= s.Length || s[i] != c) throw new FormatException("JSON: expected '" + c + "' at " + i);
            i++;
        }
        private static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        // ---- writer: Dictionary / List / string / bool / numbers / null, indented ----
        public static string Write(object v)
        {
            var b = new StringBuilder(); Write(b, v, 0); return b.ToString();
        }

        private static void Write(StringBuilder b, object v, int ind)
        {
            if (v == null) { b.Append("null"); return; }
            if (v is string) { Quote(b, (string)v); return; }
            if (v is bool) { b.Append((bool)v ? "true" : "false"); return; }
            if (v is int || v is long || v is double || v is float)
            { b.Append(Convert.ToDouble(v).ToString("R", CultureInfo.InvariantCulture)); return; }
            var d = v as IDictionary<string, object>;
            if (d != null)
            {
                if (d.Count == 0) { b.Append("{}"); return; }
                b.Append("{\n"); int n = 0;
                foreach (var kv in d)
                {
                    b.Append(' ', ind + 2); Quote(b, kv.Key); b.Append(": "); Write(b, kv.Value, ind + 2);
                    b.Append(++n < d.Count ? ",\n" : "\n");
                }
                b.Append(' ', ind).Append('}'); return;
            }
            var l = v as System.Collections.IList;
            if (l != null)
            {
                if (l.Count == 0) { b.Append("[]"); return; }
                b.Append("[\n");
                for (int k = 0; k < l.Count; k++) { b.Append(' ', ind + 2); Write(b, l[k], ind + 2); b.Append(k + 1 < l.Count ? ",\n" : "\n"); }
                b.Append(' ', ind).Append(']'); return;
            }
            Quote(b, v.ToString());
        }

        private static void Quote(StringBuilder b, string s)
        {
            b.Append('"');
            foreach (char c in s)
            {
                if (c == '"') b.Append("\\\"");
                else if (c == '\\') b.Append("\\\\");
                else if (c == '\n') b.Append("\\n");
                else if (c == '\r') b.Append("\\r");
                else if (c == '\t') b.Append("\\t");
                else if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            b.Append('"');
        }
    }
}
