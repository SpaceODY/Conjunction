// Conjunction web admin. Everything players or clients write (names, vessel names, reasons, log lines) is shown with
// textContent only: never as HTML.
"use strict";
(function () {
  let csrf = "";
  let tab = "status";
  let logAfter = 0;
  let timer = null;
  const LEVELS = ["None", "Track", "Interact", "Fly", "Manage"];
  const KINDS = ["everyone", "nation", "player"];
  const SCOPES = ["Only me", "My nation", "Anyone"]; // rule kinds 3 (recover) and 4 (terminate): who may, besides the owner
  const RULE_RECOVER = 3, RULE_TERMINATE = 4, SCOPE_DEFAULT = { 3: 1, 4: 0 };
  const scopeOf = (x, kind) => { const r = x.rules.find((r) => r.kind === kind); return r ? r.level : SCOPE_DEFAULT[kind]; };
  const HELP = {
    ServerName: "Shown to players when they join.",
    Port: "UDP game port (playit.gg tunnels this one).",
    MaxPlayers: "Players online at once.",
    PartsCheck: "When a player's part list differs: refuse, warn or off.",
    BackupMinutes: "Backup every N minutes while someone plays (0 = never).",
    BackupKeep: "How many backups to keep.",
    MaxBadMessages: "Disconnect a client after this many malformed messages (0 = never).",
    Password: "Players type this to join. Set it whenever the address is public.",
    GameMode: "career, science or sandbox. Progression is per nation.",
    StartFunds: "Funds a new nation starts with.", StartScience: "Science a new nation starts with.", StartReputation: "Reputation a new nation starts with.",
    AdminEnabled: "Serve this admin page.",
    AdminBind: "127.0.0.1 = this machine only (use an SSH tunnel). A private address such as the Tailscale IP opens it to that network. Never a public address.",
    AdminPort: "TCP port of this page. Never the game port.",
    AdminHosts: "Extra host names this page answers to, one per line (e.g. a Tailscale MagicDNS name).",
    KickMinutes: "A kicked player cannot rejoin for this many minutes.",
    UpdateCheck: "Ask GitHub every 6 hours whether a newer Conjunction release is out. Sends nothing about this server.",
    AllowUpgrade: "Let this page install a new release itself (it asks for the admin password each time). Off by default.",
    MaxPartsPerVessel: "Most parts a vessel may have when it is launched or spawned. -1 = auto (300 when listed publicly, no limit otherwise), 0 = no limit.",
    MaxVesselsPerPlayer: "Most vessels one player may own; debris, kerbals on EVA, flags and asteroids do not count. -1 = auto (25 public, 500 private).",
    MaxPartsPerPlayer: "Most parts in all of one player's vessels together (debris not counted). -1 = auto (1500 public, no limit private).",
    MaxPartsTotal: "Most parts on the whole server, debris included; new debris over it is not kept. -1 = auto (8000 public, no limit private).",
    MaxLaunches: "Launches one player may make per launch window. -1 = auto (3 public, no limit private), 0 = no limit.",
    LaunchWindowSeconds: "The launch window for MaxLaunches, in seconds. -1 = auto (120).",
    DebrisMinutes: "Debris nobody has loaded is removed after this many minutes. -1 = auto (5 public, kept private), 0 = keep debris.",
    AntiExploit: "auto (on when listed publicly), on or off: refuse vessels with parts the server's part list lacks, research only with the science paid, flag impossible position jumps.",
  };
  // Key settings (2026-12-07): unique to Conjunction, big consequences in real play. Shown first, each with one plain line.
  const KEY = {
    VesselCollisions: "On: other players' ships are solid; bumping one in orbit hands both ships to one PC for a moment (a little input lag). Off: you fly through ships other players are flying, no lag ever; empty and base-anchored ships stay solid and docking still works.",
    GameMode: "career, science or sandbox for everyone. Progress, funds and science are per nation, so nations race each other.",
    PartsCheck: "refuse keeps out players whose part mods differ from the server's (safest). warn lets them in and logs it; off can break ships for others.",
    AntiExploit: "Refuses ships with unknown parts and unpaid research, and flags teleports. Keep it on for any server strangers can join.",
    MaxVesselsPerPlayer: "Caps how many ships each player can leave around the universe. Too high and a busy server slows down for everyone.",
    TerrainDetail: "Everyone uses this terrain detail while connected, so landed ships sit at the same height for every player. 'any' lets ships float or sink a little.",
    ModTerrainColliders: "Rocks and trees added by mods (Parallax etc.) are solid only when on, and on is safe only when every player runs the same mod.",
    Public: "Lists the server in the public server list: anyone can find and join it. Set a Password or keep AntiExploit on.",
    Password: "Players must type this to join. Set it whenever the address is public.",
  };
  const SENSITIVE = ["AdminBind", "AdminHosts", "PublicAddress"];
  const CHOICES = { PartsCheck: ["refuse", "warn", "off"], GameMode: ["career", "science", "sandbox"], AntiExploit: ["auto", "on", "off"] };

  // ------------------------------------------------------------------ helpers
  function h(tag, attrs, ...kids) {
    const e = document.createElement(tag);
    if (attrs) for (const k in attrs) {
      const v = attrs[k];
      if (v == null || v === false) continue;
      if (k === "class") e.className = v;
      else if (k.startsWith("on")) e.addEventListener(k.slice(2), v);
      else if (k === "text") e.textContent = v;
      else if (k === "value") e.value = v;
      else if (k === "checked") e.checked = !!v;
      else e.setAttribute(k, v === true ? "" : v);
    }
    for (const k of kids.flat()) if (k != null && k !== false) e.append(k instanceof Node ? k : document.createTextNode(String(k)));
    return e;
  }
  const $ = (id) => document.getElementById(id);
  const fmtNum = (n) => (n == null ? "-" : Number(n).toLocaleString(undefined, { maximumFractionDigits: 0 }));
  const fmtDate = (s) => { if (!s) return "-"; const d = new Date(s); return d.getFullYear() < 2000 ? "-" : d.toLocaleString(); };
  function fmtDur(sec) {
    sec = Math.max(0, Math.floor(sec));
    const d = Math.floor(sec / 86400), hh = Math.floor(sec % 86400 / 3600), m = Math.floor(sec % 3600 / 60);
    return d > 0 ? d + "d " + hh + "h" : hh > 0 ? hh + "h " + m + "m" : m + "m " + (sec % 60) + "s";
  }
  function fmtUT(s) { // Kerbin days: 6 h
    if (!s) return "0";
    const y = Math.floor(s / 9203545), d = Math.floor(s % 9203545 / 21600), hh = Math.floor(s % 21600 / 3600), m = Math.floor(s % 3600 / 60);
    return "Y" + (y + 1) + " D" + (d + 1) + " " + String(hh).padStart(2, "0") + ":" + String(m).padStart(2, "0");
  }
  // ------------------------------------------------------------------ streamer-safe display
  // The owner may be streaming while they use this page. Addresses (player IPs, ranges, the page's own bind address)
  // are masked everywhere until a Show press, which hides them again by itself. Machine and identity keys are never sent here.
  const PRIVATE4 = /^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.)/;
  function maskIp(ip) {
    if (ip === "127.0.0.1" || ip === "::1" || ip === "0.0.0.0") return ip;
    if (/^\d/.test(ip)) { const p = ip.split("."); return PRIVATE4.test(ip) ? p[0] + "." + p[1] + ".•••" : "•••.•••.•••"; }
    return "••••:••••";
  }
  function maskText(t) {
    if (!t) return t;
    t = String(t).replace(/\b\d{1,3}(?:\.\d{1,3}){3}(?:\/\d{1,2})?\b/g, (m) => { const [ip, bits] = m.split("/"); const x = maskIp(ip); return x === ip ? m : x + (bits ? "/" + bits : ""); });
    return t.replace(/(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?:\/\d{1,3})?/gi, (m) => {
      if (m === "::1" || (!m.includes("::") && (m.match(/:/g) || []).length < 5)) return m; // a clock time, not an address
      return /^::ffff:$/i.test(m) ? m : "••••:••••";
    });
  }
  const SHOW_MS = 10000;
  const revealed = new Map(); // text -> time it hides again (survives the 3 s re-render)
  function secret(text, cls) {
    const masked = maskText(text);
    if (masked === text) return h("span", { class: cls, text });
    const span = h("span", { class: cls });
    const btn = h("button", { class: "reveal", type: "button" });
    let t = 0;
    const paint = () => {
      const until = revealed.get(text) || 0, on = until > Date.now();
      span.textContent = on ? text : masked; btn.textContent = on ? "Hide" : "Show";
      btn.setAttribute("aria-label", on ? "Hide the address" : "Show the address");
      clearTimeout(t); if (on) t = setTimeout(paint, until - Date.now());
    };
    btn.addEventListener("click", () => { if ((revealed.get(text) || 0) > Date.now()) revealed.delete(text); else revealed.set(text, Date.now() + SHOW_MS); paint(); });
    paint();
    return h("span", { class: "secret" }, span, btn);
  }
  // An input whose value is an address: drawn as dots (no layout change), with a Show button.
  function maskedField(input) {
    input.classList.add("masked"); input.setAttribute("autocomplete", "off"); input.setAttribute("spellcheck", "false");
    let t = 0;
    const btn = h("button", { class: "reveal", type: "button" }, "Show");
    btn.addEventListener("click", () => {
      const on = input.classList.toggle("masked") === false;
      btn.textContent = on ? "Hide" : "Show"; clearTimeout(t);
      if (on) t = setTimeout(() => { input.classList.add("masked"); btn.textContent = "Show"; }, SHOW_MS);
    });
    return h("span", { class: "secret field" }, input, btn);
  }
  // Log and console lines: masked unless "Show addresses" was pressed in the last 30 s.
  let linesRevealUntil = 0;
  function maskedLine(div, text) { div._raw = text; div.lastChild.textContent = linesRevealUntil > Date.now() ? text : maskText(text); return div; }
  function revealLines(btn) {
    const on = linesRevealUntil <= Date.now();
    linesRevealUntil = on ? Date.now() + 30000 : 0;
    const paint = () => {
      const show = linesRevealUntil > Date.now();
      for (const id of ["log-out", "console-out"]) for (const d of $(id).children) if (d._raw != null) d.lastChild.textContent = show ? d._raw : maskText(d._raw);
      for (const b of document.querySelectorAll(".reveal-lines")) b.textContent = show ? "Hide addresses" : "Show addresses";
    };
    paint(); if (on) setTimeout(paint, 30000);
  }

  function toast(text, bad) {
    text = maskText(text);
    const t = $("toast"); t.textContent = text; t.className = "toast" + (bad ? " bad" : ""); t.hidden = false;
    clearTimeout(t._t); t._t = setTimeout(() => (t.hidden = true), 4000);
  }

  async function api(path, body) {
    const opt = body === undefined ? { credentials: "same-origin" } : {
      method: "POST", credentials: "same-origin",
      headers: { "Content-Type": "application/json", "X-CSRF-Token": csrf, "X-Requested-With": "conjunction-admin" },
      body: JSON.stringify(body),
    };
    let r;
    try { r = await fetch(path, opt); } catch (e) { $("offline").hidden = false; throw e; }
    $("offline").hidden = true;
    let data = {};
    try { data = await r.json(); } catch (e) { /* empty */ }
    if (r.status === 401 && path !== "/api/login") { showLogin("Signed out: sign in again."); throw new Error("signed out"); }
    if (!r.ok) throw new Error(data.error || ("HTTP " + r.status));
    return data;
  }
  async function act(path, body, okText) {
    try { const d = await api(path, body); if (okText) toast(okText); await refresh(); return d; }
    catch (e) { if (e.message !== "signed out") toast(e.message, true); return null; }
  }

  // Forget a player (privacy request): their record goes; what they built stays, owned by nobody.
  async function forget(name, vessels) {
    const v = await ask("Forget " + name + "?",
      "This deletes their name, identity key, last address and PC fingerprint from this server, and their progress with it. " +
      (vessels ? "Their " + vessels + " vessel" + (vessels === 1 ? "" : "s") + " and their astronauts stay in the universe, owned by nobody. " : "Their astronauts stay in the universe, owned by nobody. ") +
      "If they join again they start as a new player. Bans, server logs and backups are not changed. This cannot be undone.", null, "Forget " + name, true);
    if (v) await act("/api/players/forget", { name }, "Forgot " + name);
  }
  function ask(title, text, fields, confirmText, danger) {
    return new Promise((resolve) => {
      const inputs = (fields || []).map((f) => {
        if (f.options) {
          const sel = h("select", null, f.options.map((o) => h("option", { value: o.value, text: o.text })));
          sel.value = f.value || (f.options[0] ? f.options[0].value : "");
          return h("label", null, f.label, sel);
        }
        return h("label", null, f.label, h("input", { type: f.type || "text", value: f.value || "", placeholder: f.placeholder || "" }));
      });
      const ok = h("button", { class: danger ? "danger" : "primary", type: "submit" }, confirmText || "OK");
      const cancel = h("button", { type: "button" }, "Cancel");
      const form = h("form", { method: "dialog" }, h("h2", { text: title }), text ? h("p", { class: "muted", text }) : null, inputs, h("div", { class: "row" }, cancel, ok));
      const d = h("dialog", null, form);
      document.body.append(d);
      cancel.addEventListener("click", () => { d.close(); d.remove(); resolve(null); });
      form.addEventListener("submit", (e) => { e.preventDefault(); const v = inputs.map((l) => l.querySelector("input, select").value); d.close(); d.remove(); resolve(v); });
      d.addEventListener("cancel", () => { d.remove(); resolve(null); });
      d.showModal();
    });
  }

  function table(cols, rows, empty) {
    if (!rows.length) return h("p", { class: "empty", text: empty || "Nothing here." });
    return h("table", null, h("thead", null, h("tr", null, cols.map((c) => h("th", { text: c })))), h("tbody", null, rows));
  }

  // Limits and anti-exploit flags (limits.md): what is in force, usage per player, recent hits (newest first).
  function limitsCard(l) {
    if (!l) return null;
    const counts = Object.keys(l.counts || {}).sort().map((k) => k + " " + l.counts[k]).join(", ");
    return h("div", { class: "card" }, h("h2", { text: "Limits and flags" }),
      h("p", { class: "hint", text: "In force: " + l.limits + ". Parts on the server: " + fmtNum(l.totalParts) + " (" + fmtNum(l.debris) + " debris, " + fmtNum(l.debrisParts) + " parts). Reference: " + fmtNum(l.referenceParts) + " parts, " + fmtNum(l.referenceTechs) + " tech nodes." }),
      counts ? h("p", { class: "hint", text: "Hits since start: " + counts }) : null,
      table(["Player", "Vessels", "Parts", "Launches in window"], l.players.map((p) => h("tr", null, h("td", { text: p.player }), h("td", { class: "mono", text: fmtNum(p.vessels) }), h("td", { class: "mono", text: fmtNum(p.parts) }), h("td", { class: "mono", text: fmtNum(p.launches) }))), "No player vessels."),
      table(["When", "Player", "Kind", "What"], l.recent.map((e) => h("tr", null, h("td", { text: fmtDate(e.utc) }), h("td", { text: e.player }), h("td", { class: "mono", text: e.kind }), h("td", { class: "muted", text: e.text }))), "No limit hits or flags yet."));
  }

  // ------------------------------------------------------------------ tabs
  const renderers = {
    async status(el) {
      const s = await api("/api/status");
      document.title = s.name + " admin";
      $("page-title").textContent = s.name;
      const stat = (k, v, sub) => h("div", { class: "stat" }, h("div", { class: "k", text: k }), h("div", { class: "v", text: v }), sub ? h("div", { class: "s", text: sub }) : null);
      const c = s.counters;
      const fact = (k, v) => h("div", null, h("dt", { text: k }), h("dd", { text: v }));
      const hr = new Date().getHours();
      const greet = hr < 5 ? "Good night" : hr < 12 ? "Good morning" : hr < 18 ? "Good afternoon" : "Good evening";
      const upd = lastUpdate && lastUpdate.newer ? h("button", { class: "linkish", onclick: () => select("updates") }, "Version " + lastUpdate.newer.tag.replace(/^v/i, "") + " is out") : null;
      el.replaceChildren(
        h("p", { class: "hero-sub" }, greet + ". Running Conjunction " + s.mod + " (protocol " + s.protocol + ").", upd ? " " : null, upd),
        !s.passwordSet ? h("div", { class: "notice" }, h("b", { text: "Open server." }), " Anyone who knows the address can join. Set a join password under Settings before you share a public (playit.gg) address.") : null,
        h("div", { class: "grid" },
          stat("Players online", s.players + " / " + s.maxPlayers, s.inUniverse + " in the universe"),
          stat("Vessels", fmtNum(s.vessels)),
          stat("Nations", fmtNum(s.nations), s.knownPlayers + " known players"),
          stat("Universe time", fmtUT(s.commonTime), "common clock")),
        h("dl", { class: "facts" },
          fact("Uptime", fmtDur(s.uptimeSeconds)),
          fact("Game mode", s.gameMode),
          fact("Join password", s.passwordSet ? "Set" : "None"),
          fact("UDP port", String(s.udpPort)),
          fact("Backups", fmtNum(s.backups))),
        h("div", { class: "card" }, h("h2", { text: "Health" }),
          table(["Counter", "Value", "Meaning"], [
            ["States relayed", c.statesRelayed, "flight updates passed between players"],
            ["Dropped (over budget)", c.dropped, "messages dropped by the per-player rate limit"],
            ["Malformed messages", c.badMessages, "messages that failed to parse"],
            ["Desync digests", c.digests, "drift checks received"],
            ["Repairs", c.repairs, "vessels re-sent or removed after drift"],
            ["Permission refusals", c.permRefusals, "actions refused by vessel permissions"],
            ["Astronaut refusals", c.kerbalRefusals, "astronaut reports refused (wrong owner)"],
            ["Hidden vessels found", c.finds, "vessels found up close"],
          ].map((r) => h("tr", null, h("td", { text: r[0] }), h("td", { class: "mono", text: fmtNum(r[1]) }), h("td", { class: "muted", text: r[2] })))),
          h("p", { class: "hint", text: s.reference ? "Reference install: " + s.reference : "No reference install yet: the first player to join defines it." })),
        limitsCard(s.limits));
    },

    async players(el) {
      const p = await api("/api/players");
      const online = p.online.map((o) => h("tr", null,
        h("td", null, h("b", { text: o.name })), h("td", { text: o.nation || "-" }), h("td", { text: o.scene || "-" }),
        h("td", { text: o.flying || "-" }), h("td", { class: "mono", text: o.ping + " ms" }),
        h("td", { class: "mono", text: o.simRank >= 0 ? "#" + (o.simRank + 1) : "-" }),
        h("td", null, secret(o.address, "mono muted")),
        h("td", { class: "actions" },
          h("button", { class: "small", onclick: () => moveNation(o.name, o.nation) }, "Nation"), " ",
          h("button", { class: "small danger", onclick: () => kick(o.name, p.kickMinutes) }, "Kick"), " ",
          h("button", { class: "small danger", onclick: () => ban(o.name, o) }, "Ban"))));
      const known = p.known.sort((a, b) => (b.lastSeen || "").localeCompare(a.lastSeen || "")).map((k) => h("tr", null,
        h("td", null, k.name, " ", k.online ? h("span", { class: "pill ok", text: "online" }) : null),
        h("td", { text: k.nation || "-" }), h("td", { class: "mono", text: fmtNum(k.vessels) }),
        h("td", { class: "mono", text: fmtUT(k.universeTime) }), h("td", { text: fmtDate(k.firstSeen) }), h("td", { text: fmtDate(k.lastSeen) }),
        h("td", { class: "actions" },
          h("button", { class: "small", onclick: () => moveNation(k.name, k.nation) }, "Nation"), " ",
          h("button", { class: "small danger", onclick: () => ban(k.name, { address: k.lastAddress, addressKind: k.addressKind, hasMachine: k.hasMachine }) }, "Ban"), " ",
          h("button", { class: "small danger", disabled: k.online, title: k.online ? "Kick them first" : "", onclick: () => forget(k.name, k.vessels) }, "Forget"))));
      const bans = p.bans.bans.map((b) => h("tr", null,
        h("td", { text: b.name }),
        h("td", null, h("span", { class: "pill " + (b.kick ? "warn" : "bad"), text: b.kick ? "kicked" : "banned" })),
        h("td", null, secret(banKeys(b))),
        h("td", { text: b.reason || "-" }),
        h("td", { text: b.until ? fmtDate(b.until) : "Until lifted" }),
        h("td", { class: "muted", text: fmtDate(b.since) + (b.by ? ", " + b.by : "") }),
        h("td", { class: "actions" }, h("button", { class: "small", onclick: () => act("/api/players/unban", { id: b.id }, "Lifted for " + b.name) }, "Lift"))));
      const history = p.bans.history.map((e) => h("tr", null,
        h("td", { text: fmtDate(e.utc) }), h("td", { text: e.action }), h("td", { text: e.name }), h("td", null, secret(e.detail || "-", "muted")), h("td", { class: "muted", text: e.by || "-" })));
      el.replaceChildren(
        h("div", { class: "card" }, h("h2", { text: "Online (" + p.online.length + ")" }),
          table(["Player", "Nation", "Scene", "Flying", "Ping", "Sim rank", "Address", ""], online, "Nobody is online.")),
        h("div", { class: "card" }, h("div", { class: "row between" }, h("h2", { text: "Bans and kicks" }),
            h("button", { class: "small", onclick: () => ban("") }, "Ban a name…")),
          table(["Player", "State", "Blocks", "Reason", "Ends", "Since", ""], bans, "No bans.")),
        h("div", { class: "card" }, h("h2", { text: "Everyone who has played (" + p.known.length + ")" }),
          table(["Player", "Nation", "Vessels", "Their time", "First seen", "Last seen", ""], known)),
        h("details", { class: "card history" }, h("summary", null, h("h2", { text: "Ban history (" + p.bans.history.length + ")" })),
          table(["When", "What", "Player", "Detail", "By"], history, "Nothing yet.")));
    },

    async nations(el) {
      const n = await api("/api/nations");
      const rows = n.nations.map((x) => {
        const sw = h("span", { class: "swatch" }); sw.style.background = /^#[0-9a-fA-F]{6}$/.test(x.color) ? x.color : "#fff";
        return h("tr", null, h("td", null, sw, h("b", { text: x.name }), x.locked ? h("div", { class: "muted", text: "password locked" }) : null),
          h("td", null, x.members.join(", ") || "-", x.removed && x.removed.length ? h("div", { class: "muted", text: "removed by the founder: " + x.removed.join(", ") }) : null),
          h("td", { class: "mono", text: x.funds == null ? "not started" : fmtNum(x.funds) }), h("td", { class: "mono", text: fmtNum(x.science) }),
          h("td", { class: "mono", text: fmtNum(x.reputation) }), h("td", { class: "mono", text: x.techs }), h("td", { class: "mono", text: fmtNum(x.vessels) }),
          h("td", { text: x.founder }), h("td", { text: fmtDate(x.founded) }),
          h("td", { class: "actions" },
            h("button", { class: "small", onclick: () => renameNation(x) }, "Rename"), " ",
            h("button", { class: "small", onclick: () => colorNation(x) }, "Colour"), " ",
            x.locked ? h("button", { class: "small", onclick: () => unlockNation(x) }, "Unlock") : null, " ",
            n.nations.length > 1 ? h("button", { class: "small", onclick: () => mergeNation(x, n.nations) }, "Merge…") : null, " ",
            h("button", { class: "small danger", onclick: () => deleteNation(x) }, "Delete…")));
      });
      const firsts = n.firsts.slice().reverse().map((f) => h("tr", null, h("td", { class: "mono", text: f.path }), h("td", { text: f.nation || "-" }), h("td", { text: f.player }), h("td", { text: fmtDate(f.utc) })));
      el.replaceChildren(
        h("div", { class: "card" }, h("h2", { text: "Nations (" + n.nations.length + ")" }),
          h("p", { class: "hint", text: "Players found or join nations in game, and a founder can remove members or lock joining with a password. Rename, recolour, merge, unlock or delete them here; move a player in or out of a nation on the Players tab. Changes reach players in game at once." }),
          table(["Nation", "Members", "Funds", "Science", "Reputation", "Techs", "Vessels", "Founder", "Founded", ""], rows, "No nations yet.")),
        h("div", { class: "card" }, h("div", { class: "row between" }, h("h2", { text: "Space race board" }),
            h("button", { class: "small danger", onclick: raceReset }, "Race reset…")),
          table(["Milestone", "Nation", "Player", "When"], firsts, "No firsts yet.")));
    },

    async chat(el) {
      const c = await api("/api/chat");
      const muteBtn = (name) => h("button", { class: "small", onclick: () => mute(name) }, "Mute");
      const lines = c.lines.slice().reverse().map((l) => h("tr", null,
        h("td", { class: "mono", text: fmtDate(l.utc) }),
        h("td", { text: l.channel === "nation" ? "nation " + (l.nation || "") : "everyone" }),
        h("td", null, h("b", { text: l.from })), h("td", null, l.text, l.filtered ? h("span", { class: "pill", text: "filtered" }) : null),
        h("td", { class: "actions" }, c.mutes.some((m) => m.name === l.from) ? h("span", { class: "muted", text: "muted" }) : muteBtn(l.from))));
      const mutes = c.mutes.map((m) => h("tr", null, h("td", null, h("b", { text: m.name })),
        h("td", { text: m.secondsLeft < 0 ? "until unmuted" : fmtDur(m.secondsLeft) }), h("td", { text: m.reason || "-" }), h("td", { text: m.by }),
        h("td", { class: "actions" }, h("button", { class: "small", onclick: () => act("/api/chat/unmute", { name: m.name }, "Unmuted " + m.name) }, "Unmute"))));
      const words = h("textarea", { rows: "4", placeholder: "one word or phrase per line" }); words.value = (c.blocklist || []).join(String.fromCharCode(10));
      const saveWords = () => act("/api/settings", { values: { ChatBlocklist: words.value.split(/\r?\n/).map((w) => w.trim()).filter((w) => w) } }, "Blocked words saved");
      const notice = h("input", { maxlength: "180", placeholder: "for example: restarting in 10 minutes" });
      const sendNotice = async () => { if (notice.value.trim() && await act("/api/chat/notice", { text: notice.value }, "Notice sent")) notice.value = ""; };
      el.replaceChildren(
        h("div", { class: "card" }, h("h2", { text: "Notice to every player" }),
          h("p", { class: "hint", text: "Shown in each player's message app in game, up to 180 characters." }),
          h("div", { class: "row" }, notice, h("button", { class: "small primary", onclick: sendNotice }, "Send"))),
        h("div", { class: "card" }, h("div", { class: "row between" }, h("h2", { text: "Chat" }), h("button", { class: "small", onclick: () => mute("") }, "Mute a player…")),
          h("p", { class: "hint", text: c.sent + " lines sent, " + c.refused + " refused since the server started. The last " + c.kept + " lines are kept in memory only, never on disk." }),
          table(["When", "To", "From", "Text", ""], lines, "Nobody has written yet.")),
        h("div", { class: "card" }, h("h2", { text: "Muted players (" + c.mutes.length + ")" }), table(["Player", "Time left", "Reason", "By", ""], mutes, "Nobody is muted.")),
        h("div", { class: "card" }, h("h2", { text: "Blocked words" }),
          h("p", { class: "hint", text: "Lines with any of these are refused, on top of the built-in filter." }), words,
          h("div", { class: "row" }, h("button", { class: "small primary", onclick: saveWords }, "Save"))));
    },

    async vessels(el) {
      const [v, rm] = await Promise.all([api("/api/vessels"), api("/api/vessels/removed")]);
      const rows = [];
      for (const x of v.vessels) {
        const ruleText = x.rules.filter((r) => r.kind < RULE_RECOVER).map((r) => (r.kind === 0 ? "everyone" : KINDS[r.kind] + " " + r.name) + ": " + LEVELS[r.level])
          .concat(["Recover: " + SCOPES[scopeOf(x, RULE_RECOVER)], "Terminate: " + SCOPES[scopeOf(x, RULE_TERMINATE)]]).join(" · ");
        const editRow = h("tr", { hidden: true }, h("td", { colspan: "6" }, ruleEditor(x)));
        rows.push(h("tr", null,
          h("td", { class: "mono", text: x.number }),
          h("td", null, h("b", { text: x.name }), h("div", { class: "muted", text: x.info })),
          h("td", null, x.owner || "-", x.nation ? h("div", { class: "muted", text: x.nation }) : null),
          h("td", null, x.flownBy ? h("span", { class: "pill ok", text: "flown by " + x.flownBy }) : x.custodian ? h("span", { class: "pill", text: "simulated by " + x.custodian }) : h("span", { class: "muted", text: "idle" })),
          h("td", { class: "muted", text: ruleText || "owner only" }),
          h("td", { class: "actions" },
            h("button", { class: "small", onclick: () => (editRow.hidden = !editRow.hidden) }, "Permissions"), " ",
            h("button", { class: "small danger", disabled: x.flownBy ? true : null, onclick: () => removeVessel(x) }, "Remove"))));
        rows.push(editRow);
      }
      const removed = rm.removed.map((r) => h("tr", null, h("td", { text: r.name || "(empty record)" }), h("td", { text: r.owner || "-" }), h("td", { text: fmtDate(r.removed) }),
        h("td", { class: "actions" }, r.restorable ? h("button", { class: "small", onclick: () => act("/api/vessels/restore", { file: r.file }, "Restored " + r.name) }, "Restore") : h("span", { class: "muted", text: "-" }))));
      el.replaceChildren(
        h("div", { class: "card" }, h("div", { class: "row between" }, h("h2", { text: "Vessels (" + v.vessels.length + ")" }),
            h("button", { class: "small danger", onclick: wipe }, "Remove all idle vessels…")),
          h("p", { class: "hint", text: "The owner always has full control. Grants add access for everyone, a nation or a player: Track (see it), Interact (dock, board), Fly, Manage. Removed vessels go to vessels/removed and can be restored below." }),
          table(["#", "Vessel", "Owner", "State", "Permissions", ""], rows, "No vessels in the universe.")),
        h("div", { class: "card" }, h("h2", { text: "Removed vessels" }), table(["Vessel", "Owner", "Removed", ""], removed, "Nothing removed.")));
    },

    async backups(el) {
      const b = await api("/api/backups");
      el.replaceChildren(h("div", { class: "card" },
        h("div", { class: "row between" }, h("h2", { text: "Backups" }), h("button", { class: "primary small", onclick: () => act("/api/backups/create", {}, "Backup written") }, "Back up now")),
        h("p", { class: "hint", text: (b.everyMinutes > 0 ? "Automatic every " + b.everyMinutes + " min while someone plays" : "Automatic backups are off") + ", keeping " + b.keep + ". To restore one, stop the server and copy its universe.json and vessels/ over the data folder's." }),
        table(["Backup", "Vessels", "Made"], b.backups.map((x) => h("tr", null, h("td", { class: "mono", text: x.name }), h("td", { class: "mono", text: x.vessels }), h("td", { text: fmtDate(x.made) }))), "No backups yet.")));
    },

    async game(el) {
      if (gameState.dirty && el.childElementCount) return;
      const g = await api("/api/game");
      gameState.server = g; gameState.preset = g.preset; gameState.values = {};
      for (const n of g.nodes) for (const f of n.fields) if (f.value != null && !f.locked) gameState.values[f.key] = f.value;
      gameState.start = Object.assign({}, g.start); gameState.dirty = false;
      drawGame(el);
    },

    async settings(el) {
      if (el.contains(document.activeElement) && el.childElementCount) return; // do not wipe what is being typed
      const s = await api("/api/settings");
      const inputs = {};
      const grid = h("div", { class: "settings" }), keyGrid = h("div", { class: "settings" });
      const order = s.settings.filter((f) => KEY[f.name]).sort((a, b) => Object.keys(KEY).indexOf(a.name) - Object.keys(KEY).indexOf(b.name)).concat(s.settings.filter((f) => !KEY[f.name]));
      for (const f of order) {
        let input;
        if (f.type === "bool") input = h("input", { type: "checkbox", checked: f.value });
        else if (CHOICES[f.name]) input = h("select", null, CHOICES[f.name].map((c) => h("option", { value: c, text: c })));
        else if (f.type === "list") input = h("textarea", { value: (f.value || []).join("\n"), rows: "3" });
        else input = h("input", { type: f.type === "number" ? "number" : "text", step: "any", value: f.value });
        if (CHOICES[f.name]) input.value = f.value;
        input.setAttribute("aria-label", f.name); // screen readers read the setting, not "on"
        inputs[f.name] = { input, f };
        // The join password and the page's own address stay dotted until Show (and hide again by themselves).
        const raw = f.type === "list" ? (f.value || []).join("") : String(f.value || "");
        const masked = (f.secret && raw) || (SENSITIVE.includes(f.name) && raw && !/^(127\.0\.0\.1|::1|localhost)$/.test(raw)) ? maskedField(input) : input;
        (KEY[f.name] ? keyGrid : grid).append(h("label", { text: f.name }), h("div", null, masked,
          h("div", { class: "help", text: (KEY[f.name] || HELP[f.name] || "") + (f.restart ? " Takes effect after a restart." : "") })));
      }
      const save = async () => {
        const values = {};
        for (const k in inputs) {
          const { input, f } = inputs[k];
          values[k] = f.type === "bool" ? input.checked : f.type === "number" ? Number(input.value) : f.type === "list" ? input.value.split("\n").map((x) => x.trim()).filter(Boolean) : input.value;
        }
        const pub = inputs.Public;
        const body = { values };
        if (pub && values.Public && !pub.f.value) {
          if (!(await confirmListPublic(values.PublicAddress))) return;
          body.confirmPublic = true;
        }
        try {
          const r = await api("/api/settings", body);
          toast(r.changed.length ? "Saved: " + r.changed.join(", ") + (r.restart.length ? ". Restart the server for " + r.restart.join(", ") + "." : "") : "Nothing changed");
          el.replaceChildren(); await refresh();
        } catch (e) { toast(e.message, true); }
      };
      const cur = h("input", { type: "password", autocomplete: "current-password" }), nw = h("input", { type: "password", autocomplete: "new-password" }), nw2 = h("input", { type: "password", autocomplete: "new-password" });
      const changePw = async () => {
        if (nw.value !== nw2.value) return toast("The new passwords differ", true);
        try { await api("/api/password", { current: cur.value, next: nw.value }); toast("Admin password changed: sign in again"); showLogin(""); }
        catch (e) { toast(e.message, true); }
      };
      el.replaceChildren(
        h("div", { class: "card key-settings" }, h("div", { class: "row between" }, h("h2", { text: "Key settings" }), h("button", { class: "primary", onclick: save }, "Save")),
          h("p", { class: "hint", text: "Unique to Conjunction, and they change how the game plays for everyone. Read these before opening the server to real players. Nations, the space race and ship permissions are set by players in game (rename, merge or delete nations on the Nations tab)." }), keyGrid),
        h("div", { class: "card" }, h("div", { class: "row between" }, h("h2", { text: "config.json" }), h("button", { class: "primary", onclick: save }, "Save")),
          h("p", { class: "hint", text: "Saved straight to the data folder's config.json. Most settings apply at once." }), grid),
        h("div", { class: "card" }, h("h2", { text: "Admin password" }),
          h("div", { class: "settings" }, h("label", { text: "Current" }), cur, h("label", { text: "New (8+ characters)" }), nw, h("label", { text: "New again" }), nw2,
            h("span"), h("div", null, h("button", { class: "primary", onclick: changePw }, "Change password")))));
    },

    async logs() {
      const d = await api("/api/log?after=" + logAfter);
      const out = $("log-out"), filter = $("log-filter").value.toLowerCase();
      for (const l of d.lines) {
        logAfter = l.n;
        const line = maskedLine(h("div", { "data-text": l.text.toLowerCase() }, h("span", { class: "t", text: l.t + "  " }), h("span")), l.text);
        if (/error|refused|banned|kicked|wrong password/i.test(l.text)) line.classList.add("err");
        if (filter && !l.text.toLowerCase().includes(filter)) line.hidden = true;
        out.append(line);
      }
      while (out.childElementCount > 2000) out.firstChild.remove();
      if ($("log-follow").checked && d.lines.length) out.scrollTop = out.scrollHeight;
    },

    async console() { /* commands only */ },

    async updates(el) {
      const u = await loadUpdate();
      const rel = (r, label, pre) => h("div", { class: "card release" + (pre ? " pre" : "") },
        h("div", { class: "row between" },
          h("div", null, h("h2", null, label + " " + r.tag.replace(/^v/i, ""), pre ? h("span", { class: "pill warn", text: "pre-release" }) : null),
            h("p", { class: "muted", text: (r.name && r.name.replace(/^v/i, "") !== r.tag.replace(/^v/i, "") ? r.name + ". " : "") + (r.published ? "Published " + fmtDate(r.published) + "." : "") + (pre ? " A test build: expect rough edges." : "") })),
          h("div", { class: "row" },
            h("a", { class: "button", href: r.url, target: "_blank", rel: "noopener noreferrer" }, "Release notes"),
            r.installable && u.canUpgrade ? h("button", { class: pre ? "" : "primary", onclick: () => install(r.tag, pre) }, "Install " + r.tag.replace(/^v/i, "")) : null)),
        r.installable && !u.canUpgrade ? h("p", { class: "hint", text: u.singleFile ? "To install from here, turn on AllowUpgrade under Settings. Or download it from the release page and replace the server file by hand." : "This server was built from source, so it cannot replace itself. Download the release or pull and rebuild." }) : null,
        !r.installable ? h("p", { class: "hint", text: "This release has no ready-made " + u.platform + " server file: download it from the release page." }) : null);
      const working = u.state === "working" || u.state === "restarting";
      el.replaceChildren(
        h("div", { class: "card" },
          h("div", { class: "row between" },
            h("div", null, h("h2", { text: "This server runs Conjunction " + u.current }),
              h("p", { class: "muted", text: !u.checkEnabled ? "Release checks are off (UpdateCheck under Settings)." : u.checkError ? "Could not reach GitHub: " + u.checkError + "." : u.checking ? "Checking GitHub..." : u.checkedUtc ? (u.newer ? "A newer release is out." : "This is the newest release.") + " Last checked " + fmtDate(u.checkedUtc) + "." : "Not checked yet." })),
            h("div", { class: "row" },
              h("a", { class: "button", href: u.releasesUrl, target: "_blank", rel: "noopener noreferrer" }, "All releases"),
              h("button", { disabled: u.checking || null, onclick: async () => { await act("/api/update/check", {}); setTimeout(refresh, 2500); } }, "Check now"))),
          working || u.state === "failed" ? h("p", { class: u.state === "failed" ? "msg" : "progress", text: u.message }) : null,
          u.canRollback ? h("p", { class: "hint" }, "The previous server file is kept. ", h("button", { class: "linkish", onclick: rollback }, "Go back to it")) : null),
        u.newer ? rel(u.newer, "Version", false) : null,
        u.preview ? rel(u.preview, "Next version", true) : null);
      if (u.state === "restarting") waitForRestart();
    },

    async look(el) {
      const w = await api("/api/wallpapers");
      const pick = (id) => act("/api/wallpaper", { id }, "Wallpaper changed").then(applyLook);
      const tile = (x) => h("button", { class: "wp" + (w.selected === x.id || (!w.selected && x.id === w.standard) ? " on" : ""), onclick: () => pick(x.id === w.standard ? "" : x.id), "aria-label": x.title },
        h("img", { src: x.thumb, alt: "", loading: "lazy", width: "320", height: "180" }),
        h("span", { class: "wp-title", text: x.title + (x.id === w.standard ? " (this release)" : "") }),
        h("span", { class: "wp-credit", text: x.credit }));
      const file = h("input", { type: "file", accept: "image/jpeg,image/png,image/webp", class: "visually-hidden", id: "wp-file" });
      file.addEventListener("change", () => upload(file));
      el.replaceChildren(
        h("div", { class: "card" },
          h("p", { class: "hint", text: "Photos from NASA (public domain). Each Conjunction release adds one and makes it the default." }),
          h("div", { class: "wp-grid" }, w.items.slice().reverse().map(tile))),
        h("div", { class: "card" }, h("h2", { text: "Your own image" }),
          h("p", { class: "hint", text: "JPEG, PNG or WebP, up to 5 MB, at least 640 x 360. It is stored in the server's data folder." }),
          h("div", { class: "row" },
            file, h("label", { class: "button", for: "wp-file" }, "Upload an image"),
            w.hasCustom ? h("button", { class: w.selected === "custom" ? "primary" : "", onclick: () => pick("custom") }, w.selected === "custom" ? "In use" : "Use my image") : null,
            w.hasCustom ? h("button", { class: "danger", onclick: () => act("/api/wallpaper/remove", {}, "Image removed").then(applyLook) }, "Remove it") : null)));
    },

    async mods(el) {
      const m = await api("/api/mods");
      if (!modState.dirty) { modState.draft = m.mods.map((x) => Object.assign({}, x)); modState.dlc = m.dlc.filter((d) => d.required).map((d) => d.id); }
      modState.server = m;
      el.replaceChildren(modListCard(m), dlcCard(m), modSearchCard(m), modSourceCard());
      watchCatalog(m.catalog);
    },
  };

  // ------------------------------------------------------------------ mods (published as modpack.ckan for the launcher)
  const modState = { draft: [], dlc: [], dirty: false, server: null, query: "", results: null, watching: false };
  const REQUIRED = ["conjunction", "harmony2", "modulemanager"];
  const LEVEL_WORD = { mod: "Mod", required: "Required", block: "Blocked", visual: "Usually personal", every: "Needed by every player", player: "Player's choice" };
  const LEVEL_PILL = { mod: "", required: "", block: "bad", visual: "" };
  // One short disclaimer for any modded server (no "tested" labels); known-broken mods stay blocked.
  const MODDED_DISCLAIMER = "Modded servers aren't guaranteed to work. Expect bugs; continue at your own risk.";
  function levelPill(x) { return h("span", { class: "pill " + (LEVEL_PILL[x.level] || ""), text: LEVEL_WORD[x.level] || x.level, title: x.text }); }
  function versionPicker(x, onChange, fixed) {
    if (fixed) return h("span", { class: "mono", text: x.version || "any" });
    const opts = [h("option", { value: "", text: "Newest that fits" })].concat((x.versions || []).map((v) => h("option", { value: v, text: v })));
    if (x.version && !(x.versions || []).includes(x.version)) opts.push(h("option", { value: x.version, text: x.version }));
    const sel = h("select", { class: "small", "aria-label": "Version of " + x.name }, opts);
    sel.value = x.version || "";
    sel.addEventListener("change", () => onChange(sel.value));
    return sel;
  }
  function modRow(x, i) {
    const fixed = REQUIRED.includes(x.id.toLowerCase());
    const say = x.level === "block" || x.level === "visual" || x.level === "every" || x.level === "player";
    return h("tr", null,
      h("td", null, h("b", { text: x.name || x.id }), x.name && x.name !== x.id ? h("div", { class: "muted small mono", text: x.id }) : null,
        !x.inCkan ? h("div", { class: "small warn-text", text: "Not in CKAN's list: the launcher cannot install it." }) : null),
      h("td", null, versionPicker(x, (v) => { x.version = v; markDirty(); }, fixed || x.id.toLowerCase() === "conjunction")),
      h("td", null, levelPill(x), say ? h("div", { class: "muted small", text: x.text }) : null),
      h("td", { class: "actions" }, fixed ? null : h("button", { class: "small", onclick: () => { modState.draft.splice(i, 1); markDirty(); } }, "Remove")));
  }
  function modListCard(m) {
    // Counts, not a long list of names. Only problems and unpublished additions get their own rows; the rest sits behind "All mods".
    const d = modState.draft;
    const was = new Set(m.mods.map((x) => x.id.toLowerCase()));
    const problem = (x) => x.level === "block" || !x.inCkan;
    const modded = d.filter((x) => !REQUIRED.includes(x.id.toLowerCase()) && x.level !== "block").length;
    const issues = d.filter(problem).length;
    const attention = d.map((x, i) => [x, i]).filter(([x]) => problem(x) || !was.has(x.id.toLowerCase()));
    const head = h("div", { class: "row between" },
      h("div", null, h("h2", { text: "Required mods" }),
        h("p", { class: "muted small", text: m.published ? "Published. Players' launchers install exactly this list before KSP starts."
          : "Stock list: Conjunction and its requirements only. Add mods below, then publish." })),
      h("div", { class: "row" },
        m.published ? h("button", { class: "small danger", onclick: modStock }, "Back to stock") : null,
        h("button", { class: "primary", id: "mods-publish", disabled: !modState.dirty, onclick: modPublish }, "Publish list")));
    const tally = h("div", { class: "mod-tally" },
      modded ? h("div", { class: "t-info" }, h("b", { text: String(modded) }), h("span", { text: (modded === 1 ? "mod. " : "mods. ") + MODDED_DISCLAIMER })) : null,
      issues ? h("div", { class: "t-warn" }, h("b", { text: String(issues) }), h("span", { text: issues === 1 ? "needs a look, listed below" : "need a look, listed below" })) : null);
    const notes = [];
    if (modState.dirty) notes.push(h("p", { class: "notice", text: "Not published yet. Players see the change after you publish it." }));
    if (!m.published && m.reference) notes.push(h("p", { class: "hint", text: "Until you publish a list, the first player's install (" + m.reference + ") sets the part check. A published list replaces it." }));
    const all = h("details", { class: "history mod-all" }, h("summary", { text: "Show all " + d.length + " mods, including Conjunction, Harmony 2 and ModuleManager" }), table(["Mod", "Version", "Status", ""], d.map(modRow)));
    all.open = !!modState.open;
    all.addEventListener("toggle", () => { modState.open = all.open; });
    return h("div", { class: "card" }, head, tally, notes,
      attention.length ? table(["Mod", "Version", "Status", ""], attention.map(([x, i]) => modRow(x, i))) : null,
      all,
      h("p", { class: "hint", text: "Look-only mods such as EVE or Scatterer are usually left to each player, who adds them in the launcher." }));
  }
  function modSourceCard() {
    return h("div", { class: "card mod-source" },
      h("h2", { text: "Where players' mods come from" }),
      h("p", { text: "This server never sends mod files. It publishes only the list of mods, by name and version." }),
      h("p", { text: "Each player's launcher downloads those mods from their authors' own sites (via CKAN's public mod list) and checks each file against CKAN's published checksum before installing it. A player can also install a mod themselves from files they choose." }),
      ckanCredit());
  }
  function ckanCredit() {
    return h("p", { class: "credit small" }, "Mod search and mod sync are powered by ",
      h("a", { href: "https://github.com/KSP-CKAN/CKAN", target: "_blank", rel: "noopener noreferrer", text: "CKAN" }),
      "'s open mod index, kept by the CKAN team and mod authors.");
  }
  function modSearchCard(m) {
    const input = h("input", { type: "search", placeholder: "Search CKAN by name, like Kerbal Engineer or Near Future", value: modState.query, "aria-label": "Search mods" });
    const out = h("div", { class: "mod-results" });
    let t = 0;
    input.addEventListener("input", () => { clearTimeout(t); t = setTimeout(() => modSearch(input.value, out), 250); });
    const st = h("p", { class: "muted small", id: "catalog-state", text: catalogText(m.catalog) });
    const card = h("div", { class: "card" },
      h("div", { class: "row between" }, h("h2", { text: "Add mods" }),
        h("button", { class: "small", onclick: () => act("/api/mods/catalog", {}, "Fetching CKAN's list").then(() => watchCatalog({ state: "fetching" })) }, "Refresh CKAN list")),
      st, input, out);
    if (modState.query) modSearch(modState.query, out);
    return card;
  }
  function catalogText(c) {
    if (!c) return "";
    if (c.state === "ready") return "CKAN's list: " + fmtNum(c.count) + " mods for KSP 1.12.5, fetched " + fmtDate(c.updated) + ".";
    if (c.state === "fetching") return "Fetching CKAN's public mod list (about 5 MB)…";
    if (c.state === "indexing") return "Reading CKAN's mod list…";
    if (c.state === "failed") return c.message || "Could not fetch CKAN's mod list.";
    return "";
  }
  async function watchCatalog(c) {
    if (modState.watching || !c || (c.state !== "fetching" && c.state !== "indexing" && c.state !== "idle")) return;
    modState.watching = true;
    try {
      for (let i = 0; i < 120 && tab === "mods"; i++) {
        await new Promise((r) => setTimeout(r, 2000));
        const m = await api("/api/mods");
        const el = $("catalog-state"); if (el) el.textContent = catalogText(m.catalog);
        if (m.catalog.state === "ready" || m.catalog.state === "failed") { if (!modState.dirty) refresh(); break; }
      }
    } finally { modState.watching = false; }
  }
  async function modSearch(q, out) {
    modState.query = q;
    if (!q.trim()) { out.replaceChildren(); return; }
    let r; try { r = await api("/api/mods/search?q=" + encodeURIComponent(q)); } catch (e) { return; }
    if (!r.ready) { out.replaceChildren(h("p", { class: "empty", text: "CKAN's list is still loading." })); return; }
    if (!r.items.length) { out.replaceChildren(h("p", { class: "empty", text: "Nothing matches “" + q + "” for KSP 1.12.5." })); return; }
    out.replaceChildren(table(["Mod", "Version", "Status", ""], r.items.map((x) => {
      const pick = { version: "" };
      const listed = modState.draft.some((d) => d.id.toLowerCase() === x.id.toLowerCase());
      const can = x.level !== "block" && !listed;
      return h("tr", null,
        h("td", null, h("b", { text: x.name }), h("span", { class: "muted small mono", text: "  " + x.id }), h("div", { class: "muted small", text: x.summary }),
          x.depends && x.depends.length ? h("div", { class: "muted small", text: "Needs " + x.depends.join(", ") + " (the launcher installs these too)" }) : null),
        h("td", null, can ? versionPicker(x, (v) => { pick.version = v; }) : h("span", { class: "mono muted", text: x.latest })),
        h("td", null, levelPill(x), x.level === "block" || x.level === "visual" ? h("div", { class: "muted small", text: x.text }) : null),
        h("td", { class: "actions" }, listed ? h("span", { class: "muted small", text: "In the list" }) : h("button", { class: "small", disabled: !can,
          onclick: () => { modState.draft.push({ id: x.id, name: x.name, version: pick.version, versions: x.versions, level: x.level, text: x.text, inCkan: true }); markDirty(); } }, "Add")));
    })));
  }
  // ------------------------------------------------------------------ game rules (KSP's new-game difficulty screen)
  const gameState = { server: null, preset: "Normal", values: {}, start: {}, dirty: false, open: {} };
  const MODE_WORD = { career: "Career", science: "Science", sandbox: "Sandbox" };
  function shown(f, v) { // value as the page shows it (percent fields as %)
    if (v == null || v === "") return "";
    const n = Number(v); return f.percent && isFinite(n) ? String(Math.round(n * 1000) / 10) : String(v);
  }
  function stored(f, text) { const n = Number(text); return f.percent ? String(n / 100) : String(n); }
  function defaultText(f) {
    if (f.default == null) return "";
    if (f.kind === "bool") return "Default: " + (String(f.default).toLowerCase() === "true" ? "on" : "off");
    return "Default: " + shown(f, f.default) + (f.percent ? "%" : "");
  }
  function gameDirty() { gameState.dirty = true; const b = $("game-save"); if (b) b.disabled = false; const n = $("game-note"); if (n) n.hidden = false; }
  function settingRow(f) {
    const has = Object.prototype.hasOwnProperty.call(gameState.values, f.key);
    const cur = f.locked ? f.value : has ? gameState.values[f.key] : f.default;
    let control;
    if (f.kind === "bool" && cur == null) {
      // The preset's value is not known yet (no player has joined): do not pretend it is off.
      control = h("select", { "aria-label": f.title }, h("option", { value: "", text: "Preset's value" }), h("option", { value: "true", text: "On" }), h("option", { value: "false", text: "Off" }));
      control.addEventListener("change", () => { if (control.value === "") delete gameState.values[f.key]; else gameState.values[f.key] = control.value; gameDirty(); row.classList.add("changed"); });
    } else if (f.kind === "bool") {
      control = h("input", { type: "checkbox", checked: String(cur).toLowerCase() === "true", disabled: f.locked, "aria-label": f.title });
      control.addEventListener("change", () => { gameState.values[f.key] = control.checked ? "true" : "false"; gameDirty(); row.classList.add("changed"); });
    } else if (f.kind === "enum") {
      control = h("select", { disabled: f.locked, "aria-label": f.title }, f.options.map((o) => h("option", { value: o, text: o })));
      if (cur != null) control.value = cur;
      control.addEventListener("change", () => { gameState.values[f.key] = control.value; gameDirty(); row.classList.add("changed"); });
    } else if (f.kind === "string") {
      control = h("input", { value: cur || "", disabled: f.locked, "aria-label": f.title });
      control.addEventListener("input", () => { gameState.values[f.key] = control.value; gameDirty(); row.classList.add("changed"); });
    } else {
      const lo = f.max > f.min ? (f.percent ? f.min * 100 : f.min) : null, hi = f.max > f.min ? (f.percent ? f.max * 100 : f.max) : null;
      const stp = f.log ? "any" : f.step > 0 && f.step < (f.max - f.min) ? (f.percent ? f.step * 100 : f.step) : "any";
      control = h("input", { type: "number", step: stp, min: lo, max: hi, value: shown(f, cur), placeholder: cur == null ? "preset" : "", disabled: f.locked, "aria-label": f.title, class: "num" });
      control.addEventListener("input", () => { if (control.value === "") delete gameState.values[f.key]; else gameState.values[f.key] = stored(f, control.value); gameDirty(); row.classList.add("changed"); });
    }
    const range = f.kind !== "bool" && f.max > f.min ? (f.percent ? f.min * 100 + "–" + f.max * 100 + "%" : f.min + "–" + f.max) : "";
    const reset = has && !f.locked ? h("button", { class: "reveal", type: "button", onclick: () => { delete gameState.values[f.key]; gameDirty(); drawGame($("tab-game")); } }, "Reset") : null;
    const row = h("div", { class: "game-row" + (has && !f.locked ? " changed" : "") + (f.locked ? " locked" : "") },
      h("div", { class: "game-label" }, h("b", { text: f.title }),
        h("span", { class: "muted small", text: f.locked ? f.lockedWhy : [f.tip, f.newGameOnly ? "Applies when players next enter." : ""].filter(Boolean).join(" ") })),
      h("div", { class: "game-control" }, control, f.percent && f.kind !== "bool" ? h("span", { class: "muted", text: "%" }) : null),
      h("div", { class: "game-meta muted small" }, f.locked ? "Set by Conjunction" : defaultText(f) || range, reset));
    return row;
  }
  function settingCard(title, nodes, hint, collapsible, key) {
    const rows = nodes.flatMap((n) => [nodes.length > 1 ? h("h3", { class: "game-sub", text: n.title }) : null, ...n.fields.map(settingRow)]);
    if (!collapsible) return h("div", { class: "card" }, h("h2", { text: title }), hint ? h("p", { class: "hint", text: hint }) : null, rows);
    const changed = nodes.reduce((a, n) => a + n.fields.filter((f) => !f.locked && Object.prototype.hasOwnProperty.call(gameState.values, f.key)).length, 0);
    const d = h("details", { class: "card history" }, h("summary", null, h("h2", { text: title + (changed ? " (" + changed + " changed)" : "") })), hint ? h("p", { class: "hint", text: hint }) : null, rows);
    d.open = !!gameState.open[key]; d.addEventListener("toggle", () => { gameState.open[key] = d.open; });
    return d;
  }
  function drawGame(el) {
    const g = gameState.server;
    const by = (s) => g.nodes.filter((n) => n.section === s);
    const preset = h("select", { "aria-label": "Difficulty preset" }, g.presets.map((p) => h("option", { value: p, text: p })));
    preset.value = gameState.preset;
    preset.addEventListener("change", async () => {
      const n = Object.keys(gameState.values).length;
      if (n && !(await ask("Switch to " + preset.value + "?", "Your " + n + " changed settings go back to the " + preset.value + " preset's values.", null, "Switch"))) { preset.value = gameState.preset; return; }
      gameState.preset = preset.value; gameState.values = {}; gameDirty(); drawGame(el);
    });
    const START_RANGE = { funds: [0, 500000, 1000], science: [0, 5000, 10], reputation: [-1000, 1000, 10] }; // the game's own sliders
    const startIn = (k, label) => {
      const [lo, hi, st] = START_RANGE[k];
      const i = h("input", { type: "number", step: st, min: lo, max: hi, value: gameState.start[k], class: "num", "aria-label": label, title: lo + " to " + hi });
      i.addEventListener("input", () => { gameState.start[k] = Number(i.value); gameDirty(); });
      const def = g.startDefaults && g.startDefaults[k] != null ? Number(g.startDefaults[k]) : null;
      return h("div", { class: "game-row" }, h("div", { class: "game-label" }, h("b", { text: label }), h("span", { class: "muted small", text: "What each nation starts with." })), h("div", { class: "game-control" }, i),
        h("div", { class: "game-meta muted small", text: def != null ? "Default: " + fmtNum(def) : "" }));
    };
    const changed = Object.keys(gameState.values).length;
    const head = h("div", { class: "card" },
      h("div", { class: "row between" },
        h("div", null, h("h2", { text: (MODE_WORD[g.mode] || g.mode) + " universe" }),
          h("p", { class: "muted small", text: changed ? changed + " setting" + (changed === 1 ? "" : "s") + " changed from " + gameState.preset + "." : "Every setting is the " + gameState.preset + " preset's." })),
        h("div", { class: "row" }, h("label", { class: "row" }, h("span", { class: "muted", text: "Preset" }), preset),
          h("button", { class: "primary", id: "game-save", disabled: !gameState.dirty, onclick: saveGame }, "Save"))),
      h("p", { class: "notice", id: "game-note", hidden: !gameState.dirty, text: "Not saved yet. Players in the universe get the new rules as soon as you save." }),
      !g.reported && g.modsListed ? h("p", { class: "hint", text: "Your mods' settings show up after the first player joins: their game tells the server. Until then, the mods keep their own defaults." }) : null,
      h("p", { class: "hint", text: "Players cannot change these in their game. Game mode is under Settings." }));
    const basic = by("basic");
    const basicCard = h("div", { class: "card" }, h("h2", { text: "Basic" }),
      g.mode === "career" || g.mode === "science" ? [startIn("funds", "Starting funds"), startIn("science", "Starting science"), startIn("reputation", "Starting reputation")].slice(g.mode === "career" ? 0 : 1, g.mode === "career" ? 3 : 2) : null,
      basic.flatMap((n) => [h("h3", { class: "game-sub", text: n.title }), ...n.fields.map(settingRow)]));
    const mods = by("mod");
    const modGroups = {};
    for (const n of mods) (modGroups[n.modSection || n.title] = modGroups[n.modSection || n.title] || []).push(n);
    el.replaceChildren(head, basicCard,
      settingCard("Advanced", by("advanced"), "", true, "advanced"),
      settingCard("CommNet", by("commnet"), "Only matters while CommNet is on.", true, "commnet"),
      Object.keys(modGroups).map((k) => settingCard(k, modGroups[k], "From a mod on this server's list.", true, "mod:" + k)));
  }
  async function saveGame() {
    const g = gameState.server;
    const st = gameState.start;
    if (!(st.funds >= 0 && st.funds <= 500000 && st.science >= 0 && st.science <= 5000 && st.reputation >= -1000 && st.reputation <= 1000))
      return toast("Starting values: funds 0 to 500,000, science 0 to 5,000, reputation -1,000 to 1,000", true);
    try {
      await api("/api/game", { preset: gameState.preset, values: gameState.values });
      const s = { StartFunds: gameState.start.funds, StartScience: gameState.start.science, StartReputation: gameState.start.reputation };
      if (s.StartFunds !== g.start.funds || s.StartScience !== g.start.science || s.StartReputation !== g.start.reputation) await api("/api/settings", { values: s });
    } catch (e) { return toast(e.message, true); }
    gameState.dirty = false; toast("Game rules saved"); refresh();
  }

  function markDirty() { modState.dirty = true; const el = $("tab-mods"); el.replaceChildren(modListCard(modState.server), dlcCard(modState.server), modSearchCard(modState.server), modSourceCard()); }
  function dlcCard(m) {
    const rows = m.dlc.map((d) => {
      const box = h("input", { type: "checkbox", checked: modState.dlc.includes(d.id) });
      box.addEventListener("change", () => { modState.dlc = modState.dlc.filter((x) => x !== d.id); if (box.checked) modState.dlc.push(d.id); markDirty(); });
      return h("label", { class: "opt" }, box, h("span", null, h("b", { text: d.title + " required" }),
        h("span", { class: "muted", text: box.checked ? "Only players who own and installed " + d.title + " can join." : "Players without " + d.title + " can join. Craft that use its parts will not load for them." })));
    });
    return h("div", { class: "card dlc-card" }, h("h2", { text: "Expansions" }),
      h("p", { class: "hint", text: "Making History and Breaking Ground are sold by KSP's publisher. They are not mods: nobody may share them, so the launcher cannot install them. Each player needs their own copy." }),
      rows);
  }
  async function modPublish() {
    try { await api("/api/mods/publish", { mods: modState.draft.map((x) => ({ id: x.id, version: x.version || "" })), dlc: modState.dlc }); }
    catch (e) { return toast(e.message, true); }
    modState.dirty = false; toast("Mod list published"); refresh();
  }
  async function modStock() {
    const v = await ask("Go back to the stock list?", "Players will need only Conjunction and its requirements. The current list is kept as modpack.ckan.old.", null, "Back to stock", true);
    if (!v) return;
    try { await api("/api/mods/stock", {}); } catch (e) { return toast(e.message, true); }
    modState.dirty = false; toast("Back to the stock list"); refresh();
  }

  function ruleEditor(x) {
    const box = h("div", { class: "rule-editor" });
    const list = h("tbody");
    const addRow = (r) => {
      const kind = h("select", null, KINDS.map((k, i) => h("option", { value: String(i), text: k })));
      kind.value = String(r.kind);
      const name = h("input", { value: r.name || "", placeholder: "name" });
      const lvl = h("select", null, LEVELS.map((k, i) => h("option", { value: String(i), text: k })));
      lvl.value = String(r.level);
      const sync = () => (name.hidden = kind.value === "0");
      kind.addEventListener("change", sync); sync();
      const tr = h("tr", null, h("td", null, kind), h("td", null, name), h("td", null, lvl), h("td", null, h("button", { class: "small ghost", type: "button", onclick: () => tr.remove() }, "Remove")));
      tr._get = () => ({ kind: Number(kind.value), name: kind.value === "0" ? "" : name.value.trim(), level: Number(lvl.value) });
      list.append(tr);
    };
    x.rules.filter((r) => r.kind < RULE_RECOVER).forEach(addRow);
    const scopeSel = (kind) => { const s = h("select", null, SCOPES.map((k, i) => h("option", { value: String(i), text: k }))); s.value = String(scopeOf(x, kind)); return s; };
    const rec = scopeSel(RULE_RECOVER), term = scopeSel(RULE_TERMINATE);
    const rules = () => [...list.children].map((t) => t._get()).concat([{ kind: RULE_RECOVER, name: "", level: Number(rec.value) }, { kind: RULE_TERMINATE, name: "", level: Number(term.value) }]);
    box.append(h("table", { class: "rules" }, list),
      h("div", { class: "row" }, h("label", null, "Who may recover it ", rec), " ", h("label", null, "Who may terminate it ", term)),
      h("div", { class: "row" },
        h("button", { class: "small", onclick: () => addRow({ kind: 1, name: "", level: 1 }) }, "Add grant"),
        h("button", { class: "small primary", onclick: () => act("/api/vessels/rules", { id: x.id, rules: rules() }, "Permissions saved for " + x.name) }, "Save"),
        h("button", { class: "small", onclick: () => act("/api/vessels/reset-rules", { id: x.id }, "Defaults restored for " + x.name) }, "Reset to defaults")));
    return box;
  }

  async function mute(name) {
    const v = await ask(name ? "Mute " + name : "Mute a player", "They can still play but cannot write in chat until the time runs out or you unmute them.",
      [{ label: "Player", value: name }, { label: "Minutes (0 = until unmuted)", type: "number", value: "30" }, { label: "Reason (shown to them)" }], "Mute", true);
    if (v) act("/api/chat/mute", { name: v[0], minutes: Number(v[1]), reason: v[2] }, "Muted " + v[0]);
  }

  async function kick(name, minutes) {
    const v = await ask("Kick " + name, "They are disconnected and cannot rejoin until the time runs out.", [{ label: "Reason (shown to them)" }, { label: "Minutes", type: "number", value: String(minutes) }], "Kick", true);
    if (v) act("/api/players/kick", { name, reason: v[0], minutes: Number(v[1]) }, "Kicked " + name);
  }
  function banKeys(b) {
    const k = [];
    if (b.identity) k.push("Identity");
    if (b.addresses && b.addresses.length) k.push("IP " + b.addresses.join(", "));
    if (b.machine) k.push("Machine");
    return k.join(", ") || "-";
  }
  const ADDRESS_NOTE = {
    tunnel: "This player came in through a tunnel such as playit.gg, or from this machine. Everyone who joins that way shares the address, so an IP ban would block them all.",
    shared: "Other players have joined from this address too. An IP ban blocks them as well.",
    local: "A local network address (LAN, VPN or tunnel). Right for a LAN; behind a relay it can hit other players.",
    public: "You can widen it to a range, like 203.0.113.0/24, if they keep changing address.",
    "": "Type an address or range, like 203.0.113.7 or 203.0.113.0/24.",
  };
  // The ban dialog: identity (default), IP or range, machine; with a duration and a reason. Player info is optional.
  async function ban(name, info) {
    info = info || {};
    const nameIn = h("input", { value: name || "", placeholder: "Player name", "aria-label": "Player name" });
    const option = (label, note, on, disabled) => {
      const box = h("input", { type: "checkbox", checked: on && !disabled, disabled: !!disabled });
      return { box, row: h("label", { class: "opt" + (disabled ? " off" : "") }, box, h("span", null, h("b", { text: label }), h("span", { class: "muted", text: note }))) };
    };
    const kind = info.addressKind || "";
    const idOpt = option("Identity", "Their name and identity key. A new name on the same game does not get around it.", true);
    const ipOpt = option("IP address", ADDRESS_NOTE[kind] || ADDRESS_NOTE[""], false, kind === "tunnel");
    const ipIn = h("input", { value: info.address || "", placeholder: "203.0.113.7 or 203.0.113.0/24", "aria-label": "IP address or range", class: "mono" });
    const mOpt = option("Machine", info.hasMachine === false ? "Their game has not sent a machine id (Conjunction 0.10.1 or newer does)."
      : "Blocks this PC under any name or address. Their game reports it, so a determined player can fake it: a deterrent, not proof.", false, info.hasMachine === false && name);
    const dur = h("select", { "aria-label": "How long" },
      [["0", "Until lifted"], ["60", "1 hour"], ["1440", "1 day"], ["10080", "7 days"], ["43200", "30 days"]].map((o) => h("option", { value: o[0], text: o[1] })));
    const reason = h("input", { placeholder: "Shown to them", "aria-label": "Reason" });
    const msg = h("p", { class: "msg", role: "alert" });
    const cancel = h("button", { type: "button" }, "Cancel");
    const ok = h("button", { class: "danger", type: "submit" }, "Ban");
    const form = h("form", { method: "dialog", class: "ban-form" },
      h("h2", { text: name ? "Ban " + name : "Ban a player" }),
      name ? null : h("label", null, "Player name", nameIn),
      h("p", { class: "label", text: "Block by" }),
      idOpt.row, ipOpt.row, h("div", { class: "opt-extra" }, info.address ? maskedField(ipIn) : ipIn), mOpt.row,
      h("div", { class: "two" }, h("label", null, "How long", dur), h("label", null, "Reason", reason)),
      msg, h("div", { class: "row" }, cancel, ok));
    const d = h("dialog", null, form);
    const sync = () => { ipIn.disabled = !ipOpt.box.checked; };
    ipOpt.box.addEventListener("change", sync); sync();
    document.body.append(d);
    cancel.addEventListener("click", () => d.close());
    d.addEventListener("close", () => d.remove());
    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      const who = (name || nameIn.value).trim();
      try {
        await api("/api/players/ban", { name: who, reason: reason.value, identity: idOpt.box.checked, ip: ipOpt.box.checked, address: ipIn.value.trim(),
          machine: mOpt.box.checked, minutes: Number(dur.value) });
      } catch (err) { msg.textContent = maskText(err.message); return; }
      d.close(); toast("Banned " + who); refresh();
    });
    d.showModal();
  }
  async function moveNation(name, current) {
    let list;
    try { list = (await api("/api/nations")).nations; } catch (e) { toast(e.message, true); return; }
    const options = list.map((x) => ({ value: x.name, text: x.name })).concat([{ value: "", text: "No nation" }]);
    const v = await ask("Nation of " + name, "Moves the player into another nation, or out of theirs (also if its founder removed them). Their funds, science and research become the new nation's (or their own, with no nation).", [{ label: "Nation", options, value: current || "" }], "Move");
    if (v) act("/api/players/nation", { name, nation: v[0] }, v[0] ? name + " moved to " + v[0] : name + " has no nation now");
  }
  async function renameNation(x) {
    const v = await ask("Rename " + x.name, "Everyone sees the new name at once: on their ships, the space race board and in chat.", [{ label: "New name", value: x.name }], "Rename");
    if (v && v[0].trim() && v[0].trim() !== x.name) act("/api/nations/rename", { name: x.name, to: v[0].trim() }, x.name + " is now " + v[0].trim());
  }
  async function colorNation(x) {
    const v = await ask("Colour of " + x.name, "Used for its orbit lines and name tags.", [{ label: "Colour", type: "color", value: /^#[0-9a-fA-F]{6}$/.test(x.color) ? x.color : "#ffffff" }], "Save");
    if (v) act("/api/nations/color", { name: x.name, color: v[0] }, "Colour saved");
  }
  async function unlockNation(x) {
    const v = await ask("Unlock " + x.name + "?", "Anyone can join it again. Its founder can lock it with a new password in game. The old password is stored only as a hash, so nobody can read it.", null, "Unlock");
    if (v) act("/api/nations/unlock", { name: x.name }, x.name + " is open to everyone");
  }
  async function mergeNation(x, all) {
    const options = all.filter((o) => o.name !== x.name).map((o) => ({ value: o.name, text: o.name }));
    const v = await ask("Merge " + x.name + " into…", "Its members, ships and space race firsts move to the nation you pick, and " + x.name + " is gone. " +
      "The nation you pick keeps its own funds, science and reputation; research, milestones and buildings from both are combined. Cannot be undone (backups can).",
      [{ label: "Into", options }], "Merge", true);
    if (v && v[0]) act("/api/nations/merge", { name: x.name, into: v[0] }, x.name + " merged into " + v[0]);
  }
  async function deleteNation(x) {
    const m = x.members.length;
    const v = await ask("Delete " + x.name + "?", (m ? "Its " + m + " member" + (m === 1 ? "" : "s") + " will have no nation and play on their own progress until they found or join another. " : "") +
      "Its funds, science and research are lost. Ships keep their owners; its space race firsts stay on the board under the player's name. Cannot be undone (backups can).", null, "Delete " + x.name, true);
    if (v) act("/api/nations/delete", { name: x.name }, x.name + " deleted");
  }
  async function raceReset() {
    const v = await ask("Race reset", "Clears the space race board and puts every nation's funds, science and techs back to the start values. Cannot be undone (backups can).", null, "Reset everything", true);
    if (v) act("/api/nations/race-reset", {}, "Race reset");
  }
  async function removeVessel(x) {
    const v = await ask("Remove " + x.name, "It disappears for everyone. The file is kept in vessels/removed and can be restored.", null, "Remove", true);
    if (v) act("/api/vessels/remove", { id: x.id }, "Removed " + x.name);
  }
  async function wipe() {
    const v = await ask("Remove all idle vessels", "Every vessel nobody is flying is removed (restorable from vessels/removed).", null, "Remove all", true);
    if (v) act("/api/vessels/wipe", {}, "Vessels removed");
  }

  // ------------------------------------------------------------------ look, updates, issue reports
  let lastUpdate = null, shownVersion = null;
  async function applyLook() {
    try {
      const l = await (await fetch("/api/look", { credentials: "same-origin" })).json();
      shownVersion = l.version;
      $("login-ver").textContent = "Server " + l.version;
      $("side-ver").textContent = "Server " + l.version;
      const w = l.wallpaper; if (!w) return;
      const img = $("wall");
      if (img.getAttribute("src") !== w.url) { img.classList.remove("in"); img.onload = () => img.classList.add("in"); img.src = w.url; }
      const c = $("wall-credit");
      c.hidden = !w.credit; c.textContent = w.title + ". " + w.credit; if (w.link) c.href = w.link; else c.removeAttribute("href");
    } catch (e) { /* wallpaper is decoration */ }
  }
  async function loadUpdate() {
    const u = await api("/api/update"); lastUpdate = u;
    $("update-dot").hidden = !u.newer;
    return u;
  }
  async function install(tag, pre) {
    const v = await ask("Install " + tag.replace(/^v/i, "") + (pre ? " (pre-release)" : ""), "The server downloads it, checks its SHA-256 hash, tests it on this data folder, backs up the universe, keeps the current file to go back to, then restarts. Players are disconnected for a moment.", [{ label: "Admin password", type: "password" }], "Install and restart", false);
    if (v) { await act("/api/update/install", { tag, password: v[0] }, "Upgrade started"); }
  }
  async function rollback() {
    const v = await ask("Go back to the previous server file", "The server swaps the files back and restarts.", [{ label: "Admin password", type: "password" }], "Go back and restart", true);
    if (v) { await act("/api/update/rollback", { password: v[0] }, "Going back"); }
  }
  let waiting = false;
  async function waitForRestart() {
    if (waiting) return; waiting = true;
    for (let i = 0; i < 90; i++) {
      await new Promise((r) => setTimeout(r, 2000));
      try { const r = await fetch("/api/look", { credentials: "same-origin" }); if (r.ok) { const l = await r.json(); if (!lastUpdate || l.version !== lastUpdate.current) { location.reload(); return; } } } catch (e) { /* still restarting */ }
    }
    waiting = false;
  }
  function upload(input) {
    const f = input.files[0]; input.value = "";
    if (!f) return;
    if (f.size > 5 * 1024 * 1024) return toast("Images up to 5 MB", true);
    const rd = new FileReader();
    rd.onload = () => act("/api/wallpaper/upload", { data: String(rd.result).split(",")[1] || "" }, "Wallpaper uploaded").then(() => { applyLook(); refresh(); });
    rd.readAsDataURL(f);
  }
  async function report() {
    const v = await ask("Report an issue", "The server saves a diagnostics file (log and settings, with player names, addresses, paths and passwords removed). Then you attach it to a new issue on GitHub.", [{ label: "What went wrong? (one line, optional)" }], "Make the report");
    if (!v) return;
    let r; try { r = await api("/api/report", { what: v[0] }); } catch (e) { return toast(e.message, true); }
    const d = h("dialog", null, h("form", { method: "dialog" },
      h("h2", { text: "Report ready" }),
      h("p", { class: "muted", text: "1. Download the file. 2. Open the issue form, describe what happened and drag the file into it." }),
      h("p", { class: "mono small", text: r.file }),
      h("div", { class: "row" },
        h("a", { class: "button", href: r.download, download: r.file }, "Download the file"),
        h("a", { class: "button primary", href: r.issueUrl, target: "_blank", rel: "noopener noreferrer" }, "Open the issue form"),
        h("button", { type: "submit" }, "Close"))));
    document.body.append(d); d.addEventListener("close", () => d.remove()); d.showModal();
  }

  // ------------------------------------------------------------------ console
  // Commands run one after another, so each one's output lands under its own line.
  let consoleChain = Promise.resolve();
  function runCommand(line) { consoleChain = consoleChain.then(() => runOne(line)); }
  async function runOne(line) {
    const out = $("console-out");
    out.append(maskedLine(h("div", { class: "cmd" }, h("span")), "> " + line));
    if (/^(stop|exit|quit)$/i.test(line.trim())) {
      const v = await ask("Stop the server?", "Everyone is disconnected and the server process exits. Start it again on the machine.", null, "Stop server", true);
      if (!v) { out.append(h("div", { class: "t", text: "cancelled" })); return; }
    }
    try {
      const d = await api("/api/console", { command: line });
      for (const l of d.output) out.append(maskedLine(h("div", null, h("span")), l));
    } catch (e) { out.append(h("div", { class: "err", text: e.message })); }
    out.scrollTop = out.scrollHeight;
  }

  // ------------------------------------------------------------------ shell
  async function refresh() {
    const el = $("tab-" + tab);
    try { await renderers[tab](el); } catch (e) { if (e.message !== "signed out") toast(e.message, true); }
  }
  function select(name) {
    tab = name;
    for (const b of $("tabs").children) { const on = b.dataset.tab === name; b.classList.toggle("on", on); if (on) { b.setAttribute("aria-current", "page"); $("page-title").textContent = b.firstChild.textContent.trim(); } else b.removeAttribute("aria-current"); }
    for (const s of document.querySelectorAll(".tab")) s.hidden = s.id !== "tab-" + name;
    refresh();
    if (name === "console") $("console-in").focus();
  }
  // A page left open across an upgrade done outside the web admin (new binary, restart) still showed the old version
  // and old code: reload once the server reports another version (playtest feedback 2026-12-07).
  let ticks = 0;
  async function versionCheck() {
    try {
      const r = await fetch("/api/look", { credentials: "same-origin" }); if (!r.ok) return;
      const l = await r.json();
      if (shownVersion && l.version && l.version !== shownVersion) location.reload();
    } catch (e) { /* restarting */ }
  }
  function loop() {
    clearInterval(timer);
    timer = setInterval(() => {
      if (document.hidden || $("app").hidden) return;
      if (++ticks % 10 === 0) versionCheck();
      if (tab === "logs" || tab === "status" || tab === "players" || (tab === "updates" && lastUpdate && lastUpdate.state !== "idle")) refresh();
    }, 3000);
  }
  function showLogin(msg) {
    csrf = ""; clearInterval(timer);
    $("app").hidden = true; $("login").hidden = false; $("login-msg").textContent = msg || ""; $("pw").value = ""; $("pw").focus();
  }
  function showApp(pw) { $("login").hidden = true; $("app").hidden = false; select(tab); loop(); loadUpdate().catch(() => {}); passwordCheck(pw); }

  // Host privacy notice: once at the first sign-in (before the password prompt), and from "About and privacy" any time.
  const PRIVACY_URL = "https://github.com/SpaceODY/Conjunction/blob/HEAD/PRIVACY.md";
  function bullets(items) { return h("ul", { class: "notice-list" }, items.map((t) => h("li", { text: t }))); }
  function privacyNotice(first, then) {
    const ok = h("button", { class: "primary", type: "submit" }, first ? "I understand" : "Close");
    const form = h("form", { method: "dialog", class: "privacy" },
      h("h2", { text: first ? "Before you start: your players' data" : "About and privacy" }),
      first ? null : h("p", { class: "muted", text: "Conjunction " + ($("side-ver").textContent || "server") + ". Not affiliated with Squad or Take-Two Interactive; it ships no Kerbal Space Program files." }),
      h("p", { text: "To run the game, this server keeps the following in its data folder on this computer:" }),
      bullets([
        "Player names, their nations and game progress, and the universe with its vessels.",
        "Each player's identity: a public key and a check value that proves it is the same player again. Never a readable password.",
        "The internet (IP) address each player last joined from, and a machine fingerprint: a salted hash of their PC, not its details.",
        "Bans and ban history, with the names, addresses and fingerprints a ban covers.",
        "Server logs and backups, which also contain names and addresses.",
      ]),
      h("p", { text: "The server sends none of this anywhere else. Only if you turn on List publicly does it send a short listing, which that switch describes first." }),
      h("h3", { text: "This is your responsibility" }),
      h("p", { text: "As the host you decide what is kept, and you look after it. Tell your players what this server keeps, keep the data folder and backups private, and remove a player's data when they ask you to." }),
      h("h3", { text: "Opening this page to other machines" }),
      h("p", { text: "This page normally opens only on this computer (127.0.0.1). If you make it reachable over your network or a VPN such as Tailscale (AdminBind), anyone who can reach it and knows the admin password can see all of the above. Set your own password first." }),
      h("p", { class: "credit small" }, "Full details: ", h("a", { href: PRIVACY_URL, target: "_blank", rel: "noopener noreferrer", text: "privacy notice (PRIVACY.md)" }),
        ". Mod search and mod sync are powered by ", h("a", { href: "https://github.com/KSP-CKAN/CKAN", target: "_blank", rel: "noopener noreferrer", text: "CKAN" }), "'s open mod index."),
      h("div", { class: "row end" }, ok));
    const d = h("dialog", { class: "wide" }, form);
    document.body.append(d);
    d.addEventListener("close", () => { d.remove(); if (then) then(); });
    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      if (first) { try { await api("/api/privacy/seen", {}); } catch (err) { /* shown again next time */ } }
      d.close();
    });
    d.addEventListener("cancel", (e) => { if (first) e.preventDefault(); }); // the first time it needs the button
    d.showModal(); ok.focus();
  }

  // "List publicly": a second, specific notice. Resolves true only when the host ticks the box and confirms.
  function confirmListPublic(address) {
    return new Promise((resolve) => {
      const a = String(address || "").trim().toLowerCase();
      const home = a === "auto" || a === "punch";
      const tick = h("input", { type: "checkbox" });
      const go = h("button", { class: "primary", type: "submit", disabled: true }, "List publicly");
      const no = h("button", { type: "button" }, "Cancel");
      tick.addEventListener("change", () => { go.disabled = !tick.checked; });
      const form = h("form", { method: "dialog", class: "privacy" },
        h("h2", { text: "List this server publicly?" }),
        h("p", { text: "Anyone on the internet will be able to see, in the public server list and in every player's launcher:" }),
        bullets(["The address and port players join, set by PublicAddress.", "The server's name, player count and limit, and game mode.",
          "Whether it needs a join password, the Conjunction version, and the required mods.", "The server's public key, which proves the listing is really this server."]),
        home ? h("p", { class: "notice", text: "PublicAddress is \"" + a + "\", so the listing shows your home internet address to everyone, and every player who joins learns it too. A playit.gg or domain address hides it and is the safer choice." })
          : h("p", { class: "muted", text: "A playit.gg address or your own domain keeps your home internet address out of the list. \"auto\" and \"punch\" would show it." }),
        h("p", { class: "muted", text: "The list runs on Cloudflare, which processes each listing (including the address it comes from) to serve it. The listing is removed when the server stops or you turn this off." }),
        h("p", { class: "credit small" }, "Details: ", h("a", { href: PRIVACY_URL, target: "_blank", rel: "noopener noreferrer", text: "privacy notice (PRIVACY.md)" }), "."),
        h("label", { class: "check" }, tick, "I understand what the listing shows to everyone."),
        h("div", { class: "row end" }, no, go));
      const d = h("dialog", { class: "wide" }, form);
      document.body.append(d);
      let yes = false;
      d.addEventListener("close", () => { d.remove(); resolve(yes); });
      no.addEventListener("click", () => d.close());
      form.addEventListener("submit", (e) => { e.preventDefault(); yes = tick.checked; d.close(); });
      d.showModal(); no.focus();
    });
  }

  // Default password "admin": suggest a change at sign-in, never force it. Exposed beyond this machine: a banner too.
  function passwordCheck(pw) {
    const b = $("pw-banner");
    b.hidden = !(pw && pw.isDefault && pw.exposed) || sessionStorage.getItem("pw-banner") === "off";
    const prompt = () => { if (pw && pw.ask) setTimeout(passwordPrompt, 300); };
    if (pw && pw.privacyNotice) setTimeout(() => privacyNotice(true, prompt), 300); else prompt();
  }
  function passwordPrompt() {
    const nw = h("input", { type: "password", autocomplete: "new-password", "aria-label": "New password" });
    const nw2 = h("input", { type: "password", autocomplete: "new-password", "aria-label": "New password again" });
    const msg = h("p", { class: "msg", role: "alert" });
    const skip = h("button", { type: "button" }, "Skip");
    const ok = h("button", { class: "primary", type: "submit" }, "Change password");
    const form = h("form", { method: "dialog" }, h("h2", { text: "Change the admin password" }),
      h("p", { class: "muted", text: "This page still uses the default password, admin. We recommend your own, so nobody else who can open the page can sign in. You can also change it later under Settings." }),
      h("label", null, "New password (8 or more characters)", nw), h("label", null, "New password again", nw2), msg, h("div", { class: "row" }, skip, ok));
    const d = h("dialog", null, form);
    document.body.append(d);
    d.addEventListener("close", () => d.remove());
    skip.addEventListener("click", async () => { try { await api("/api/password/skip", {}); } catch (e) { /* asked again next time */ } d.close(); });
    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      if (nw.value !== nw2.value) { msg.textContent = "The two passwords differ."; return; }
      try {
        await api("/api/password", { current: "admin", next: nw.value });
        const s = await api("/api/login", { password: nw.value }); csrf = s.csrf; // the change signs every session out
      } catch (err) { msg.textContent = err.message; return; }
      nw.value = nw2.value = ""; d.close(); $("pw-banner").hidden = true; toast("Admin password changed");
    });
    d.showModal(); nw.focus();
  }

  document.addEventListener("DOMContentLoaded", async () => {
    applyLook();
    $("login-form").addEventListener("submit", async (e) => {
      e.preventDefault();
      try { const d = await api("/api/login", { password: $("pw").value }); csrf = d.csrf; $("pw").value = ""; showApp(d.password); }
      catch (err) { $("login-msg").textContent = err.message; }
    });
    $("report").addEventListener("click", report);
    $("pw-banner-off").addEventListener("click", () => { sessionStorage.setItem("pw-banner", "off"); $("pw-banner").hidden = true; });
    $("pw-banner-go").addEventListener("click", () => select("settings"));
    for (const b of document.querySelectorAll(".reveal-lines")) b.addEventListener("click", () => revealLines(b));
    $("about").addEventListener("click", () => privacyNotice(false));
    // Mod logo slot (as in the launcher): shown only once img/mod-logo.png exists in the build.
    for (const im of document.querySelectorAll(".mod-logo")) { im.addEventListener("load", () => { im.hidden = false; }); im.src = "/img/mod-logo.png"; }
    $("logout").addEventListener("click", async () => { try { await api("/api/logout", {}); } catch (e) { /* signed out anyway */ } showLogin("Signed out."); });
    for (const b of $("tabs").children) b.addEventListener("click", () => select(b.dataset.tab));
    $("console-form").addEventListener("submit", (e) => { e.preventDefault(); const v = $("console-in").value.trim(); $("console-in").value = ""; if (v) runCommand(v); });
    $("log-filter").addEventListener("input", () => { const f = $("log-filter").value.toLowerCase(); for (const l of $("log-out").children) l.hidden = !!f && !l.dataset.text.includes(f); });
    try { const s = await api("/api/session"); if (s.loggedIn) { csrf = s.csrf; showApp(s.password); } else showLogin(""); }
    catch (e) { showLogin("Cannot reach the server."); }
  });
})();
