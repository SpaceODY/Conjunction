using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Conjunction.Shared
{
    /// <summary>
    /// Shared by the client ("Report an issue") and the server (web admin): scrubs personal data out of log text and builds the
    /// GitHub new-issue link. No zip here: each side packs the files with what it has (Ionic.Zip in KSP, System.IO.Compression on the server).
    /// What is removed: given secrets and names (player names, passwords, server address, tokens), IPv4/IPv6 addresses, e-mail
    /// addresses, user folders in paths (Windows, macOS, Linux), long hex/base64 tokens, and "password/secret/token = value" pairs.
    /// </summary>
    public static class IssueReport
    {
        public const string Repo = "SpaceODY/Conjunction";

        private static readonly Regex[] Patterns =
        {
            new Regex(@"(?i)\b(password|passwd|pwd|secret|token|ticket|apikey|api_key|auth)\b(\s*[:=]\s*|\s+)(""[^""]*""|\S+)", RegexOptions.Compiled),
            new Regex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.Compiled),
            new Regex(@"(?i)([A-Z]:[\\/](?:Users|Documents and Settings)[\\/])[^\\/\r\n""']+", RegexOptions.Compiled),
            new Regex(@"(/(?:home|Users)/)[^/\r\n""' ]+", RegexOptions.Compiled),
            new Regex(@"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b", RegexOptions.Compiled),
            new Regex(@"(?i)\b(?:[0-9a-f]{1,4}:){3,7}[0-9a-f]{1,4}\b", RegexOptions.Compiled),
            new Regex(@"\b[0-9a-fA-F]{32,}\b", RegexOptions.Compiled),
            new Regex(@"\b[A-Za-z0-9+_-]{40,}={0,2}", RegexOptions.Compiled),
        };
        private static readonly string[] Replacements = { "$1$2<removed>", "<email>", "$1<user>", "$1<user>", "<ip>", "<ip>", "<token>", "<token>" };

        /// <summary>Text with the given secrets (exact, case-insensitive) and every pattern above replaced. Loopback 127.0.0.1 stays.</summary>
        public static string Scrub(string text, IEnumerable<KeyValuePair<string, string>> secrets)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            if (secrets != null)
            {
                var list = new List<KeyValuePair<string, string>>(secrets);
                list.Sort((a, b) => (b.Key ?? "").Length.CompareTo((a.Key ?? "").Length)); // longest first: "Jeb Kerman" before "Jeb"
                foreach (var kv in list)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Key.Length < 2) continue;
                    text = Regex.Replace(text, Regex.Escape(kv.Key), kv.Value, RegexOptions.IgnoreCase);
                }
            }
            for (int i = 0; i < Patterns.Length; i++)
            {
                string src = text;
                text = Patterns[i].Replace(src, m =>
                {
                    if (i == 4)
                    {
                        if (m.Value == "127.0.0.1") return m.Value;
                        // version numbers, not host addresses: 0.x.x.x, x.x.x.0 (assembly versions; .0 is a network, not a host), v1.2.3.4, part of a longer dotted number
                        char before = m.Index > 0 ? src[m.Index - 1] : ' ';
                        if (m.Value.StartsWith("0.") || m.Value.EndsWith(".0") || before == 'v' || before == 'V' || before == '.' || char.IsDigit(before)) return m.Value;
                    }
                    return m.Result(Replacements[i]);
                });
            }
            return text;
        }

        /// <summary>Lines of a big log worth sending: every line holding one of the tags, plus exceptions with a few lines of stack after them.
        /// At most maxLines, newest kept.</summary>
        public static string Pick(IEnumerable<string> lines, string[] tags, int maxLines)
        {
            var keep = new List<string>(); int stack = 0;
            foreach (var line in lines)
            {
                bool tagged = false;
                foreach (var t in tags) if (line.IndexOf(t, StringComparison.Ordinal) >= 0) { tagged = true; break; }
                bool exc = line.IndexOf("Exception", StringComparison.Ordinal) >= 0;
                if (tagged || exc) { keep.Add(line); stack = exc ? 8 : 0; }
                else if (stack > 0) { keep.Add(line); stack--; }
            }
            if (keep.Count > maxLines) keep.RemoveRange(0, keep.Count - maxLines);
            return string.Join("\n", keep.ToArray());
        }

        /// <summary>GitHub new-issue link with the bug form prefilled (field ids from .github/ISSUE_TEMPLATE/bug_report.yml).</summary>
        public static string NewIssueUrl(string title, string side, string version, string what, string mods, string zipName)
        {
            var sb = new StringBuilder("https://github.com/" + Repo + "/issues/new?template=bug_report.yml");
            Add(sb, "title", title);
            Add(sb, "side", side);
            Add(sb, "version", version);
            Add(sb, "what", what);
            Add(sb, "mods", Clip(mods, 1500));
            Add(sb, "logs", "Please drag the file " + zipName + " into this box. It was saved with names, addresses, paths and passwords removed; open it first if you want to check.");
            return sb.ToString();
        }

        private static void Add(StringBuilder sb, string key, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            sb.Append('&').Append(key).Append('=').Append(Uri.EscapeDataString(value));
        }

        private static string Clip(string s, int n) { return s == null || s.Length <= n ? s : s.Substring(0, n) + " …"; }
    }
}
