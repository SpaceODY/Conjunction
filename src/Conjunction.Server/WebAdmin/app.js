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
  };
  const CHOICES = { PartsCheck: ["refuse", "warn", "off"], GameMode: ["career", "science", "sandbox"] };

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
  function toast(text, bad) {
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

  function ask(title, text, fields, confirmText, danger) {
    return new Promise((resolve) => {
      const inputs = (fields || []).map((f) => h("label", null, f.label, h("input", { type: f.type || "text", value: f.value || "", placeholder: f.placeholder || "" })));
      const ok = h("button", { class: danger ? "danger" : "primary", type: "submit" }, confirmText || "OK");
      const cancel = h("button", { type: "button" }, "Cancel");
      const form = h("form", { method: "dialog" }, h("h2", { text: title }), text ? h("p", { class: "muted", text }) : null, inputs, h("div", { class: "row" }, cancel, ok));
      const d = h("dialog", null, form);
      document.body.append(d);
      cancel.addEventListener("click", () => { d.close(); d.remove(); resolve(null); });
      form.addEventListener("submit", (e) => { e.preventDefault(); const v = inputs.map((l) => l.querySelector("input").value); d.close(); d.remove(); resolve(v); });
      d.addEventListener("cancel", () => { d.remove(); resolve(null); });
      d.showModal();
    });
  }

  function table(cols, rows, empty) {
    if (!rows.length) return h("p", { class: "empty", text: empty || "Nothing here." });
    return h("table", null, h("thead", null, h("tr", null, cols.map((c) => h("th", { text: c })))), h("tbody", null, rows));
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
          h("p", { class: "hint", text: s.reference ? "Reference install: " + s.reference : "No reference install yet: the first player to join defines it." })));
    },

    async players(el) {
      const p = await api("/api/players");
      const online = p.online.map((o) => h("tr", null,
        h("td", null, h("b", { text: o.name })), h("td", { text: o.nation || "-" }), h("td", { text: o.scene || "-" }),
        h("td", { text: o.flying || "-" }), h("td", { class: "mono", text: o.ping + " ms" }),
        h("td", { class: "mono", text: o.simRank >= 0 ? "#" + (o.simRank + 1) : "-" }),
        h("td", { class: "mono muted", text: o.address }),
        h("td", { class: "actions" },
          h("button", { class: "small", onclick: () => moveNation(o.name) }, "Nation"), " ",
          h("button", { class: "small danger", onclick: () => kick(o.name, p.kickMinutes) }, "Kick"), " ",
          h("button", { class: "small danger", onclick: () => ban(o.name, o) }, "Ban"))));
      const known = p.known.sort((a, b) => (b.lastSeen || "").localeCompare(a.lastSeen || "")).map((k) => h("tr", null,
        h("td", null, k.name, " ", k.online ? h("span", { class: "pill ok", text: "online" }) : null),
        h("td", { text: k.nation || "-" }), h("td", { class: "mono", text: fmtNum(k.vessels) }),
        h("td", { class: "mono", text: fmtUT(k.universeTime) }), h("td", { text: fmtDate(k.firstSeen) }), h("td", { text: fmtDate(k.lastSeen) }),
        h("td", { class: "actions" },
          h("button", { class: "small", onclick: () => moveNation(k.name) }, "Nation"), " ",
          h("button", { class: "small danger", onclick: () => ban(k.name, { address: k.lastAddress, addressKind: k.addressKind, hasMachine: k.hasMachine }) }, "Ban"))));
      const bans = p.bans.bans.map((b) => h("tr", null,
        h("td", { text: b.name }),
        h("td", null, h("span", { class: "pill " + (b.kick ? "warn" : "bad"), text: b.kick ? "kicked" : "banned" })),
        h("td", { text: banKeys(b) }),
        h("td", { text: b.reason || "-" }),
        h("td", { text: b.until ? fmtDate(b.until) : "Until lifted" }),
        h("td", { class: "muted", text: fmtDate(b.since) + (b.by ? ", " + b.by : "") }),
        h("td", { class: "actions" }, h("button", { class: "small", onclick: () => act("/api/players/unban", { id: b.id }, "Lifted for " + b.name) }, "Lift"))));
      const history = p.bans.history.map((e) => h("tr", null,
        h("td", { text: fmtDate(e.utc) }), h("td", { text: e.action }), h("td", { text: e.name }), h("td", { class: "muted", text: e.detail || "-" }), h("td", { class: "muted", text: e.by || "-" })));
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
        return h("tr", null, h("td", null, sw, h("b", { text: x.name })), h("td", { text: x.members.join(", ") || "-" }),
          h("td", { class: "mono", text: x.funds == null ? "not started" : fmtNum(x.funds) }), h("td", { class: "mono", text: fmtNum(x.science) }),
          h("td", { class: "mono", text: fmtNum(x.reputation) }), h("td", { class: "mono", text: x.techs }), h("td", { text: x.founder }), h("td", { text: fmtDate(x.founded) }));
      });
      const firsts = n.firsts.slice().reverse().map((f) => h("tr", null, h("td", { class: "mono", text: f.path }), h("td", { text: f.nation || "-" }), h("td", { text: f.player }), h("td", { text: fmtDate(f.utc) })));
      el.replaceChildren(
        h("div", { class: "card" }, h("h2", { text: "Nations (" + n.nations.length + ")" }),
          h("p", { class: "hint", text: "Players found or join nations in game. Move a player on the Players tab." }),
          table(["Nation", "Members", "Funds", "Science", "Reputation", "Techs", "Founder", "Founded"], rows, "No nations yet.")),
        h("div", { class: "card" }, h("div", { class: "row between" }, h("h2", { text: "Space race board" }),
            h("button", { class: "small danger", onclick: raceReset }, "Race reset…")),
          table(["Milestone", "Nation", "Player", "When"], firsts, "No firsts yet.")));
    },

    async vessels(el) {
      const [v, rm] = await Promise.all([api("/api/vessels"), api("/api/vessels/removed")]);
      const rows = [];
      for (const x of v.vessels) {
        const ruleText = x.rules.map((r) => (r.kind === 0 ? "everyone" : KINDS[r.kind] + " " + r.name) + ": " + LEVELS[r.level]).join(" · ");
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

    async settings(el) {
      if (el.contains(document.activeElement) && el.childElementCount) return; // do not wipe what is being typed
      const s = await api("/api/settings");
      const inputs = {};
      const grid = h("div", { class: "settings" });
      for (const f of s.settings) {
        let input;
        if (f.type === "bool") input = h("input", { type: "checkbox", checked: f.value });
        else if (CHOICES[f.name]) input = h("select", null, CHOICES[f.name].map((c) => h("option", { value: c, text: c })));
        else if (f.type === "list") input = h("textarea", { value: (f.value || []).join("\n"), rows: "3" });
        else input = h("input", { type: f.secret ? "password" : f.type === "number" ? "number" : "text", step: "any", value: f.value });
        if (CHOICES[f.name]) input.value = f.value;
        inputs[f.name] = { input, f };
        grid.append(h("label", { text: f.name }), h("div", null, input, f.secret ? h("button", { class: "small ghost", type: "button", onclick: () => (input.type = input.type === "password" ? "text" : "password") }, "show") : null,
          h("div", { class: "help", text: (HELP[f.name] || "") + (f.restart ? " Takes effect after a restart." : "") })));
      }
      const save = async () => {
        const values = {};
        for (const k in inputs) {
          const { input, f } = inputs[k];
          values[k] = f.type === "bool" ? input.checked : f.type === "number" ? Number(input.value) : f.type === "list" ? input.value.split("\n").map((x) => x.trim()).filter(Boolean) : input.value;
        }
        try {
          const r = await api("/api/settings", { values });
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
        const line = h("div", { "data-text": l.text.toLowerCase() }, h("span", { class: "t", text: l.t + "  " }), l.text);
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
      el.replaceChildren(h("div", { class: "card" }, h("h2", { text: "Mods" }), h("p", { class: "muted", text: m.note })));
    },
  };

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
    x.rules.forEach(addRow);
    box.append(h("table", { class: "rules" }, list),
      h("div", { class: "row" },
        h("button", { class: "small", onclick: () => addRow({ kind: 1, name: "", level: 1 }) }, "Add grant"),
        h("button", { class: "small primary", onclick: () => act("/api/vessels/rules", { id: x.id, rules: [...list.children].map((t) => t._get()) }, "Permissions saved for " + x.name) }, "Save"),
        h("button", { class: "small", onclick: () => act("/api/vessels/reset-rules", { id: x.id }, "Defaults restored for " + x.name) }, "Reset to defaults")));
    return box;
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
      idOpt.row, ipOpt.row, h("div", { class: "opt-extra" }, ipIn), mOpt.row,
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
      } catch (err) { msg.textContent = err.message; return; }
      d.close(); toast("Banned " + who); refresh();
    });
    d.showModal();
  }
  async function moveNation(name) {
    const v = await ask("Move " + name, "Moves the player into an existing nation.", [{ label: "Nation" }], "Move");
    if (v) act("/api/players/nation", { name, nation: v[0] }, name + " moved to " + v[0]);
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
  let lastUpdate = null;
  async function applyLook() {
    try {
      const l = await (await fetch("/api/look", { credentials: "same-origin" })).json();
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
    out.append(h("div", { class: "cmd", text: "> " + line }));
    if (/^(stop|exit|quit)$/i.test(line.trim())) {
      const v = await ask("Stop the server?", "Everyone is disconnected and the server process exits. Start it again on the machine.", null, "Stop server", true);
      if (!v) { out.append(h("div", { class: "t", text: "cancelled" })); return; }
    }
    try {
      const d = await api("/api/console", { command: line });
      for (const l of d.output) out.append(h("div", { text: l }));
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
  function loop() {
    clearInterval(timer);
    timer = setInterval(() => {
      if (document.hidden || $("app").hidden) return;
      if (tab === "logs" || tab === "status" || tab === "players" || (tab === "updates" && lastUpdate && lastUpdate.state !== "idle")) refresh();
    }, 3000);
  }
  function showLogin(msg) {
    csrf = ""; clearInterval(timer);
    $("app").hidden = true; $("login").hidden = false; $("login-msg").textContent = msg || ""; $("pw").value = ""; $("pw").focus();
  }
  function showApp() { $("login").hidden = true; $("app").hidden = false; select(tab); loop(); loadUpdate().catch(() => {}); }

  document.addEventListener("DOMContentLoaded", async () => {
    applyLook();
    $("login-form").addEventListener("submit", async (e) => {
      e.preventDefault();
      try { const d = await api("/api/login", { password: $("pw").value }); csrf = d.csrf; $("pw").value = ""; showApp(); }
      catch (err) { $("login-msg").textContent = err.message; }
    });
    $("report").addEventListener("click", report);
    $("logout").addEventListener("click", async () => { try { await api("/api/logout", {}); } catch (e) { /* signed out anyway */ } showLogin("Signed out."); });
    for (const b of $("tabs").children) b.addEventListener("click", () => select(b.dataset.tab));
    $("console-form").addEventListener("submit", (e) => { e.preventDefault(); const v = $("console-in").value.trim(); $("console-in").value = ""; if (v) runCommand(v); });
    $("log-filter").addEventListener("input", () => { const f = $("log-filter").value.toLowerCase(); for (const l of $("log-out").children) l.hidden = !!f && !l.dataset.text.includes(f); });
    try { const s = await api("/api/session"); if (s.loggedIn) { csrf = s.csrf; showApp(); } else showLogin(""); }
    catch (e) { showLogin("Cannot reach the server."); }
  });
})();
