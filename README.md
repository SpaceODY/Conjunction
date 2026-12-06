# Conjunction

**Conjunction is a free multiplayer mod and launcher for Kerbal Space Program 1 (version 1.12.5).** You and your friends play
together in one shared game on a server: launch side by side, meet up in orbit, dock your ships, and build stations and
bases together. Each player can still time-warp on their own.

> **Status: in development, not yet released.** The `dev` branch is ongoing work and may be broken at any moment.
> `main` only gets builds that have been tested and packaged, and releases are made from `main`.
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

## Documentation

Read it online at **[spaceody.github.io/Conjunction](https://spaceody.github.io/Conjunction/)**, or in the files below.

| For | Read |
|---|---|
| New players | [Getting started](docs/getting-started.md): from a clean KSP to your first launch, with screenshots |
| Players | [Player Guide](docs/player-guide.md): install, joining, your identity, nations, time and ghosts, permissions |
| Server hosts | [Server Host Guide](docs/host-guide.md): Windows and Linux, ports, playit.gg or Tailscale, config, web admin, backups |
| Developers | [Developer Docs](docs/dev/README.md) and [CONTRIBUTING.md](CONTRIBUTING.md) |
| Everyone | [Privacy](PRIVACY.md): what the game, servers and the public server list see |
| Everyone | [Feature status](docs/status.md): what works today and what is coming |

This README is the overview; the guides have the details.

---

## Contents
- [Documentation](#documentation)
- [Features](#features)
- [How it works](#how-it-works)
- [Installing (players)](#installing-players)
- [Playing](#playing)
- [Hosting a server](#hosting-a-server)
- [Security](#security)
- [Planned](#planned)
- [Known limitations](#known-limitations)
- [Reporting bugs and requesting mod support](#reporting-bugs-and-requesting-mod-support)
- [Building from source](#building-from-source)
- [Legal notices](#legal-notices)
- [License and credits](#license-and-credits)
- [Support SpaceODY](#support-spaceody)

---

## Features

### Shared universe
- One universe per server, saved by the server. Vessels, astronauts, nations, career progress and the space-race board
  stay there between sessions.
- Every vessel launched by any player exists for everyone (subject to permissions, below). Orbits, landed craft,
  debris and stations all persist.
- If you disconnect, you reconnect without leaving flight. The server and your game compare a summary of the universe
  and repair any difference.
- The server makes automatic backups on a timer, and the owner can make one on demand.

### Close-range multiplayer physics
- When players come within physics range (about 2.5 km), they form a *bubble*. **The fastest PC in the bubble runs
  the physics for every vessel in it.** The other players send their controls (throttle, steering, staging, action
  groups, RCS, SAS) and see the result. A slower PC never holds back a faster one.
- Positions near other players are exchanged relative to each other, not as absolute coordinates. Small timing errors
  therefore cost centimetres instead of tens of metres. This is what makes docking and formation flight work.
- Roles never switch during contact. The player simulating a docking keeps that role until the vessels separate.
- Supported up close: docking and undocking, the Klaw, staging and decoupling, EVA (jetpack, ladders, boarding
  another vessel), crew transfer, rovers driving into each other, planes side by side, and Breaking Ground robotics
  (hinges, rotors, pistons). Breaking Ground deployed science also works.
- Three or more players in one bubble work, as do chains of players spread across a bubble.
- Engine plumes and effects of other players' ships are shown on every player's screen, driven by the simulating PC.
- **Landed anchor:** a ship standing on the ground that nobody is driving is held in place (kept out of physics), so
  parked planes, landers and bases never creep or get kicked when players come and go. It wakes up as soon as its
  pilot gives any input, or a moving ship comes within 40 m, and stays awake for 10 s after the last activity.
  Your own ship is never held. A *base mode* that keeps a ship held even while flown is planned.

### Time: per-player clocks, never backwards
- Everyone may time-warp whenever they like. Each player has their own universe time, and **time only moves forward**.
- A vessel flown by someone at a different time, or changed in your future, is a **ghost**. It is drawn, labelled with
  the time gap, and has no collisions. You cannot dock with it, board it or switch to it.
- **Sync** jumps you forward to another player's time, and their ghosts become real for you. Its button sits beside
  KSP's time-warp arrows (flight: right of the clock row); it lists every player, nearest first, with their time gap.
  Only players ahead of you can be picked. Players close to each
  other in time (within about 2 minutes) are synced automatically.
- The server keeps one current state per vessel, with no history. A player in the past can therefore never dock to a
  port that is already occupied in the future.

### Nations, career and the space race
- On first join you found a nation or join an existing one, with a name and colour. Only the server owner can move a
  player to another nation.
- **Progression is per nation.** Each nation has its own funds, science, reputation and tech tree. Career, science and
  sandbox modes are supported.
- **Space-race board:** stock milestones (first orbit, first Mun landing, and so on) are recorded per nation. The first
  nation to reach each one is credited, and everyone gets a message in KSP's message app.
- Vessels and orbit lines are coloured by nation.

### Vessel and astronaut permissions
- Every vessel has an owner and a nation. Access levels, each including the ones before it:
  1. **Hidden:** not in the tracking station or the map view.
  2. **Track:** listed, visible, can be targeted.
  3. **Interact:** dock, transfer crew and resources, board.
  4. **Fly:** switch to it and control it.
  5. **Manage:** rename, recover or terminate, change permissions.
- **Recover** and **Terminate** each have their own setting per vessel: *Only me*, *My nation* or *Anyone* (defaults:
  Recover = My nation, so a nation-mate can bring your landed ship home; Terminate = Only me). Refused attempts say why.
- **Where to set it:** right-click the vessel's command part in flight (group *Vessel access*: Recover, Terminate, *Who
  may use it...*), or right-click its row in the Tracking Station. Only the owner can change anything; others see the values.
- Rules can grant a level to everyone, to your own nation, to another nation or to a named player, and the most
  specific rule wins. The default is your own nation at Fly and everyone else at Track.
- **The server enforces permissions, not the client.** A player who may not see a vessel is never sent it.
- A hidden vessel can still be found by flying within physics range of it. Physical acts such as ramming or grabbing
  with the Klaw are never blocked, so a spy satellite can be hunted down.
- Astronauts belong to the player who hired them. EVA astronauts follow the same permission rules as vessels.

### Chat
- A chat window with two tabs: **Global** (everyone on the server) and **Nation** (your nation's members). Open it with
  the **`** key (BackQuote; change it in `chat.cfg`) or the **Chat** button on the Players tab. New messages show
  briefly at the top left while the window is closed.
- **Word filter, on by default:** the server marks common swear words (an offline list in the mod, nothing is sent
  anywhere) and your game hides them. Turn it off for yourself under **Options** in the chat window; the same choice
  covers server names in the main menu. Look-alike letters, digits for letters and spaced-out letters are caught; a
  filter like this still misses plenty.
- **Mute** a player on your own PC by clicking their name. Server admins can mute or kick players, and hosts can block
  extra words (`ChatBlocklist`).
- Lines are at most 200 characters, with a rate limit. Chat carries names only, never addresses, and is not saved by
  your game or the server (see [PRIVACY.md](PRIVACY.md)). **Chat is not moderated by SpaceODY.**

### Restart instead of Revert
- Stock *Revert Flight* would rewind the shared clock, so it is replaced. **Restart** removes the current launch and
  everything it dropped, then puts a fresh copy on the pad or takes it back to the VAB/SPH. The universe clock keeps
  running.

### Bad networks
- Built on UDP, with separate channels for fast state updates and reliable events. Packet loss, jitter and lag spikes
  are tolerated, and a lost packet does not stall the others.
- Works with tunnelling services such as [playit.gg](https://playit.gg), whose free tier supports UDP, so hosts don't
  need to port-forward.

---

## How it works

```
 Player A (KSP + Conjunction) ─┐                         ┌─ Player C
                               ├── UDP ── Server ── UDP ──┤
 Player B (KSP + Conjunction) ─┘   (standalone .NET,      └─ ...
                                    no KSP, no physics)
```

- **Client** (`Conjunction.dll` in `GameData/Conjunction/Plugins`): a normal KSP plugin. It changes stock behaviour
  only through **Harmony** patches at load time. No KSP file is ever changed on disk. All game state is touched on
  Unity's main thread only. The network runs on a background thread and hands messages over at one fixed point in the
  frame.
- **Server** (`ConjunctionServer`): a small standalone .NET 8 program for Windows or Linux. It holds the universe save,
  vessel ownership and permissions, nations, progress, the roster, and the order of structural events. It decides who
  simulates each bubble. It never runs physics itself, because that would need a full copy of KSP per bubble.
- **Authority:**
  - The server is the record for everything except live physics.
  - Live physics in a bubble is run by one client, the fastest one there. The server keeps a speed ranking from each
    client's reported physics rate and only changes it while nobody is in contact.
  - A lone player always simulates their own vessels.
- **Structural events** (dock, undock, decouple, part destroyed, EVA, crew transfer) are performed by the simulating
  client. The server numbers them, and everyone applies them in the same order.
- **Clock:** each client measures its offset to the server clock with repeated round trips. Players in the same bubble
  are kept on the same universe time. The side that is ahead is slowed slightly rather than anyone jumping back.
- **Handshake:** the protocol version, KSP version, DLC and the post-ModuleManager part set are compared with the
  server's reference install. A mismatch is refused with a reason.
- **Saves:** the server keeps its universe as files in its data folder, with rolling backups. To restore, start the
  server on a backup folder.

---

## Installing (players)

> **Use a fresh, dedicated KSP install for Conjunction. Never install it into a KSP you play single-player saves on.**
> Conjunction is closer to an extension game than a normal mod: it replaces core mechanics KSP was built on for single
> player (time, physics authority, saves, the main menu flow). Copy a clean KSP 1.12.5 folder for it and keep your
> single-player install separate. Each server setup is its own install, and once mod sync arrives the server decides
> what that install's GameData contains.

Requirements:
- KSP **1.12.5**. Making History and Breaking Ground are supported, but the server decides which DLC are needed.
- [Harmony](https://github.com/KSPModdingLibs/HarmonyKSP) (`000_Harmony`)
- [ModuleManager](https://github.com/sarbian/ModuleManager)

Then:
1. Download **ConjunctionLauncher.exe** and run it. It is one self-contained program: Conjunction itself is inside it.
2. The first time, it shows a short privacy notice (the player summary from [PRIVACY.md](PRIVACY.md)), then a setup:
   - **A KSP just for Conjunction.** Copy your whole KSP 1.12.5 folder (Steam: *Manage > Browse local files*) to a new
     folder, or install KSP 1.12.5 again from the KSP Store or GOG into a new folder.
   - **Choose that folder.** The launcher checks it: `KSP_x64.exe` present, version 1.12.5, and a clear warning if it holds
     single-player saves or is Steam's own folder (Steam can update or verify it and undo changes). It never touches a KSP
     folder you did not choose.
   - **Install.** It puts Conjunction into that folder's `GameData`, and Harmony and ModuleManager from CKAN's index
     (see below). On every start it brings Conjunction up to date from the copy inside the launcher.
   - Optionally it installs itself for your Windows user (`%LOCALAPPDATA%\Programs\Conjunction`) with a Start menu entry
     and an entry under *Settings > Apps*.
3. The server list opens. *Change folder* (or *About and privacy > Change KSP folder*) runs the folder check again.

Start Conjunction from the launcher (Start menu > *Conjunction*), never KSP directly: pick a server there and it
opens KSP for you. KSP started any other way (the exe, Steam, a shortcut) shows *"Please start KSP from the Conjunction
Launcher"* and a Quit button. There is no single-player path in this install.

**Uninstalling.** *Settings > Apps > Conjunction launcher > Uninstall* removes the launcher, its Start menu entry and its
Apps entry, nothing else. Your server list and settings (`%APPDATA%\Conjunction`) and your KSP folders stay until you
delete them yourself.

The launcher runs on Windows 10/11 with nothing else to install (it uses the .NET Framework that ships with Windows).
It is not code-signed yet, so Windows SmartScreen or an antivirus may warn about it or scan it on first start.

There are no release downloads yet (see Status). Full steps: [Getting started](docs/getting-started.md) and the [Player Guide](docs/player-guide.md).

---

## Playing

**The launcher** works like a game's multiplayer server list:
- Type your **player name** at the top. It is how other players and the server know you.
- **Add Server**: a name for your list, the address your host gave you (`host:port`, port 7654 if left out), and the
  password if the server has one. **Edit** and **Remove** change the list. Each row shows whether the server is up,
  its name, players online and your ping; it refreshes every 15 seconds or with **Refresh**.
- **Click a server** (or its arrow) to open its details before you join: game mode, Conjunction version, its mods,
  and what you can build there: parts per vessel, vessels and parts per player, the server's part budget, launch rate,
  debris cleanup, anti-exploit and terrain detail ("No limit" or "Off" where the host set none). Older servers do
  not send their limits: those lines read "Not reported". Hover a line for what it means.
- **Join Server** (or double-click): the launcher asks the server for its list of required mods and checks your
  `GameData` against it:
  - green: matches the server;
  - amber (warning, you can *Start anyway*): a mod installed but not on the server's list (if it adds parts, the
    server will refuse you). Mods not yet tested with Conjunction are counted in one line, not warned about;
  - red (stops the launch): wrong KSP version, a required mod missing or at another version, or a mod known not to work
    with Conjunction (see the block list below). If only required mods are missing or at another version,
    **Install mods** fetches them for you (see *How mod sync works* below).
  - When everything matches, KSP starts. The main menu shows, under the KSP logo, the server's name, how many players
    are online and your ping, then **Enter Universe** (it replaces *Start Game*), Settings, Credits and Quit.
    Enter Universe joins that server and drops you at its Space Center. To change server, go back to the launcher.
- Your server list and name are kept in `%APPDATA%\Conjunction\launcher.json`, outside the launcher and KSP folders, so
  updating either never loses them. Passwords are stored there and are never put on KSP's command line.
- When a newer Conjunction release is out, the launcher shows **Update to <version>** under its name: it downloads the new
  launcher from GitHub, checks its SHA-256 hash and restarts, and the new launcher updates Conjunction in your KSP. A
  beta launcher is offered betas too; an official one only official releases. An older launcher never replaces a newer
  Conjunction in KSP (`GameData/Conjunction/install.json` records what is installed), and an update removes files the
  new release no longer has, never `PluginData`.
- Streamer-safe: server addresses and your KSP folder path are hidden on screen until you press **Show addresses**
  (hidden again at every start). Editing a server does not show its address either; leave the field empty to keep it.

### In-game UI

- Open the Conjunction window with its **toolbar button** (its light shows the connection: green connected, amber
  connecting, red lost) or **F8**, at the main menu or in game.
- **Tabs:** Players, Mods, Log, Options, and an opt-in Diagnostics tab. Connecting goes through
  the launcher; the Connect tab shows only in developer mode (`dev = True` in `settings.cfg`).
- **Administration building:** your nation (members, firsts), everyone online (nation, where they are, how far ahead
  or behind in time) and the space-race board, in the panel on the right of the strategy screen. Selecting a strategy
  shows its details there instead; the *Multiplayer* tab under it brings the panel back.
- **Nation choice:** a player without a nation gets a *Choose your nation* popup on reaching the Space Center (join one,
  or found one with a name and colour). *Later* puts it off; it is also in the Administration building.
- **Status strip:** ping, who simulates a close approach, and a red banner if the connection is lost.
- **Messages:** server notices (space-race firsts, nations founded or joined, refunds, warnings, kicks, the admin's
  `notice`) arrive in KSP's own message app (the envelope on the toolbar); warnings and admin notices also flash on screen.
  Joins and leaves stay in the window's Log tab.
- **Chat:** the **`** key or the Chat button on the Players tab (see [Chat](#chat)).
- **Report an issue** (KSP's Esc menu in flight and at the Space Center, *Report an Issue...*; at the main menu the
  window's Log tab): writes a scrubbed diagnostics zip and opens a prefilled GitHub bug form.
- **Data folder:** settings, window layout and reports live in `%APPDATA%\Conjunction\client` (Linux
  `~/.config/conjunction/client`, macOS `~/Library/Application Support/Conjunction/client`), so they survive mod updates.
- **Your identity:** a key pair made on first start and kept in your user profile (`%APPDATA%\Conjunction` on Windows,
  `~/.config/conjunction` on Linux), not in KSP. **Options > Your identity** exports a backup (optionally with a
  password), imports one, or opens its folder; the game never shows the key or its location. **Never share this file.
  Anyone with it can play as you.** Your name is a label: pick another and, if it is free, your account moves to it.
- **Privacy and your data** (Options): lists everything Conjunction keeps on this PC and where (folder names only,
  never your user path or any key or password), sets how long issue reports are kept, and **Delete my local
  Conjunction data** removes your identity key, known server keys, settings, layout and chat choices (optionally your
  identity backups and reports) after a confirmation. Without an exported backup a deleted identity cannot be
  recovered. Servers keep their own copy: ask the host to use *Forget player*. A server password handed over by the
  launcher is used for the session only and is not saved in game settings.
- **Tracking Station filters:** a second row under the stock filter bar shows All, Mine, My nation, one button per
  nation and a Player menu, each with a count. It works together with the stock vessel-type buttons, and the map's
  orbits follow it. The list is grouped by nation and player under headers you can click to fold. Vessels another
  player sees in a different time are tagged "(ghost)". Vessels hidden from you never show up in any view.
- **The game never pauses:** Esc, the KSC menu, buildings, flight results and other dialogs leave the clock running,
  as it does for everyone else on the server. First-time intros and the physics-warp warning are switched off.
- **Window icon and title:** the KSP window shows the Conjunction icon and title, so you can tell it apart from plain KSP.
  Nothing on disk changes.
- **Nothing sensitive on screen:** server addresses, passwords and secrets are never shown in-game, so streaming or
  sharing a screenshot is safe.

### Session

- **Enter universe:** loads the server's universe in place of a local save.
- **Nation:** on first join, choose a nation to join, or found one with a name and colour. You cannot change it
  yourself later.
- **Players list** (window, Players tab): each player's nation and how far ahead or behind your time they are (Sync
  itself is the button beside the time-warp arrows).
- **Permissions:** in KSP's own menus, not the window: right-click the vessel in flight or its row in the Tracking
  Station (see [Vessel and astronaut permissions](#vessel-and-astronaut-permissions)).
- **Space race:** the board of firsts per nation, in the Administration building.
- **Esc menu:** *Restart Flight* replaces *Revert Flight* (see Features).

---

### How mod sync works

**Mod sync is powered by [CKAN](https://github.com/KSP-CKAN/CKAN)'s open mod index.** Every mod the launcher installs
comes from one of two places, and the launcher shows which on every download screen:
- **CKAN's index:** downloaded from the mod's own site (the address CKAN lists) and checked against the checksum CKAN
  publishes. Shown as *CKAN, downloaded from &lt;site&gt;*.
- **Files you imported yourself** (*Personal mods > Import*). Shown as *imported by you*.

Servers and other players never send files: a server sends only mod names and versions.

**Thanks to CKAN.** Conjunction's mod sync stands on the work of the CKAN team and the many volunteers who keep
[CKAN-meta](https://github.com/KSP-CKAN/CKAN-meta) up to date: every mod's name, version, dependencies, download address
and checksum come from them. See the [CKAN project](https://github.com/KSP-CKAN/CKAN).
The launcher also shows each mod's authors as CKAN lists them. Mods belong to their authors: please support them.

The launcher installs the mods a server requires by itself, using the public metadata of
[CKAN](https://github.com/KSP-CKAN/CKAN), the Comprehensive Kerbal Archive Network. You do not need CKAN installed.

1. The server sends only a list of CKAN mod names and versions. It never sends files, links or install paths.
2. The launcher downloads CKAN's public mod list, [CKAN-meta](https://github.com/KSP-CKAN/CKAN-meta), and looks each name
   up there. It works out the dependencies, picks the versions made for KSP 1.12.5 (or the exact version the server
   pins), and checks for conflicts.
3. It tells you how many mods it would install, how big they are and which sites they come from (**Show all** lists
   each one with its version, site, size and license). Nothing is downloaded until you press **Download and install**.
4. Each mod comes from the download link in its CKAN entry: the author's own release on GitHub, SpaceDock or similar.
   The launcher re-hosts nothing. Each file must match the size and SHA-256 checksum CKAN publishes, or it is thrown away.
5. Files are unpacked following the mod's CKAN install rules, and only into `GameData`. A mod that installs anywhere
   else, would overwrite KSP's own files, or would overwrite a file the launcher did not install is refused, with a note
   to install it by hand.
6. It installs everything or nothing. Replaced versions are set aside and put back if anything fails.
7. What it installed is listed in `ConjunctionLauncher/installed.json` next to `KSP_x64.exe`. It only ever updates or
   removes those files. Mods you installed yourself, or with CKAN, are never touched: if one is at the wrong version,
   the launcher tells you which folder to delete.

**Switching servers.** When you join a server that needs a different set of mods, the launcher takes out the mods it
installed for the previous server that this one does not use (never mods you installed yourself), and puts in the
ones this server needs. Two caches make switching back quick:

- Mod downloads are kept on this PC in `%LOCALAPPDATA%\Conjunction\cache\downloads`, named by their checksum and
  checked again before every use, so a mod is downloaded once whichever server or KSP folder needs it.
- ModuleManager's cache (`ModuleManager.ConfigCache` and friends in `GameData`) is saved for each exact set of mods
  before the set changes, and put back when that same set returns, so KSP skips the slow first-load patching.
  ModuleManager still checks its own checksum and rebuilds if anything differs.

The cache keeps the most recently used 4 GB of downloads and 24 mod sets; **Clear download cache** in the launcher
empties it (your installed mods stay). CKAN's mod list is cached in `ConjunctionLauncher/` in your KSP folder.
Conjunction itself is not in CKAN: it comes with the launcher.

The join check is short on purpose: "12 mods ready", one line for mods not yet tested with Conjunction (most work fine;
the host chose them), and a line of its own only for a real problem. **Show all** lists every mod.

**Expansions (Making History, Breaking Ground).** These are paid DLC from Squad and may not be redistributed, so the
launcher never downloads, uploads or shares them. A server that needs one says so on its row ("Needs Breaking Ground"),
and Join stays blocked until your Conjunction KSP has it. **Import DLC** asks for `KSP_x64.exe` in the KSP you normally
play (Steam, GOG or the KSP Store, version 1.12), only reads that folder, and copies just its official
`GameData/SquadExpansion/MakingHistory` and `Serenity` folders into your Conjunction KSP. It never overwrites or
removes an expansion that is already there.

**Physics mods are the server's.** Kerbal Joint Reinforcement (KJR Continued, 3.9.0.0) changes how parts are joined, and
near other players one PC simulates everyone's ships, so a server that uses it installs it for every player, and a player
who has it cannot join a server that does not. While you are connected, Conjunction keeps KJR's settings at the values the
mod ships with (its toggles in the game's settings have no effect), so a rocket is as stiff on a friend's PC as on yours.

**FreeIVA is your own choice.** FreeIVA (0.2.20.2) lets you float around inside your ship, open hatches and go EVA
from a hatch. It only changes the view inside your own ships, so add it yourself; other players do not need it. The
same rules apply as without it: you can only move or send on EVA your own kerbals (or another player's, if you may fly
their ship), nothing at all on a ship you may only look at, and near other players your moves go to the PC that
simulates the ship. One exception: with B9PartSwitch installed, FreeIVA also gives stock fuel tanks a crew-tube
variant, so on a server that uses B9PartSwitch it must be on that server's list for everyone (the launcher tells you).

**Personal mods (visual and sound mods you choose).** Scatterer, EVE, Distant Object, Deferred, TUFX, Waterfall,
Rocket Sound Enhancement and the like are yours, not the server's. **Personal mods** in the launcher suggests popular
visual mods and searches all of CKAN; what you add stays installed on every server, and switching servers never removes
it. Config files you change (quality settings, profiles) are never overwritten: an update keeps your copy, and removing
a mod keeps it in `ConjunctionLauncher/tweaks/` so adding the mod again puts it back. Mods you already have, such as
paid or Patreon packs, come in through **Import folder** or **Import zip**: the launcher copies only mod folders from
your own files into `GameData` (never `Squad` or `SquadExpansion`), never over a folder you installed by hand, and never
downloads, uploads or shares them. The launcher does not decide what a server allows: each server checks your mods when
you join.
Engine-effect mods such as Waterfall draw other players' engine plumes too, since Conjunction sends each engine's
throttle rather than its effects. With Firefly, other players' ships also show re-entry effects, worked out from how
fast they are moving through the air.

## Hosting a server

Full steps, including Linux with systemd and remote access: [Server Host Guide](docs/host-guide.md).

1. Download the server for your OS from a release, or build it (see below). Windows and Linux x64 are supported.
2. Run `ConjunctionServer` once. It creates `config.json` and the universe files in its data folder.
3. Edit `config.json` if needed (or use the web admin page), then restart.
4. Players connect to your address on the UDP port (default **7654**). With playit.gg, create a UDP tunnel to that port.

Command-line options: `--data <folder>` and `--port <udp port>`.

**Data folder.** Everything the server must not lose (universe, vessels, settings, the admin password hash, bans,
player identities, the mod list, backups) lives in `data/servers/main` next to the server program (or `--data <folder>`);
an upgrade replaces only the program file. The first start of a new version copies the folder to
`upgrade-backups/` before changing anything, and a version refuses data written in a newer data format than it knows
(`data-version.json`, [compatibility](docs/compatibility.md)). Data from an older location (`%APPDATA%\ConjunctionServer`,
`~/.local/share/conjunction-server`, a flat `./data`) is copied there on first start and the old folder left in place.

**Required mods (`<data>/modpack.ckan`).** The server tells the launcher which mods players need. Without this file it
requires stock KSP 1.12.5 plus Conjunction (same version as the server), Harmony and ModuleManager. To require mods,
pick them on the web admin page's **Mods** tab (search CKAN's public list, choose a version or "newest that fits",
then *Publish list*), or install them in your own KSP with CKAN, use CKAN's *Export modpack*, and save the file as `<data>/modpack.ckan`
(a CKAN metapackage: each mod's CKAN identifier and exact version). The server only publishes that list; it never
hosts mod files. Players' launchers install the listed mods from CKAN's public metadata (see *How mod sync works*). It refuses to start if the file is broken or names a blocked mod.
The Mods tab refuses blocked mods and mods that need one, labels look-only mods that players usually add themselves (you can still require one), labels physics mods *Needed by every player* (Kerbal Joint Reinforcement: one PC simulates every ship near a player, so all must run it the same way), labels FreeIVA *Player's choice* (list it only if the server uses B9PartSwitch), and
warns about mods not yet verified with Conjunction. Once a list is published, it (not the first player's install) decides
the part check: the launcher makes every player's GameData match it.

**Expansions.** Making History and Breaking Ground are sold by KSP's publisher and may not be shared, so the launcher never
installs them. The Mods tab has a switch for each: a required expansion goes into modpack.ckan as an ordinary dependency
(`MakingHistory-DLC`, `BreakingGround-DLC`, CKAN's own names), the launcher shows it, and the server refuses players who
do not have it installed. Having an expansion the server does not require is fine.

**Blocked mods** (known not to work with Conjunction; no override): Principia, FMRS, KRASH, KSP Recall, KSP1 Retooled,
LunaMultiplayer, DarkMultiPlayer, PhysicsRangeExtender, Kerbalism, Kerbal Construction Time, RP-1, BDArmory,
VesselMover, HyperEdit, KAS, KIS. A mod leaves the list in the release that supports it.

### config.json
| Setting | Default | Meaning |
|---|---|---|
| `ServerName` | `Conjunction server` | Shown to players |
| `Port` | `7654` | UDP port |
| `MaxPlayers` | `8` | |
| `Password` | *(empty)* | Players must type this to join. **Set one whenever the address is public.** |
| `GameMode` | `career` | `career`, `science` or `sandbox` |
| `StartFunds` / `StartScience` / `StartReputation` | `25000` / `0` / `0` | Starting values for each new nation |
| `PartsCheck` | `refuse` | `refuse`, `warn` or `off`: what to do when a client's part set differs from the reference install |
| `BackupMinutes` / `BackupKeep` | `10` / `12` | Automatic backup interval, and how many backups are kept |
| `MaxBadMessages` | `200` | Malformed messages tolerated before a client is disconnected |
| `KickMinutes` | `5` | How long a kicked player has to wait before rejoining |
| `ChatBlocklist` | `[]` | Extra words your server refuses: a chat line with one is not sent, and a player name with one cannot join (whole words; look-alikes and repeats are caught) |
| `AdminEnabled` | `true` | Serve the web admin page |
| `AdminBind` / `AdminPort` | `127.0.0.1` / `7655` | Address and TCP port of the web admin page (see below) |
| `AdminHosts` | *(empty)* | Extra host names the admin page answers to, such as a Tailscale MagicDNS name |
| `AdminPassword` | *(empty)* | Type a new admin password here and restart: it is stored hashed (`AdminPasswordHash`) and this field is blanked |
| `MaxPartsPerVessel` | `-1` (auto) | Most parts a vessel may have when it is launched or appears. Auto: 300 on a public server, no limit otherwise. `0` = no limit |
| `MaxVesselsPerPlayer` | `-1` (auto) | Most vessels one player may own (debris, kerbals on EVA, flags and asteroids not counted). Auto: 25 public, 500 private |
| `MaxPartsPerPlayer` | `-1` (auto) | Most parts in all of one player's vessels (debris not counted). Auto: 1500 public, no limit private |
| `MaxPartsTotal` | `-1` (auto) | Most parts on the whole server, debris included. Auto: 8000 public, no limit private |
| `MaxLaunches` / `LaunchWindowSeconds` | `-1` / `-1` (auto) | Launches per player per window. Auto: 3 per 120 s public, no limit private |
| `DebrisMinutes` | `-1` (auto) | Debris nobody has loaded is removed after this many minutes (so are crewless wrecks left in flight, which KSP destroys anyway). Auto: 5 public, kept private. `0` = keep |
| `AntiExploit` | `auto` | `auto` (on when public), `on` or `off`: refuse vessels with parts the server's part list lacks, research only with the science paid, report impossible position jumps to the admin |

The **reference install** is the first player who ever joins. Their KSP version, DLC and part set become the standard.
Use `reset-reference` after changing the server's mod set.

### Limits against spam
Every new vessel is checked on the server, however it appears: launched from the VAB or SPH, from the launch-site
dialog at the space center, split off by staging or undocking. A refused vessel is taken out of the player's game
(a launch is recovered, as with the Recover button) and they see why, for example "You have 25 of 25 vessels: recover or
terminate one to launch". The game also checks before a launch spawns, with the same wording. Debris counts only toward
the server's total; debris nobody is flying near is removed after `DebrisMinutes`. Docking may grow a station past the
per-vessel limit. Limit hits are listed on the web admin's Status page and by the `limits` console command.

### Console commands
| Command | Does |
|---|---|
| `players` | Who is online, their scene and ping |
| `vessels` | List vessels |
| `remove <n>` | Remove a vessel |
| `clone <n>` / `nudge <n>` | Copy a vessel, or move it slightly (admin repair) |
| `wipe-vessels` | Remove every vessel |
| `nation <player> <nation>` | Move a player to a nation |
| `kerbals` | List astronauts and their owners |
| `limits` | The limits in force, hits since start and the latest events (refusals, debris cleanup, anti-exploit reports) |
| `race-reset` | Clear the space-race board and reset every nation's progress |
| `backup` | Make a backup now |
| `repairs` | Count of universe checks and repairs |
| `reset-reference` | Forget the reference install |
| `kick <player> [reason]` | Disconnect a player; they cannot rejoin for `KickMinutes` |
| `mute <player> [minutes] [reason]` / `unmute <player>` | Stop a player's chat (no minutes = until unmuted; a server restart lifts mutes) |
| `notice <text>` | A notice to every player online: it appears in their message app and on screen (180 characters) |
| `chat` | The last 100 chat lines and current mutes (kept in memory only, never on disk) |
| `ban <player> [reason]` / `unban <player or ban id>` | Ban a player (their name and their identity key, so a new name does not help) / lift a ban or kick. IP and machine bans are on the web admin page |
| `identities` | The server's fingerprint and each player's key |
| `rename <player> <new name>` | Rename a player everywhere (vessels, astronauts, nation, race board, bans) |
| `release <player>` | Free an account whose owner lost their key: the next player to join with the name takes it |
| `bans` | List bans and kicks |
| `admin-password <new>` | Set the web admin password (8 characters or more) |
| `stop` | Save and shut down |

Commands can also be appended to `<data>/commands.txt`; their output goes to `<data>/command-output.txt`.

### Web admin page
The server serves a management page from the same process. Open **http://127.0.0.1:7655/** on the server machine.
- **First start:** the admin password is `admin`. When you sign in with it, the page suggests your own (you can skip
  that). Change it any time on the Settings tab, with `admin-password <new>`, or by typing it into `AdminPassword` in
  `config.json` and restarting. If the page is opened to other machines while the password is still `admin`, a banner
  says so until you dismiss it.
- **Game rules:** KSP's new-game difficulty screen for the whole universe: a preset (Easy, Normal, Moderate, Hard),
  starting funds, science and reputation, rewards and penalties, crew respawn, re-entry heating, CommNet and re-entry
  blackout, G-force and pressure limits, part upgrades and the rest of the advanced settings, then every setting your
  mods add. Players get them when they enter and whenever you save, and cannot change them in their game. Each
  setting's default per preset, and the mods' settings, appear once a player has joined (their game reports them).
- **Safe to stream:** addresses (player IPs, ban ranges, the page's own network address, the join password) are dotted
  out everywhere, including the log and console, until you press *Show*, and they hide again on their own.
- **Tabs:** status and health counters; players (online and everyone who has played, kick, ban, unban, move to a
  nation); nations and the space-race board (race reset); vessels and permissions (edit grants, reset them, remove,
  restore removed vessels); backups (list, back up now); settings (every `config.json` setting, validated, applied at
  once unless marked *restart*); a console that runs the same commands as the server console; the live log; the required mods (Mods tab).
- **From another PC:** by default the page only listens on `127.0.0.1`, so nothing else on the network can reach it.
  - *SSH tunnel* (nothing to change on the server): `ssh -L 7655:127.0.0.1:7655 <user>@<server>`, then open
    http://localhost:7655/ on your own PC.
  - *Private network such as Tailscale or a LAN:* set `AdminBind` to the server's address on that network (for example
    its Tailscale `100.x.y.z` address) and restart. To use a host name instead of the address, add it to `AdminHosts`.
  - Never bind it to a public address, and never point a playit.gg tunnel at it. The page is plain HTTP: run it only on
    loopback, a VPN such as Tailscale, or behind an SSH tunnel.
- **Looks:** the ODY logo and the running version sit in the corner, over a NASA photo (public domain, credited in
  the corner). Each release adds one photo and makes it the default. Pick another on the Wallpaper tab, or upload your
  own JPEG, PNG or WebP (up to 5 MB, at least 640 x 360; it is checked to be a real image and stored in the data folder).
- **Bans:** choose what a ban blocks, in any mix:
  - *Identity* (the default): the name and the player's identity key, so a new name on the same game does not help.
  - *IP address or range* (`203.0.113.7`, `203.0.113.0/24`, IPv6 too). Players who come in through a tunnel such as
    playit.gg all arrive from the tunnel's address on your machine, so the page refuses IP bans on it and warns when an
    address is local or shared by several players. Conjunction cannot see a player's real address through playit.gg.
  - *Machine:* the player's game sends a hash of its device id, and the server hashes it again with its own random salt
    before storing it, so the value means nothing on another server and no hardware id is kept. The game reports it, so
    a determined player can fake it: it is a deterrent, not proof.
  - Each ban has a reason (shown to the player), runs until lifted or for 1 hour to 30 days, and every ban, kick and lift
    is kept in the ban history with who did it.
- **Updates:** the page checks GitHub for a newer release (and, labelled separately, a newer pre-release) every 6 hours;
  turn this off with `UpdateCheck`. With `AllowUpgrade` set to `true`, a release-built server can upgrade itself from
  the Updates tab after you type the admin password: it downloads `ConjunctionServer-<version>-<platform>[.exe]` from the
  release, checks it against the release's `SHA256SUMS`, runs it once on a copy of your data folder as a self-test, copies the
  whole data folder to `upgrade-backups/` (the newest three are kept), keeps the current file as `<name>.prev` (one
  click goes back to it), then restarts. The new version runs on trial: if it cannot start, or stops before it has run
  for a minute, the next start puts the previous file back by itself. Only the program file is ever replaced. Under systemd it exits
  with code 75 for systemd to start it again, so use `Restart=always` (or `on-failure`) in the unit.
- **Report an issue:** the sidebar button saves a diagnostics zip (version, OS, a settings summary and the recent log,
  with player names, addresses, host names, paths and passwords removed) to `<data>/reports`, offers it for download and
  opens GitHub's bug form filled in with the version. Drag the zip into the form.

---

## Security

The server is meant to be safe to host for strangers.
- It **never runs code it receives**. Vessel data is parsed as data, and compressed data has a size limit that stops
  "zip bombs".
- **Permissions are checked on the server.** A modified client still cannot change, delete or watch vessels it has no
  rights to.
- Per-player rate limits, and caps on vessels per player, on progress entries and on message sizes. Flooding or garbage
  gets a client disconnected. Limits on parts, vessels, launches and debris (see Limits against spam).
- **Anti-exploit checks** (on by default for public servers): a vessel with a part the server's part list lacks is
  refused; research needs the science to have been paid; a ship that moves further than its speed allows is reported to
  the admin (never kicked automatically). Mods that only add effects or sounds to existing parts are fine.
- **Career gains are capped** per player over time, so a cheating client cannot hand its nation unlimited funds or
  science.
- Clock reports from a client are bounded by how fast its time could really have moved.
- **Identity key pair** per player (Ed25519), kept in the user profile. Joining is a signature over a fresh challenge that
  is bound to the server's own key, so nothing a server or the network sees can be used to join elsewhere as you.
- **Encrypted connection:** every packet is encrypted and authenticated (X25519 per session, ChaCha20-Poly1305), with
  replay protection. The server has a key too; the game remembers it and warns if it changes.
- Optional server password, proved per session and never sent.
- **Web admin page:** its own TCP port, separate from the UDP game port, and listening on `127.0.0.1` only unless you
  choose another address. The admin password is stored as a salted PBKDF2 hash. Signing in gives an HttpOnly,
  SameSite=Strict session cookie; every change also needs a per-session CSRF token and a same-origin request. The page
  only answers to its own host names (no DNS rebinding), wrong passwords lock the address out for a growing time, and a
  strict Content-Security-Policy blocks scripts from anywhere else. Player-supplied text is never inserted as HTML.
- Honest limit: physics in a bubble runs on a player's PC, as in every KSP multiplayer mod, so the simulating player's
  game is trusted for what happens physically in that bubble.

Found a security problem? Report it privately with GitHub's [private report form](https://github.com/SpaceODY/Conjunction/security/advisories/new), not in a public issue. See [SECURITY.md](SECURITY.md).

---

## Planned

- **Mod sync, next steps:** the launcher already checks your mods against the server and installs missing ones
  from CKAN's public metadata. Next: updating Conjunction itself from a release, and the join check naming the mod that differs
  (DLL and ModuleManager config hashes) instead of only refusing a different part list.
- **Mod support:** Scatterer, EVE, MechJeb, Kerbal Engineer Redux and FreeIVA are tested first. Request others in
  [Issues](../../issues).
- More permission features: ownership transfer between players (the receiver must accept), Klaw capture seizing a
  vessel, a docked visitor getting its own identity back when it undocks, and per-nation default permissions.
- Land claims and nation launch sites.

---

## Known limitations

- KSP 1.12.5 only.
- Within a bubble, players who are not simulating see their controls take effect after a round trip to the
  simulating player (usually tens of milliseconds).
- A ghost moving under physics (in atmosphere, sub-orbital or rolling) cannot be drawn at your time. It appears as a
  marker until you sync.
- Whoever is furthest ahead in time and touches a shared vessel makes it a ghost for everyone behind, until they sync.
- Other mods are untested until listed under Planned or in a release note.

---

## Reporting bugs and requesting mod support

Mod support is best effort: stock KSP is always tested first, and a mod that works today is not guaranteed to keep
working (see [What to expect](#what-to-expect)).

Use the [issue templates](../../issues/new/choose):
- **Bug report:** what happened, steps to reproduce, the Conjunction version (shown in the Conjunction window), or the zip from *Report an issue*, your other mods,
  and `KSP.log` (lines with `[Conjunction]` matter most). Server hosts, please add the server log.
- **Mod support request:** the mod, its version and link, and what goes wrong in multiplayer.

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
- **Privacy.** Servers are run by players, not by SpaceODY, and each host is responsible for the data on their server.
  See [PRIVACY.md](PRIVACY.md) for what players, hosts and the public server list handle.
- **Content from other players.** Server names, player and nation names, vessel names and chat are written
  by other players and hosts. SpaceODY does not review or moderate any of it, and you see it at your own risk. The
  built-in word filter only hides common swear words and is no guarantee. Each
  person is responsible for what they post, and each host for their own server. See
  [Content from other players](docs/player-guide.md#10-content-from-other-players).
- **No warranty.** Conjunction is provided "as is", without warranty of any kind, under the [MIT license](LICENSE).
  Keep backups of anything you care about.
- **Names and logos.** See [TRADEMARKS.md](TRADEMARKS.md).

---

## License and credits

MIT, see [LICENSE](LICENSE). The names Conjunction, SpaceODY and ODY Studios and their logos are not covered by the
license: see [TRADEMARKS.md](TRADEMARKS.md). LiteNetLib keeps its own MIT license (`third_party/LiteNetLib/LICENSE.txt`), and BouncyCastle its own MIT license
(`third_party/BouncyCastle/LICENSE.md`).

- Created by **SpaceODY / ODY Studios**. Developed together with Claude (Anthropic), credited as co-author on commits.
- [LiteNetLib](https://github.com/RevenantX/LiteNetLib) by RevenantX and contributors (MIT).
- Mod sync uses the mod metadata of [CKAN](https://github.com/KSP-CKAN/CKAN) (the Comprehensive Kerbal Archive
  Network), published as [CKAN-meta](https://github.com/KSP-CKAN/CKAN-meta) under CC0, and follows CKAN's public
  [metadata spec](https://github.com/KSP-CKAN/CKAN/blob/master/Spec.md). The launcher's installer is Conjunction's own
  code, written from that spec; it contains no CKAN code. Thanks to the CKAN team and the volunteers who keep that
  metadata up to date. Every mod stays under its own license, downloaded from its author's own release.
- [BouncyCastle C#](https://github.com/bcgit/bc-csharp) by the Legion of the Bouncy Castle (MIT).
- Thanks to the authors of LunaMultiplayer and DarkMultiPlayer, whose public work showed which problems KSP
  multiplayer has to solve. Conjunction shares no code with them.

## Support SpaceODY

Conjunction is free, and every feature stays free. If you would like to say thanks, you can
[tip SpaceODY on GitHub Sponsors](https://github.com/sponsors/SpaceODY). A tip is a personal thank-you to the author:
it buys no perks, priority support or features, and nothing in Conjunction is locked behind it.

Conjunction stands on other people's free work, and they deserve your thanks and support just as much:

- [CKAN](https://github.com/KSP-CKAN/CKAN) and the volunteers who maintain [CKAN-meta](https://github.com/KSP-CKAN/CKAN-meta).
  Mod sync works only because they keep that metadata up to date.
- [Harmony](https://github.com/pardeike/Harmony) by Andreas Pardeike, packaged for KSP as
  [HarmonyKSP](https://github.com/KSPModdingLibs/HarmonyKSP) by the KSP Modding Libs team.
- [ModuleManager](https://github.com/sarbian/ModuleManager) by sarbian and its contributors.
- [LiteNetLib](https://github.com/RevenantX/LiteNetLib) by RevenantX and contributors.
- [BouncyCastle C#](https://github.com/bcgit/bc-csharp) by the Legion of the Bouncy Castle.
- The authors of [LunaMultiplayer](https://github.com/LunaMultiplayer/LunaMultiplayer) and
  [DarkMultiPlayer](https://github.com/godarklight/DarkMultiPlayer), whose public work showed what KSP multiplayer
  has to solve.
- Every author of the mods you play alongside Conjunction.

If you can, support them too.
