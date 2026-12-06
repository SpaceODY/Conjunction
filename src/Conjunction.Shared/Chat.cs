using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LiteNetLib.Utils;

namespace Conjunction.Shared
{
    /// <summary>Chat channels: everyone on the server, or my nation only.</summary>
    public enum ChatChannel : byte { Global = 0, Nation = 1 }

    /// <summary>Why the server did not pass a chat line on (ChatNotice).</summary>
    public enum ChatRefusal : byte { RateLimited = 1, TooLong = 2, Blocked = 3, Muted = 4, NoNation = 5 }

    /// <summary>
    /// One chat line as everyone receives it (MsgType.Chat). The server never sends an address: player id, name and nation only.
    /// Spans: the parts the server's word filter marked; each game hides them unless its player turned the filter off.
    /// </summary>
    public sealed class ChatLine
    {
        public ChatChannel Channel; public int From; public string Name = "", Nation = "", Text = "";
        public readonly List<KeyValuePair<int, int>> Spans = new List<KeyValuePair<int, int>>();
        public bool System; // a line the client made itself (a refusal, the mute state); not from a player
        public DateTime Local = DateTime.Now;

        public void Write(NetDataWriter w)
        {
            w.Put((byte)MsgType.Chat); w.Put((byte)Channel); w.Put(From); w.Put(Name); w.Put(Nation); w.Put(Text);
            int n = Math.Min(Spans.Count, 64); w.Put((byte)n);
            for (int i = 0; i < n; i++) { w.Put((ushort)Spans[i].Key); w.Put((ushort)Spans[i].Value); }
        }

        /// <summary>Reads after the type byte. Spans outside the text are dropped.</summary>
        public static ChatLine Read(NetDataReader r)
        {
            var l = new ChatLine { Channel = (ChatChannel)r.GetByte(), From = r.GetInt(), Name = r.GetString(64), Nation = r.GetString(64), Text = Chat.Clean(r.GetString(Chat.MaxChars * 2)) };
            if (l.Channel != ChatChannel.Nation) l.Channel = ChatChannel.Global;
            int n = r.GetByte();
            for (int i = 0; i < n; i++)
            {
                int s = r.GetUShort(), len = r.GetUShort();
                if (len > 0 && s + len <= l.Text.Length) l.Spans.Add(new KeyValuePair<int, int>(s, len));
            }
            return l;
        }

        /// <summary>The text with the filtered spans starred out (filter on), or as written (filter off).</summary>
        public string Shown(bool filter) { return filter ? WordFilter.Mask(Text, Spans) : Text; }
    }

    public static class Chat
    {
        public const int MaxChars = 200;          // per line, after Clean
        public const int Burst = 5;               // lines at once ...
        public const double PerSecond = 0.5;      // ... then one every 2 s
        public const int RecentKept = 100;        // server: last lines in memory for the admin (never written to disk)

