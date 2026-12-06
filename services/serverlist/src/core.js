// Conjunction public server list: record format, validation and signature checks. No Cloudflare APIs here,
// so the same code runs under Node for tests. Everything a server sends is treated as hostile.

export const MAGIC = "CJLIST1";
export const DEL_MAGIC = "CJLIST1-DEL";
export const LIMITS = {
  body: 2048,          // bytes in an announce/remove request
  name: 48,            // characters
  host: 253,
  mode: 12,
  version: 24,
  mods: 24,            // mod ids in the summary
  modId: 40,
  clockSkewS: 300,     // signed timestamp must be this close to the Worker's clock
};
const MODES = new Set(["career", "science", "sandbox"]);
const MOD_ID = /^[A-Za-z0-9_.\-]{1,40}$/;
const HOSTNAME = /^(?=.{1,253}$)([A-Za-z0-9]([A-Za-z0-9\-]{0,61}[A-Za-z0-9])?)(\.[A-Za-z0-9]([A-Za-z0-9\-]{0,61}[A-Za-z0-9])?)+$/;
const VERSION = /^[0-9A-Za-z.\-+]{1,24}$/;
const B64 = /^[A-Za-z0-9+/]+={0,2}$/;

export function b64ToBytes(s) {
  if (typeof s !== "string" || !B64.test(s)) return null;
  try { const bin = atob(s); const out = new Uint8Array(bin.length); for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i); return out; }
  catch { return null; }
}

/** Server names: printable text only. Control, bidi-override, zero-width and tag/markup characters are refused, not stripped. */
export function cleanName(s) {
  if (typeof s !== "string") return null;
  s = s.normalize("NFC").trim();
  if (s.length < 1 || [...s].length > LIMITS.name) return null;
  if (/[\u0000-\u001f\u007f-\u009f​-‏‪-‮⁠-⁯﻿￹-￻<>{}\\]/u.test(s)) return null;
  if (/[\u{e0000}-\u{e007f}]/u.test(s)) return null;
  return s;
}

/** IPv4 literal -> octets, else null. */
export function ipv4(s) {
  const m = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/.exec(s || "");
  if (!m) return null;
  const o = m.slice(1).map(Number);
  return o.every(x => x <= 255) ? o : null;
}

/** Addresses nobody outside the host's own network could reach, or that would point players at infrastructure. */
export function isNonPublicIp(s) {
  const o = ipv4(s);
  if (o) {
    const [a, b] = o;
    return a === 0 || a === 10 || a === 127 || a >= 224 || (a === 100 && b >= 64 && b <= 127) || (a === 169 && b === 254) ||
      (a === 172 && b >= 16 && b <= 31) || (a === 192 && b === 168) || (a === 192 && b === 0) || (a === 198 && (b === 18 || b === 19));
  }
  if (s.includes(":")) {
    const l = s.toLowerCase();
    return l === "::" || l === "::1" || l.startsWith("fc") || l.startsWith("fd") || l.startsWith("fe8") || l.startsWith("fe9") ||
      l.startsWith("fea") || l.startsWith("feb") || l.startsWith("ff") || l.startsWith("::ffff:");
  }
  return false;
}

export function validHost(s) {
  if (typeof s !== "string" || s.length > LIMITS.host) return false;
  if (ipv4(s)) return !isNonPublicIp(s);
  if (/^[0-9a-fA-F:]+$/.test(s) && s.includes(":")) return s.length <= 39 && !isNonPublicIp(s);
  if (!HOSTNAME.test(s)) return false;
  const l = s.toLowerCase();
  return !(l === "localhost" || l.endsWith(".localhost") || l.endsWith(".local") || l.endsWith(".internal") || l.endsWith(".lan") ||
    l.endsWith(".home.arpa") || /^\d+(\.\d+)*$/.test(l));
}

function int(s, lo, hi) {
  if (!/^\d{1,10}$/.test(s)) return null;
  const n = Number(s);
  return n >= lo && n <= hi ? n : null;
}

/**
 * Announce body = the signed text itself plus the signature line:
 *   CJLIST1 \n key \n host|auto \n port \n name \n players \n max \n mode \n version \n protocol \n password(0/1) \n mods(a,b,c) \n punch(0/1) \n ts \n sig
 * The signature covers every line before it, joined with \n. Returns {rec, signed, sig} or {error}.
 */
