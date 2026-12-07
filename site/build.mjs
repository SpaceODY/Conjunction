// Builds the Conjunction documentation site into site/_site from the repository's Markdown files.
// The Markdown stays the source of truth and keeps reading well on GitHub; this only gives it a home.
// Usage: cd site && npm ci && node build.mjs   (BRANCH=dev sets the branch that "View on GitHub" links use)
import { Marked } from 'marked';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const SITE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(SITE, '..');
const OUT = path.join(SITE, '_site');
const REPO = 'https://github.com/SpaceODY/Conjunction';
const BRANCH = process.env.BRANCH || process.env.GITHUB_REF_NAME || 'dev';
const SITE_URL = 'https://spaceody.github.io/Conjunction/';
const WEBIMG = path.join(ROOT, 'src/Conjunction.Server/WebAdmin/img');

// Navigation. `src` is the Markdown file, relative to the repository root.
const NAV = [
  { group: 'Start here', items: [
    { src: 'README.md', label: 'Home' },
    { src: 'docs/getting-started.md', label: 'Getting started' },
    { src: 'docs/README.md', label: 'All documentation' },
  ] },
  { group: 'Play', items: [
    { src: 'docs/player-guide.md', label: 'Player guide' },
    { src: 'docs/launcher.md', label: 'The launcher and mods' },
    { src: 'docs/official-server.md', label: 'Official demo server' },
  ] },
  { group: 'Host', items: [
    { src: 'docs/host-guide.md', label: 'Server host guide' },
  ] },
  { group: 'Project', items: [
    { src: 'docs/status.md', label: 'Feature status' },
    { src: 'PRIVACY.md', label: 'Privacy' },
    { src: 'TRADEMARKS.md', label: 'Trademarks' },
    { src: 'docs/support.md', label: 'Support and thanks' },
    { src: 'SECURITY.md', label: 'Security' },
    { src: 'CONTRIBUTING.md', label: 'Contributing' },
  ] },
  { group: 'Developers', items: [
    { src: 'docs/dev/README.md', label: 'Overview' },
    { src: 'docs/dev/architecture.md', label: 'Architecture' },
    { src: 'docs/dev/protocol.md', label: 'Protocol' },
    { src: 'docs/dev/authority-and-contact.md', label: 'Authority and contact' },
    { src: 'docs/dev/time-and-ghosts.md', label: 'Time and ghosts' },
    { src: 'docs/dev/security-model.md', label: 'Security model' },
    { src: 'docs/dev/mod-sync.md', label: 'Mod sync' },
    { src: 'docs/dev/building.md', label: 'Building' },
  ] },
];
const PAGES = NAV.flatMap(g => g.items);
const RENDERED = new Set(PAGES.map(p => p.src));

// README.md -> index.html, docs/README.md -> docs/index.html, x.md -> x.html
const outPath = src => src.replace(/(^|\/)README\.md$/, '$1index.html').replace(/\.md$/, '.html');

const relTo = (fromOut, toOut) => {
  const r = path.posix.relative(path.posix.dirname(fromOut), toOut);
  return r === '' ? path.posix.basename(toOut) : r;
};

const esc = s => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');

// GitHub's heading anchors: lower case, drop punctuation, spaces to hyphens.
function slugger() {
  const seen = new Map();
  return text => {
    let s = text.toLowerCase().trim()
      .replace(/<[^>]+>/g, '')
      .replace(/[^\p{L}\p{N}\s_-]/gu, '')
      .replace(/\s/g, '-');
    const n = seen.get(s) || 0;
    seen.set(s, n + 1);
    return n ? `${s}-${n}` : s;
  };
}

