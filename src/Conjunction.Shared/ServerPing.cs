using System;
using LiteNetLib.Utils;

namespace Conjunction.Shared
{
    /// <summary>
    /// Server-list status query, sent as a LiteNetLib unconnected message (no connection, no handshake).
    /// The request is padded to RequestSize and the reply is never larger, so the server cannot be used to amplify traffic.
    /// Adding this changes no connected message, so the protocol version stays.
    /// </summary>
    public static class ServerPing
    {
        public const int RequestSize = 96;
        private static readonly byte[] Ask = { (byte)'C', (byte)'J', (byte)'P', (byte)'?' };
        private static readonly byte[] Answer = { (byte)'C', (byte)'J', (byte)'P', (byte)'!' };

        public sealed class Status
        {
            public ushort Protocol; public string ModVersion = "", Name = ""; public int Players, MaxPlayers; public bool Password; public long Token; public ushort MinProtocol;
            /// <summary>Trailing details (servers from 0.11 on): game mode and the limits in force. Null = an older server, which
            /// sends neither: show "Not reported".</summary>
            public string GameMode; public LimitSet Limits;
        }

        // Details block, after MinProtocol: version byte (1), game mode byte (Modes index, 0 = unknown), flags byte (bit 0
        // anti-exploit), terrain byte (LimitSet.TerrainDetail), then 7 ushorts (parts/vessel, vessels/player, parts/player, parts in
        // all, launches, launch window s, debris min; 0 = no limit / off, larger values capped at 65535). 18 bytes; a later version
        // only appends, so readers take what they know and skip the rest. Older launchers stop after MinProtocol.
        public const byte DetailsVersion = 1;
        public const int DetailsSize = 4 + 7 * 2;
        public static readonly string[] Modes = { "", "career", "science", "sandbox" };

        public static byte[] Request(long token)
        {
            var b = new byte[RequestSize];
            Array.Copy(Ask, b, 4);
            BitConverter.GetBytes(token).CopyTo(b, 4);
            return b;
        }

        /// <summary>Server side: the token of a valid request, or null.</summary>
        public static long? ReadRequest(NetDataReader r)
        {
            if (r.AvailableBytes != RequestSize) return null;
            var raw = r.RawData; int o = r.Position;
            for (int i = 0; i < 4; i++) if (raw[o + i] != Ask[i]) return null;
            return BitConverter.ToInt64(raw, o + 4);
        }

        public static void WriteReply(NetDataWriter w, Status s)
        {
            // Non-ASCII names take more bytes: shorten the name until the reply fits in the request's size.
            for (int n = 32; n >= 0; n -= 4)
            {
                w.Reset();
                w.Put(Answer); w.Put(s.Token); w.Put(s.Protocol);
                w.Put(Clip(s.ModVersion, 12)); w.Put(Clip(s.Name, n));
                w.Put((byte)Math.Min(255, Math.Max(0, s.Players))); w.Put((byte)Math.Min(255, Math.Max(0, s.MaxPlayers))); w.Put(s.Password); w.Put(s.MinProtocol);
                if (s.Limits != null) WriteDetails(w, s.GameMode, s.Limits);
                if (w.Length <= RequestSize) return;
            }
            throw new InvalidOperationException("ping reply larger than request");
        }

        /// <summary>Client side: the reply, or null if the packet is not one.</summary>
        public static Status ReadReply(NetDataReader r)
        {
            try
            {
                if (r.AvailableBytes < 4 + 8 + 2) return null;
                var raw = r.RawData; int o = r.Position;
                for (int i = 0; i < 4; i++) if (raw[o + i] != Answer[i]) return null;
                r.SkipBytes(4);
                var s = new Status { Token = r.GetLong(), Protocol = r.GetUShort() };
                s.ModVersion = r.GetString(12); s.Name = r.GetString(32);
                s.Players = r.GetByte(); s.MaxPlayers = r.GetByte(); s.Password = r.GetBool();
                s.MinProtocol = r.AvailableBytes >= 2 ? r.GetUShort() : s.Protocol; // older servers: one version
                if (r.AvailableBytes >= DetailsSize && r.PeekByte() >= 1) ReadDetails(r, s);
                return s;
            }
            catch (Exception) { return null; }
        }

        private static void WriteDetails(NetDataWriter w, string mode, LimitSet l)
        {
            int m = Array.IndexOf(Modes, (mode ?? "").ToLowerInvariant());
            w.Put(DetailsVersion); w.Put((byte)Math.Max(0, m)); w.Put((byte)(l.AntiExploit ? 1 : 0)); w.Put((byte)Math.Max(0, Math.Min(255, l.TerrainDetail)));
            foreach (var v in new[] { l.PartsPerVessel, l.VesselsPerPlayer, l.PartsPerPlayer, l.PartsTotal, l.Launches, l.LaunchWindowSeconds, l.DebrisMinutes })
                w.Put((ushort)Math.Max(0, Math.Min(ushort.MaxValue, v)));
        }

        private static void ReadDetails(NetDataReader r, Status s)
        {
            r.GetByte(); // version: every version starts with these fields
            int m = r.GetByte(); s.GameMode = m < Modes.Length ? Modes[m] : "";
            int flags = r.GetByte(), terrain = r.GetByte();
            var v = new int[7]; for (int i = 0; i < 7; i++) v[i] = r.GetUShort();
            s.Limits = new LimitSet { PartsPerVessel = v[0], VesselsPerPlayer = v[1], PartsPerPlayer = v[2], PartsTotal = v[3], Launches = v[4],
                LaunchWindowSeconds = v[5], DebrisMinutes = v[6], AntiExploit = (flags & 1) != 0, TerrainDetail = Math.Min(terrain, LimitSet.TerrainPresets.Length - 1) };
        }

        private static string Clip(string s, int n) { s = s ?? ""; return s.Length > n ? s.Substring(0, n) : s; }
    }
}
