// Conjunction public server list: Cloudflare Worker entry point (free plan: Worker + one SQLite Durable Object).
// Routes:  GET /v1/servers  - the list (text, see registry.js list())
//          POST /v1/announce - signed heartbeat from a server (core.js parseAnnounce)
//          POST /v1/remove   - signed removal on shutdown
//          GET /v1/punch/listen (WebSocket) - a punch-through server waiting for join requests (signed query)
//          POST /v1/punch    - a player asking a punch-through server to open its side
//          GET /v1/official  - SpaceODY-signed list of official server keys (Shared/OfficialServers.cs)
//          GET /v1/official/status (JSON) and /v1/official/badge.svg - is SpaceODY's official demo server up?
//          GET /v1/health - shields.io endpoint JSON (README badge: img.shields.io/endpoint?url=.../v1/health; shields shows an error when we are down)
//          /v1/admin/...     - operator only, Authorization: Bearer <ADMIN_TOKEN secret>
import { DurableObject } from "cloudflare:workers";
import { parseAnnounce, parseRemove, parsePunch, parseOfficial, statusBadge, verifyEd25519, b64ToBytes, ipTag, isNonPublicIp, ipv4, LIMITS } from "./core.js";
import { RegistryCore } from "./registry.js";

const TEXT = { "content-type": "text/plain; charset=utf-8", "x-content-type-options": "nosniff", "cache-control": "no-store" };
const reply = (status, body) => new Response(body + (body.endsWith("\n") ? "" : "\n"), { status, headers: TEXT });

export class Registry extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env); this.core = new RegistryCore(ctx.storage.sql);
    // keep-alives answered without waking the object (not billed)
    ctx.setWebSocketAutoResponse(new WebSocketRequestResponsePair("ping", "pong"));
  }
  /** Only the listen WebSocket reaches fetch() (index.js checked the signature first). Hibernation API: idle sockets cost nothing. */
  async fetch(req) {
    const u = new URL(req.url), key = u.searchParams.get("key") || "", ts = Number(u.searchParams.get("ts"));
    const [status, msg] = this.core.listenAllowed(key, ts);
    if (status !== 200) return reply(status, msg);
    for (const old of this.ctx.getWebSockets(key)) { try { old.close(4000, "replaced"); } catch {} }
    const pair = new WebSocketPair();
    this.ctx.acceptWebSocket(pair[1], [key]);
    return new Response(null, { status: 101, webSocket: pair[0] });
  }
  webSocketMessage(ws, msg) { /* servers only listen; anything they send is ignored */ }
  webSocketClose(ws, code) { try { ws.close(1000, "bye"); } catch {} }
  punch(p, tag) {
    const [status, msg] = this.core.punchAllowed(p.key, tag);
    if (status !== 200) return [status, msg];
    const socks = this.ctx.getWebSockets(p.key);
    if (!socks.length) return [404, "server is not waiting for punch-through right now"];
    try { socks[socks.length - 1].send(`punch ${p.ip} ${p.port} ${p.nonce}`); } catch { return [503, "server connection dropped"]; }
    return [200, msg];
  }
  announce(a, host, tag) { return this.core.announce(a, host, tag); }
  remove(d, tag) { return this.core.remove(d, tag); }
  list() { return this.core.list(); }
  block(v, why) { return this.core.block(v, why); }
  unblock(v) { return this.core.unblock(v); }
  adminList() { return this.core.adminList(); }
  official() { const o = this.core.official(); return o ? o.text : null; }
  setOfficial(o) { return this.core.setOfficial(o); }
  officialStatus() { return this.core.officialStatus(); }
  health() { return this.core.health(); }
}

async function readBody(req, max) {
  const len = Number(req.headers.get("content-length") || "0");
  if (len > max) return null;
  const buf = await req.arrayBuffer();
  if (buf.byteLength > max) return null;
  try { return new TextDecoder("utf-8", { fatal: true }).decode(buf); } catch { return null; }
}

function equalTime(a, b) {
  if (typeof a !== "string" || typeof b !== "string" || a.length !== b.length) return false;
  let d = 0; for (let i = 0; i < a.length; i++) d |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return d === 0;
}

let listCache = null, listCacheAt = 0;