        /// <summary>
        /// Printable text on one line: control, bidi-override, zero-width and tag characters removed, whitespace runs to one
        /// space, trimmed. Never null. Markup characters stay (every chat view draws plain text).
        /// </summary>
        public static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            try { s = s.Normalize(NormalizationForm.FormC); } catch (ArgumentException) { return ""; }
            var sb = new StringBuilder(s.Length); bool space = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) continue;
                    int cp = char.ConvertToUtf32(c, s[i + 1]); i++;
                    if (cp >= 0xE0000 && cp <= 0xE007F) continue;
                    if (space && sb.Length > 0) sb.Append(' '); space = false;
                    sb.Append(c).Append(s[i]); continue;
                }
                if (char.IsLowSurrogate(c)) continue;
                if (char.IsWhiteSpace(c) || c <= 0x1F || (c >= 0x7F && c <= 0x9F)) { space = true; continue; }
                if ((c >= 0x200B && c <= 0x200F) || (c >= 0x202A && c <= 0x202E) || (c >= 0x2060 && c <= 0x206F) || c == 0xFEFF || (c >= 0xFFF9 && c <= 0xFFFB)) continue;
                if (space && sb.Length > 0) sb.Append(' '); space = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        public static string RefusalText(ChatRefusal why, int seconds)
        {
            switch (why)
            {
                case ChatRefusal.RateLimited: return "Slow down: wait a moment before sending more.";
                case ChatRefusal.TooLong: return "Too long: at most " + MaxChars + " characters.";
                case ChatRefusal.Blocked: return "Not sent: it contains a word this server blocks.";
                case ChatRefusal.Muted: return "You are muted on this server" + (seconds > 0 ? " for " + Minutes(seconds) + "." : ".");
                case ChatRefusal.NoNation: return "Join a nation to talk in its channel.";
                default: return "Not sent.";
            }
        }

        public static string Minutes(int seconds) { int m = (seconds + 59) / 60; return m <= 1 ? "1 more minute" : m + " more minutes"; }
    }

    /// <summary>
    /// Offline word filter: a fixed list in the mod (no service, nothing sent anywhere) plus words a host adds. Text is
    /// normalised before matching: case, accents, look-alike letters (Cyrillic а/е/о...), digits and symbols used as letters
    /// (0→o, 1→i, 3→e, 4→a, 5→s, @→a, $→s ...), repeated letters ("fuuuck") and single letters spread out ("f u c k").
    /// Stems match inside a word; the rest match whole words with common endings, so "class" or "Scunthorpe" pass.
    /// </summary>
    public sealed class WordFilter
    {
        // ROT13, so the source does not read as a word list. Stems: anywhere inside a word.
        private const string Stems = "shpx fuvg avttre avttn snttbg ovgpu juber";
        // Whole words (+ endings below).
        private const string Words = "nff nffubyr nefr nefrubyr onfgneq obyybpxf pbpx pbpxfhpxre phag qvpx qvpxurnq qlxr snt xvxr fcvp puvax jnax jnaxre gjng fyhg chffl ergneq genaal encr encvfg phz wvmm cvff cevpx gvgf gvggl cbea";
        private const string Endings = "(?:s|es|ed|er|ers|ing|in|y|ies|z)?";

        public static readonly WordFilter Default = new WordFilter(null);

        private readonly List<Regex> _stems = new List<Regex>(), _words = new List<Regex>();

        /// <summary>The built-in list plus extra whole words (a host's blocklist). Extra words are normalised the same way.</summary>
        public WordFilter(IEnumerable<string> extra, bool builtIn = true)
        {
            if (builtIn)
            {
                foreach (var w in Rot13(Stems).Split(' ')) _stems.Add(Pattern(w, false));
                foreach (var w in Rot13(Words).Split(' ')) _words.Add(Pattern(w, true));
            }
            if (extra != null)
                foreach (var raw in extra)
                {
                    var t = Tokens(raw ?? "");
                    if (t.Count == 1 && t[0].Norm.Length >= 2) _words.Add(Pattern(t[0].Norm, true));
                }
        }

        public bool Empty => _stems.Count == 0 && _words.Count == 0;

        /// <summary>The parts of the text to hide: (start, length) in the text as given.</summary>
        public List<KeyValuePair<int, int>> Find(string text)
        {
            var spans = new List<KeyValuePair<int, int>>();
            if (string.IsNullOrEmpty(text) || Empty) return spans;
            foreach (var t in Tokens(text))
            {
                bool hit = false;
                foreach (var r in _stems) if (r.IsMatch(t.Norm)) { hit = true; break; }
                if (!hit) foreach (var r in _words) if (r.IsMatch(t.Norm) || (t.Trim.Length > 0 && r.IsMatch(t.Trim))) { hit = true; break; }
                if (hit) spans.Add(new KeyValuePair<int, int>(t.Start, t.End - t.Start));
            }
            return spans;
        }

        public bool Matches(string text) { return Find(text).Count > 0; }

        /// <summary>Every letter and digit inside the spans becomes '*' (spaces and punctuation stay, so the length shows).</summary>
        public static string Mask(string text, IList<KeyValuePair<int, int>> spans)
        {
            if (string.IsNullOrEmpty(text) || spans == null || spans.Count == 0) return text ?? "";
            var c = text.ToCharArray();
            foreach (var s in spans)
                for (int i = Math.Max(0, s.Key); i < Math.Min(c.Length, s.Key + s.Value); i++)
                    if (char.IsLetterOrDigit(c[i]) || Leet(c[i]) != '\0' || char.IsSurrogate(c[i])) c[i] = '*';
            return new string(c);
        }

        /// <summary>Text with this filter's words starred out (server names in the launcher list and the main menu).</summary>
        public string MaskText(string text) { return Mask(text, Find(text)); }

        // ---- normalising ----

        private struct Token { public int Start, End; public string Norm, Trim; } // Trim: without symbols at the end ("ass!" → "ass")

        private static List<Token> Tokens(string text)
        {
            var raw = new List<Token>();
            var sb = new StringBuilder(); int start = -1;
            for (int i = 0; i <= text.Length; i++)
            {
                char n = i < text.Length ? Letter(text[i]) : '\0';
                if (n != '\0') { if (start < 0) start = i; sb.Append(n); continue; }
                if (start >= 0)
                {
                    int e = i; while (e > start && !char.IsLetterOrDigit(text[e - 1])) e--;
                    string norm = sb.ToString();
                    raw.Add(new Token { Start = start, End = i, Norm = norm, Trim = norm.Substring(0, Math.Max(0, norm.Length - (i - e))) });
                    sb.Length = 0; start = -1;
                }
            }
            // "f u c k", "f.u.c.k": runs of single letters one or two characters apart are one word
            var t = new List<Token>();
            for (int i = 0; i < raw.Count; i++)
            {
                if (raw[i].Norm.Length == 1 && i + 1 < raw.Count && raw[i + 1].Norm.Length == 1 && raw[i + 1].Start - raw[i].End <= 2)
                {
                    var j = i; var w = new StringBuilder(raw[i].Norm);
                    while (j + 1 < raw.Count && raw[j + 1].Norm.Length == 1 && raw[j + 1].Start - raw[j].End <= 2) { j++; w.Append(raw[j].Norm); }
                    t.Add(new Token { Start = raw[i].Start, End = raw[j].End, Norm = w.ToString(), Trim = w.ToString() });
                    i = j;
                }
                else t.Add(raw[i]);
            }
            return t;
        }

        /// <summary>The plain lower-case Latin letter a character stands for, or '\0' for a separator.</summary>
        private static char Letter(char c)
        {
            char l = Leet(c); if (l != '\0') return l;
            if (c >= 'a' && c <= 'z') return c;
            if (c >= 'A' && c <= 'Z') return (char)(c + 32);
            switch (c) // Cyrillic / Greek look-alikes
            {
                case 'а': case 'А': case 'α': return 'a';
                case 'е': case 'Е': case 'ε': return 'e';
                case 'о': case 'О': case 'ο': return 'o';
                case 'р': case 'Р': case 'ρ': return 'p';
                case 'с': case 'С': return 'c';
                case 'у': case 'У': return 'y';
                case 'х': case 'Х': case 'χ': return 'x';
                case 'і': case 'І': case 'ι': return 'i';
                case 'к': case 'К': case 'κ': return 'k';
                case 'т': case 'Т': case 'τ': return 't';
                case 'н': case 'Н': return 'h';
                case 'в': case 'В': return 'b';
                case 'м': case 'М': return 'm';
            }
            if (char.IsLetter(c))
            {
                string d = c.ToString().Normalize(NormalizationForm.FormD); // é → e + accent
                char b = char.ToLowerInvariant(d[0]);
                if (b >= 'a' && b <= 'z') return b;
                return char.ToLowerInvariant(c); // other scripts: kept as they are, so whole-word matching still works
            }
            return '\0';
        }

        private static char Leet(char c)
        {
            switch (c)
            {
                case '0': return 'o'; case '1': case '!': case '|': return 'i'; case '3': return 'e'; case '4': case '@': return 'a';
                case '5': case '$': return 's'; case '7': case '+': return 't'; case '8': return 'b'; case '9': return 'g';
                default: return '\0';
            }
        }

        /// <summary>"fuck" → f+u+c+k+, "ass" → a+ss+ (a run of n letters needs at least n): repeats never get past it.</summary>
        private static Regex Pattern(string word, bool whole)
        {
            var sb = new StringBuilder(whole ? "^" : "");
            for (int i = 0; i < word.Length; )
            {
                int j = i; while (j < word.Length && word[j] == word[i]) j++;
                string ch = Regex.Escape(word[i].ToString());
                for (int k = i; k < j; k++) sb.Append(ch);
                sb.Append('+');
                i = j;
            }
            if (whole) sb.Append(Endings).Append('$');
            return new Regex(sb.ToString(), RegexOptions.CultureInvariant);
        }

        private static string Rot13(string s)
        {
            var c = s.ToCharArray();
            for (int i = 0; i < c.Length; i++)
                if (c[i] >= 'a' && c[i] <= 'z') c[i] = (char)('a' + (c[i] - 'a' + 13) % 26);
            return new string(c);
        }
    }
}
