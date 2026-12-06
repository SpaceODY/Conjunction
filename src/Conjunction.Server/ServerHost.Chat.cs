using System;
using System.Collections.Generic;
using Conjunction.Shared;
using LiteNetLib;

namespace Conjunction.Server
{
    /// <summary>
    /// Chat (Chat.cs): Global (everyone connected) and Nation (my nation's members). The server cleans each line, enforces the
    /// length cap and a per-player rate limit, refuses lines with a word from the host's blocklist (ChatBlocklist in
    /// config.json), and marks the built-in filter's words so each game can hide them. Lines carry player id, name and nation,
    /// never an address. Nothing is written to disk: the last Chat.RecentKept lines stay in memory for the admin (console
    /// "chat", web admin AdminChat) until the server stops. Mutes are kept in memory too (a restart lifts them).
    /// </summary>
    public sealed partial class ServerHost
    {
        public sealed class ChatMute { public string Name = "", Reason = "", By = ""; public DateTime Until = DateTime.MaxValue; }
        public sealed class ChatRecord { public DateTime Utc; public ChatChannel Channel; public string Nation = "", From = "", Text = ""; public bool Filtered; }

        private readonly Dictionary<string, ChatMute> _chatMutes = new Dictionary<string, ChatMute>(StringComparer.OrdinalIgnoreCase);
        private readonly List<ChatRecord> _chatRecent = new List<ChatRecord>();
        private WordFilter _hostWords; private string _hostWordsFor;
        public long ChatLines, ChatRefused;

        /// <summary>The host's own blocklist (whole words, normalised like the built-in list). Rebuilt when the config changes.</summary>
        private WordFilter HostWords
        {
            get
            {
                string key = string.Join("\n", (Config.ChatBlocklist ?? new List<string>()).ToArray());
                if (_hostWords == null || key != _hostWordsFor) { _hostWords = new WordFilter(Config.ChatBlocklist, false); _hostWordsFor = key; }
                return _hostWords;
            }
        }

        /// <summary>Player names with a word from the host's blocklist are refused at join (null = fine).</summary>
        private string BlockedName(string name) { return HostWords.Matches(name) ? "This server does not allow that player name: pick another in the Conjunction launcher." : null; }

        /// <summary>A new nation name with a word from the built-in filter or the host's blocklist is refused (null = fine).
        /// Founding only: joining an existing nation never checks its name.</summary>
        public string BlockedNationName(string name)
        {
            return WordFilter.Default.Matches(name) || HostWords.Matches(name) ? "That nation name isn't allowed. Pick another name." : null;
        }

        private void HandleChat(Conn c, LiteNetLib.Utils.NetDataReader r)
        {
            var ch = (ChatChannel)r.GetByte();
            string text = Chat.Clean(r.GetString(Chat.MaxChars * 4));
            if (ch != ChatChannel.Nation) ch = ChatChannel.Global;
            if (text.Length == 0) return;
            long now = MonoClock.NowUs;
            int left = MuteLeft(c.Name);
            if (left != 0) { Refuse(c, ChatRefusal.Muted, Math.Max(0, left)); return; }
            // rate limit: Chat.Burst lines at once, then Chat.PerSecond
            c.ChatTokens = Math.Min(Chat.Burst, c.ChatTokens + (now - c.ChatUs) / 1e6 * Chat.PerSecond); c.ChatUs = now;
            if (c.ChatTokens < 1) { Refuse(c, ChatRefusal.RateLimited, 0); return; }
            c.ChatTokens -= 1;
            if (text.Length > Chat.MaxChars) { Refuse(c, ChatRefusal.TooLong, 0); return; }
            if (HostWords.Matches(text)) { Refuse(c, ChatRefusal.Blocked, 0); return; }
            string nation = NationOf(c.Name);
            if (ch == ChatChannel.Nation && nation.Length == 0) { Refuse(c, ChatRefusal.NoNation, 0); return; }

            var line = new ChatLine { Channel = ch, From = c.Id, Name = c.Name, Nation = nation, Text = text };
            line.Spans.AddRange(WordFilter.Default.Find(text));
            _writer.Reset(); line.Write(_writer);
            foreach (var o in _conns.Values)
                if (ch == ChatChannel.Global || string.Equals(NationOf(o.Name), nation, StringComparison.OrdinalIgnoreCase))
                    o.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
            ChatLines++;
            _chatRecent.Add(new ChatRecord { Utc = DateTime.UtcNow, Channel = ch, Nation = nation, From = c.Name, Text = text, Filtered = line.Spans.Count > 0 });
            if (_chatRecent.Count > Chat.RecentKept) _chatRecent.RemoveAt(0);
        }

