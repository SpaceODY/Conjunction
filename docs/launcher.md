# The launcher and mods

*For players. Describes the Conjunction launcher 0.12.x on Windows. First time? [Getting started](getting-started.md)
walks through it with screenshots; this page is the reference.*

- [Installing and removing](#installing-and-removing)
- [The server list](#the-server-list)
- [The join check](#the-join-check)
- [Updates](#updates)
- [How mod sync works](#how-mod-sync-works)
- [Switching servers and the caches](#switching-servers-and-the-caches)
- [Expansions](#expansions)
- [Mods with their own rules](#mods-with-their-own-rules)
- [Personal mods](#personal-mods)

---

## Installing and removing

> **Use a KSP install that is only for Conjunction.** Conjunction replaces core parts of the game (time, saves, who runs
> the physics, the main menu), and the server decides which mods that install holds. Never use a KSP you play
> single-player saves on.

`ConjunctionLauncher.exe` is one self-contained program with Conjunction inside it. It runs on Windows 10 and 11 with
nothing else to install. It is not code-signed yet, so Windows SmartScreen or an antivirus may warn about it on first
start.

On first start it shows a short privacy notice (the player summary from [PRIVACY.md](../PRIVACY.md)), then a setup:

1. **A KSP just for Conjunction.** Copy your whole KSP 1.12.5 folder (Steam: *Manage > Browse local files*) to a new
   folder, or install KSP 1.12.5 again from the KSP Store or GOG into a new folder.
2. **Choose that folder.** The launcher checks for `KSP_x64.exe` and version 1.12.5, and warns if the folder holds
   single-player saves or is Steam's own (Steam can update or verify it and undo changes). It never touches a KSP folder
   you did not choose.
3. **Install.** It puts Conjunction into that folder's `GameData`, with [Harmony](https://github.com/KSPModdingLibs/HarmonyKSP)
   and [ModuleManager](https://github.com/sarbian/ModuleManager) from CKAN's index. On every start it brings Conjunction
   up to date from the copy inside the launcher.
4. Optionally it installs itself for your Windows user (`%LOCALAPPDATA%\Programs\Conjunction`), with a Start menu entry
   and an entry under *Settings > Apps*.

*Change folder* (or *About and privacy > Change KSP folder*) runs the folder check again.

**Always start from the launcher.** KSP started any other way (the exe, Steam, a shortcut) shows *Please start KSP from
the Conjunction Launcher* and a Quit button. There is no single-player path in this install.

**Uninstalling.** *Settings > Apps > Conjunction launcher > Uninstall* removes the launcher and its Start menu and Apps
entries, nothing else. Your server list and settings (`%APPDATA%\Conjunction`) and your KSP folders stay until you
delete them yourself.

## The server list

- Type your **player name** at the top. It is how other players and the server know you.
- **Add Server:** a name for your list, the address your host gave you (`host:port`; port 7654 if left out), and the
  password if there is one. **Edit** and **Remove** change the list.
- Each row shows whether the server is up, its name, players online and your ping. It refreshes every 15 seconds, or
  with **Refresh**.
- **Click a server** for its details before you join: game mode, Conjunction version, its mods, and what you can build
  there (parts per vessel, vessels and parts per player, the server's part budget, launch rate, debris cleanup,
  anti-exploit, terrain detail). Hover a line for what it means. Older servers show "Not reported".
- **Official badge:** servers run by SpaceODY carry an **Official** badge. It comes from a list SpaceODY signs, matched by
  the server's identity key (which the game checks when you join), so a server that copies the name or address gets no
  badge. While SpaceODY runs a demo server, a card above the list shows it with its player count; **Show server** opens
  it in the Public tab. When no demo is running, the card is not shown.
- **Streamer-safe:** server addresses and your KSP folder path are hidden until you press **Show addresses**, and hidden
  again at every start. Editing a server does not show its address; leave the field empty to keep it.
- Your list and name are kept in `%APPDATA%\Conjunction\launcher.json`, outside the launcher and KSP folders, so updating
  either never loses them. Saved passwords are stored there and are never put on KSP's command line.

## The join check

**Join Server** (or a double-click) asks the server for its list of required mods and compares your `GameData` with it:

- **Green:** matches the server.
- **Amber** (a warning; you can *Start anyway*): a mod you have that is not on the server's list. If it adds parts, the
  server will refuse you.
- **Red** (stops the launch): wrong KSP version, a required mod missing or at another version, or a mod known not to
  work with Conjunction. When only required mods are missing or at another version, **Install mods** fetches them.

The check is short on purpose: "12 mods ready", one line counting mods not yet tested with Conjunction (most work fine;
the host chose them), and a line of its own only for a real problem. **Show all** lists every mod.

When everything matches, KSP starts. Its main menu shows the server's name, players online and your ping, then
**Enter Universe**. To change server, go back to the launcher.

## Updates

When a newer Conjunction release is out, the launcher shows **Update to <version>** under its name. It downloads the new
launcher from GitHub, checks SpaceODY's signature on the release and the file's SHA-256 hash, and restarts; the new launcher then updates Conjunction in your KSP.

We recommend always staying on the newest version. The launcher and the Conjunction mod are a pair: the mod in your KSP
is brought up to the launcher's version every time the launcher starts and every time you join a server (if KSP was
open when the launcher started, it catches up on your next join).

- A beta launcher is offered betas too; an official one only official releases.
- An older launcher never replaces a newer Conjunction in KSP (`GameData/Conjunction/install.json` records what is
  installed).
- An update removes files the new release no longer has, but never `PluginData`.

## How mod sync works

**Mod sync is powered by [CKAN](https://github.com/KSP-CKAN/CKAN)'s open mod index.** Every mod's name, version,
dependencies, download address and checksum come from the CKAN team and the volunteers who keep
[CKAN-meta](https://github.com/KSP-CKAN/CKAN-meta) up to date. You do not need CKAN installed. The launcher shows each
mod's authors as CKAN lists them. Mods belong to their authors: please support them.

Every mod the launcher installs comes from one of two places, shown on every download screen:

- **CKAN's index:** downloaded from the mod's own site and checked against the checksum CKAN publishes.
- **Files you imported yourself** (*Personal mods > Import*).

**Servers and other players never send files, links or install paths.** A server sends only mod names and versions.

1. The launcher downloads CKAN's public mod list and looks each name up there. It works out dependencies, picks the
   versions made for KSP 1.12.5 (or the exact version the server pins), and checks for conflicts.
2. It tells you how many mods it would install, how big they are and which sites they come from. **Show all** lists each
   one with its version, site, size and license. Nothing is downloaded until you press **Download and install**.
3. Each mod comes from the download link in its CKAN entry: the author's own release on GitHub, SpaceDock or similar.
   The launcher re-hosts nothing. A file that does not match CKAN's size and SHA-256 checksum is thrown away.
4. Files are unpacked following the mod's CKAN install rules, and only into `GameData`. A mod that would install
   anywhere else, overwrite KSP's own files, or overwrite a file the launcher did not install is refused, with a note
   to install it by hand.
5. It installs everything or nothing. Replaced versions are set aside and put back if anything fails.
6. What it installed is listed in `ConjunctionLauncher/installed.json` next to `KSP_x64.exe`. It only ever updates or
   removes those files. Mods you installed yourself, or with CKAN, are never touched: if one is at the wrong version,
   the launcher tells you which folder to delete.

Conjunction itself is not in CKAN: it comes with the launcher.

## Switching servers and the caches

When you join a server that needs a different set of mods, the launcher takes out the mods it installed for the previous
server that this one does not use, and puts in the ones this server needs. Two caches make switching back quick:

- **Downloads** are kept in `%LOCALAPPDATA%\Conjunction\cache\downloads`, named by their checksum and checked again
  before every use, so a mod is downloaded once whichever server or KSP folder needs it.
- **ModuleManager's cache** is saved for each exact set of mods and put back when that set returns, so KSP skips the
  slow first-load patching. ModuleManager still checks its own checksum and rebuilds if anything differs.

The cache keeps the most recently used 4 GB of downloads and 24 mod sets. **Clear download cache** empties it; your
installed mods stay. CKAN's mod list is cached in `ConjunctionLauncher/` in your KSP folder.

## Expansions

Making History and Breaking Ground are paid DLC and may not be redistributed, so the launcher never downloads, uploads
or shares them. A server that needs one says so on its row ("Needs Breaking Ground"), and Join stays blocked until your
Conjunction KSP has it.

**Import DLC** asks for `KSP_x64.exe` in the KSP you normally play (Steam, GOG or the KSP Store, version 1.12), only
reads that folder, and copies just its official `GameData/SquadExpansion/MakingHistory` and `Serenity` folders into your
Conjunction KSP. It never overwrites or removes an expansion that is already there.

## Mods with their own rules

**Physics mods are the server's.** Kerbal Joint Reinforcement (KJR Continued, 3.9.0.0) changes how parts are joined, and
near other players one PC simulates everyone's ships. So a server that uses it installs it for every player, and a
player who has it cannot join a server that does not. While you are connected, Conjunction keeps KJR's settings at the
values the mod ships with, so a rocket is as stiff on a friend's PC as on yours.

**FreeIVA is your own choice.** FreeIVA (0.2.20.2) only changes the view inside your own ships, so add it yourself;
other players do not need it. The usual rules still apply: you can only move or send on EVA your own kerbals (or another
player's, if you may fly their ship). One exception: with B9PartSwitch installed, FreeIVA gives stock fuel tanks a
crew-tube variant, so on a server that uses B9PartSwitch it must be on the server's list for everyone. The launcher
tells you.

## Personal mods

Visual and sound mods (Scatterer, EVE, Distant Object, Deferred, TUFX, Waterfall, Rocket Sound Enhancement and the like)
are yours, not the server's.

- **Personal mods** in the launcher suggests popular visual mods and searches all of CKAN. What you add stays installed
  on every server; switching servers never removes it.
- Config files you change (quality settings, profiles) are never overwritten. An update keeps your copy, and removing a
  mod keeps it in `ConjunctionLauncher/tweaks/`, so adding the mod again puts it back.
- Mods you already have, such as paid or Patreon packs, come in through **Import folder** or **Import zip**. The launcher
  copies only mod folders from your own files into `GameData` (never `Squad` or `SquadExpansion`), never over a folder
  you installed by hand, and never downloads, uploads or shares them.
- The launcher does not decide what a server allows: each server checks your mods when you join. See the
  [Player Guide](player-guide.md#1-install) for how untested mods are labelled.

Engine-effect mods such as Waterfall draw other players' plumes too, because Conjunction sends each engine's throttle
rather than its effects. With Firefly, other players' ships also show re-entry effects.