export default {
  async fetch(req, env) {
    const url = new URL(req.url);
    const reg = env.REGISTRY.get(env.REGISTRY.idFromName("list"));
    const ip = req.headers.get("cf-connecting-ip") || "";
    try {
      if (req.method === "GET" && url.pathname === "/v1/servers") {
        const now = Date.now();
        if (!listCache || now - listCacheAt > 15000) { listCache = await reg.list(); listCacheAt = now; }
        return new Response(listCache, { headers: { ...TEXT, "cache-control": "public, max-age=15" } });
      }
      if (req.method === "GET" && (url.pathname === "/v1/official/status" || url.pathname === "/v1/official/badge.svg")) {
        const st = await reg.officialStatus();
        if (url.pathname.endsWith(".svg"))
          return new Response(statusBadge(st), { headers: { "content-type": "image/svg+xml; charset=utf-8", "x-content-type-options": "nosniff",
            "cache-control": "public, max-age=60", "content-security-policy": "default-src 'none'; style-src 'unsafe-inline'" } });
        return new Response(JSON.stringify(st), { headers: { "content-type": "application/json; charset=utf-8", "x-content-type-options": "nosniff",
          "cache-control": "public, max-age=30", "access-control-allow-origin": "*" } });
      }
      if (req.method === "GET" && url.pathname === "/v1/health") {
        return new Response(JSON.stringify(await reg.health()), { headers: { "content-type": "application/json; charset=utf-8", "x-content-type-options": "nosniff",
          "cache-control": "public, max-age=60", "access-control-allow-origin": "*" } });
      }
      if (req.method === "GET" && url.pathname === "/v1/official") {
        const t = await reg.official();
        if (!t) return reply(404, "no official list");
        return new Response(t, { headers: { ...TEXT, "cache-control": "public, max-age=300" } });
      }
      if (req.method === "POST" && url.pathname === "/v1/announce") {
        const body = await readBody(req, LIMITS.body);
        if (body === null) return reply(413, "too large");
        const a = parseAnnounce(body);
        if (a.error) return reply(400, a.error);
        if (!(await verifyEd25519(a.keyBytes, a.signed, a.sig))) return reply(401, "signature does not match the key");
        let host = a.rec.host;
        if (a.rec.auto) {
          if (!ip || !ipv4(ip) || isNonPublicIp(ip)) return reply(400, "auto address: the list saw no public IPv4 address; set PublicAddress to your address");
          host = ip;
        }
        const [status, msg] = await reg.announce({ rec: a.rec, signed: a.signed, sig: body.split("\n")[14] }, host, await ipTag(ip, (env.IP_SALT || "").trim()));
        return reply(status, msg + (status === 200 ? "\nlisted-as " + host + ":" + a.rec.port : ""));
      }
      if (req.method === "POST" && url.pathname === "/v1/remove") {
        const body = await readBody(req, 512);
        if (body === null) return reply(413, "too large");
        const d = parseRemove(body);
        if (d.error) return reply(400, d.error);
        if (!(await verifyEd25519(d.keyBytes, d.signed, d.sig))) return reply(401, "signature does not match the key");
        const [status, msg] = await reg.remove(d, await ipTag(ip, (env.IP_SALT || "").trim()));
        return reply(status, msg);
      }
      if (url.pathname === "/v1/punch/listen") {
        if ((req.headers.get("upgrade") || "").toLowerCase() !== "websocket") return reply(426, "websocket only");
        const key = url.searchParams.get("key") || "", ts = url.searchParams.get("ts") || "", sig = b64ToBytes(url.searchParams.get("sig") || "");
        const kb = b64ToBytes(key);
        if (!kb || kb.length !== 32 || !/^\d{1,10}$/.test(ts) || !sig || sig.length !== 64) return reply(400, "bad query");
        if (!(await verifyEd25519(kb, "CJPUNCH-LISTEN\n" + key + "\n" + ts, sig))) return reply(401, "signature does not match the key");
        return reg.fetch(new Request("https://registry/listen?key=" + encodeURIComponent(key) + "&ts=" + ts, req));
      }
      if (req.method === "POST" && url.pathname === "/v1/punch") {
        const body = await readBody(req, 256);
        if (body === null) return reply(413, "too large");
        const p = parsePunch(body);
        if (p.error) return reply(400, p.error);
        // Anti-reflection: over IPv4 the address must be the caller's own, so nobody can aim servers' packets at a third party.
        // (Over IPv6 the HTTP address cannot be compared; servers rate-limit and send only a few 21-byte packets.)
        if (ipv4(ip) && ip !== p.ip) return reply(403, "address is not yours");
        const [status, msg] = await reg.punch(p, await ipTag(ip, (env.IP_SALT || "").trim()));
        return reply(status, msg);
      }
      if (url.pathname.startsWith("/v1/admin/")) {
        const auth = req.headers.get("authorization") || "";
        const admin = (env.ADMIN_TOKEN || "").trim();
        if (admin.length < 32 || !equalTime(auth, "Bearer " + admin)) return reply(404, "not found");
        const v = (url.searchParams.get("value") || "").slice(0, 64);
        if (req.method === "GET" && url.pathname === "/v1/admin/list") return reply(200, await reg.adminList());
        if (req.method === "POST" && url.pathname === "/v1/admin/block" && v) { const [s, m] = await reg.block(v, url.searchParams.get("why")); return reply(s, m); }
        if (req.method === "POST" && url.pathname === "/v1/admin/unblock" && v) { const [s, m] = await reg.unblock(v); return reply(s, m); }
        if (req.method === "POST" && url.pathname === "/v1/admin/official") {
          const body = await readBody(req, 16384);
          const o = body === null ? { error: "too large" } : await parseOfficial(body);
          if (o.error) return reply(400, o.error);
          const [s, m] = await reg.setOfficial(o); return reply(s, m);
        }
        if (req.method === "GET" && url.pathname === "/v1/admin/tag") return reply(200, await ipTag(v, (env.IP_SALT || "").trim()));
      }
      return reply(404, "not found");
    } catch (e) {
      if (url.pathname === "/v1/health")
        return new Response(JSON.stringify({ schemaVersion: 1, label: "server list", message: "down", color: "red", isError: true }), { status: 200, headers: { "content-type": "application/json" } });
      return reply(503, "unavailable");
    }
  },
};
