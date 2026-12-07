using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Conjunction.Shared;

namespace Conjunction.Server
{
    /// <summary>
    /// M10 web admin (docs: webadmin.md). A small HTTP/1.1 server on its own TCP port, 127.0.0.1 by default. It never shares
    /// the UDP game port. Security: password (PBKDF2) -> session cookie (HttpOnly, SameSite=Strict); every POST needs the
    /// session's CSRF token in a header and a same-origin Origin; the Host header must name this server (DNS rebinding);
    /// failed logins back off per address; strict CSP. Requests are parsed on worker threads, but every action runs on the
    /// server's main thread (RunPending, called from the server loop), like everything else that touches game state.
    /// </summary>
    public sealed partial class WebAdmin
    {
        public static WebAdmin Current { get; private set; }

        private readonly ServerHost _host;
        private TcpListener _listener;
        private volatile bool _running;
        private readonly SemaphoreSlim _slots = new SemaphoreSlim(16);
        private readonly ConcurrentQueue<Job> _jobs = new ConcurrentQueue<Job>();
        private readonly object _lock = new object();
        private readonly Dictionary<string, Session> _sessions = new Dictionary<string, Session>(StringComparer.Ordinal);
        private readonly Dictionary<string, Failures> _failures = new Dictionary<string, Failures>(StringComparer.Ordinal);
        private readonly HashSet<string> _hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly object _verify = new object(); // one PBKDF2 check at a time
        private string _bindHost = "";

        public const int MaxHeaderBytes = 16 * 1024, MaxBodyBytes = 256 * 1024, MaxUploadBytes = 7 * 1024 * 1024, MaxSessions = 20;
        public static TimeSpan IdleTimeout = TimeSpan.FromHours(2), MaxSessionAge = TimeSpan.FromHours(24);
        public const string CookieName = "conj_admin";
        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

        private sealed class Session { public string Csrf; public DateTime Created, LastUsed; }
        private sealed class Failures { public int Count; public DateTime LockedUntil; }
        private sealed class Job { public Func<object> Work; public object Result; public Exception Error; public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false); }

        public WebAdmin(ServerHost host) { _host = host; }

        // ---------------------------------------------------------------- log ring (shown on the Logs and Console tabs)
        private static readonly object LogLock = new object();
        private static readonly LinkedList<(long n, string t, string text)> LogRing = new LinkedList<(long, string, string)>();
        private static long _logSeq;
        public const int LogKeep = 2000;

        public static void AddLog(string line)
        {
            lock (LogLock)
            {
                LogRing.AddLast((++_logSeq, DateTime.Now.ToString("HH:mm:ss"), line ?? ""));
                while (LogRing.Count > LogKeep) LogRing.RemoveFirst();
            }
        }

        public static long LogSeq { get { lock (LogLock) return _logSeq; } }

        public sealed class LogLine { public long n { get; set; } public string t { get; set; } public string text { get; set; } }

        public static List<LogLine> LogSince(long after, int max)
        {
            var list = new List<LogLine>();
            lock (LogLock)
                foreach (var e in LogRing) if (e.n > after) { list.Add(new LogLine { n = e.n, t = e.t, text = e.text }); if (list.Count >= max) break; }
            return list;
        }

        // ---------------------------------------------------------------- password

