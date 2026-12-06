using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Conjunction.Shared;
using LiteNetLib;

namespace Conjunction.Launcher
{
    /// <summary>
    /// Talks to servers without connecting: status pings (ServerPing) and the modpack (ModPackQuery), both LiteNetLib
    /// unconnected messages. Everything runs on the UI thread: Poll() is called from a DispatcherTimer.
    /// </summary>
    internal sealed class ServerNet : IDisposable
    {
        private readonly NetManager _net;
        private readonly EventBasedNetListener _listener = new EventBasedNetListener();
        private readonly Random _rng = new Random();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private sealed class PingJob { public long Token; public double SentMs; public Action<ServerPing.Status, int> Done; }
        private readonly Dictionary<long, PingJob> _pings = new Dictionary<long, PingJob>();

        private sealed class PackJob
        {
            public long Token; public IPEndPoint Ep; public byte[][] Pages; public int Total = -1; public double StartMs, LastAskMs; public int Tries;
            public Action<ModPack, string> Done;
        }
        private readonly Dictionary<long, PackJob> _packs = new Dictionary<long, PackJob>();

        public ServerNet()
        {
            // Replies are stamped on the network thread as they arrive (so the ping is not padded by the UI timer) and
            // handled on the UI thread in Poll().
            _net = new NetManager(_listener, new SecureLayer(false)) { UnconnectedMessagesEnabled = true, IPv6Enabled = true, UnsyncedEvents = true };
            _listener.NetworkReceiveUnconnectedEvent += (ep, r, t) => _inbox.Enqueue(new Arrived { Ms = Now, Data = r.GetRemainingBytes() });
            _net.Start();
        }

        public void Dispose() { _net.Stop(); }

        private double Now { get { lock (_clock) return _clock.Elapsed.TotalMilliseconds; } }
        private long NewToken() { var b = new byte[8]; _rng.NextBytes(b); return BitConverter.ToInt64(b, 0); }

        public static async Task<IPEndPoint> Resolve(string host, int port)
        {
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip)) return new IPEndPoint(ip, port);
            var all = await Dns.GetHostAddressesAsync(host).ConfigureAwait(true);
            var pick = all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? all.FirstOrDefault();
            if (pick == null) throw new SocketException((int)SocketError.HostNotFound);
            return new IPEndPoint(pick, port);
        }

        /// <summary>Done(status, pingMs) with status null = no answer within 3 s.</summary>
        public void Ping(IPEndPoint ep, Action<ServerPing.Status, int> done)
        {
            var job = new PingJob { Token = NewToken(), SentMs = Now, Done = done };
            _pings[job.Token] = job;
            _net.SendUnconnectedMessage(ServerPing.Request(job.Token), ep);
        }

        /// <summary>Done(pack, error): exactly one of them is null. Gives up after 8 s.</summary>
        public void FetchModPack(IPEndPoint ep, Action<ModPack, string> done)
        {
            var job = new PackJob { Token = NewToken(), Ep = ep, StartMs = Now, Done = done };
            _packs[job.Token] = job;
            Ask(job);
        }

        private void Ask(PackJob job)
        {
            job.LastAskMs = Now; job.Tries++;
            if (job.Pages == null) { _net.SendUnconnectedMessage(ModPackQuery.Request(job.Token, 0), job.Ep); return; }
            for (int i = 0; i < job.Pages.Length; i++)
                if (job.Pages[i] == null) _net.SendUnconnectedMessage(ModPackQuery.Request(job.Token, i), job.Ep);
        }

        private sealed class Arrived { public double Ms; public byte[] Data; }
        private readonly System.Collections.Concurrent.ConcurrentQueue<Arrived> _inbox = new System.Collections.Concurrent.ConcurrentQueue<Arrived>();

        public void Poll()
        {
            Arrived a;
            while (_inbox.TryDequeue(out a)) OnUnconnected(a.Ms, new LiteNetLib.Utils.NetDataReader(a.Data));
            double now = Now;
            foreach (var p in _pings.Values.Where(p => now - p.SentMs > 3000).ToList()) { _pings.Remove(p.Token); p.Done(null, -1); }
            foreach (var j in _packs.Values.ToList())
            {
                if (now - j.StartMs > 8000) { _packs.Remove(j.Token); j.Done(null, "The server did not send its mod list (no answer, or an older Conjunction server)."); }
                else if (now - j.LastAskMs > 1000) Ask(j);
            }
        }

        private void OnUnconnected(double arrivedMs, LiteNetLib.Utils.NetDataReader reader)
        {
            var st = ServerPing.ReadReply(reader);
            if (st != null)
            {
                PingJob p;
                if (_pings.TryGetValue(st.Token, out p)) { _pings.Remove(st.Token); p.Done(st, (int)Math.Round(arrivedMs - p.SentMs)); }
                return;
            }
            var page = ModPackQuery.ReadReply(reader);
            PackJob j;
            if (page == null || !_packs.TryGetValue(page.Token, out j)) return;
            if (j.Pages == null) { j.Pages = new byte[page.Count][]; j.Total = page.Total; }
            if (page.Count != j.Pages.Length || page.Total != j.Total) return;
            j.Pages[page.Index] = page.Data;
            if (j.Pages.Any(x => x == null))
            {
                if (page.Index == 0 && j.Pages.Length > 1) Ask(j); // now we know how many: ask for the rest
                return;
            }
            _packs.Remove(j.Token);
            try
            {
                var all = j.Pages.SelectMany(x => x).ToArray();
                if (all.Length != j.Total) throw new FormatException("length mismatch");
                j.Done(ModPack.Parse(ModPack.Decompress(all)), null);
            }
            catch (Exception e) { j.Done(null, "The server's mod list is damaged: " + e.Message); }
        }
    }
}