// Rewrite a Markdown link so it works on the site the way it works on GitHub.
function rewriteHref(href, src) {
  if (/^(https?:|mailto:|#)/.test(href)) return href;
  const [p, hash = ''] = href.split('#');
  const anchor = hash ? '#' + hash : '';
  const resolved = path.posix.normalize(path.posix.join(path.posix.dirname(src), p));
  if (resolved.startsWith('../')) {
    // GitHub-relative links such as ../../issues from the README.
    const rest = resolved.replace(/^(\.\.\/)+/, '');
    return `${REPO}/${rest}${anchor}`;
  }
  if (RENDERED.has(resolved)) return relTo(outPath(src), outPath(resolved)) + anchor;
  if (resolved.startsWith('docs/img/')) return relTo(outPath(src), resolved);
  return `${REPO}/blob/${BRANCH}/${resolved}${anchor}`;
}

const CALLOUT = /^<p><strong>(Planned|In testing|Beta|Status)\b/;

function render(src) {
  const md = fs.readFileSync(path.join(ROOT, src), 'utf8');
  const slug = slugger();
  const toc = [];
  let title = '';
  const marked = new Marked({ gfm: true });
  marked.use({
    renderer: {
      heading({ tokens, depth, text }) {
        const inner = this.parser.parseInline(tokens);
        const id = slug(text);
        if (depth === 1 && !title) title = inner.replace(/<[^>]+>/g, '');
        if (depth === 2) toc.push({ id, text: inner.replace(/<[^>]+>/g, '') });
        if (depth === 1) return `<h1 id="${id}">${inner}</h1>\n`;
        return `<h${depth} id="${id}"><a class="anchor" href="#${id}" aria-hidden="true">#</a>${inner}</h${depth}>\n`;
      },
      link({ href, title: t, tokens }) {
        const h = rewriteHref(href, src);
        const ext = /^https?:/.test(h) && !h.startsWith(REPO) ? ' rel="noopener"' : '';
        return `<a href="${esc(h)}"${t ? ` title="${esc(t)}"` : ''}${ext}>${this.parser.parseInline(tokens)}</a>`;
      },
      image({ href, title: t, text }) {
        const h = rewriteHref(href, src);
        return `<img src="${esc(h)}" alt="${esc(text)}" loading="lazy"${t ? ` title="${esc(t)}"` : ''}>`;
      },
      blockquote({ tokens }) {
        const body = this.parser.parse(tokens);
        const m = body.match(CALLOUT);
        const kind = m ? m[1].toLowerCase().replace(' ', '-') : 'note';
        return `<blockquote class="callout callout-${kind}">\n${body}</blockquote>\n`;
      },
      table(token) {
        // Default table rendering, wrapped so wide tables scroll on phones.
        return `<div class="table-wrap">${this.constructor.prototype.table.call(this, token)}</div>\n`;
      },
    },
  });
  let html = marked.parse(md);
  // An image alone in a paragraph becomes a figure; an italic line right after it is its caption.
  html = html.replace(/<p>(<img [^>]+>)\n?<em>([^<]+)<\/em><\/p>/g, '<figure>$1<figcaption>$2</figcaption></figure>');
  html = html.replace(/<p>(<img [^>]+>)<\/p>/g, '<figure>$1</figure>');
  return { title, toc, html };
}

function navHtml(current) {
  return NAV.map(g => `
      <div class="nav-group">
        <div class="nav-head">${g.group}</div>
        ${g.items.map(i => {
          const href = relTo(outPath(current), outPath(i.src));
          const on = i.src === current ? ' class="on" aria-current="page"' : '';
          return `<a href="${href}"${on}>${i.label}</a>`;
        }).join('\n        ')}
      </div>`).join('');
}

function shell({ src, title, body, toc = [], home = false }) {
  const out = outPath(src);
  const up = relTo(out, 'assets/x').replace(/x$/, '');
  const tocHtml = toc.length > 2 ? `
    <aside class="toc" aria-label="On this page">
      <div class="nav-head">On this page</div>
      ${toc.map(t => `<a href="#${t.id}">${esc(t.text)}</a>`).join('\n      ')}
    </aside>` : '';
  const pageTitle = home ? 'Conjunction: multiplayer mod and launcher for Kerbal Space Program' : `${title} · Conjunction`;
  return `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>${esc(pageTitle)}</title>
<meta name="description" content="Conjunction is a free multiplayer mod and launcher for Kerbal Space Program 1 (1.12.5): play together on a server, meet up in orbit, dock and build together.">
<meta name="theme-color" content="#10151d">
<meta property="og:title" content="${esc(pageTitle)}">
<meta property="og:description" content="A free multiplayer mod and launcher for Kerbal Space Program 1.">
<meta property="og:image" content="${SITE_URL}docs/img/social-preview.png">
<meta property="og:image:width" content="1280">
<meta property="og:image:height" content="640">
<meta name="twitter:card" content="summary_large_image">
<link rel="icon" href="${up}favicon-32.png" sizes="32x32">
<link rel="apple-touch-icon" href="${up}favicon-180.png">
<link rel="stylesheet" href="${up}style.css">
</head>
<body class="${home ? 'home' : 'doc'}">
<a class="skip" href="#main">Skip to content</a>
<div class="wall" aria-hidden="true"></div>
<div class="layout">
  <nav class="side" aria-label="Documentation">
    <a class="brand" href="${relTo(out, 'index.html')}">
      <img src="${up}mod-logo.png" alt="" width="36" height="36">
      <span><b>Conjunction</b><small>Documentation · Beta</small></span>
    </a>
    <details class="nav-toggle">
      <summary>Menu</summary>
      ${navHtml(src)}
    </details>
    <div class="nav-full">${navHtml(src)}
    </div>
    <div class="side-foot">
      <a href="${REPO}" rel="noopener">GitHub</a>
      <a href="${REPO}/issues/new/choose" rel="noopener">Report a problem</a>
      <a href="${relTo(out, 'docs/support.html')}">Support SpaceODY</a>
    </div>
  </nav>
  <main id="main" class="${home ? 'home-main' : 'doc-main'}">
${body}
    <footer class="foot">
      ${home ? '' : `<a class="edit" href="${REPO}/blob/${BRANCH}/${src}" rel="noopener">View this page on GitHub</a>`}
      <p>Conjunction is free software under the MIT license, made by SpaceODY (ODY Studios). It is not affiliated with or
      endorsed by Take-Two Interactive, Private Division or Squad. Kerbal Space Program is their trademark.
      <a href="${relTo(out, 'TRADEMARKS.html')}">Trademarks</a> · <a href="${relTo(out, 'PRIVACY.html')}">Privacy</a></p>
      <p class="credit">${home
        ? 'Earthrise, NASA, Apollo 8 crew (AS08-14-2383), 1968. Social preview: Atlantis docked to Mir, NASA, STS-71 and Mir-19 crews (STS071-S-072), 1995.'
        : 'The Bahamas from orbit, NASA, Expedition 71 crew (iss071e449837), 2024.'}</p>
    </footer>
  </main>${tocHtml}
</div>
</body>
</html>
`;
}

function homeBody() {
  return `
    <section class="hero">
      <div class="hero-inner">
        <p class="eyebrow">A free mod and launcher for Kerbal Space Program 1 (1.12.5) · Beta</p>
        <h1>Multiplayer for Kerbal Space Program</h1>
        <p class="lede">Conjunction is a free multiplayer mod and launcher for KSP 1. You and your friends play together in one shared
        game on a server: launch side by side, meet up in orbit, dock your ships, and build stations and bases together.
        Each player can still time-warp on their own.</p>
        <p class="warn"><b>Early test beta: not ready for real play yet.</b> Two players' ships close together (docking, formation
        flying, handing control between players) are still buggy and laggy. Conjunction is published for testing and feedback only,
        so please don't use it for a save you care about yet. <a href="docs/status.html#known-issues">Known issues and what works</a> ·
        <a href="https://github.com/SpaceODY/Conjunction/issues">Report bugs on GitHub</a>.</p>
        <div class="cta">
          <a class="btn primary" href="docs/getting-started.html">Get started</a>
          <a class="btn glass" href="docs/host-guide.html">Host a server</a>
        </div>
      </div>
    </section>

    <section class="keys" aria-label="Key features">
      <div><b>Smooth docking (in the works)</b><span>Physics replication built for close-range play: one PC simulates everything nearby. Once it's finished, the design should keep docking and formation flying steady, but it isn't there yet.</span></div>
      <div><b>Space race mode</b><span>Found a nation and race the others for the stock milestones, each with its own funds, science and tech tree.</span></div>
      <div><b>Vessel permissions</b><span>Choose which nations and players may see, dock with, fly or recover your ships and kerbals. The server enforces it.</span></div>
      <div><b>Automatic mod sync</b><span>Join any modded server and the launcher installs exactly the mods it needs, from their original sources, and swaps them when you switch.</span></div>
    </section>

    <section class="paths" aria-label="Choose your guide">
      <a class="path" href="docs/getting-started.html">
        <span class="path-k">Play</span>
        <span class="path-t">Getting started</span>
        <span class="path-d">From a clean copy of KSP to your first launch with friends, step by step.</span>
      </a>
      <a class="path" href="docs/host-guide.html">
        <span class="path-k">Host</span>
        <span class="path-t">Run a server</span>
        <span class="path-d">A small standalone program for Windows or Linux. No KSP needed on the server.</span>
      </a>
      <a class="path" href="docs/dev/index.html">
        <span class="path-k">Build</span>
        <span class="path-t">How it works</span>
        <span class="path-d">Architecture, protocol, physics authority and time, for contributors.</span>
      </a>
    </section>

    <section class="feature">
      <div class="feature-text">
        <h2>The launcher does the setup</h2>
        <p>Keep a list of servers, see who is playing, and press <b>Join server</b>. The launcher checks your mods
        against the server's list and installs what is missing, each mod from its own author's site through CKAN's
        open mod index. Then it starts KSP for you.</p>
        <p class="tag">In testing for the first release</p>
      </div>
      <figure class="shot"><img src="docs/img/launcher-servers.jpg" alt="The Conjunction launcher's server list, with one server online and Join server ready" loading="lazy"></figure>
    </section>

    <section class="feature flip">
      <div class="feature-text">
        <h2>A server you can run from a browser</h2>
        <p>Players, nations, vessels, backups, settings and the server's mod list, all on one admin page that only
        your own machine can open unless you choose otherwise.</p>
        <p><a href="docs/host-guide.html#7-the-web-admin-page">About the web admin page</a></p>
      </div>
      <figure class="shot"><img src="docs/img/admin-status.jpg" alt="The web admin page's Status view for a server called Kerbin Space Alliance" loading="lazy"></figure>
    </section>

    <section class="facts">
      <div><b>Your own clock</b><span>Time only moves forward. Players far apart in time see each other as ghosts until they sync.</span></div>
      <div><b>Shared physics</b><span>The fastest PC near you runs the physics for everyone close by, so docking and bumping just work.</span></div>
      <div><b>Nations</b><span>Found a nation or join one. Funds, science and the tech tree are shared, and the space race is on.</span></div>
      <div><b>Your data</b><span>No accounts, no tracking. Servers are run by players. <a href="PRIVACY.html">Privacy</a></span></div>
    </section>

    <section class="compare">
      <h2>How it differs from DarkMultiPlayer and LunaMultiplayer</h2>
      <p>DMP and LMP are long-running mods whose public work showed what KSP multiplayer needs. Conjunction is a new
      codebase with a different design underneath.</p>
      <dl>
        <dt>Who simulates nearby ships</dt><dd>In DMP and LMP each player simulates their own ship, and other players' ships
        are placed from network updates. In Conjunction, the fastest PC among players within about 2.5 km simulates every
        vessel there, with nearby positions sent relative to each other, aiming for steady docking and formation flight (still in the works).</dd>
        <dt>Contact</dt><dd>A docking or collision is decided once, by the PC running that physics, instead of separately on two machines.</dd>
        <dt>Time</dt><dd>Everyone warps freely, but time never moves backwards. Ships changed in your future are ghosts until you
        press Sync; players within about 2 minutes of each other sync automatically.</dd>
        <dt>Space race</dt><dd>Funds, science and the tech tree belong to your nation, and a board credits the first nation to each stock milestone.</dd>
        <dt>Permissions</dt><dd>Hidden, Track, Interact, Fly and Manage for each vessel and kerbal, by nation or player, enforced by the server.</dd>
        <dt>Mod sync</dt><dd>No matching a server's mod list by hand. Press Join server and the launcher compares your GameData with the
        server's list (green, amber or red, with the reason), then <b>Install mods</b> fetches exactly what is missing from each mod's own
        site through CKAN's index, checks every checksum, and swaps mod sets when you switch servers. Mods you installed yourself are
        never touched, and the server checks KSP version, DLC and part set again on connect.</dd>
        <dt>Launcher</dt><dd>A public server list, saved servers and direct connect. It keeps your own visual mods and updates itself, with signed releases.</dd>
      </dl>
      <h2 class="built">How it's built</h2>
      <p>Conjunction is built with AI assistance (Claude), which wrote most of the code. I designed the architecture, set the
      security model (signed releases, key-pair identity, audits), tested everything in game and decided what ships.
      All the code is <a href="https://github.com/SpaceODY/Conjunction">open for review</a>.</p>
    </section>

    <section class="beta">
      <p><b>Beta.</b> Conjunction is pre-release. Expect changes between versions, and a server's universe may need to be
      reset when you update. <a href="docs/status.html">See what works today</a>.</p>
      <p id="what-to-expect"><b>What to expect.</b> Conjunction is a hobby project, made by SpaceODY in spare time. Stock KSP comes first: it
      is what gets built, tested and fixed first. Mod support comes second and is best effort, so a mod that works today
      may break with an update, and some mods may never work. Updates come when they come, with no promise to keep the
      project going. If that sounds good to you, welcome aboard.</p>
    </section>
`;
}

// ---- build ----
fs.rmSync(OUT, { recursive: true, force: true });
fs.mkdirSync(path.join(OUT, 'assets'), { recursive: true });

for (const page of PAGES) {
  const dest = path.join(OUT, outPath(page.src));
  fs.mkdirSync(path.dirname(dest), { recursive: true });
  if (page.src === 'README.md') {
    fs.writeFileSync(dest, shell({ src: page.src, title: 'Conjunction', body: homeBody(), home: true }));
    continue;
  }
  const { title, toc, html } = render(page.src);
  fs.writeFileSync(dest, shell({ src: page.src, title, toc, body: `<article class="prose">\n${html}</article>` }));
}

fs.copyFileSync(path.join(SITE, 'style.css'), path.join(OUT, 'assets/style.css'));
for (const f of ['mod-logo.png', 'favicon-32.png', 'favicon-180.png', 'earthrise.jpg', 'bahamas-2024.jpg'])
  fs.copyFileSync(path.join(WEBIMG, f), path.join(OUT, 'assets', f));
fs.cpSync(path.join(ROOT, 'docs/img'), path.join(OUT, 'docs/img'), { recursive: true });
console.log(`Built ${PAGES.length} pages into ${path.relative(ROOT, OUT)}`);