export function parseAnnounce(text) {
  if (typeof text !== "string" || text.length > LIMITS.body) return { error: "too large" };
  const L = text.split("\n");
  if (L.length !== 15 || L[0] !== MAGIC) return { error: "bad format" };
  const key = b64ToBytes(L[1]);
  if (!key || key.length !== 32) return { error: "bad key" };
  const auto = L[2] === "auto";
  if (!auto && !validHost(L[2])) return { error: "bad address" };
  const port = int(L[3], 1, 65535);
  const name = cleanName(L[4]);
  const players = int(L[5], 0, 999), max = int(L[6], 1, 999);
  const mode = MODES.has(L[7]) ? L[7] : null;
  const version = VERSION.test(L[8]) ? L[8] : null;
  const protocol = int(L[9], 1, 65535);
  const pw = L[10] === "1" ? 1 : L[10] === "0" ? 0 : null;
  const mods = L[11] === "" ? [] : L[11].split(",");
  const punch = L[12] === "1" ? 1 : L[12] === "0" ? 0 : null;
  const ts = int(L[13], 1, 4102444800);
  const sig = b64ToBytes(L[14]);
  if (port === null) return { error: "bad port" };
  if (name === null) return { error: "bad name" };
  if (players === null || max === null || players > max) return { error: "bad player count" };
  if (!mode || !version || protocol === null || pw === null || punch === null || ts === null) return { error: "bad field" };
  if (mods.length > LIMITS.mods || !mods.every(m => MOD_ID.test(m))) return { error: "bad mod list" };
  if (!sig || sig.length !== 64) return { error: "bad signature" };
  return {
    rec: { key: L[1], host: L[2], auto, port, name, players, max, mode, version, protocol, pw, mods: L[11], punch, ts },
    signed: L.slice(0, 14).join("\n"), sig, keyBytes: key,
  };
}

/** Remove body: CJLIST1-DEL \n key \n ts \n sig */
export function parseRemove(text) {
  if (typeof text !== "string" || text.length > 512) return { error: "too large" };
  const L = text.split("\n");
  if (L.length !== 4 || L[0] !== DEL_MAGIC) return { error: "bad format" };
  const key = b64ToBytes(L[1]), ts = int(L[2], 1, 4102444800), sig = b64ToBytes(L[3]);
  if (!key || key.length !== 32 || ts === null || !sig || sig.length !== 64) return { error: "bad field" };
  return { key: L[1], keyBytes: key, ts, signed: L.slice(0, 3).join("\n"), sig };
}

export async function verifyEd25519(keyBytes, message, sig) {
  try {
    const k = await crypto.subtle.importKey("raw", keyBytes, { name: "Ed25519" }, false, ["verify"]);
    return await crypto.subtle.verify({ name: "Ed25519" }, k, sig, new TextEncoder().encode(message));
  } catch { return false; }
}

/** POST /v1/punch body: CJPUNCH1 \n server key \n client IPv4 \n client port \n nonce(16 B, base64). */
export function parsePunch(text) {
  if (typeof text !== "string" || text.length > 256) return { error: "too large" };
  const L = text.split("\n");
  if (L.length !== 5 || L[0] !== "CJPUNCH1") return { error: "bad format" };
  const key = b64ToBytes(L[1]), nonce = b64ToBytes(L[4]), port = int(L[3], 1, 65535);
  if (!key || key.length !== 32) return { error: "bad key" };
  if (!ipv4(L[2]) || isNonPublicIp(L[2])) return { error: "bad address" };
  if (port === null || !nonce || nonce.length !== 16) return { error: "bad field" };
  return { key: L[1], ip: L[2], port, nonce: L[4] };
}

/** SHA-256(salt + ip), hex, first 32 chars: rate limits without storing anyone's address. */
/** What a per-address limit counts by: an IPv4 address as it is, an IPv6 address by its /64. A home or a rented
 *  machine has a whole /64 (2^64 addresses), so counting each address alone would be no limit at all. */
export function rateKey(ip) {
  const t = String(ip || "").trim().toLowerCase();
  if (t.indexOf(":") < 0) return t;
  const m = /^::ffff:(\d+\.\d+\.\d+\.\d+)$/.exec(t);
  if (m) return m[1];
  const halves = t.split("%")[0].split("::");
  if (halves.length > 2) return t;
  const head = halves[0] ? halves[0].split(":") : [], tail = halves.length === 2 && halves[1] ? halves[1].split(":") : [];
  if (tail.length && tail[tail.length - 1].indexOf(".") >= 0) tail.splice(tail.length - 1, 1, "0", "0");   // embedded IPv4 = two groups
  const fill = halves.length === 2 ? Math.max(0, 8 - head.length - tail.length) : 0;
  const groups = head.concat(new Array(fill).fill("0"), tail);
  if (groups.length !== 8 || groups.some(g => !/^[0-9a-f]{1,4}$/.test(g))) return t;
  return groups.slice(0, 4).map(g => parseInt(g, 16).toString(16)).join(":") + "::/64";
}

