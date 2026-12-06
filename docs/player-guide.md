# Player Guide

*Describes Conjunction 0.10.x. Items marked **Planned** or **In testing** are not in the current build;
see [status.md](status.md).*

> **Beta.** Conjunction is pre-release. Expect changes between versions, and a server's universe may need to be reset
> when you update.

**New here?** [Getting started](getting-started.md) walks you through your first launch with screenshots.

**Privacy:** see [PRIVACY.md](../PRIVACY.md) for what a server and other players see about you.

- [1. Install](#1-install)
- [2. Start the game](#2-start-the-game)
- [3. Join a server](#3-join-a-server)
- [4. Your identity](#4-your-identity)
- [5. Nations](#5-nations)
- [6. Time, ghosts and Sync](#6-time-ghosts-and-sync)
- [7. Flying near other players](#7-flying-near-other-players)
- [8. Permissions](#8-permissions)
- [9. Reporting a problem](#9-reporting-a-problem)

---

## 1. Install

**Use a fresh KSP install that is only for Conjunction.** Conjunction replaces core parts of the game (time, saves,
who runs the physics), so never add it to a KSP you play single-player saves on.

1. Copy a clean **KSP 1.12.5** folder somewhere new, for example `KSP-Conjunction`. Owning the DLC (Making History,
   Breaking Ground) is fine; the server decides which DLC everyone needs.
2. Into that copy's `GameData` folder, add:
   - `000_Harmony` ([HarmonyKSP](https://github.com/KSPModdingLibs/HarmonyKSP))
   - `ModuleManager.x.y.z.dll` ([ModuleManager](https://github.com/sarbian/ModuleManager))
   - `Conjunction` (from a Conjunction release)
3. Add only the mods the server uses. Every player must have the same gameplay mods as the server, or the server
   refuses the connection and says why.

> **Planned:** there are no release downloads yet. Until the first release, Conjunction has to be built from source
> ([building.md](dev/building.md)).

> **In testing: the Conjunction launcher.** A small program that lists your servers, checks your mods against the
> server's list, can install missing mods through [CKAN](https://github.com/KSP-CKAN/CKAN), and then starts KSP for
> you. Once it ships, it becomes the way to start Conjunction. [Getting started](getting-started.md) shows it step by
> step.

## 2. Start the game

Start KSP from your Conjunction copy. If Harmony or ModuleManager is missing, Conjunction says which one and does not
connect.

> **In testing:** with the launcher, KSP started any other way (the plain exe, Steam) shows *Please start KSP from
> the Conjunction launcher*. The main menu's *Start Game* becomes **Enter Universe**, which joins the server you
> picked in the launcher.

## 3. Join a server

1. At the main menu press **F8** to open the Conjunction window.
2. Type the server address (the host gives you this; it may be a name, an IP address, or a playit.gg address), the
   port (default **7654**), your player name, and the server password if it has one.
3. Press **Connect**. The window shows your ping, the other players, and a feed of events.
4. Press **Enter universe**. The server's universe loads in place of a local save. There are no local saves in
   Conjunction.

If the server refuses you, the window says why: different Conjunction version, KSP version, DLC or parts; name taken;
wrong password; server full; or kicked or banned.

If your connection drops, you stay in flight. Conjunction reconnects by itself and repairs any differences.

> **In testing:** a redesigned window with tabs (Players, Vessel, Nation, Race, Mods, Log, Options) and a toolbar
> button. F8 still opens it.

## 4. Your identity

The first time you start Conjunction it creates a random **identity secret** for you. It proves to a server that your
player name belongs to you, so nobody else can join under your name, and a ban follows the identity, not only the name.

- **Where it lives:** `GameData/Conjunction/PluginData/settings.cfg`, the `secret` line. The same file keeps the last
  server address, your name and the server password you typed.
- **Back it up.** Copy `settings.cfg` somewhere safe. If you lose it, servers you played on will refuse your old name
  (*name in use*). Copying it into a new Conjunction install keeps your identity.
- **Never share it.** Never post `settings.cfg`, never paste the secret anywhere, and never send it to anyone,
  including a server owner or someone claiming to be a Conjunction developer. Nobody needs it to help you.
  Anyone who has it can play as you.

> **Planned: identity key pair.** The secret will be replaced by a key pair. The private key stays on your PC, and
> servers only keep your public key. When this lands, this section will give the new file location and how to move an
> existing identity over.

## 5. Nations

On your first join you either **found a nation** (name and colour) or **join an existing one**. You cannot change
nation yourself afterwards; only the server owner can move you.

- **Progress is per nation.** Funds, science, reputation and the tech tree are shared by everyone in your nation.
  Research a node and your nation-mates have it too.
- **Space-race board:** milestones such as first orbit or first Mun landing are credited to the first nation to reach
  them, and everyone sees a feed line.
- Vessels and orbit lines are coloured by nation.

## 6. Time, ghosts and Sync

Everyone has their **own clock** and may time-warp whenever they like. **Time only moves forward**; nobody is ever
pulled back.

- A vessel flown by someone at a different time, or changed in your future, is a **ghost**. It is drawn and labelled
  with the time gap, but it has no collisions, and you cannot dock with it, board it or switch to it.
- **Sync** (in the players list) jumps your clock forward to another player's time. Their ghosts become real for you.
  Sync advances your own flights too, so check your manoeuvre nodes first.
- Players within about **2 minutes** of each other are kept in sync automatically.
- A ghost moving under physics (in atmosphere, sub-orbital, rolling on the ground) cannot be shown at your time, so you
  see it only after you sync.

> **Planned:** a warning when Sync would skip one of your manoeuvre nodes or SOI changes, and group warp
> ("warp with me").

## 7. Flying near other players

Within about 2.5 km of another player you share a physics bubble. The fastest PC in the bubble runs the physics for
everyone in it; the others send their controls and see the result. You will notice:

- Docking, bumping, formation flight, EVA onto another ship and crew transfer all work.
- If someone else's PC is simulating, your controls reach your ship after a short round trip (usually tens of
  milliseconds).
- A ship parked on the ground that nobody is flying is held in place, so it never creeps.

**Revert Flight is replaced by Restart Flight** (Esc menu). Reverting would rewind the shared clock; Restart removes the
current launch and what it dropped, and puts a fresh copy on the pad or back in the VAB/SPH.

## 8. Permissions

Every vessel has an owner and a nation. Access levels, each including the ones before it:

| Level | Lets you |
|---|---|
| Hidden | Nothing: not in the tracking station or map |
| Track | See it, list it, target it |
| Interact | Dock, board, transfer crew and resources |
| Fly | Switch to it and control it |
| Manage | Rename, recover or terminate, change permissions |

- The default is **your nation: Fly**, **everyone else: Track**.
- While flying a vessel you own, the Conjunction window lets you change its level for your nation and for everyone.
- The server enforces these, not your game.
- A hidden vessel can still be found by flying within physics range of it, and physical acts like ramming or grabbing
  it with the Klaw are never blocked.
- Astronauts belong to the player who hired them and follow the same rules on EVA.

## 9. Reporting a problem

Open an issue with the [issue templates](https://github.com/SpaceODY/Conjunction/issues/new/choose):

- **Bug report:** what happened, how to make it happen, your Conjunction version (shown in the Conjunction window),
  your other mods, and your `KSP.log` (in the KSP folder; lines with `[Conjunction]` matter most).
- **Mod support request:** the mod, its version and link, and what goes wrong in multiplayer.

Before you attach a log, open it and check it: `KSP.log` can contain your Windows user name in file paths, which you
may want to replace. **Never attach `settings.cfg`.**

Found a security problem? Open an issue that only says *security*, without details, and you will be contacted.
