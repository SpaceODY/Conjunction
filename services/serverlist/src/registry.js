// The one Durable Object that holds the list (SQLite storage, Workers free plan). Requests reach it only through
// index.js, after the body has been parsed and the signature checked.

import { reservedName } from "./core.js";

export const RULES = {
  heartbeatMinS: 60,        // a key announcing faster than this is refused without a write
  expireS: 600,             // no heartbeat for 10 min = gone (servers send one every 4 min)
  keysPerIp: 3,             // live listings from one source address
  requestsPerIpHour: 40,    // announce + remove, per source address
  maxListed: 1000,
  dailyWrites: 60000,       // stop accepting new rows well below the free plan's 100,000 rows written/day
  listCacheS: 20,
  punchesPerIpHour: 60,     // join attempts through punch-through, per source address
};

export class RegistryCore {
  /** sql: Durable Object `ctx.storage.sql` (or a Node test double with the same exec(...).toArray() shape). */
  constructor(sql, now = () => Math.floor(Date.now() / 1000)) {
    this.sql = sql; this.now = now; this.cache = null; this.cacheAt = 0;
    sql.exec(`CREATE TABLE IF NOT EXISTS servers (key TEXT PRIMARY KEY, host TEXT, port INTEGER, signed TEXT, sig TEXT,
      ts INTEGER, iptag TEXT, last_seen INTEGER, first_seen INTEGER, punch INTEGER DEFAULT 0)`);
    sql.exec(`CREATE TABLE IF NOT EXISTS listen_ts (key TEXT PRIMARY KEY, ts INTEGER)`);
    sql.exec(`CREATE TABLE IF NOT EXISTS seen_ts (key TEXT PRIMARY KEY, ts INTEGER)`);
    sql.exec(`CREATE TABLE IF NOT EXISTS iplimit (tag TEXT PRIMARY KEY, hour INTEGER, n INTEGER)`);
    sql.exec(`CREATE TABLE IF NOT EXISTS blocked (value TEXT PRIMARY KEY, why TEXT, at INTEGER)`);
    sql.exec(`CREATE TABLE IF NOT EXISTS budget (day INTEGER PRIMARY KEY, writes INTEGER)`);
    sql.exec(`CREATE TABLE IF NOT EXISTS official (id INTEGER PRIMARY KEY, text TEXT, keys TEXT, issued INTEGER, expires INTEGER)`);
  }

  /** Official-server list (signed by SpaceODY, checked in index.js before storing). anyAge: the name rule keeps using an expired list's keys,
   *  so an official server is never delisted just because nobody re-signed in time. Clients only trust an unexpired list.
   *  Official-server list (signed by SpaceODY, checked in index.js before storing). Returns {text, keys:Set, expires} or null. */
  official(anyAge = false) {
    const r = this.rows(`SELECT text, keys, expires FROM official WHERE id = 1`);
    if (!r.length || (!anyAge && r[0].expires < this.now())) return null;
    return { text: r[0].text, keys: new Set(r[0].keys ? r[0].keys.split(",") : []), expires: r[0].expires };
  }
  /** Health for the docs badge (shields.io endpoint format). Reads the database, so a broken store shows as an error. */
  health() {
    const n = this.rows(`SELECT COUNT(*) AS n FROM servers WHERE last_seen >= ?`, this.now() - RULES.expireS)[0].n;
    return { schemaVersion: 1, label: "server list", message: "up · " + n + (n === 1 ? " server" : " servers"), color: "brightgreen", cacheSeconds: 300 };
  }

  /** Public status of SpaceODY's official servers (docs badge, launcher card). state: online | offline | none (no list yet). */
  officialStatus() {
    const o = this.official(true), now = this.now(), cut = now - RULES.expireS;
    if (!o || !o.keys.size) return { state: "none", servers: [] };
    const labels = {};
    for (const line of o.text.split("\n")) { const p = line.split(" "); if (p[0] === "server") labels[p[1]] = p.slice(2).join(" "); }
    const servers = [];
    for (const key of o.keys) {
      const r = this.rows(`SELECT signed, host, port, last_seen FROM servers WHERE key = ? AND last_seen >= ?`, key, cut);
      if (!r.length) { servers.push({ label: labels[key] || "Official server", online: false }); continue; }
      const L = r[0].signed.split("\n");
      servers.push({ label: labels[key] || "Official server", online: true, name: L[4], players: Number(L[5]), max: Number(L[6]),
        mode: L[7], version: L[8], address: r[0].host + ":" + r[0].port, seenS: now - r[0].last_seen });
    }
    return { state: servers.some(x => x.online) ? "online" : "offline", servers };
  }