        private void Refuse(Conn c, ChatRefusal why, int seconds)
        {
            ChatRefused++;
            _writer.Reset(); _writer.Put((byte)MsgType.ChatNotice); _writer.Put((byte)why); _writer.Put(seconds);
            c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        /// <summary>0 = not muted, -1 = muted until unmuted, else seconds left.</summary>
        private int MuteLeft(string name)
        {
            ChatMute m;
            if (name == null || !_chatMutes.TryGetValue(name, out m)) return 0;
            if (m.Until == DateTime.MaxValue) return -1;
            double s = (m.Until - DateTime.UtcNow).TotalSeconds;
            if (s <= 0) { _chatMutes.Remove(name); return 0; }
            return (int)Math.Ceiling(s);
        }

        private void SendChatState(Conn c)
        {
            if (c == null) return;
            int left = MuteLeft(c.Name); ChatMute m; _chatMutes.TryGetValue(c.Name, out m);
            _writer.Reset(); _writer.Put((byte)MsgType.ChatState); _writer.Put(left != 0); _writer.Put(left); _writer.Put(left != 0 && m != null ? m.Reason : "");
            c.Peer.Send(_writer, DeliveryMethod.ReliableOrdered);
        }

        // ---------------------------------------------------------------- admin (console + web admin API)

        /// <summary>Mute a player's chat (online or not) for minutes (0 = until unmuted or the server restarts). Null = done.</summary>
        public string ChatMutePlayer(string name, int minutes, string reason, string by = "console")
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "Give a player name";
            var online = OnlineByName(name);
            if (online == null && !Universe.Players.ContainsKey(name)) return "No player called " + name + " has joined this server";
            if (online != null) name = online.Name;
            _chatMutes[name] = new ChatMute { Name = name, Reason = Clean(reason), By = by, Until = minutes > 0 ? DateTime.UtcNow.AddMinutes(minutes) : DateTime.MaxValue };
            SendChatState(online);
            Log("Chat: muted " + name + (minutes > 0 ? " for " + minutes + " min" : "") + " by " + by);
            return null;
        }

        public string ChatUnmutePlayer(string name, string by = "console")
        {
            name = (name ?? "").Trim();
            if (!_chatMutes.Remove(name)) return name + " is not muted";
            SendChatState(OnlineByName(name));
            Log("Chat: unmuted " + name + " by " + by);
            return null;
        }

        /// <summary>Web admin view: recent lines (memory only, newest last), mutes, counters. Never an address.</summary>
        public object AdminChat()
        {
            var lines = new List<object>();
            foreach (var l in _chatRecent)
                lines.Add(new { utc = l.Utc.ToString("o"), channel = l.Channel == ChatChannel.Nation ? "nation" : "global", nation = l.Nation, from = l.From, text = l.Text, filtered = l.Filtered });
            var mutes = new List<object>();
            foreach (var m in new List<ChatMute>(_chatMutes.Values))
            {
                int left = MuteLeft(m.Name); if (left == 0) continue;
                mutes.Add(new { name = m.Name, secondsLeft = left, reason = m.Reason, by = m.By });
            }
            return new { lines, mutes, sent = ChatLines, refused = ChatRefused, blocklist = Config.ChatBlocklist ?? new List<string>(), kept = Chat.RecentKept };
        }

        public IEnumerable<string> ChatLinesForConsole()
        {
            foreach (var l in _chatRecent)
                yield return l.Utc.ToLocalTime().ToString("HH:mm:ss") + " [" + (l.Channel == ChatChannel.Nation ? l.Nation : "Global") + "] " + l.From + ": " + l.Text;
            foreach (var m in new List<ChatMute>(_chatMutes.Values))
            {
                int left = MuteLeft(m.Name); if (left == 0) continue;
                yield return "muted: " + m.Name + (left > 0 ? " (" + Chat.Minutes(left) + ")" : " (until unmuted)") + (m.Reason.Length > 0 ? " - " + m.Reason : "");
            }
        }
    }
}
