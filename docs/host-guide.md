# Server Host Guide

*Describes the Conjunction server 0.12.x (network protocol 18). Items marked **Planned** or **In testing** are not in
the current build; see [status.md](status.md).*

> **Beta.** Conjunction is pre-release. Expect changes between versions, and a server's universe may need to be reset
> when you update.

**Privacy:** see [PRIVACY.md](../PRIVACY.md) for what your server stores, and your responsibilities to your players.

**Your server, your rules.** SpaceODY does not moderate server names, player names or chat. You are
responsible for your server's name, and for what happens on your server: set rules, and use mute, kick and ban when
needed. `ChatBlocklist` refuses words you choose; the built-in word filter only hides common swear words for players
who keep it on.

- [1. What you need](#1-what-you-need)
- [2. Install on Windows](#2-install-on-windows)
- [3. Install on Linux (systemd)](#3-install-on-linux-systemd)
- [4. Ports](#4-ports)
- [5. Letting players in: port forward, playit.gg or Tailscale](#5-letting-players-in)
- [6. Configuration](#6-configuration)
- [7. The web admin page](#7-the-web-admin-page)
- [8. Console commands](#8-console-commands)
- [9. Mods and the modpack](#9-mods-and-the-modpack)
- [10. Updates](#10-updates)
- [11. Backups and restoring](#11-backups-and-restoring)

---

## 1. What you need

- A Windows or Linux (x64 or arm64) machine that stays on while people play. It does **not** need KSP: the server is a small
  standalone program that never runs physics. A spare PC, a home server or a small VPS is enough.
- The server program: `ConjunctionServer.exe` (Windows) or `ConjunctionServer` (Linux). Both are self-contained, so you
  do not need to install .NET.

Download it from the [releases](https://github.com/SpaceODY/Conjunction/releases), or build it from source
([building.md](dev/building.md)).

> **Planned:** a move from .NET 8 to .NET 10. It doesn't change how you run the server.

Everything the server keeps lives in its **data folder**, next to the program: `data/servers/main/` in the folder
you extracted the server to (one subfolder per server; `main` for now), or whatever `--data <folder>` names. Replacing
the program file during an upgrade never touches it, and moving the server to another machine is one folder copy.
Extract the zip to a folder of its own before you start it: a server started from inside the zip warns that its data
is in a temporary folder. A server that used an older location (`%APPDATA%\ConjunctionServer`,
`~/.local/share/conjunction-server` or a flat `./data`) copies it there on its first start and leaves the old folder as
it was, with a `MOVED.txt` inside:

| Path | What |
|---|---|
| `config.json` | Settings ([section 6](#6-configuration)) |
| `universe.json` | Universe time, nations, progress, players, reference install |
| `vessels/` | One file per vessel; `vessels/removed/` keeps removed ones so they can be restored |
| `backups/` | Automatic backups ([section 11](#11-backups-and-restoring)) |
| `bans.json` | Kicks and bans |
| `server-identity.key` | The server's own identity key. Players remember it the first time they join and are warned if it ever changes. **Back it up and never share it** |
| `commands.txt`, `command-output.txt` | Run console commands from a file ([section 8](#8-console-commands)) |

Options: `--data <folder>` and `--port <udp port>`. `--help` lists them and the console commands.

## 2. Install on Windows

1. Make a folder, for example `C:\ConjunctionServer`, and put `ConjunctionServer.exe` in it.
2. Double-click it, or run it from a terminal in that folder. On first start it creates `config.json` in the data folder (`data\servers\main` next to the program).
3. Open the web admin page and set your own admin password ([section 7](#7-the-web-admin-page)).
4. If Windows Firewall asks, allow it on **private** networks. If players join over the internet by port forwarding,
   allow inbound **UDP 7654**.
5. Stop it with `stop` in its console, or by closing the window. Both save first.

Some antivirus programs flag new unsigned programs. If yours quarantines the server, restore it and add an exception
for the folder.

## 3. Install on Linux (systemd)

These steps run the server as its own unprivileged user that starts at boot.

```sh
sudo useradd --system --create-home --home-dir /opt/conjunction --shell /usr/sbin/nologin conjunction
sudo cp ConjunctionServer /opt/conjunction/
sudo chmod +x /opt/conjunction/ConjunctionServer
sudo chown -R conjunction:conjunction /opt/conjunction
```

Create `/etc/systemd/system/conjunction.service`:

```ini
[Unit]
Description=Conjunction KSP multiplayer server
After=network-online.target
Wants=network-online.target

[Service]
User=conjunction
WorkingDirectory=/opt/conjunction
ExecStart=/opt/conjunction/ConjunctionServer --data /opt/conjunction/data
Restart=on-failure
RestartSec=5
# The server saves when it receives SIGTERM; give it time to finish.
TimeoutStopSec=30

[Install]
WantedBy=multi-user.target
```

Then:

```sh
sudo systemctl daemon-reload
sudo systemctl enable --now conjunction
journalctl -u conjunction -f                                # live log
sudo systemctl stop conjunction                              # saves, then stops
```

A service has no console to type into. Run commands through the web admin page, or append them to the commands file:

```sh
echo players | sudo -u conjunction tee -a /opt/conjunction/data/commands.txt
cat /opt/conjunction/data/command-output.txt
```

Only open the firewall if players connect by port forwarding: `sudo ufw allow 7654/udp`. Never open 7655.

## 4. Ports

| Port | Protocol | Used for | Open to players? |
|---|---|---|---|
| **7654** | UDP | The game | Yes |
| **7655** | TCP | Web admin page | **No.** Local machine only by default |

Change them with `Port` and `AdminPort` in `config.json`. They must differ.

## 5. Letting players in

Pick one. In every case, **set a `Password`** in `config.json` unless only people you trust can reach the server.

The connection is encrypted whichever way you choose. The console shows the server's **identity fingerprint** at start
(`Server identity ab12-...`); give it to your players with the address, so they can check it the first time they join
(the Conjunction window shows it once connected). If you move the server to a new machine, copy `server-identity.key`
with the rest of the data folder, or every player is warned that the server's identity changed.

**Port forwarding.** Forward UDP 7654 on your router to the server machine and allow it in its firewall. Players connect
to your public IP address. Simple, but your home address is visible to players.

**[playit.gg](https://playit.gg).** No router changes. Install the playit agent on the server machine, create a
**UDP** tunnel (free tier) to `127.0.0.1:7654`, and give players the tunnel's address and port. Everyone then appears
to come from the tunnel, so bans work by player identity, not by IP address.

**[Tailscale](https://tailscale.com).** Nothing is opened to the internet. Install Tailscale on the server, then
share the machine with each player from the Tailscale admin console. Players install Tailscale, accept the share, and
connect to the server's Tailscale address (`100.x.y.z`) or its MagicDNS name. This also works on networks that block
hosting UDP, such as many campus networks, because players connect out over Tailscale.

> **Planned:** a TCP fallback for players on networks that block UDP entirely.

**The public server list (optional).** A server is private unless you set `Public` to `true` and give a
`PublicAddress`. It then appears in every launcher's public list with its name, address, player count and mods, for
anyone to see and join, so set limits and rules first. `PublicAddress` is one of:

- your playit.gg address or a domain (with `PublicPort` if it differs from the game port): only that is shown;
- `auto`: the list shows the IP address your server connects from. For a home server that is **your home IP**; use it
  only with port forwarding;
- `punch`: joining without port forwarding. The list shows your home IP and the port your router opened, and relays
  join requests to your server. It does not work behind every router.

The log warns at start when `auto` or `punch` will publish your IP. [PRIVACY.md](../PRIVACY.md#the-public-server-list)
says exactly what is listed.

## 6. Configuration

Edit `<data>/config.json` and restart, or change settings live from the web admin page's Settings tab (most apply at
once; ones marked *restart* need a restart).

**Key settings.** The top of the web admin Settings tab groups the settings that are unique to Conjunction and change how
the game plays for everyone: `VesselCollisions`, `GameMode`, `PartsCheck`, `AntiExploit`, `MaxVesselsPerPlayer`,
`TerrainDetail`, `ModTerrainColliders`, `Public` and `Password`, each with one line on what it does in real play. Read
them before you open the server to real players. Nations, the space race and ship permissions are set by players in game;
you can rename, recolour, merge or delete nations on the Nations tab.

| Setting | Default | Meaning |
|---|---|---|
| `ServerName` | `Conjunction server` | Shown to players |
| `Port` | `7654` | UDP game port |
| `MaxPlayers` | `8` | |
| `Password` | *(empty)* | Players must type this to join. Set one whenever the address is public |
| `GameMode` | `career` | `career`, `science` or `sandbox` |
| `StartFunds` / `StartScience` / `StartReputation` | `25000` / `0` / `0` | Starting values for each new nation |
| `PartsCheck` | `refuse` | `refuse`, `warn` or `off`: what to do when a player's parts differ from the reference install |
| `BackupMinutes` / `BackupKeep` | `10` / `12` | Backup interval while anyone plays, and how many to keep |
| `MaxBadMessages` | `200` | Malformed messages tolerated before a client is disconnected |
| `KickMinutes` | `5` | How long a kicked player must wait before rejoining |
| `ChatBlocklist` | `[]` | Extra words your server refuses, e.g. `["word1", "word2"]`: a chat line with one is not sent, and a player name with one cannot join. Whole words; look-alike letters, digits for letters and repeats are caught |
| `AdminEnabled` | `true` | Serve the web admin page |
| `AdminBind` / `AdminPort` | `127.0.0.1` / `7655` | Address and TCP port of the web admin page |
| `AdminHosts` | *(empty)* | Extra host names the admin page answers to, such as a Tailscale MagicDNS name |
| `AdminPassword` | *(empty)* | Type a new admin password here and restart; it is stored hashed in `AdminPasswordHash` and this field is cleared |
| `MaxPartsPerVessel` | `-1` (auto) | Most parts a vessel may have when it is launched or appears. Auto: 300 when listed publicly, no limit otherwise. `0` = no limit |
| `MaxVesselsPerPlayer` | `-1` (auto) | Most vessels one player may own; debris, kerbals on EVA, flags and asteroids do not count. Auto: 25 public, 500 private |
| `MaxPartsPerPlayer` | `-1` (auto) | Most parts in all of one player's vessels (debris not counted). Auto: 1500 public, no limit private |
| `MaxPartsTotal` | `-1` (auto) | Most parts on the whole server, debris included; new debris over it is not kept. Auto: 8000 public, no limit private |
| `MaxLaunches` / `LaunchWindowSeconds` | `-1` / `-1` (auto) | Launches per player per window. Auto: 3 per 120 s public, no limit private |
| `DebrisMinutes` | `-1` (auto) | Debris nobody is flying near is removed after this many minutes. Auto: 5 public, kept private. `0` = keep |
| `TerrainDetail` | `"auto"` | KSP terrain detail every player uses while connected: `Low`, `Default`, `High`, or `any` (each player keeps their own). Lower detail builds a coarser ground, so with `any` a landed vessel can sit a few cm higher or lower for one player than another. Auto = `High`. The in-game slider is locked while connected and the player's own setting returns when they leave |
| `ModTerrainColliders` | `"off"` | Colliders that mods add to the ground, such as Parallax Continued's rocks and trees. `off` turns them off for every player while connected: a player without the mod has no rock there, so a crash against it would destroy a vessel that, for everyone else, hit nothing. Vessels then pass through such rocks. Set `on` only when every player must install the same mod (it is in your mod pack) with the same collision settings |
| `Public` / `PublicAddress` / `PublicPort` | `false` / *(empty)* / `0` | Show the server in the public server list ([section 5](#5-letting-players-in)) |
| `UpdateCheck` | `true` | Ask GitHub every 6 hours whether a newer release is out |
| `AllowUpgrade` | `false` | Let the web admin page install a release ([section 10](#10-updates)) |
| `AntiExploit` | `auto` | `auto` (on when listed publicly), `on` or `off`: refuse vessels with parts the server's part list lacks, research only with the science paid, report impossible position jumps to you (never an automatic kick) |
| `Diagnostics` / `DiagnosticsDays` / `DiagnosticsMaxMB` | `false` / `30` / `512` | Keep diagnostics players chose to send. Games send them only to SpaceODY's official servers (signed list), so this is for the official demo server; on any other server nothing arrives. Kept per player under a hashed ID in `diagnostics/`, at most 30 days, never in backups; players can delete theirs from the game, and Forget player deletes them too. See [PRIVACY.md](../PRIVACY.md#optional-diagnostics-official-server-only) |
| `VesselCollisions` | `true` | Ships other players are flying are solid. `false`: players fly through each other's flown ships (no bumps, and never the short input lag of sharing physics after a bump); empty and parked (base-anchored) ships stay solid, and docking ports still dock |

**The reference install.** The first player who ever joins sets the standard: KSP version, DLC and part set. Others
must match. If you change the server's mods, run `reset-reference` and have the player with the new set join first.

**Limits against spam.** Every new vessel is checked on the server however it appears (VAB, SPH, the space center's
launch-site dialog, staging, undocking). A refused launch is recovered in the player's game and they are told why, for
example "You have 25 of 25 vessels: recover or terminate one to launch"; the game checks before launching too. Docking
may grow a station past the per-vessel limit. Limit hits and anti-exploit reports are on the Status page and in `limits`.

## 7. The web admin page

Open **http://127.0.0.1:7655/** on the server machine.

- **Password:** on first start it is `admin`. When you sign in with it, the page suggests your own (you can skip
  that). Change it any time on the Settings tab, with the console command `admin-password <new>` (8 characters or
  more), or by putting a new one in `AdminPassword` and restarting. If the page is opened to other machines while the
  password is still `admin`, a banner says so until you dismiss it. **Set your own before you do that.**
- **Tabs:** status and health counters; players (online and past; kick, ban, unban, move into or out of a nation, forget); nations
  (rename, colour, merge, unlock, delete) and the space-race board; vessels and permissions (edit, reset, remove, restore removed vessels); backups; settings
  (every `config.json` setting, applied at once unless marked *restart*); game rules; the required mods; a console that
  runs the same commands as the server console; the live log.
- **Game rules:** KSP's new-game difficulty screen for the whole universe: a preset (Easy, Normal, Moderate, Hard),
  starting funds, science and reputation, rewards and penalties, crew respawn, re-entry heating, CommNet, G-force and
  pressure limits, part upgrades and the other advanced settings, then every setting your mods add. Players get them
  when they enter and whenever you save, and cannot change them in their game. Preset defaults and mod settings appear
  once a player has joined (their game reports them).
- **Safe to stream:** addresses (player IPs, ban ranges, the page's own address, the join password) are dotted out
  everywhere, including the log and console, until you press *Show*, and they hide again on their own.
- **Wallpaper:** the page sits over a NASA photo (public domain, credited in the corner); each release adds one. Pick
  another on the Wallpaper tab, or upload your own JPEG, PNG or WebP (up to 5 MB, at least 640 x 360).
- **Report an issue:** the sidebar button saves a diagnostics zip (version, OS, a settings summary and the recent log,
  with player names, addresses, host names, paths and passwords removed) to `<data>/reports`, offers it for download
  and opens GitHub's bug form.

**Bans.** Choose what a ban blocks, in any mix:

- **Identity** (the default): the name and the player's identity key, so a new name does not help.
- **IP address or range** (`203.0.113.7`, `203.0.113.0/24`, IPv6 too). Players who come in through a tunnel such as
  playit.gg all arrive from the tunnel's address on your machine, so the page refuses IP bans on it and warns when an
  address is local or shared. Conjunction cannot see a player's real address through playit.gg.
- **Machine:** the player's game sends a hash of its device ID, and the server hashes it again with its own random
  salt, so the value means nothing on another server. A determined player can fake it: it is a deterrent, not proof.

Each ban has a reason (shown to the player) and runs until lifted or for 1 hour to 30 days. Every ban, kick and lift is
kept in the ban history with who did it.

**From another computer.** The page is plain HTTP and listens only on the server itself by default. Reach it one of
these ways, and never any other:

- **SSH tunnel** (nothing to change on the server): `ssh -L 7655:127.0.0.1:7655 <you>@<server>`, then open
  http://localhost:7655/ on your own PC.
- **Tailscale or a private LAN:** set `AdminBind` to the server's address on that network (for example its
  `100.x.y.z` Tailscale address) and restart. To use a name instead, add it to `AdminHosts`.

**Never** bind it to a public address, port-forward 7655, or point a playit.gg tunnel at it.

![The web admin page: Status](img/admin-status.jpg)
*On your first sign-in the page explains what your server keeps about players.*

![The first sign-in notice about players' data](img/admin-privacy.jpg)

## 8. Console commands

Type these in the server console, in the web admin Console tab, or append them to `<data>/commands.txt` (output goes to
`<data>/command-output.txt`).

| Command | Does |
|---|---|
| `players` | Who is online, their scene and ping |
| `vessels` | List vessels |
| `remove <n>` | Remove a vessel (restorable from the web admin page) |
| `clone <n>` / `nudge <n>` | Copy a vessel, or move it slightly (repairs) |
| `wipe-vessels` | Remove every vessel |
| `nation <player> <nation>` / `nation-leave <player>` | Move a player to a nation / take them out of theirs |
| `nation-rename <old> > <new>` | Rename a nation; members, ships, permissions and firsts follow |
| `nation-color <nation> #rrggbb` | Change a nation's colour |
| `nation-merge <from> > <into>` | Merge two nations: members, ships and firsts move over; the target keeps its funds, research is combined |
| `nation-delete <nation>` | Delete a nation: members have none until they found or join one; its progress is lost |
| `nation-unlock <nation>` | Open a nation its founder locked with a password (the password itself is stored only as a hash) |
| `kerbals` | List astronauts and their owners |
| `limits` | The limits in force, hits since start and the latest refusals, debris cleanups and anti-exploit reports |
| `race-reset` | Clear the space-race board and reset every nation's progress |
| `backup` | Make a backup now |
| `repairs` | How many universe differences were found and repaired |
| `reset-reference` | Forget the reference install |
| `kick <player> [reason]` | Disconnect a player for `KickMinutes` |
| `mute <player> [minutes] [reason]` / `unmute <player>` | Stop a player's chat; the player is told why and for how long. No minutes = until unmuted. Mutes are in memory: a restart lifts them |
| `notice <text>` | Tell every player online something (a restart, maintenance): it appears in their KSP message app and on screen. Up to 180 characters; players who join later do not get it |
| `chat` | The last 100 chat lines (Global and each nation) and current mutes. Kept in memory only, never written to disk |
| `ban <player> [reason]` / `unban <player or ban id>` | Ban a player (by name and identity key) / lift a ban or kick. IP and machine bans are on the web admin page |
| `identities` | The server's fingerprint and every player's key |
| `rename <player> <new name>` | Rename a player everywhere: vessels, grants, astronauts, nation, race board, bans |
| `release <player>` | Free an account whose owner lost their key. The **next player to join with that name takes it**, with its vessels and astronauts: use it only when you know who that will be |
| `bans` | List bans and kicks |
| `admin-password <new>` | Set the web admin password (not available from the web console) |
| `collisions [on\|off]` | Show or set `VesselCollisions` for every player at once |
| `stop` | Save and shut down |

## 9. Mods and the modpack

Mod support is best effort. Stock KSP is always tested first, and a mod that works today is not guaranteed to keep
working. See *What to expect* in the [README](../README.md#what-to-expect).

**Required mods (`<data>/modpack.ckan`).** The server tells each player's launcher which mods they need. Without this
file it requires stock KSP 1.12.5 plus Conjunction (same version as the server), Harmony and ModuleManager. To require
mods, either:

- pick them on the web admin page's **Mods** tab (search CKAN's public list, choose a version or "newest that fits",
  then *Publish list*); or
- set up your own KSP with CKAN, use CKAN's *Export modpack*, and save the file as `<data>/modpack.ckan` (a CKAN
  metapackage: each mod's CKAN identifier and exact version).

The server only publishes the list; it never hosts mod files. Players' launchers install the listed mods from each
author's own download site ([how mod sync works](launcher.md#how-mod-sync-works)). The server refuses to start if the
file is broken or names a blocked mod. Once a list is published, it decides the part check: the launcher makes every
player's `GameData` match it. Without one, the first player to join is the reference install (`PartsCheck`,
[section 6](#6-configuration)).

The Mods tab refuses blocked mods and mods that need one, labels look-only mods that players usually add themselves,
and warns about mods not yet verified with Conjunction.

**Expansions.** Making History and Breaking Ground may not be shared, so the launcher never installs them. The Mods tab
has a switch for each: a required expansion goes into `modpack.ckan` as a dependency (`MakingHistory-DLC`,
`BreakingGround-DLC`), and the server refuses players who do not have it. Having an expansion the server does not
require is fine.

**Blocked mods** (known not to work with Conjunction; no override): Principia, FMRS, KRASH, KSP Recall, KSP1 Retooled,
LunaMultiplayer, DarkMultiPlayer, PhysicsRangeExtender, Kerbalism, Kerbal Construction Time, RP-1, BDArmory,
VesselMover, HyperEdit, KAS, KIS. A mod leaves the list in the release that supports it.

Physics mods are needed by every player: the Mods tab labels them *Needed by every player*. Kerbal Joint Reinforcement
(`KerbalJointReinforcementContinued`, 3.9.0.0) is the first: list it and every player's launcher installs it; a player
who has it cannot join a server that does not list it. Its settings need no attention: Conjunction holds them at the mod's
shipped values on every player's PC while connected.

FreeIVA (`FreeIva`, 0.2.20.2) is labeled *Player's choice*: players add it for themselves and you do not need to list
it. The exception is a server that uses B9PartSwitch: with B9PartSwitch, FreeIVA gives stock fuel tanks a crew-tube
variant (less fuel, other mass), so list FreeIVA there and every player gets it; a player who has it cannot join a
B9PartSwitch server that does not list it.

**Look-only mods (visual and sound) are each player's own choice.** Players add them in the launcher's *Personal mods*;
other players and the server do not need them. The Mods tab says which ones Conjunction has tested this way and on
which version, for example *Tested on 0.11.1: works client-side; not every player needs it* for Waterfall. You can still
list one in your modpack: the launcher then installs it for every player, but nobody needs it to play with the others.
A version newer than the tested one is marked *Untested*.

Tested client-side so far: Waterfall 0.11.1, Stock Waterfall Effects 0.8.0, Firefly 1.0.6, Rocket Sound Enhancement
0.9.13 with its default sound pack 1.3.1. This list comes from SpaceODY's signed compatibility file
([official/README.md](../official/README.md#mod-compatibility-data)), so it can grow without a new server.

**Ground colliders added by mods** (Parallax Continued's rocks and trees, for example) are turned off for every player
while connected: a player without the mod has no rock there, so a crash against it would destroy a vessel that, for
everyone else, hit nothing. Set `ModTerrainColliders` to `on` only when every player must install the same mod with
the same collision settings.

## 10. Updates

1. Update when a release comes out. From 0.13.1-b on, players join only a server of the exact same release
   ([compatibility](compatibility.md)); their launchers update themselves, so a server left behind is one nobody can join.
2. Either let the web admin install the release (About, when `AllowUpgrade` is on: it downloads, checks SpaceODY's signature on the release and the file's SHA-256 hash,
   tests the new build on a copy of your data, makes a copy, swaps the program file and restarts; you type the admin
   password first). The new version runs on trial: if it cannot start, or stops within a minute, the next start puts
   the previous file back by itself. Under systemd it exits with code 75 to be started again, so use `Restart=always`
   or `on-failure` in the unit. Or by hand: `stop`
   (or `sudo systemctl stop conjunction`), replace `ConjunctionServer(.exe)` and start it again. The data folder
   (`data/servers/main` next to the program) is never part of the download.
3. On its first start a new version copies the data folder to `<data>/upgrade-backups/<time>-<old>-to-<new>/` before it
   changes anything (the newest 3 copies are kept). If the release changed the data format it then upgrades the folder.
4. Going back: an older version runs on the same folder only while the data format is the same; on newer data it refuses to
   start and names the copy to restore. The web admin's Roll back puts that copy back for you when the format changed.
   New `config.json` settings are added with their defaults; settings an older version does not know are kept (from 0.12.0).


## 11. Backups and restoring

- While anyone is in the universe, the server writes a backup every `BackupMinutes` to `<data>/backups/<time>/`
  (`universe.json`, `config.json`, `server-identity.key`, `vessels/`) and keeps the newest `BackupKeep`. `backup` makes one now.
- Vessel changes are written to disk every few seconds, so a crash or power cut loses at most a few seconds of play.
- Also back up the whole data folder yourself now and then (copy it while the server is stopped), especially before
  updates. Automatic backups do not include `bans.json`.

**To restore:**

1. Stop the server.
2. Move the current `data` folder aside (for example to `data-old`).
3. Copy the backup folder you want to a new `data` folder, and copy `bans.json` from `data-old` into it.
4. Start the server.

Players who reconnect after a restore have their game brought in line with the restored universe. Their own clocks
never go backwards, so a restored universe can be behind some players in time.
