using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Conjunction.Shared;

namespace Conjunction.Server
{
    /// <summary>
    /// Public server list (serverlist.md): when Config.Public is on, a background task sends a signed heartbeat to the list
    /// every 4 minutes and a signed removal on Stop. Off by default; nothing is sent anywhere unless the host turns it on.
    /// Answers listing proofs (CJV?) so launchers can confirm the listed address really is this server.
    /// PublicAddress = "punch": NAT punch-through. STUN (through the game socket) finds the internet address and port, which
    /// is what gets listed; a WebSocket to the list receives join requests and the server fires a few packets at each player.
    /// </summary>
    public sealed partial class ServerHost
    {
        public string ListingStatus { get; private set; } = "off";
        public string PunchStatus { get; private set; } = "off";
        private CancellationTokenSource _listCts;
        private volatile int _listPlayers;
        private volatile bool _announceNow;
        /// <summary>Mod ids for the list's summary (filled from the server's modpack once the launcher work is merged).</summary>
        public Func<IList<string>> ListingModIds = () => new string[0];
        // IPv4 only: the list refuses PublicAddress "auto" from an IPv6 caller, so it must see us on IPv4.
        private static readonly HttpClient Http = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = async (ctx, ct) =>
            {
                IPAddress[] addrs = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, AddressFamily.InterNetwork, ct).ConfigureAwait(false);
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(addrs[0], ctx.DnsEndPoint.Port), ct).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        }) { Timeout = TimeSpan.FromSeconds(10) };

        // punch-through state (main thread unless noted)
        private bool _punchMode;
        private IPEndPoint _stunEp; private byte[] _stunTx; private long _stunNextUs;
        private volatile IPEndPoint _mapped;
        private readonly ConcurrentQueue<(IPEndPoint ep, byte[] nonce)> _orders = new ConcurrentQueue<(IPEndPoint, byte[])>(); // from the WebSocket task
        private readonly List<(IPEndPoint ep, byte[] nonce, int left, long nextUs)> _punching = new List<(IPEndPoint, byte[], int, long)>();
        private readonly Dictionary<IPAddress, (long minuteUs, int n)> _punchByIp = new Dictionary<IPAddress, (long, int)>();
        private long _punchMinuteUs; private int _punchCount;
        public static int PunchesPerIpPerMinute = 3, PunchesPerMinute = 30;
        public static long StunEveryUs = 20000000; // also keeps the NAT mapping alive

        private string ListingHost()
        {
            string a = (Config.PublicAddress ?? "").Trim();
            if (a.Equals("auto", StringComparison.OrdinalIgnoreCase)) return "auto";
            if (a.Equals("punch", StringComparison.OrdinalIgnoreCase)) { var m = _mapped; return m != null ? m.Address.ToString() : null; }
            return PublicList.ValidHost(a) ? a : null;
        }

        private int ListingPort
        {
            get
            {
                if (_punchMode) { var m = _mapped; return m != null ? m.Port : 0; }
                return Config.PublicPort > 0 ? Config.PublicPort : (_net != null ? _net.LocalPort : Config.Port);
            }
        }

        private string BuildAnnouncement()
        {
            string signed = PublicList.BuildSigned(_serverPub, ListingHost(), ListingPort, Config.ServerName, _listPlayers, Config.MaxPlayers,
                Array.IndexOf(PublicList.Modes, Config.GameMode) >= 0 ? Config.GameMode : "career", Protocol.ModVersion, Protocol.Version,
                !string.IsNullOrEmpty(Config.Password), ListingModIds(), DateTimeOffset.UtcNow.ToUnixTimeSeconds(), _punchMode);
            return PublicList.SignBody(signed, _serverSeed);
        }

        private void ListingStart()
        {
            if (!Config.Public) { ListingStatus = "off"; return; }
            string url = (Config.ListUrl ?? "").TrimEnd('/');
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { ListingStatus = "not listed: ListUrl must be https"; Log("Public list: ListUrl must start with https://"); return; }
            _punchMode = string.Equals((Config.PublicAddress ?? "").Trim(), "punch", StringComparison.OrdinalIgnoreCase);
            if (_punchMode)
            {
                try { _stunEp = Stun.Endpoint(); }
                catch (Exception e) { _punchMode = false; ListingStatus = "not listed: cannot reach STUN (" + e.Message + ")"; Log("Public list: " + ListingStatus); return; }
                _layer.AllowRaw(_stunEp); _stunNextUs = 0; PunchStatus = "finding this server's internet address";
                Log("Public list: punch-through on. Your internet address will be shown publicly and to every player who joins.");
            }
            else
            {
                string host = ListingHost();
                if (host == null)
                {
                    ListingStatus = "not listed: PublicAddress is empty or not a public address";
                    Log("Public list: NOT listed. Set PublicAddress to the address players use (your playit.gg address, a domain, \"auto\" to publish the internet address the list sees, or \"punch\" for punch-through without port forwarding).");
                    return;
                }
                string first = BuildAnnouncement(), err;
                if (PublicList.ParseSigned(first.Substring(0, first.LastIndexOf('\n')), out err) == null) { ListingStatus = "not listed: " + err; Log("Public list: NOT listed (" + err + ")"); return; }
                if (host == "auto") Log("Public list: PublicAddress = auto, so your internet address will be shown publicly. Behind playit.gg, set your playit address instead.");
            }
            if (string.IsNullOrEmpty(Config.Password)) Log("Public list: this server has no password; anyone who finds it in the list can join.");
            _listPlayers = _conns.Count;
            _listCts = new CancellationTokenSource();
            var token = _listCts.Token;
            ListingStatus = "starting";
            Task.Run(() => ListingLoop(url, token));
            if (_punchMode) Task.Run(() => PunchListenLoop(url, token));
        }

        private async Task ListingLoop(string url, CancellationToken token)
        {
            int waitS = 0; long lastSentUs = long.MinValue / 2;
            while (!token.IsCancellationRequested)
            {
                // wait in 1 s steps: a punch-through mapping change asks for an early heartbeat (never faster than 65 s)
                for (int i = 0; i < waitS && !token.IsCancellationRequested; i++)
                {
                    if (_announceNow && MonoClock.NowUs - lastSentUs > 65000000) break;
                    try { await Task.Delay(1000, token); } catch (TaskCanceledException) { return; }
                }
                if (token.IsCancellationRequested) return;
                if (ListingHost() == null) { ListingStatus = "waiting for this server's internet address (STUN)"; waitS = 2; continue; }
                _announceNow = false; lastSentUs = MonoClock.NowUs;
                int status = 0; string body = "";
                try
                {
                    using (var content = new StringContent(BuildAnnouncement(), Encoding.UTF8, "text/plain"))
                    using (var resp = await Http.PostAsync(url + "/v1/announce", content, token))
                    {
                        status = (int)resp.StatusCode;
                        body = await resp.Content.ReadAsStringAsync();
                        if (body.Length > 300) body = body.Substring(0, 300);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception e) { body = e.GetType().Name; }
                string line = body.Split('\n')[0];
                string prev = ListingStatus;
                if (status == 200) { ListingStatus = "listed (" + body.Replace("\n", ", ").Trim(' ', ',') + ")"; waitS = PublicList.HeartbeatSeconds; }
                else if (status == 429 || status == 503) { ListingStatus = "list busy: " + line; waitS = PublicList.HeartbeatSeconds; }
                // 409 = an announcement with this or a later signed time was already seen: a restart within the same second as the
                // old process's goodbye (demo server 2026-12-07). Retry soon with a fresh time instead of waiting 30 minutes.
                else if (status == 409) { ListingStatus = "refused by the list: " + line + " (retrying)"; waitS = 15; }
                else if (status >= 400 && status < 500) { ListingStatus = "refused by the list: " + line; waitS = 30 * 60; }
                else { ListingStatus = "list unreachable (" + (status == 0 ? line : status.ToString()) + ")"; waitS = Math.Min(Math.Max(waitS * 2, 60), PublicList.HeartbeatSeconds); }
                if (ListingStatus != prev) Log("Public list: " + ListingStatus);
            }
        }

        /// <summary>Background task: hold the list's WebSocket open and queue each join request for the main thread.</summary>
        private async Task PunchListenLoop(string url, CancellationToken token)
        {
            int backoffS = 5;
            string wss = "wss://" + url.Substring("https://".Length) + "/v1/punch/listen?";
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(backoffS * 1000, token); } catch (TaskCanceledException) { return; }
                if (!ListingStatus.StartsWith("listed")) { backoffS = 10; continue; }
                try
                {
                    using (var ws = new ClientWebSocket())
                    {
                        ws.Options.KeepAliveInterval = TimeSpan.Zero;
                        await ws.ConnectAsync(new Uri(wss + NatPunch.ListenQuery(_serverPub, _serverSeed, DateTimeOffset.UtcNow.ToUnixTimeSeconds())), token);
                        PunchStatus = "ready: waiting for players"; Log("Public list: punch-through " + PunchStatus);
                        backoffS = 5;
                        var buf = new byte[256]; var ping = Encoding.ASCII.GetBytes("ping");
                        var lastPing = DateTime.UtcNow;
                        while (ws.State == WebSocketState.Open && !token.IsCancellationRequested)
                        {
                            using (var t = CancellationTokenSource.CreateLinkedTokenSource(token))
                            {
                                t.CancelAfter(30000);
                                WebSocketReceiveResult r;
                                try { r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), t.Token); }
                                catch (OperationCanceledException) when (!token.IsCancellationRequested) { r = null; }
                                if (r != null && r.MessageType == WebSocketMessageType.Close) break;
                                if (r != null && r.EndOfMessage && r.MessageType == WebSocketMessageType.Text && r.Count < buf.Length)
                                {
                                    string line = Encoding.UTF8.GetString(buf, 0, r.Count);
                                    byte[] nonce; var ep = NatPunch.ParseOrder(line, out nonce);
                                    if (ep != null && _orders.Count < 64) _orders.Enqueue((ep, nonce));
                                }
                                if (r == null && ws.State != WebSocketState.Open) break;
                            }
                            if ((DateTime.UtcNow - lastPing).TotalSeconds >= 30)
                            {
                                lastPing = DateTime.UtcNow;
                                await ws.SendAsync(new ArraySegment<byte>(ping), WebSocketMessageType.Text, true, token);
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception e) { PunchStatus = "list connection lost (" + e.GetType().Name + ")"; }
                if (!token.IsCancellationRequested) { PunchStatus = "reconnecting to the list"; backoffS = Math.Min(backoffS * 2, 300); }
            }
        }

        /// <summary>Main thread, from Tick: player count for the heartbeat; STUN refresh; punch packets.</summary>
        private void ListingTick()
        {
            _listPlayers = _conns.Count;
            if (!_punchMode || _net == null) return;
            long now = MonoClock.NowUs;
            if (now >= _stunNextUs)
            {
                _stunNextUs = now + (_mapped == null ? 2000000 : StunEveryUs);
                _net.SendUnconnectedMessage(Stun.Request(out _stunTx), _stunEp);
            }
            (IPEndPoint ep, byte[] nonce) o;
            while (_orders.TryDequeue(out o)) if (PunchAllowed(o.ep.Address, now)) _punching.Add((o.ep, o.nonce, NatPunch.Packets, now));
            for (int i = _punching.Count - 1; i >= 0; i--)
            {
                var p = _punching[i];
                if (now < p.nextUs) continue;
                _net.SendUnconnectedMessage(NatPunch.Packet(p.nonce), p.ep);
                if (p.left <= 1) _punching.RemoveAt(i); else _punching[i] = (p.ep, p.nonce, p.left - 1, now + 250000);
            }
        }

        /// <summary>Queue a punch toward a player (normally from the list's WebSocket; public for tests). Rate limits still apply.</summary>
        public void QueuePunch(IPEndPoint ep, byte[] nonce) { if (ep != null && nonce != null && nonce.Length == 16 && _orders.Count < 64) _orders.Enqueue((ep, nonce)); }
        public IPEndPoint MappedAddress => _mapped;

        private bool PunchAllowed(IPAddress ip, long now)
        {
            if (now - _punchMinuteUs > 60000000) { _punchMinuteUs = now; _punchCount = 0; _punchByIp.Clear(); }
            if (++_punchCount > PunchesPerMinute) return false;
            (long minuteUs, int n) e; _punchByIp.TryGetValue(ip, out e); e.n++; _punchByIp[ip] = e;
            return e.n <= PunchesPerIpPerMinute;
        }

        /// <summary>STUN answer (main thread, PollEvents). Only from the STUN server, only for our latest transaction id.</summary>
        private bool OnStunAnswer(IPEndPoint ep, byte[] data)
        {
            if (!_punchMode || _stunEp == null || ep == null || !ep.Address.Equals(_stunEp.Address) || ep.Port != _stunEp.Port) return false;
            var m = Stun.ParseResponse(data, _stunTx);
            if (m == null) return true;
            if (PublicList.IsNonPublicIp(m.Address.ToString())) { PunchStatus = "STUN says " + m.Address + ": behind carrier-grade NAT? Punch-through cannot work; use playit.gg"; return true; }
            var old = _mapped;
            if (old == null || !old.Equals(m))
            {
                _mapped = m;
                Log("Public list: internet address " + m + (old == null ? "" : " (was " + old + ")"));
                if (old != null) _announceNow = true;
            }
            return true;
        }

        private void ListingStop()
        {
            if (_listCts == null) return;
            _listCts.Cancel(); _listCts = null;
            try
            {
                string url = (Config.ListUrl ?? "").TrimEnd('/');
                using (var cts = new CancellationTokenSource(3000))
                using (var content = new StringContent(PublicList.BuildRemove(_serverPub, _serverSeed, DateTimeOffset.UtcNow.ToUnixTimeSeconds()), Encoding.UTF8, "text/plain"))
                    Http.PostAsync(url + "/v1/remove", content, cts.Token).Wait(3000);
                Log("Public list: removed");
            }
            catch (Exception) { Log("Public list: could not send the removal (the entry expires by itself within 10 minutes)"); }
            ListingStatus = "off"; PunchStatus = "off";
        }

        /// <summary>A launcher asking us to prove we own the listed address (main thread, PollEvents). Shares the key-exchange budget.</summary>
        private void OnListingProof(IPEndPoint ep, byte[] data)
        {
            if (!KxAllowed(ep.Address, MonoClock.NowUs)) { KxRefused++; return; }
            var answer = ListingProof.Answer(data, _serverSeed, _serverPub);
            if (answer != null) _net.SendUnconnectedMessage(answer, ep);
        }
    }
}
