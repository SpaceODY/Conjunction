# Player Guide

*Describes Conjunction 0.12.x. Items marked **Planned** or **In testing** are not in the current build;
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
- [10. Content from other players](#10-content-from-other-players)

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
wrong password; server full; kicked or banned; or the server's identity changed (see *Your identity*).

If your connection drops, you stay in flight. Conjunction reconnects by itself and repairs any differences.

> **In testing:** a redesigned window with tabs (Players, Mods, Log, Options) and a toolbar button. F8 still opens
> it. Nations, the online roster and the space race move to the Administration building (see [5. Nations](#5-nations)).

## 4. Your identity

The first time you start Conjunction it creates your **identity**: a key pair. It is who you are on every server. Your
player name is only a label: servers know you by your key, so nobody else can join as you, a ban follows you whatever
name you pick, and you can change your name (pick a new one in the Name box; if it is free on that server, your vessels,
astronauts and nation membership move with you).

- **Where it lives:** in your user profile, outside any KSP install, so reinstalling or copying KSP never loses it:
  - Windows: `%APPDATA%\Conjunction\identity.cjid`
  - Linux: `~/.config/conjunction/identity.cjid`
  - macOS: `~/Library/Application Support/Conjunction/identity.cjid`
- **Your identity panel:** the **Options** tab of the Conjunction window, under *Your identity*, has **Export**, **Import** and
  **Open folder**. The game never shows your key or where the file is, only a shortened fingerprint, so it is safe to
  stream or share screenshots of the window. Nothing about your identity is written to `KSP.log` beyond that.
- **Back it up.** The first time, Conjunction reminds you. *Export* writes a copy into the `exports` folder beside your
  identity (press *Open folder*); type an export password first to protect the copy with it. Copy the export somewhere
  safe. If you lose the key, servers you played on cannot give your account back to you, except by the host releasing
  your name.
- **Moving to a new PC:** export on the old one. On the new one press *Open import folder*, put the file there (only
  that one), type its password if it has one, and press *Import*. The identity you had there is kept beside it as
  `identity-replaced-...`. Then delete the file from the `import` folder.

> **Never share this file. Anyone with it can play as you.** Nobody needs it to help you: not a server owner, not
> someone claiming to be a Conjunction developer.

**Nothing secret is sent to a server.** When you join, the server sends a fresh challenge and your game answers with a
signature that only works for that server and that connection. A server, or anyone watching the network, cannot reuse
it to join somewhere else as you. The server password is proved the same way and never sent.

**Server identity.** Servers have a key too. The first time you join a server, Conjunction remembers its fingerprint
(shown in the window once connected). If a later connection to the same address shows a different key, Conjunction
refuses to log you in and says so: someone may be in between. If the host tells you they reinstalled the server, press
**Forget server key** and connect again.

All traffic between you and the server is **encrypted**.

## 5. Nations

On your first join you either **found a nation** (name and colour) or **join an existing one**. You cannot change
nation yourself afterwards; only the server owner can move you.

The choice pops up the first time you reach the Space Center without a nation (*Later* puts it off). Your nation,
everyone online and the space-race board are in the **Administration building**, in the panel on the right of the
strategy screen; when you select a strategy its details take that place, and the *Multiplayer* tab under it brings the
panel back.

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
- **Sync** (the button beside KSP's time-warp arrows; in flight right of the clock) jumps your clock forward to another player's time. Their ghosts become real for you.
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
- **Recover** and **Terminate** have their own setting: *Only me*, *My nation* or *Anyone*. Defaults: Recover = My nation
  (a nation-mate can recover your landed ship), Terminate = Only me.
- To change them, right-click the vessel's command part in flight (group *Vessel access*) or right-click its row in the
  Tracking Station. Only the owner can change them; everyone else sees the current values there.
- The server enforces these, not your game.
- A hidden vessel can still be found by flying within physics range of it, and physical acts like ramming or grabbing
  it with the Klaw are never blocked.
- Astronauts belong to the player who hired them and follow the same rules on EVA.

## 9. Reporting a problem

The quickest way: press **Esc** in flight or at the Space Center and choose **Report an Issue...**. Conjunction saves a
diagnostics zip (names, addresses, paths and passwords removed) and opens a prefilled GitHub bug form; you attach the
zip and press Submit. Nothing is sent by itself.

Or open an issue with the [issue templates](https://github.com/SpaceODY/Conjunction/issues/new/choose):

- **Bug report:** what happened, how to make it happen, your Conjunction version (shown in the Conjunction window),
  your other mods, and your `KSP.log` (in the KSP folder; lines with `[Conjunction]` matter most).
- **Mod support request:** the mod, its version and link, and what goes wrong in multiplayer.

Before you attach a log, open it and check it: `KSP.log` can contain your Windows user name in file paths, which you
may want to replace. **Never attach your identity key (`identity.cjid`).**

Found a security problem? Report it with the [private report form](https://github.com/SpaceODY/Conjunction/security/advisories/new), not in a public issue.

## 10. Content from other players

Server names, player names, nation names, vessel names and chat are all written by other people.

- **Nobody moderates it.** SpaceODY does not review or moderate server names, the public server list, names or
  chat, and cannot remove what someone says on a server it does not run. You see this content at your own risk.
- **The word filter only hides words.** Conjunction marks common swear words with an offline list and your game hides
  them (chat and server names). It is on by default, you can turn it off, and it misses plenty.
- **Each person is responsible for what they post,** and each host for their own server and its rules. Hosts can
  kick and ban players.
- If someone on a server bothers you, mute them (click their name in the chat), leave the server and tell its host.
  Server admins can mute and kick. To report a server on the public server
  list that breaks the law, use the [private report form](https://github.com/SpaceODY/Conjunction/security/advisories/new).

**Chat.** Press **`** (or **Chat** on the Players tab). **Global** is everyone on the server, **Nation** your nation's
members. The first time, a notice explains that chat is not moderated. **Options** in the chat window: hide swear
words (on by default), show new messages on screen while the chat is closed, and the players you muted. Chat is not
saved by your game or by the server.

