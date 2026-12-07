# Conjunction

> [!WARNING]
> **Early test beta: not ready for real play yet.** Two players' ships close together (docking, formation flying,
> handing control between players) are still buggy and laggy. Conjunction is published for testing and feedback only,
> so please don't use it for a save you care about yet. See the [known issues](docs/status.md#known-issues); bug reports
> are very welcome in [Issues](../../issues).

**Conjunction is a free multiplayer mod and launcher for Kerbal Space Program 1 (version 1.12.5).** You and your friends play
together in one shared game on a server: launch side by side, meet up in orbit, dock your ships, and build stations and
bases together. Each player can still time-warp on their own.

| **Smooth docking (in the works)** | **Space race mode** |
|---|---|
| Physics replication built for close-range play: one PC simulates everything nearby. Once it's finished, the design should keep docking and formation flying steady, but it isn't there yet. | Found a nation and race the others for the stock milestones, each with its own funds, science and tech tree. |
| **Vessel permissions** | **Automatic mod sync** |
| Choose which nations and players may see, dock with, fly or recover your ships and kerbals. The server enforces it. | Join any modded server and the launcher installs exactly the mods it needs, from their original sources, and swaps them when you switch. |

> **Status: beta.** The latest release is **0.13.0-b** in [Releases](../../releases); `main` holds the released code. The
> `dev` branch is ongoing work that is not released yet, and may be broken at any moment.
> [Feature status](docs/status.md) lists what works, what is fixed on `dev` only, what is untested and the known issues.
> Bug reports and mod-support requests are welcome in [Issues](../../issues).
>
> **Beta:** Conjunction is pre-release. Expect changes between versions, and a server's universe may need to be reset
> when you update. How it works underneath (physics authority, contact, time, the network protocol) is still
> evolving and may change substantially.

### What to expect

Conjunction is a hobby project, made by SpaceODY in spare time. Stock KSP comes first: it is
what gets built, tested and fixed first. Mod support comes second and is best effort, so a mod that works today may
break with an update, and some mods may never work. Updates come when they come, with no promise to keep the project
going. If that sounds good to you, welcome aboard.

### How it differs from DarkMultiPlayer and LunaMultiplayer

DarkMultiPlayer and LunaMultiplayer are long-running mods whose public work showed what KSP multiplayer needs.
Conjunction is a new codebase with a different design underneath:

| | Conjunction |
|---|---|
| **Who simulates nearby ships** | In DMP and LMP each player simulates their own ship, and other players' ships are placed from network updates. In Conjunction, the fastest PC among players within about 2.5 km simulates every vessel there, and nearby positions are sent relative to each other. The aim is steady docking, bumping and formation flight; that part is still in the works. |
| **Contact** | A docking or collision is decided once, by the PC running that physics, instead of being detected separately on two machines. |
| **Time** | Everyone still warps freely, but time never moves backwards. Ships changed in your future show as labelled ghosts until you press Sync; players within about 2 minutes of each other sync automatically. |
| **Space race** | Funds, science and the tech tree belong to your nation, and a board credits the first nation to reach each stock milestone. |
| **Permissions** | Access levels for each vessel and kerbal (Hidden, Track, Interact, Fly, Manage) by nation or player, enforced by the server. A hidden vessel is never sent to players who may not see it. |
| **Mod sync** | No matching a server's mod list by hand. Each server publishes its required mods (names and versions only). When you press Join server, the launcher compares your `GameData` with that list: green when it matches, amber for extra mods that may cause trouble, red with the reason for a wrong KSP version or a missing or mismatched mod. **Install mods** then fetches exactly what is missing from each mod's own download site through CKAN's index, checks every file's checksum, and swaps mod sets when you switch servers without touching mods you installed yourself. On connect, the server checks the protocol, KSP version, DLC and part set again. |
| **Launcher** | A public server list, saved servers and direct connect. It keeps your own visual mods and updates itself, with signed releases. |
| **Server** | Windows and Linux (x64 and arm64), with a web admin page. |

### How it's built

Conjunction is built with AI assistance (Claude), which wrote most of the code. I designed the architecture, set the
security model (signed releases, key-pair identity, audits), tested everything in game and decided what ships. All the
code is open for review.

