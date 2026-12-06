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
        }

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
                return s;
            }
            catch (Exception) { return null; }
        }

        private static string Clip(string s, int n) { s = s ?? ""; return s.Length > n ? s.Substring(0, n) : s; }
    }
}