        public static string HashPassword(string password)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            const int iterations = 200000;
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
            return "pbkdf2-sha256$" + iterations + "$" + Convert.ToBase64String(salt) + "$" + Convert.ToBase64String(hash);
        }

        public static bool CheckPassword(string password, string stored)
        {
            try
            {
                var p = (stored ?? "").Split('$');
                if (p.Length != 4 || p[0] != "pbkdf2-sha256") return false;
                int iterations = int.Parse(p[1]);
                if (iterations < 10000 || iterations > 5000000) return false;
                byte[] salt = Convert.FromBase64String(p[2]), want = Convert.FromBase64String(p[3]);
                byte[] got = Rfc2898DeriveBytes.Pbkdf2(password ?? "", salt, iterations, HashAlgorithmName.SHA256, want.Length);
                return CryptographicOperations.FixedTimeEquals(got, want);
            }
            catch (Exception) { return false; }
        }

        /// <summary>Main thread. Set a new admin password (8-200 characters); signs everyone out. Returns null or why not.</summary>
        public static string SetPassword(ServerHost host, string password)
        {
            if (password == null || password.Length < 8 || password.Length > 200) return "The admin password needs 8 to 200 characters";
            host.Config.AdminPasswordHash = HashPassword(password);
            host.Config.AdminPassword = "";
            host.Config.AdminPasswordDefault = false; host.Config.AdminPasswordSkipped = false;
            host.SaveConfig();
            if (Current != null) lock (Current._lock) Current._sessions.Clear();
            host.Log("Web admin password changed");
            return null;
        }

        public const string DefaultPassword = "admin";

        /// <summary>At start: hash a password typed into config.json, or use the default "admin" if there is none (the page
        /// then suggests a change at sign-in). Returns a line for the console, or null.</summary>
        public static string PreparePassword(ServerHost host)
        {
            var c = host.Config;
            if (!string.IsNullOrEmpty(c.AdminPassword))
            {
                string why = SetPassword(host, c.AdminPassword);
                if (why != null) { host.Log("AdminPassword in config.json ignored: " + why); c.AdminPassword = ""; host.SaveConfig(); }
                else host.Log("Web admin password taken from config.json (stored hashed; the field is blank again)");
            }
            if (!string.IsNullOrEmpty(c.AdminPasswordHash)) return c.AdminPasswordDefault ? "Web admin password: still the default \"admin\". Change it on the page or with: admin-password <new>" : null;
            c.AdminPasswordHash = HashPassword(DefaultPassword);
            c.AdminPasswordDefault = true; c.AdminPasswordSkipped = false;
            host.SaveConfig();
            return "Web admin password: \"admin\" (the default). The page suggests a new one when you first sign in.";
        }

        // ---------------------------------------------------------------- start / stop

        public static bool IsLoopback(string bind)
        {
            IPAddress a; return IPAddress.TryParse(bind, out a) && IPAddress.IsLoopback(a);
        }

        /// <summary>Main thread. Returns false (and logs why) when the page cannot be served.</summary>
        public bool Start()
        {
            var c = _host.Config;
            IPAddress addr;
            if (!IPAddress.TryParse((c.AdminBind ?? "").Trim(), out addr)) { _host.Log("Web admin OFF: AdminBind '" + c.AdminBind + "' is not an IP address"); return false; }
            if (c.AdminPort < 1 || c.AdminPort > 65535 || c.AdminPort == _host.Port) { _host.Log("Web admin OFF: AdminPort must be 1-65535 and not the game port"); return false; }
            try
            {
                _listener = new TcpListener(addr, c.AdminPort);
                if (addr.Equals(IPAddress.IPv6Any)) _listener.Server.DualMode = true;
                _listener.Start(32);
            }
            catch (Exception e) { _host.Log("Web admin OFF: could not listen on " + addr + ":" + c.AdminPort + " (" + e.Message + ")"); _listener = null; return false; }
            _bindHost = addr.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + addr + "]" : addr.ToString();
            _hosts.Clear();
            foreach (var h in new[] { "localhost", "127.0.0.1", "[::1]" }) _hosts.Add(h);
            if (!addr.Equals(IPAddress.Any) && !addr.Equals(IPAddress.IPv6Any)) _hosts.Add(_bindHost);
            if (c.AdminHosts != null) foreach (var h in c.AdminHosts) if (!string.IsNullOrWhiteSpace(h)) _hosts.Add(h.Trim());
            _running = true;
            Current = this;
            new Thread(AcceptLoop) { IsBackground = true, Name = "web admin" }.Start();
            _host.Log("Web admin on http://" + _bindHost + ":" + c.AdminPort + "/" + (IPAddress.IsLoopback(addr) ? " (this machine only)" : ""));
            if (!IPAddress.IsLoopback(addr))
                _host.Log("WARNING: the web admin listens on " + addr + ", not only this machine. Use a private address (LAN / Tailscale), never a public one, and keep it off playit.gg."
                    + (c.AdminPasswordDefault ? " Its password is still the default \"admin\": change it." : ""));
            return true;
        }

        public void Stop()
        {
            _running = false;
            try { _listener?.Stop(); } catch (Exception) { }
            _listener = null;
        }

        /// <summary>Server main thread, every loop: run what the web requests asked for.</summary>
        public void RunPending()
        {
            Job j;
            while (_jobs.TryDequeue(out j))
            {
                try { j.Result = j.Work(); } catch (Exception e) { j.Error = e; }
                j.Done.Set();
            }
        }

        private object OnMain(Func<object> work)
        {
            var j = new Job { Work = work };
            _jobs.Enqueue(j);
            if (!j.Done.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("the server loop did not answer in 10 s");
            if (j.Error != null) throw new Exception(j.Error.Message);
            return j.Result;
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch (Exception) { if (!_running) return; Thread.Sleep(50); continue; }
                if (!_slots.Wait(0)) { client.Close(); continue; } // busy: drop rather than queue without bound
                Task.Run(() => { try { Serve(client); } catch (Exception) { } finally { client.Close(); _slots.Release(); } });
            }
        }

        // ---------------------------------------------------------------- HTTP

        public sealed class Request
        {
            public string Method = "", Path = "", Query = "";
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public byte[] Body = new byte[0];
            public string Remote = "";
            public string Header(string n) { string v; return Headers.TryGetValue(n, out v) ? v : null; }
        }

        public sealed class Response
        {
            public int Status = 200; public string Type = "application/json; charset=utf-8"; public byte[] Body = new byte[0];
            public List<string> Extra = new List<string>();
            public static Response Json(object o, int status = 200) => new Response { Status = status, Body = JsonSerializer.SerializeToUtf8Bytes(o, WebAdmin.Json) };
            public static Response Error(int status, string message) => Json(new { error = message }, status);
        }

        private void Serve(TcpClient client)
        {
            client.ReceiveTimeout = 10000; client.SendTimeout = 10000; client.NoDelay = true;
            var stream = client.GetStream();
            Response res;
            Request req = null;
            try
            {
                // Only a signed-in wallpaper upload may send a large body; everything else stays at 256 KB.
                req = Read(stream, r => r.Method == "POST" && r.Path == "/api/wallpaper/upload" && Find(CookieValue(r.Header("Cookie"), CookieName)) != null ? MaxUploadBytes : MaxBodyBytes);
                req.Remote = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
                res = Handle(req);
            }
            catch (BadRequest e) { res = Response.Error(e.Status, e.Message); }
            catch (IOException) { return; }
            catch (Exception e) { res = Response.Error(500, e.Message); }
            Write(stream, res);
            // Close gracefully: send FIN, then drain what the browser still sends, so Windows does not reset the
            // connection and cut off the end of a large response (seen with several wallpaper downloads at once).
            try
            {
                client.Client.Shutdown(SocketShutdown.Send);
                client.Client.ReceiveTimeout = 2000;
                var sink = new byte[4096];
                while (client.Client.Receive(sink) > 0) { }
            }
            catch (Exception) { }
        }

        private sealed class BadRequest : Exception { public int Status; public BadRequest(int s, string m) : base(m) { Status = s; } }

        public static int HeaderDeadlineMs = 15000;

        /// <summary>Read one request: headers up to 16 KB, a Content-Length body up to 256 KB. No chunked bodies.</summary>
        public static Request Read(Stream s, Func<Request, int> bodyLimit = null)
        {
            // security: the socket timeout only bounds each read, so a client sending one byte every few seconds could hold
            // a connection slot for hours. The whole request has a deadline: headers in 15 s, then the body at 16 KB/s or better.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var head = new MemoryStream();
            int matched = 0;
            while (true)
            {
                int b = s.ReadByte();
                if (b < 0) throw new IOException("closed");
                if (clock.ElapsedMilliseconds > HeaderDeadlineMs) throw new IOException("slow request");
                head.WriteByte((byte)b);
                if (head.Length > MaxHeaderBytes) throw new BadRequest(431, "headers too large");
                matched = (b == '\r' && (matched == 0 || matched == 2)) || (b == '\n' && (matched == 1 || matched == 3)) ? matched + 1 : (b == '\r' ? 1 : 0);
                if (matched == 4) break;
            }
            var lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length != 3 || !first[2].StartsWith("HTTP/1.")) throw new BadRequest(400, "bad request line");
            var req = new Request { Method = first[0] };
            string target = first[1];
            if (!target.StartsWith("/")) throw new BadRequest(400, "bad target");
            int q = target.IndexOf('?');
            req.Path = q < 0 ? target : target.Substring(0, q); req.Query = q < 0 ? "" : target.Substring(q + 1);
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                int c = lines[i].IndexOf(':');
                if (c <= 0) throw new BadRequest(400, "bad header");
                string name = lines[i].Substring(0, c).Trim(), value = lines[i].Substring(c + 1).Trim();
                if (req.Headers.ContainsKey(name) && (name.Equals("Host", StringComparison.OrdinalIgnoreCase) || name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)))
                    throw new BadRequest(400, "duplicate " + name);
                req.Headers[name] = req.Headers.ContainsKey(name) ? req.Headers[name] + ", " + value : value;
            }
            if (req.Header("Transfer-Encoding") != null) throw new BadRequest(411, "send Content-Length");
            string cl = req.Header("Content-Length");
            if (cl != null)
            {
                int len;
                if (!int.TryParse(cl, out len) || len < 0) throw new BadRequest(400, "bad Content-Length");
                if (len > (bodyLimit == null ? MaxBodyBytes : bodyLimit(req))) throw new BadRequest(413, "body too large");
                req.Body = new byte[len];
                int got = 0;
                long bodyDeadline = clock.ElapsedMilliseconds + HeaderDeadlineMs + len / 16L;
                while (got < len)
                {
                    int n = s.Read(req.Body, got, len - got); if (n <= 0) throw new IOException("closed"); got += n;
                    if (clock.ElapsedMilliseconds > bodyDeadline) throw new IOException("slow request");
                }
            }
            return req;
        }

        private static readonly Dictionary<int, string> Reasons = new Dictionary<int, string>
        {
            { 200, "OK" }, { 400, "Bad Request" }, { 401, "Unauthorized" }, { 403, "Forbidden" }, { 404, "Not Found" }, { 405, "Method Not Allowed" },
            { 411, "Length Required" }, { 413, "Payload Too Large" }, { 421, "Misdirected Request" }, { 429, "Too Many Requests" },
            { 431, "Request Header Fields Too Large" }, { 500, "Internal Server Error" }
        };

        private const string Csp = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; form-action 'none'; frame-ancestors 'none'; base-uri 'none'";

        private static void Write(Stream s, Response r)
        {
            string reason; if (!Reasons.TryGetValue(r.Status, out reason)) reason = "Status";
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(r.Status).Append(' ').Append(reason).Append("\r\n");
            sb.Append("Content-Type: ").Append(r.Type).Append("\r\n");
            sb.Append("Content-Length: ").Append(r.Body.Length).Append("\r\n");
            sb.Append("Connection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\n");
            sb.Append("Referrer-Policy: no-referrer\r\nCross-Origin-Opener-Policy: same-origin\r\nCross-Origin-Resource-Policy: same-origin\r\n");
            sb.Append("Content-Security-Policy: ").Append(Csp).Append("\r\n");
            foreach (var e in r.Extra) sb.Append(e).Append("\r\n");
            sb.Append("\r\n");
            try
            {
                var h = Encoding.ASCII.GetBytes(sb.ToString());
                s.Write(h, 0, h.Length);
                for (int at = 0; at < r.Body.Length; at += 32 * 1024) s.Write(r.Body, at, Math.Min(32 * 1024, r.Body.Length - at));
                s.Flush();
            }
            catch (IOException) { }
        }

        /// <summary>Host header without the port. Loopback names work on any port (SSH tunnels pick their own local port).</summary>
        public bool HostAllowed(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string name = host;
            if (name.StartsWith("[")) { int e = name.IndexOf(']'); if (e < 0) return false; name = name.Substring(0, e + 1); }
            else { int c = name.LastIndexOf(':'); if (c >= 0) name = name.Substring(0, c); }
            return _hosts.Contains(name);
        }

        // ---------------------------------------------------------------- routing

        public Response Handle(Request req)
        {
            if (!HostAllowed(req.Header("Host"))) return Response.Error(421, "This admin page only answers to its own address (see AdminHosts in config.json).");
            bool post = req.Method == "POST";
            if (!post && req.Method != "GET") return Response.Error(405, "GET or POST only");

            if (!req.Path.StartsWith("/api/"))
            {
                if (post) return Response.Error(405, "GET only");
                return StaticMore(req.Path) ?? Static(req.Path);
            }

            if (post)
            {
                string origin = req.Header("Origin");
                if (origin != null && !SameOrigin(origin, req.Header("Host"))) return Response.Error(403, "Cross-site request refused");
                string site = req.Header("Sec-Fetch-Site");
                if (site != null && site != "same-origin" && site != "none") return Response.Error(403, "Cross-site request refused");
                if (!(req.Header("Content-Type") ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) return Response.Error(400, "JSON only");
            }

            if (req.Path == "/api/login" && post) return Login(req);
            if (req.Path == "/api/look" && !post) return Response.Json(Look()); // wallpaper for the sign-in page too

            string token = CookieValue(req.Header("Cookie"), CookieName);
            Session session = Find(token);
            if (req.Path == "/api/session" && !post)
                return Response.Json(new { loggedIn = session != null, csrf = session?.Csrf ?? "", password = session != null ? PasswordState() : null });
            if (session == null) return Response.Error(401, "Not signed in");
            if (post)
            {
                string sent = req.Header("X-CSRF-Token") ?? "";
                if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(sent), Encoding.ASCII.GetBytes(session.Csrf)))
                    return Response.Error(403, "Missing or wrong CSRF token: reload the page");
            }
            if (req.Path == "/api/logout" && post)
            {
                lock (_lock) _sessions.Remove(token);
                var r = Response.Json(new { ok = true });
                r.Extra.Add("Set-Cookie: " + CookieName + "=; Path=/; HttpOnly; SameSite=Strict; Max-Age=0");
                return r;
            }

            JsonElement body = default;
            if (post)
            {
                try { body = JsonDocument.Parse(req.Body.Length == 0 ? Encoding.UTF8.GetBytes("{}") : req.Body).RootElement; }
                catch (JsonException) { return Response.Error(400, "Bad JSON"); }
                if (body.ValueKind != JsonValueKind.Object) return Response.Error(400, "Bad JSON");
            }
            return Api(req, post, body);
        }

        private Response Api(Request req, bool post, JsonElement b)
        {
            string key = (post ? "POST " : "GET ") + req.Path;
            switch (key)
            {
                case "GET /api/status": return Main(() => _host.AdminStatus());
                case "GET /api/players": return Main(() => _host.AdminPlayers());
                case "GET /api/nations": return Main(() => _host.AdminNations());
                case "GET /api/vessels": return Main(() => _host.AdminVessels());
                case "GET /api/vessels/removed": return Main(() => _host.AdminRemovedVessels());
                case "GET /api/backups": return Main(() => _host.AdminBackups());
                case "GET /api/chat": return Main(() => _host.AdminChat());
                case "POST /api/chat/mute": return Done(() => _host.ChatMutePlayer(Str(b, "name"), Math.Max(0, Int(b, "minutes", 0)), Str(b, "reason"), "web admin"));
                case "POST /api/chat/notice": return Done(() => _host.AdminNotice(Str(b, "text")));
                case "POST /api/chat/unmute": return Done(() => _host.ChatUnmutePlayer(Str(b, "name"), "web admin"));
                case "GET /api/settings": return Main(() => SettingsView());
                case "GET /api/log":
                {
                    long after = 0; long.TryParse(QueryValue(req.Query, "after") ?? "0", out after);
                    return Response.Json(new { lines = LogSince(after, 500), last = LogSeq });
                }

                case "POST /api/players/kick":
                {
                    int minutes = Int(b, "minutes", -1);
                    if (minutes > 60 * 24 * 30) return Response.Error(400, "30 days at most; use ban");
                    return Done(() => _host.Kick(Str(b, "name"), Str(b, "reason"), minutes, "web admin"));
                }
                case "POST /api/players/ban":
                {
                    var r = new BanRequest
                    {
                        Name = Str(b, "name"), Reason = Str(b, "reason"), By = "web admin", Identity = Bool(b, "identity", true), Ip = Bool(b, "ip", false),
                        Address = Str(b, "address"), Machine = Bool(b, "machine", false), Minutes = Int(b, "minutes", 0)
                    };
                    if (r.Address.Length > 64) return Response.Error(400, "Address too long");
                    return Done(() => _host.Ban(r));
                }
                case "POST /api/players/forget": return Done(() => _host.ForgetPlayer(Str(b, "name"), "web admin"));
                case "POST /api/players/unban": return Done(() => _host.Unban(Str(b, "id").Length > 0 ? Str(b, "id") : Str(b, "name"), "web admin"));
                case "POST /api/players/nation": return Done(() => _host.AdminSetPlayerNation(Str(b, "name"), Str(b, "nation"), "web admin"));
                case "POST /api/nations/race-reset": return Done(() => { _host.RaceReset(); return null; });
                case "POST /api/nations/rename": return Done(() => _host.RenameNation(Str(b, "name"), Str(b, "to"), "web admin"));
                case "POST /api/nations/color": return Done(() => _host.SetNationColor(Str(b, "name"), Str(b, "color"), "web admin"));
                case "POST /api/nations/merge": return Done(() => _host.MergeNation(Str(b, "name"), Str(b, "into"), "web admin"));
                case "POST /api/nations/unlock": return Done(() => _host.AdminUnlockNation(Str(b, "name"), "web admin"));
                case "POST /api/nations/delete": return Done(() => _host.DeleteNation(Str(b, "name"), "web admin"));
                case "POST /api/vessels/remove": return Done(() => _host.AdminRemoveById(Str(b, "id")));
                case "POST /api/vessels/restore": return Done(() => _host.AdminRestore(Str(b, "file")));
                case "POST /api/vessels/reset-rules": return Done(() => _host.AdminResetRules(Str(b, "id")));
                case "POST /api/vessels/rules":
                {
                    var rules = new List<AccessRule>();
                    JsonElement arr;
                    if (!b.TryGetProperty("rules", out arr) || arr.ValueKind != JsonValueKind.Array) return Response.Error(400, "rules: a list");
                    foreach (var e in arr.EnumerateArray())
                    {
                        int kind = Int(e, "kind", -1), level = Int(e, "level", -1);
                        if (kind < 0 || kind > Perm.TerminateRule || level < 0 || level > (kind > 2 ? (int)RemoveScope.Anyone : (int)Access.Manage)) return Response.Error(400, "Bad rule");
                        rules.Add(new AccessRule { Kind = (byte)kind, Name = kind == 0 || kind > 2 ? "" : Str(e, "name").Trim(), Level = (Access)level });
                    }
                    return Done(() => _host.AdminSetRules(Str(b, "id"), rules));
                }
                case "POST /api/vessels/wipe": return Main(() => new { ok = true, removed = _host.AdminRemoveAll() });
                case "POST /api/backups/create":
                    return Main(() => { string to = _host.Backup(); return to == null ? (object)new { error = "Backup failed: see the log" } : new { ok = true, name = Path.GetFileName(to) }; });
                case "POST /api/settings": return Main(() => ApplySettings(b));
                case "POST /api/privacy/seen":
                    return Done(() => { if (!_host.Config.PrivacyNoticeSeen) { _host.Config.PrivacyNoticeSeen = true; _host.SaveConfig(); } return null; });
                case "POST /api/password/skip":
                    return Done(() => { _host.Config.AdminPasswordSkipped = true; _host.SaveConfig(); _host.Log("Web admin: kept the default password"); return null; });
                case "POST /api/password":
                {
                    string current = Str(b, "current"), next = Str(b, "next");
                    bool ok; lock (_verify) ok = CheckPassword(current, _host.Config.AdminPasswordHash);
                    if (!ok) return Response.Error(403, "The current password is wrong");
                    var r = Done(() => SetPassword(_host, next));
                    return r;
                }
                case "POST /api/console":
                {
                    string line = Str(b, "command").Trim();
                    if (line.Length > 500) return Response.Error(400, "Too long");
                    string verb = line.Split(' ')[0].ToLowerInvariant();
                    if (verb == "admin-password") return Response.Error(400, "Change the admin password on the Settings tab (it asks for the current one).");
                    return Main(() =>
                    {
                        var output = new List<string>();
                        long before = LogSeq;
                        bool keepRunning = Commands.Run(_host, line, s => output.Add(s));
                        foreach (var l in LogSince(before, 200)) if (!output.Contains(l.text)) output.Add(l.text);
                        if (!keepRunning) { output.Add("Stopping the server..."); StopRequested = true; }
                        return new { output };
                    });
                }
            }
            return ApiMore(req, key, b) ?? Response.Error(404, "No such API");
        }

        /// <summary>Set by the web console's 'stop'; the server loop checks it.</summary>
        public volatile bool StopRequested;

        private Response Main(Func<object> work)
        {
            object o = OnMain(work);
            var t = o?.GetType();
            if (t != null && t.GetProperty("error") != null) return Response.Json(o, 400);
            return Response.Json(o);
        }

        /// <summary>Run an action that returns null on success or a message saying why not.</summary>
        private Response Done(Func<string> work)
        {
            string why = (string)OnMain(() => work());
            return why == null ? Response.Json(new { ok = true }) : Response.Error(400, why);
        }

        private static string Str(JsonElement e, string name)
        {
            JsonElement v; return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
        }

        private static bool Bool(JsonElement e, string name, bool fallback)
        {
            JsonElement v;
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out v)) return fallback;
            return v.ValueKind == JsonValueKind.True ? true : v.ValueKind == JsonValueKind.False ? false : fallback;
        }

        private static int Int(JsonElement e, string name, int fallback)
        {
            JsonElement v; int i;
            return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out i) ? i : fallback;
        }

        private static string QueryValue(string query, string name)
        {
            foreach (var part in (query ?? "").Split('&'))
            {
                int e = part.IndexOf('=');
                if (e > 0 && part.Substring(0, e) == name) return Uri.UnescapeDataString(part.Substring(e + 1));
            }
            return null;
        }

        public static string CookieValue(string header, string name)
        {
            if (header == null) return null;
            foreach (var part in header.Split(';'))
            {
                var p = part.Trim(); int e = p.IndexOf('=');
                if (e > 0 && p.Substring(0, e) == name) return p.Substring(e + 1);
            }
            return null;
        }

        private static bool SameOrigin(string origin, string host)
        {
            Uri u;
            if (!Uri.TryCreate(origin, UriKind.Absolute, out u) || u.Scheme != "http") return false;
            return string.Equals(u.Authority, host, StringComparison.OrdinalIgnoreCase);
        }

        // ---------------------------------------------------------------- sessions and login

        private Session Find(string token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            lock (_lock)
            {
                Session s;
                if (!_sessions.TryGetValue(token, out s)) return null;
                var now = DateTime.UtcNow;
                if (now - s.LastUsed > IdleTimeout || now - s.Created > MaxSessionAge) { _sessions.Remove(token); return null; }
                s.LastUsed = now;
                return s;
            }
        }

        private static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

        private Response Login(Request req)
        {
            // A custom header cannot be sent cross-site without a CORS preflight, which this server never grants.
            if (req.Header("X-Requested-With") != "conjunction-admin") return Response.Error(403, "Cross-site request refused");
            string who = req.Remote;
            var now = DateTime.UtcNow;
            lock (_lock)
            {
                Failures f;
                if (_failures.TryGetValue(who, out f) && f.LockedUntil > now)
                    return Response.Error(429, "Too many wrong passwords. Try again in " + Math.Ceiling((f.LockedUntil - now).TotalSeconds) + " s.");
            }
            string password;
            try { using (var d = JsonDocument.Parse(req.Body)) password = Str(d.RootElement, "password"); }
            catch (JsonException) { return Response.Error(400, "Bad JSON"); }
            bool ok;
            lock (_verify) ok = CheckPassword(password, _host.Config.AdminPasswordHash);
            if (!ok)
            {
                int count;
                lock (_lock)
                {
                    Failures f; if (!_failures.TryGetValue(who, out f)) _failures[who] = f = new Failures();
                    count = ++f.Count;
                    if (count >= 5) f.LockedUntil = now.AddSeconds(Math.Min(900, 30 * Math.Pow(2, count - 5)));
                    if (_failures.Count > 1000) _failures.Clear();
                }
                OnMainQuiet(() => _host.Log("Web admin: wrong password from " + who + " (" + count + " in a row)"));
                return Response.Error(401, "Wrong password");
            }
            string token = Token();
            var s = new Session { Csrf = Token(), Created = now, LastUsed = now };
            lock (_lock)
            {
                _failures.Remove(who);
                if (_sessions.Count >= MaxSessions)
                {
                    string oldest = null; DateTime t = DateTime.MaxValue;
                    foreach (var kv in _sessions) if (kv.Value.LastUsed < t) { t = kv.Value.LastUsed; oldest = kv.Key; }
                    if (oldest != null) _sessions.Remove(oldest);
                }
                _sessions[token] = s;
            }
            OnMainQuiet(() => _host.Log("Web admin: signed in from " + who));
            var r = Response.Json(new { ok = true, csrf = s.Csrf, password = PasswordState() });
            r.Extra.Add("Set-Cookie: " + CookieName + "=" + token + "; Path=/; HttpOnly; SameSite=Strict; Max-Age=" + (int)MaxSessionAge.TotalSeconds);
            return r;
        }

        /// <summary>For the page: is the password still "admin", should it ask for a change, and is the page reachable from other machines.</summary>
        private object PasswordState()
        {
            var c = _host.Config;
            return new { isDefault = c.AdminPasswordDefault, ask = c.AdminPasswordDefault && !c.AdminPasswordSkipped, exposed = !IsLoopback((c.AdminBind ?? "").Trim()), privacyNotice = !c.PrivacyNoticeSeen };
        }

        private void OnMainQuiet(Action a) { _jobs.Enqueue(new Job { Work = () => { a(); return null; } }); }

        // ---------------------------------------------------------------- settings (config.json)

        private static readonly HashSet<string> Hidden = new HashSet<string> { "AdminPassword", "AdminPasswordHash", "AdminWallpaper", "AdminPasswordDefault", "AdminPasswordSkipped", "PrivacyNoticeSeen", "Extra" };
        private static readonly HashSet<string> NeedsRestart = new HashSet<string> { "Port", "AdminEnabled", "AdminBind", "AdminPort", "AdminHosts" };

        private object SettingsView()
        {
            var list = new List<object>();
            foreach (var p in typeof(ServerConfig).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (Hidden.Contains(p.Name)) continue;
                object v = p.GetValue(_host.Config);
                string type = p.PropertyType == typeof(bool) ? "bool" : p.PropertyType == typeof(string) ? "string"
                    : p.PropertyType == typeof(List<string>) ? "list" : "number";
                list.Add(new { name = p.Name, type, value = v, restart = NeedsRestart.Contains(p.Name), secret = p.Name == "Password" });
            }
            return new { settings = list };
        }

        /// <summary>Main thread. Apply the posted values (all or nothing) and write config.json.</summary>
        private object ApplySettings(JsonElement b)
        {
            JsonElement values;
            if (!b.TryGetProperty("values", out values) || values.ValueKind != JsonValueKind.Object) return new { error = "values: an object" };
            var copy = JsonSerializer.Deserialize<ServerConfig>(JsonSerializer.Serialize(_host.Config));
            var changed = new List<string>();
            foreach (var prop in values.EnumerateObject())
            {
                var p = typeof(ServerConfig).GetProperty(prop.Name, BindingFlags.Public | BindingFlags.Instance);
                if (p == null || Hidden.Contains(p.Name)) return new { error = "Unknown setting " + prop.Name };
                object v;
                try
                {
                    var t = p.PropertyType; var e = prop.Value;
                    if (t == typeof(string)) v = e.GetString() ?? "";
                    else if (t == typeof(bool)) v = e.GetBoolean();
                    else if (t == typeof(int)) v = e.GetInt32();
                    else if (t == typeof(double)) v = e.GetDouble();
                    else if (t == typeof(float)) v = e.GetSingle();
                    else if (t == typeof(List<string>)) { var l = new List<string>(); foreach (var x in e.EnumerateArray()) { var sx = (x.GetString() ?? "").Trim(); if (sx.Length > 0) l.Add(sx); } v = l; }
                    else return new { error = "Setting " + p.Name + " cannot be edited here" };
                }
                catch (Exception) { return new { error = "Bad value for " + prop.Name }; }
                if (!Equals(Show(p.GetValue(copy)), Show(v))) changed.Add(p.Name);
                p.SetValue(copy, v);
            }
            string why = ValidateConfig(copy);
            if (why != null) return new { error = why };
            // Listing publicly shows the server's address to everyone: only with the page's explicit confirmation.
            var pub = typeof(ServerConfig).GetProperty("Public", BindingFlags.Public | BindingFlags.Instance);
            JsonElement ack;
            if (pub != null && pub.PropertyType == typeof(bool) && (bool)pub.GetValue(copy) && !(bool)pub.GetValue(_host.Config)
                && !(b.TryGetProperty("confirmPublic", out ack) && ack.ValueKind == JsonValueKind.True))
                return new { error = "Listing this server publicly needs confirming on the page first", confirm = "public" };
            foreach (var p in typeof(ServerConfig).GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (!Hidden.Contains(p.Name)) p.SetValue(_host.Config, p.GetValue(copy));
            _host.SaveConfig();
            if (changed.Count > 0) _host.Log("Web admin changed settings: " + string.Join(", ", changed));
            if (changed.Count > 0) _host.LimitsChanged();
            var restart = changed.FindAll(n => NeedsRestart.Contains(n));
            return new { ok = true, changed, restart };
        }

        private static string Show(object v) => v is List<string> l ? string.Join("\n", l) : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);

        public static string ValidateConfig(ServerConfig c)
        {
            if (string.IsNullOrWhiteSpace(c.ServerName) || c.ServerName.Length > 64) return "ServerName: 1-64 characters";
            if (c.Port < 1 || c.Port > 65535) return "Port: 1-65535";
            if (c.MaxPlayers < 1 || c.MaxPlayers > 256) return "MaxPlayers: 1-256";
            if (c.PartsCheck != "refuse" && c.PartsCheck != "warn" && c.PartsCheck != "off") return "PartsCheck: refuse, warn or off";
            if (c.GameMode != "career" && c.GameMode != "science" && c.GameMode != "sandbox") return "GameMode: career, science or sandbox";
            foreach (var (n, v) in new[] { ("MaxPartsPerVessel", c.MaxPartsPerVessel), ("MaxVesselsPerPlayer", c.MaxVesselsPerPlayer), ("MaxPartsPerPlayer", c.MaxPartsPerPlayer),
                ("MaxPartsTotal", c.MaxPartsTotal), ("MaxLaunches", c.MaxLaunches), ("LaunchWindowSeconds", c.LaunchWindowSeconds), ("DebrisMinutes", c.DebrisMinutes) })
                if (v < -1 || v > 1000000) return n + ": -1 (auto), 0 (no limit) or a positive number";
            if (c.LaunchWindowSeconds == 0) return "LaunchWindowSeconds: -1 (auto) or 1 and more";
            if (c.AntiExploit != "auto" && c.AntiExploit != "on" && c.AntiExploit != "off") return "AntiExploit: auto, on or off";
            if (c.BackupMinutes < 0 || c.BackupKeep < 1 || c.MaxBadMessages < 0 || c.KickMinutes < 0) return "Numbers must not be negative (BackupKeep at least 1)";
            if ((c.Password ?? "").Length > 100) return "Password: 100 characters at most";
            if (c.StartFunds < 0 || c.StartFunds > 500000) return "StartFunds: 0 to 500,000 (the game's own limits)";
            if (c.StartScience < 0 || c.StartScience > 5000) return "StartScience: 0 to 5,000";
            if (c.StartReputation < -1000 || c.StartReputation > 1000) return "StartReputation: -1,000 to 1,000";
            if (double.IsNaN(c.StartFunds) || c.StartFunds < 0 || float.IsNaN(c.StartScience) || c.StartScience < 0 || float.IsNaN(c.StartReputation)) return "Start values must be numbers, funds and science not negative";
            IPAddress a; if (!IPAddress.TryParse((c.AdminBind ?? "").Trim(), out a)) return "AdminBind: an IP address, e.g. 127.0.0.1";
            if (c.AdminPort < 1 || c.AdminPort > 65535 || c.AdminPort == c.Port) return "AdminPort: 1-65535 and not the game port";
            foreach (var h in c.AdminHosts) if (h.Length > 253 || h.IndexOfAny(new[] { ' ', '/', '@', ':' }) >= 0 && !h.StartsWith("[")) return "AdminHosts: plain host names";
            return null;
        }

        // ---------------------------------------------------------------- static files

        private static Response Static(string path)
        {
            string name = path == "/" || path == "/index.html" ? "index.html" : path == "/app.js" ? "app.js" : path == "/app.css" ? "app.css" : null;
            if (name == null) return Response.Error(404, "Not found");
            using (var s = typeof(WebAdmin).Assembly.GetManifestResourceStream("webadmin/" + name))
            {
                if (s == null) return Response.Error(500, "Page missing from the build");
                var ms = new MemoryStream(); s.CopyTo(ms);
                string type = name.EndsWith(".html") ? "text/html; charset=utf-8" : name.EndsWith(".js") ? "text/javascript; charset=utf-8" : "text/css; charset=utf-8";
                return new Response { Body = ms.ToArray(), Type = type };
            }
        }
    }
}