export async function ipTag(ip, salt) {
  const d = await crypto.subtle.digest("SHA-256", new TextEncoder().encode((salt || "") + "|" + rateKey(ip)));
  return [...new Uint8Array(d)].slice(0, 16).map(b => b.toString(16).padStart(2, "0")).join("");
}

// ---------------------------------------------------------------- official servers (mirror of Shared/OfficialServers.cs)
export const OFFICIAL_MAGIC = "CJOFFICIAL1";
/** SpaceODY signing keys (Ed25519 public): primary + offline spare. Same values as OfficialServers.SignerKeys. */
export const OFFICIAL_SIGNERS = ["aYg1IpKDOPgpZDKNLDN8YI6OkIjUbl+8p6UY4U/zkac=", "yWnbwySp5LnNvgO7pDG9nWYN3ZvS7YDw4+E7p+us9x4="];

/** Signed official-server list -> {keys:Set, issued, expires} or {error}. Signature checked against OFFICIAL_SIGNERS. */
export async function parseOfficial(text, now = Math.floor(Date.now() / 1000), signers = OFFICIAL_SIGNERS) {
  if (typeof text !== "string" || text.length < 1 || text.length > 16384) return { error: "missing or too large" };
  const L = text.replace(/\r\n/g, "\n").replace(/\n+$/, "").split("\n");
  if (L.length < 4 || L.length > 36 || L[0] !== OFFICIAL_MAGIC) return { error: "bad format" };
  const body = L.slice(0, -1).join("\n"), sig = b64ToBytes(L[L.length - 1]);
  if (!sig || sig.length !== 64) return { error: "bad signature" };
  let ok = false;
  for (const k of signers) { const kb = b64ToBytes(k); if (kb && kb.length === 32 && await verifyEd25519(kb, body, sig)) { ok = true; break; } }
  if (!ok) return { error: "signature is not SpaceODY's" };
  const mi = /^issued (\d{1,10})$/.exec(L[1]), me = /^expires (\d{1,10})$/.exec(L[2]);
  if (!mi || !me) return { error: "bad dates" };
  const issued = Number(mi[1]), expires = Number(me[1]);
  if (now > expires) return { error: "expired" };
  const keys = new Set();
  for (const line of L.slice(3, -1)) {
    const p = line.split(" ");
    const kb = p[0] === "server" ? b64ToBytes(p[1]) : null;
    if (!kb || kb.length !== 32) return { error: "bad server line" };
    keys.add(p[1]);
  }
  return { keys, issued, expires, text: L.join("\n") + "\n" };
}

/** Names only official servers may use: "official" / "spaceody", ignoring case, spaces and punctuation (0 counts as o). */
export function reservedName(name) {
  if (typeof name !== "string") return false;
  let s; try { s = name.normalize("NFKD").toLowerCase(); } catch { return true; }
  s = s.replace(/[^a-z0-9]/g, "").replace(/0/g, "o");
  return s.includes("official") || s.includes("spaceody");
}

/** Shields-style SVG badge for the official server status (no external service, no script). */
export function statusBadge(st) {
  const on = st.servers.filter(x => x.online), players = on.reduce((a, x) => a + x.players, 0), max = on.reduce((a, x) => a + x.max, 0);
  const [msg, color] = st.state === "online" ? [`online · ${players}/${max} players`, "#2e9e4f"] : st.state === "offline" ? ["offline", "#9f3a38"] : ["not available", "#6b6b6b"];
  const label = "official demo server", w = s => Math.round(s.length * 6.6 + 12), lw = w(label), mw = w(msg);
  const esc = s => s.replace(/[&<>"]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
  return `<svg xmlns="http://www.w3.org/2000/svg" width="${lw + mw}" height="20" role="img" aria-label="${esc(label)}: ${esc(msg)}"><title>${esc(label)}: ${esc(msg)}</title>` +
    `<rect width="${lw}" height="20" fill="#555"/><rect x="${lw}" width="${mw}" height="20" fill="${color}"/>` +
    `<g fill="#fff" font-family="Verdana,DejaVu Sans,sans-serif" font-size="11" text-anchor="middle">` +
    `<text x="${lw / 2}" y="14">${esc(label)}</text><text x="${lw + mw / 2}" y="14">${esc(msg)}</text></g></svg>`;
}