  /** Operator only: replace the official list. Older lists (by issued time) are refused, so a stale copy cannot roll it back. */
  setOfficial(o) {
    const cur = this.rows(`SELECT issued FROM official WHERE id = 1`);
    if (cur.length && o.issued <= cur[0].issued) return [409, "older than the stored list"];
    this.sql.exec(`INSERT OR REPLACE INTO official(id, text, keys, issued, expires) VALUES(1, ?, ?, ?, ?)`, o.text, [...o.keys].join(","), o.issued, o.expires);
    return [200, "official list stored (" + o.keys.size + " servers)"];
  }

  rows(q, ...b) { return this.sql.exec(q, ...b).toArray(); }

  spend(n) {
    const day = Math.floor(this.now() / 86400);
    const r = this.rows(`SELECT writes FROM budget WHERE day = ?`, day);
    const used = r.length ? r[0].writes : 0;
    if (used + n > RULES.dailyWrites) return false;
    this.sql.exec(`INSERT INTO budget(day, writes) VALUES(?, ?) ON CONFLICT(day) DO UPDATE SET writes = writes + ?`, day, n, n);
    if (!r.length) this.sql.exec(`DELETE FROM budget WHERE day < ?`, day - 2);
    return true;
  }

  /** Per source address: requests this hour. True = allowed. Counted before any other work. */
  ipAllowed(tag, limit = RULES.requestsPerIpHour) {
    const hour = Math.floor(this.now() / 3600);
    const r = this.rows(`SELECT hour, n FROM iplimit WHERE tag = ?`, tag);
    if (r.length && r[0].hour === hour && r[0].n >= limit) return false;
    if (!this.spend(1)) return false;
    if (r.length && r[0].hour === hour) this.sql.exec(`UPDATE iplimit SET n = n + 1 WHERE tag = ?`, tag);
    else this.sql.exec(`INSERT OR REPLACE INTO iplimit(tag, hour, n) VALUES(?, ?, 1)`, tag, hour);
    return true;
  }

  expire() {
    const cut = this.now() - RULES.expireS;
    this.sql.exec(`DELETE FROM servers WHERE last_seen < ?`, cut);
    this.sql.exec(`DELETE FROM iplimit WHERE hour < ?`, Math.floor(this.now() / 3600) - 1);
    this.sql.exec(`DELETE FROM seen_ts WHERE ts < ?`, this.now() - 86400);
  }

  isBlocked(...values) {
    return values.some(v => v && this.rows(`SELECT 1 FROM blocked WHERE value = ?`, v).length > 0);
  }

  /** a = {rec, signed, sig(b64)}; host = address to publish (declared, or the caller's own IP when rec.auto). */
  announce(a, host, tag) {
    const now = this.now(), r = a.rec;
    if (Math.abs(now - r.ts) > 300) return [400, "clock: signed time is more than 5 minutes off"];
    if (this.isBlocked(r.key, tag)) return [403, "blocked"];
    if (reservedName(r.name)) { const o = this.official(true); if (!o || !o.keys.has(r.key)) return [403, "\"Official\" and \"SpaceODY\" are reserved for SpaceODY's own servers; please pick another name"]; }
    if (!this.ipAllowed(tag)) return [429, "too many requests from this address"];
    const last = this.rows(`SELECT ts FROM seen_ts WHERE key = ?`, r.key);
    if (last.length && r.ts <= last[0].ts) return [409, "replayed or out-of-order announcement"];
    this.expire();
    const cur = this.rows(`SELECT last_seen, iptag FROM servers WHERE key = ?`, r.key);
    if (cur.length && now - cur[0].last_seen < RULES.heartbeatMinS) return [429, "heartbeat too fast"];
    if (!cur.length) {
      const fromIp = this.rows(`SELECT COUNT(*) AS n FROM servers WHERE iptag = ?`, tag)[0].n;
      if (fromIp >= RULES.keysPerIp) return [429, "too many servers listed from this address"];
      const all = this.rows(`SELECT COUNT(*) AS n FROM servers`)[0].n;
      if (all >= RULES.maxListed) return [503, "list is full"];
    }
    // one host:port = one listing, so a stranger's key cannot sit on someone else's published address
    if (this.rows(`SELECT 1 FROM servers WHERE host = ? AND port = ? AND key <> ?`, host, r.port, r.key).length)
      return [409, "that address is already listed by another server key"];
    if (!this.spend(2)) return [503, "daily budget used up; try again after 00:00 UTC"];
    this.sql.exec(`INSERT INTO servers(key, host, port, signed, sig, ts, iptag, last_seen, first_seen, punch) VALUES(?,?,?,?,?,?,?,?,?,?)
      ON CONFLICT(key) DO UPDATE SET host=excluded.host, port=excluded.port, signed=excluded.signed, sig=excluded.sig, ts=excluded.ts,
      iptag=excluded.iptag, last_seen=excluded.last_seen, punch=excluded.punch`, r.key, host, r.port, a.signed, a.sig, r.ts, tag, now, now, r.punch ? 1 : 0);
    this.sql.exec(`INSERT OR REPLACE INTO seen_ts(key, ts) VALUES(?, ?)`, r.key, r.ts);
    this.cache = null;
    return [200, cur.length ? "updated" : "listed"];
  }

