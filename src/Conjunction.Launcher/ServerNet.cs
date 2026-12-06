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

        // public list (serverlist.md): proofs that a listed address is run by the listed key, and NAT punch-through
        private sealed class ProofJob { public byte[] Nonce, Ask, Key; public IPEndPoint Ep; public double StartMs, LastMs; public Action<bool> Done; }
        private readonly List<ProofJob> _proofs = new List<ProofJob>();
        private sealed class PunchJob { public byte[] Key, Tx; public IPEndPoint Stun; public double StartMs, LastMs; public int Tries; public bool Posted; public Action<string> Done; }
        private readonly List<PunchJob> _punches = new List<PunchJob>();
        private readonly SecureLayer _layer = new SecureLayer(false);

        public ServerNet()
        {
            // Replies are stamped on the network thread as they arrive (so the ping is not padded by the UI timer) and
            // handled on the UI thread in Poll().
            _net = new NetManager(_listener, _layer) { UnconnectedMessagesEnabled = true, IPv6Enabled = true, UnsyncedEvents = true };
            _listener.NetworkReceiveUnconnectedEvent += (ep, r, t) => _inbox.Enqueue(new Arrived { Ms = Now, Ep = ep, Data = r.GetRemainingBytes() });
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

        private sealed class Arrived { public double Ms; public IPEndPoint Ep; public byte[] Data; }
        private readonly System.Collections.Concurrent.ConcurrentQueue<Arrived> _inbox = new System.Collections.Concurrent.ConcurrentQueue<Arrived>();

        public void Poll()
        {
            Arrived a;
            while (_inbox.TryDequeue(out a)) { if (!OnListArrival(a)) OnUnconnected(a.Ms, new LiteNetLib.Utils.NetDataReader(a.Data)); }
            Action act; while (_inbox2.TryDequeue(out act)) act();
            double now = Now;
            foreach (var j in _proofs.ToList())
            {
                if (now - j.StartMs > 3000) { _proofs.Remove(j); j.Done(false); }
                else if (now - j.LastMs > 1000) { j.LastMs = now; _net.SendUnconnectedMessage(j.Ask, j.Ep); }
            }
            foreach (var j in _punches.ToList())
            {
                if (now - j.StartMs > 12000) { _punches.Remove(j); j.Done(j.Posted ? "The public list did not answer." : "The address check service (STUN) did not answer."); }
                else if (!j.Posted && now - j.LastMs > 1000 && j.Tries < 3) { j.Tries++; j.LastMs = now; _net.SendUnconnectedMessage(Stun.Request(out j.Tx), j.Stun); }
            }
            foreach (var p in _pings.Values.Where(p => now - p.SentMs > 3000).ToList()) { _pings.Remove(p.Token); p.Done(null, -1); }
            foreach (var j in _packs.Values.ToList())
            {
                if (now - j.StartMs > 8000) { _packs.Remove(j.Token); j.Done(null, "The server did not send its mod list (no answer, or an older Conjunction server)."); }
                else if (now - j.LastAskMs > 1000) Ask(j);
            }
        }

        /// <summary>
        /// Asks host:port to sign a random nonce with the key the public list named (ListingProof). Done(true) only for a
        /// valid answer from that key within 3 s. A listing that points at someone else's address never passes.
        /// </summary>
        public void Prove(IPEndPoint ep, byte[] key, Action<bool> done)
        {
            byte[] nonce; var ask = ListingProof.Ask(out nonce);
            var j = new ProofJob { Nonce = nonce, Ask = ask, Key = key, Ep = ep, StartMs = Now, LastMs = Now, Done = done };
            _proofs.Add(j);
            _net.SendUnconnectedMessage(ask, ep);
        }

        /// <summary>
        /// NAT punch-through for a server listed with punch=1 (NatPunch.cs): learn this socket's internet address from STUN,
        /// then ask the public list to tell the server to send to it. Done(null) when the server was signalled, else why not.
        /// Afterwards pings and the mod list go through the opened path for as long as the routers keep it (about 30 s idle).
        /// </summary>
        public async void Punch(byte[] serverKey, Action<string> done)
        {
            IPEndPoint stun;
            try { stun = await Resolve(Stun.DefaultServer, Stun.DefaultPort); }
            catch (Exception) { done("The address check service (STUN) was not found."); return; }
            if (stun.AddressFamily != AddressFamily.InterNetwork) { done("The address check service has no IPv4 address."); return; }
            _layer.AllowRaw(stun);
            var j = new PunchJob { Key = serverKey, Stun = stun, StartMs = Now, LastMs = Now, Tries = 1, Done = done };
            _punches.Add(j);
            _net.SendUnconnectedMessage(Stun.Request(out j.Tx), stun);
        }

        private bool OnListArrival(Arrived a)
        {
            var d = a.Data;
            if (d == null) return false;
            if (d.Length == ListingProof.AnswerSize && d[0] == ListingProof.AnswerMagic[0] && d[1] == ListingProof.AnswerMagic[1] && d[2] == ListingProof.AnswerMagic[2] && d[3] == ListingProof.AnswerMagic[3])
            {
                var j = _proofs.FirstOrDefault(p => a.Ep != null && p.Ep.Equals(a.Ep) && ListingProof.Check(d, p.Nonce, p.Key));
                if (j != null) { _proofs.Remove(j); j.Done(true); }
                return true;
            }
            if (NatPunch.IsPacket(d)) return true; // the server opening its side of the path
            if (Stun.LooksLikeStun(d, 0, d.Length))
            {
                foreach (var j in _punches.Where(p => !p.Posted && a.Ep != null && p.Stun.Equals(a.Ep)).ToList())
                {
                    var mapped = Stun.ParseResponse(d, j.Tx);
                    if (mapped == null || mapped.AddressFamily != AddressFamily.InterNetwork) continue;
                    j.Posted = true;
                    NatPunch.PostAsync(PublicList.DefaultUrl + "/v1/punch", NatPunch.RequestBody(j.Key, mapped, Crypto.RandomBytes(16)), (status, body) =>
                        _inbox2.Enqueue(() => { if (!_punches.Remove(j)) return; j.Done(status == 200 ? null : "The public list refused (" + status + ")."); }));
                }
                return true;
            }
            return false;
        }
        private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _inbox2 = new System.Collections.Concurrent.ConcurrentQueue<Action>();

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