## Documentation

Read it online at **[spaceody.github.io/Conjunction](https://spaceody.github.io/Conjunction/)**, or in the files below.
This README is the overview; the guides have the details.

| For | Read |
|---|---|
| New players | [Getting started](docs/getting-started.md): from a clean KSP to your first launch, with screenshots |
| Players | [Player Guide](docs/player-guide.md): joining, your identity, nations, time and ghosts, permissions, chat |
| Players | [The launcher and mods](docs/launcher.md): the server list, the join check, how mod sync works, personal mods |
| Server hosts | [Server Host Guide](docs/host-guide.md): Windows and Linux, ports, playit.gg or Tailscale, config, web admin, mods, backups |
| Developers | [Developer Docs](docs/dev/README.md) and [CONTRIBUTING.md](CONTRIBUTING.md) |
| Everyone | [Privacy](PRIVACY.md): what the game, servers and the public server list see |
| Everyone | [Feature status](docs/status.md): what works, what is fixed on `dev` only, known issues and what is coming |

---

## Features

### Shared universe
- One universe per server, saved by the server: vessels, astronauts, nations, career progress and the space-race board.
- Every vessel launched by any player exists for everyone (subject to permissions). Orbits, landed craft, debris and
  stations all persist.
- If you disconnect, you reconnect without leaving flight, and any difference is repaired.
- The server makes automatic backups.

### Close-range multiplayer physics
- Players within physics range (about 2.5 km) form a *bubble*. **The fastest PC in the bubble runs the physics for
  every vessel in it.** The others send their controls and see the result, so a slower PC never holds back a faster one.
- Positions near other players are exchanged relative to each other, so small timing errors cost centimetres instead
  of tens of metres. This is meant to keep docking and formation flight steady; it is still being tuned.
- Roles never switch during contact: the player simulating a docking keeps that role until the vessels separate.
- Built for close range (testing only for now, see [known issues](docs/status.md#known-issues)): docking and undocking, the Klaw, staging, EVA (jetpack, ladders, boarding), crew transfer, rovers,
  planes side by side, Breaking Ground robotics and deployed science, with three or more players in one bubble.
- Other players' engine plumes and effects are shown on your screen.
- **Landed anchor:** a parked ship that nobody is driving is held in place, so planes, landers and bases never creep or
  get kicked when players come and go. It wakes when its pilot gives input or a moving ship comes within 40 m.

### Time: per-player clocks, never backwards
- Everyone may time-warp whenever they like. Each player has their own universe time, and **time only moves forward**.
- A vessel flown by someone at a different time, or changed in your future, is a **ghost**: drawn and labelled with the
  time gap, but with no collisions. You cannot dock with it, board it or switch to it.
- **Sync** (the button beside KSP's time-warp arrows) jumps you forward to another player's time, and their ghosts
  become real for you. Players within about 2 minutes of each other are synced automatically.

### Nations, career and the space race
- On first join you found your own nation or join one (later: the **Nation** tab of the Conjunction window, in any game
  mode); the founder can rename it, lock it with a password, remove
  members or hand it over. **Progression is per nation:** funds, science, reputation and tech tree. Career, science
  and sandbox modes are supported.
- **Space-race board:** stock milestones (first orbit, first Mun landing, ...) are credited to the first nation to reach
  each one.
- Vessels and orbit lines are coloured by nation.

### Vessel and astronaut permissions
- Every vessel has an owner and a nation. Access levels, each including the ones before it: **Hidden**, **Track**,
  **Interact** (dock, transfer, board), **Fly**, **Manage**. Recover and Terminate have their own setting.
- Rules can grant a level to everyone, a nation or a named player. The default is your own nation at Fly and everyone
  else at Track. Set them by right-clicking the vessel in flight or in the Tracking Station.
- **The server enforces permissions, not the client.** A player who may not see a vessel is never sent it.
- Physical acts are never blocked: a hidden vessel can still be found by flying up to it, rammed or grabbed.
- Astronauts belong to the player who hired them, under the same rules.

### Chat
- **Global** and **Nation** tabs, opened with the **`** key. Lines carry names only, never addresses, and are not saved
  by your game or the server.
- A word filter (an offline list, on by default) hides common swear words; it misses plenty. You can mute players for
  yourself, and admins can mute or kick. **Chat is not moderated by SpaceODY.**

### Made for multiplayer
- **Restart instead of Revert:** stock *Revert Flight* would rewind the shared clock, so **Restart** removes the launch
  and puts a fresh copy on the pad or back in the editor.
- **The game never pauses**, and most of what Conjunction adds sits in KSP's own screens: the main menu, the
  Administration building, the Tracking Station, the message app and the Esc menu.
- **Bad networks:** built on UDP with separate channels for fast updates and reliable events, so packet loss and lag
  spikes are tolerated. Works through [playit.gg](https://playit.gg) and Tailscale, so hosts don't need to port-forward.

Details: [Player Guide](docs/player-guide.md).

---

## How it works

```
 Player A (KSP + Conjunction) ─┐                         ┌─ Player C
                               ├── UDP ── Server ── UDP ──┤
 Player B (KSP + Conjunction) ─┘   (standalone .NET,      └─ ...
                                    no KSP, no physics)
```

- **Client** (`Conjunction.dll`): a normal KSP plugin. It changes stock behaviour only through **Harmony** patches at
  load time; no KSP file is ever changed on disk.
- **Server** (`ConjunctionServer`): a small standalone .NET 8 program for Windows or Linux. It holds the universe,
  ownership and permissions, nations, progress and the order of structural events, and decides who simulates each
  bubble. It never runs physics itself.
- **Authority:** the server is the record for everything except live physics. Live physics in a bubble is run by the
  fastest client there; a lone player always simulates their own vessels.
- **Join check:** the protocol version, KSP version, DLC and part set are compared with the server's. A mismatch is
  refused with a reason.

More: [Developer Docs](docs/dev/README.md).

---

## Playing

> **Use a fresh KSP install that is only for Conjunction.** It replaces core mechanics KSP was built on for single
> player (time, physics authority, saves, the main menu). Never install it into a KSP you play single-player saves on.

You need your own copy of KSP **1.12.5** and Windows 10 or 11. Download **ConjunctionLauncher.exe** and run it: it sets
up a KSP folder you choose, installs Conjunction, Harmony and ModuleManager, keeps your server list, checks your mods
against each server, installs missing ones and starts KSP. Always start from the launcher.

**Stay on the newest version.** The launcher tells you when a new release is out; press Update. The launcher and the
Conjunction mod come as a pair, so updating the launcher also updates Conjunction in your KSP. Older versions may
still join for now, but they miss fixes, and that will not always be true while Conjunction is in beta.

Download it from [Releases](../../releases). Steps: [Getting started](docs/getting-started.md). Reference:
[The launcher and mods](docs/launcher.md).

**Mod sync is powered by [CKAN](https://github.com/KSP-CKAN/CKAN)'s open mod index.** The launcher downloads each mod
from its author's own site and checks it against the checksum CKAN publishes. Servers and other players never send
files: a server sends only mod names and versions. Mods belong to their authors: please support them.

## Hosting a server

1. Download the server for Windows or Linux (x64 or arm64) from a [release](../../releases), or [build it](#building-from-source). It needs no KSP.
2. Run `ConjunctionServer` once. It creates `config.json` and the universe in its data folder.
3. Open the web admin page at http://127.0.0.1:7655/ (first password `admin`; set your own), or edit `config.json`.
4. Players connect to your address on UDP port **7654**: port forwarding, a playit.gg UDP tunnel, or Tailscale.

**Set a `Password` whenever the address is public,** and never expose the web admin page to the internet. Everything
else is in the [Server Host Guide](docs/host-guide.md): settings, limits against spam, console commands, the web admin
page, bans, required mods, the public server list, updates and backups.

---

## Security

The server is meant to be safe to host for strangers.

- It **never runs code it receives**, and permissions are checked on the server: a modified client cannot change,
  delete or watch vessels it has no rights to.
- Rate limits and caps on messages, vessels, parts, launches, accounts and career gains. Flooding or garbage gets a
  client disconnected.
- **Identity key pair** per player (Ed25519), kept on your PC. Joining is a signature over a fresh challenge bound to
  the server's own key, so nothing a server or the network sees can be used to join elsewhere as you.
- **Encrypted connection** (X25519 per session, ChaCha20-Poly1305) with replay protection. The game remembers each
  server's key and warns if it changes.
- **Signed updates:** the launcher and server only install a release whose checksums carry SpaceODY's signature.
- **Web admin page:** local machine only by default, salted password hash, session cookie with a CSRF token, lockout
  after wrong passwords, a strict Content-Security-Policy.
- Honest limit: physics in a bubble runs on a player's PC, as in every KSP multiplayer mod, so the simulating player's
  game is trusted for what happens physically in that bubble.

More: [security model](docs/dev/security-model.md). Found a security problem? Report it privately with GitHub's
[private report form](https://github.com/SpaceODY/Conjunction/security/advisories/new), not in a public issue. See
[SECURITY.md](SECURITY.md).

---

## Planned

- **Mod support:** Scatterer, EVE, MechJeb, Kerbal Engineer Redux and Atmosphere Autopilot are tested first. Request
  others in [Issues](../../issues).
- More permission features: ownership transfer between players, Klaw capture seizing a vessel, per-nation defaults.
- Land claims, nation launch sites, and a *base mode* that keeps a ship anchored while flown.

See [Feature status](docs/status.md).

## Known limitations

- Two-player close-range play is for testing only: see [known issues](docs/status.md#known-issues).
- KSP 1.12.5 only. The launcher is Windows only.
- Within a bubble, players who are not simulating see their controls take effect after a round trip to the simulating
  player (usually tens of milliseconds).
- A ghost moving under physics (in atmosphere, sub-orbital or rolling) cannot be drawn at your time. It appears as a
  marker until you sync.
- Whoever is furthest ahead in time and touches a shared vessel makes it a ghost for everyone behind, until they sync.
- Other mods are untested until listed in [Feature status](docs/status.md) or a release note.

---

## Reporting bugs and requesting mod support

Use the [issue templates](../../issues/new/choose):
- **Bug report:** what happened, steps to reproduce, the Conjunction version, your other mods, and the zip from
  *Report an issue* (Esc menu) or `KSP.log`. Server hosts, please add the server log. If you turned on the optional
  diagnostics on the official server, add your diagnostics ID (Options > Privacy and your data).
- **Mod support request:** the mod, its version and link, and what goes wrong in multiplayer. Mod support is best
  effort (see [What to expect](#what-to-expect)).

---

## Building from source

Needs the .NET 8 SDK and a KSP 1.12.5 install with Harmony. The KSP install provides the reference assemblies, which
are never committed here.

```
dotnet build src/Conjunction.Client -c Release -p:KspDir="C:/path/to/Kerbal Space Program"
dotnet publish src/Conjunction.Server -c Release -r win-x64     # or linux-x64
dotnet build src/Conjunction.Launcher -c Release                 # Windows only
```

Source layout:
- `src/Conjunction.Client`: the KSP plugin (.NET Framework 4.7.2, Unity 2019.4)
- `src/Conjunction.Server`: the dedicated server (.NET 8 console app)
- `src/Conjunction.Launcher`: the launcher (WPF, .NET Framework 4.7.2, Windows)
- `src/Conjunction.Shared`: the wire protocol and code shared by both
- `third_party/LiteNetLib`: the networking library, vendored with small patches listed in `README-CONJUNCTION.md`
- `third_party/BouncyCastle`: the parts of BouncyCastle C# used for identity keys and encryption (Ed25519, X25519,
  ChaCha20-Poly1305), vendored as source; changes listed in its `README-CONJUNCTION.md`

Branches: open pull requests against `dev`. See [CONTRIBUTING.md](CONTRIBUTING.md) and the
[Developer Docs](docs/dev/README.md).

---

## Legal notices

- **Not affiliated.** Conjunction is a fan-made mod. It is not affiliated with, endorsed by or sponsored by
  Take-Two Interactive, Private Division or Squad. *Kerbal Space Program* is a trademark of its owners and is used here
  only to say what the mod works with.
- **No game files.** Conjunction contains and distributes no KSP files, art or DLC. Every player needs their own legal
  copy of KSP 1.12.5, and their own copy of any DLC a server requires.
- **Free.** Conjunction is free and will stay free. Optional donations may be added later; they will never be
  required and never unlock anything.
- **Other mods.** Third-party mods keep their own licenses. Conjunction does not host or redistribute them: the
  launcher downloads each one from its author's own release. Mod information comes from
  [CKAN-meta](https://github.com/KSP-CKAN/CKAN-meta) (CC0).
- **Privacy.** Servers are run by players, plus one official demo server run by SpaceODY, and each host is responsible
  for the data on their server. On the official server only, the game asks once whether you want to send diagnostics
  (Conjunction's own log lines and trace, scrubbed, kept 30 days); it is off unless you say yes, and you can turn it off
  or delete what was sent under Options > Privacy and your data. See [PRIVACY.md](PRIVACY.md) for what players, hosts
  and the public server list handle.
- **Content from other players.** Server names, player and nation names, vessel names and chat are written
  by other players and hosts. SpaceODY does not review or moderate any of it, and you see it at your own risk. The
  built-in word filter only hides common swear words and is no guarantee. Each
  person is responsible for what they post, and each host for their own server. See
  [Content from other players](docs/player-guide.md#10-content-from-other-players).
- **No warranty.** Conjunction is provided "as is", without warranty of any kind, under the [MIT license](LICENSE).
  Keep backups of anything you care about.
- **Names and logos.** The ODY / SpaceODY branding and "official" claims are reserved. See [TRADEMARKS.md](TRADEMARKS.md).

---

## License and credits

MIT, see [LICENSE](LICENSE). Pull requests, issues and suggestions are the preferred way to change Conjunction, so
every player gets the change; forks are welcome too. *Conjunction* is just the project's title. A fork must not use the
ODY / SpaceODY names, logo or wordmark, or claim to be official: see [TRADEMARKS.md](TRADEMARKS.md).

- Created by **SpaceODY / ODY Studios**. Developed together with Claude (Anthropic), credited as co-author on commits.
- [CKAN](https://github.com/KSP-CKAN/CKAN) (the Comprehensive Kerbal Archive Network): mod sync uses its mod metadata,
  [CKAN-meta](https://github.com/KSP-CKAN/CKAN-meta) (CC0), and follows its public
  [metadata spec](https://github.com/KSP-CKAN/CKAN/blob/master/Spec.md). The launcher's installer is Conjunction's own
  code and contains no CKAN code. Thanks to the CKAN team and the volunteers who keep that metadata up to date.
- [Harmony](https://github.com/pardeike/Harmony) by Andreas Pardeike, packaged for KSP as
  [HarmonyKSP](https://github.com/KSPModdingLibs/HarmonyKSP) by the KSP Modding Libs team.
- [ModuleManager](https://github.com/sarbian/ModuleManager) by sarbian and its contributors.
- [LiteNetLib](https://github.com/RevenantX/LiteNetLib) by RevenantX and contributors (MIT,
  `third_party/LiteNetLib/LICENSE.txt`).
- [BouncyCastle C#](https://github.com/bcgit/bc-csharp) by the Legion of the Bouncy Castle (MIT,
  `third_party/BouncyCastle/LICENSE.md`).
- The authors of [LunaMultiplayer](https://github.com/LunaMultiplayer/LunaMultiplayer) and
  [DarkMultiPlayer](https://github.com/godarklight/DarkMultiPlayer), whose public work showed which problems KSP
  multiplayer has to solve. Conjunction shares no code with them.
- Every author of the mods you play alongside Conjunction. Each mod stays under its own license.

## Support SpaceODY

Conjunction is free, and every feature stays free. If you would like to say thanks, you can
[tip SpaceODY on GitHub Sponsors](https://github.com/sponsors/SpaceODY). A tip is a personal thank-you: it buys no
perks, priority support or features. The people credited above deserve your support just as much: see
[Support and thanks](docs/support.md).
