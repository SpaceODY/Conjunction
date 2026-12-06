using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace Conjunction.Shared
{
    /// <summary>
    /// Minimal STUN (RFC 5389) Binding request/response: learns the internet address and port the NAT gave the game socket.
    /// Sent through SecureLayer's raw pass-through so the mapping belongs to the same socket the game then uses.
    /// </summary>
    public static class Stun
    {
        public const int HeaderSize = 20;
        public static string DefaultServer = "stun.cloudflare.com"; public static int DefaultPort = 3478; // free, no account (Cloudflare docs); tests point these at a fake
        /// <summary>The STUN server's endpoint, IPv4 first: many hosts (home servers, VPSs) have no IPv6 route, and the public
        /// list needs the server's IPv4 internet address anyway.</summary>
        public static IPEndPoint Endpoint()
        {
            var all = Dns.GetHostAddresses(DefaultServer);
            if (all.Length == 0) throw new IOException("no address for " + DefaultServer);
            var v4 = Array.Find(all, a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            return new IPEndPoint(v4 ?? all[0], DefaultPort);
        }

        private static readonly byte[] Cookie = { 0x21, 0x12, 0xA4, 0x42 };

        public static bool LooksLikeStun(byte[] d, int o, int len)
        {
            if (len < HeaderSize || len > 548 || (len & 3) != 0 || d[o] >= 0x40) return false;
            if (d[o + 4] != Cookie[0] || d[o + 5] != Cookie[1] || d[o + 6] != Cookie[2] || d[o + 7] != Cookie[3]) return false;
            return ((d[o + 2] << 8) | d[o + 3]) + HeaderSize == len;
        }

        public static byte[] Request(out byte[] txid)
        {
            txid = Crypto.RandomBytes(12);
            var r = new byte[HeaderSize];
            r[0] = 0x00; r[1] = 0x01; // Binding request, no attributes
            Buffer.BlockCopy(Cookie, 0, r, 4, 4); Buffer.BlockCopy(txid, 0, r, 8, 12);
            return r;
        }

        /// <summary>The mapped address from a Binding success response to our transaction, or null. IPv4 only.</summary>
        public static IPEndPoint ParseResponse(byte[] d, byte[] txid)
        {
            if (d == null || txid == null || !LooksLikeStun(d, 0, d.Length) || d[0] != 0x01 || d[1] != 0x01) return null;
            for (int i = 0; i < 12; i++) if (d[8 + i] != txid[i]) return null;
            IPEndPoint plain = null;
            int p = HeaderSize;
            while (p + 4 <= d.Length)
            {
                int type = (d[p] << 8) | d[p + 1], len = (d[p + 2] << 8) | d[p + 3];
                int v = p + 4;
                if (v + len > d.Length) return null;
                if ((type == 0x0020 || type == 0x0001) && len == 8 && d[v + 1] == 0x01)
                {
                    int port = (d[v + 2] << 8) | d[v + 3];
                    var ip = new byte[4]; Buffer.BlockCopy(d, v + 4, ip, 0, 4);
                    if (type == 0x0020) { port ^= 0x2112; for (int i = 0; i < 4; i++) ip[i] ^= Cookie[i]; return new IPEndPoint(new IPAddress(ip), port); }
                    plain = new IPEndPoint(new IPAddress(ip), port);
                }
                p = v + ((len + 3) & ~3);
            }
            return plain;
        }
    }

    /// <summary>
    /// Punch-through signalling with the list Worker (serverlist.md). The client tells the Worker its mapped address; the
    /// Worker passes it to the server over the server's WebSocket; the server fires a few small packets at it while the client
    /// starts its key exchange. Both NATs then let the traffic through. No relay: if the NATs are strict, it simply fails.
    /// </summary>
    public static class NatPunch
    {
        public static readonly byte[] Magic = { (byte)'C', (byte)'J', (byte)'H', (byte)'!' };
        public const int PacketSize = 4 + 16, Packets = 4;

        public static byte[] Packet(byte[] nonce)
        {
            var p = new byte[PacketSize]; Buffer.BlockCopy(Magic, 0, p, 0, 4); Buffer.BlockCopy(nonce, 0, p, 4, 16); return p;
        }
        public static bool IsPacket(byte[] d) { return d != null && d.Length == PacketSize && d[0] == Magic[0] && d[1] == Magic[1] && d[2] == Magic[2] && d[3] == Magic[3]; }

        /// <summary>Body of POST /v1/punch (client -> Worker). Unsigned: the Worker checks the address against the caller's.</summary>
        public static string RequestBody(byte[] serverKey, IPEndPoint mapped, byte[] nonce)
        {
            return "CJPUNCH1\n" + Convert.ToBase64String(serverKey) + "\n" + mapped.Address + "\n" + mapped.Port + "\n" + Convert.ToBase64String(nonce);
        }

        /// <summary>Signed query for the server's listen WebSocket: proves the socket belongs to the listed key.</summary>
        public static string ListenQuery(byte[] serverPub, byte[] serverSeed, long unix)
        {
            string signed = "CJPUNCH-LISTEN\n" + Convert.ToBase64String(serverPub) + "\n" + unix;
            return "key=" + Uri.EscapeDataString(Convert.ToBase64String(serverPub)) + "&ts=" + unix +
                   "&sig=" + Uri.EscapeDataString(Convert.ToBase64String(Crypto.EdSign(serverSeed, Encoding.UTF8.GetBytes(signed))));
        }

        /// <summary>A "punch ip port nonce" line from the Worker, checked like hostile input. Null when it is not acceptable.</summary>
        public static IPEndPoint ParseOrder(string line, out byte[] nonce)
        {
            nonce = null;
            if (line == null || line.Length > 128) return null;
            var f = line.Split(' ');
            if (f.Length != 4 || f[0] != "punch" || !PublicList.ValidHost(f[1])) return null;
            IPAddress ip; int port;
            if (!IPAddress.TryParse(f[1], out ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return null;
            if (!int.TryParse(f[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535) return null;
            try { nonce = Convert.FromBase64String(f[3]); } catch (FormatException) { return null; }
            if (nonce.Length != 16) { nonce = null; return null; }
            return new IPEndPoint(ip, port);
        }

        /// <summary>
        /// POST text over HTTPS with HttpWebRequest (in System.dll, so it loads in KSP; HttpClient is not in KSP's Managed).
        /// Runs the request on a worker thread; done(status, body) is called there. Body capped at 4 KB.
        /// </summary>
        public static void PostAsync(string url, string body, Action<int, string> done)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                int status = 0; string text = "";
                try
                {
                    if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("https only");
                    try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (Exception) { }
#pragma warning disable SYSLIB0014
                    var req = (HttpWebRequest)WebRequest.Create(url);
#pragma warning restore SYSLIB0014
                    req.Method = "POST"; req.ContentType = "text/plain; charset=utf-8"; req.Timeout = 8000; req.ReadWriteTimeout = 8000;
                    req.AllowAutoRedirect = false; req.UserAgent = "Conjunction/" + Protocol.ModVersion;
                    var bytes = Encoding.UTF8.GetBytes(body);
                    req.ContentLength = bytes.Length;
                    using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                    HttpWebResponse resp;
                    try { resp = (HttpWebResponse)req.GetResponse(); }
                    catch (WebException we) when (we.Response is HttpWebResponse) { resp = (HttpWebResponse)we.Response; }
                    using (resp)
                    {
                        status = (int)resp.StatusCode;
                        using (var rs = resp.GetResponseStream())
                        {
                            var buf = new byte[4096]; int n = 0, k;
                            while (n < buf.Length && (k = rs.Read(buf, n, buf.Length - n)) > 0) n += k;
                            text = Encoding.UTF8.GetString(buf, 0, n);
                        }
                    }
                }
                catch (Exception e) { text = e.GetType().Name + ": " + e.Message; }
                try { done(status, text); } catch (Exception) { }
            });
        }
    }
}