  remove(d, tag) {
    const now = this.now();
    if (Math.abs(now - d.ts) > 300) return [400, "clock"];
    if (!this.ipAllowed(tag)) return [429, "too many requests from this address"];
    const last = this.rows(`SELECT ts FROM seen_ts WHERE key = ?`, d.key);
    if (last.length && d.ts <= last[0].ts) return [409, "replayed"];
    this.sql.exec(`DELETE FROM servers WHERE key = ?`, d.key);
    this.sql.exec(`INSERT OR REPLACE INTO seen_ts(key, ts) VALUES(?, ?)`, d.key, d.ts);
    this.cache = null;
    return [200, "removed"];
  }

  /** Text list. Line 1: CJLIST1-LIST <now>. Then one line per server: b64(signed) \t sig \t host \t seconds since heartbeat. */
  list() {
    const now = this.now();
    if (this.cache && now - this.cacheAt < RULES.listCacheS) return this.cache;
    const cut = now - RULES.expireS;
    const lines = [`CJLIST1-LIST ${now}`];
    for (const s of this.rows(`SELECT signed, sig, host, last_seen FROM servers WHERE last_seen >= ? ORDER BY first_seen LIMIT ?`, cut, RULES.maxListed))
      lines.push([btoa(unescape(encodeURIComponent(s.signed))), s.sig, s.host, now - s.last_seen].join("\t"));
    this.cache = lines.join("\n") + "\n"; this.cacheAt = now;
    return this.cache;
  }

  /** Server opening its listen WebSocket (signature already checked): must be listed with punch on; ts strictly increasing. */
  listenAllowed(key, ts) {
    const now = this.now();
    if (Math.abs(now - ts) > 300) return [400, "clock"];
    if (this.isBlocked(key)) return [403, "blocked"];
    const s = this.rows(`SELECT punch FROM servers WHERE key = ? AND last_seen >= ?`, key, now - RULES.expireS);
    if (!s.length || !s[0].punch) return [404, "not listed with punch-through"];
    const last = this.rows(`SELECT ts FROM listen_ts WHERE key = ?`, key);
    if (last.length && ts <= last[0].ts) return [409, "replayed"];
    if (!this.spend(1)) return [503, "daily budget used up"];
    this.sql.exec(`INSERT OR REPLACE INTO listen_ts(key, ts) VALUES(?, ?)`, key, ts);
    return [200, "ok"];
  }

  /** A player asking to be let in through punch-through. Returns [status, msg]; on 200 msg = the server's listed host:port. */
  punchAllowed(key, tag) {
    if (!this.ipAllowed("p:" + tag, RULES.punchesPerIpHour)) return [429, "too many join attempts from this address"];
    const s = this.rows(`SELECT host, port, punch FROM servers WHERE key = ? AND last_seen >= ?`, key, this.now() - RULES.expireS);
    if (!s.length || !s[0].punch) return [404, "server not listed with punch-through"];
    return [200, s[0].host + ":" + s[0].port];
  }

  /** Operator only (ADMIN_TOKEN): block a server key or a source tag and drop its listings. */
  block(value, why) {
    this.sql.exec(`INSERT OR REPLACE INTO blocked(value, why, at) VALUES(?, ?, ?)`, value, (why || "").slice(0, 200), this.now());
    this.sql.exec(`DELETE FROM servers WHERE key = ? OR iptag = ?`, value, value);
    this.cache = null;
    return [200, "blocked"];
  }
  unblock(value) { this.sql.exec(`DELETE FROM blocked WHERE value = ?`, value); return [200, "unblocked"]; }
  /** Operator view: listings with their source tags (never raw addresses), for finding what to block. */
  adminList() {
    return this.rows(`SELECT key, host, port, iptag, last_seen FROM servers ORDER BY first_seen`).map(s =>
      [s.key, s.host, s.port, s.iptag, s.last_seen].join("\t")).join("\n") + "\n";
  }
}
