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

The **Conjunction launcher** does the install: point it at a clean copy of **KSP 1.12.5** and it adds Conjunction,
[Harmony](https://github.com/KSPModdingLibs/HarmonyKSP) and [ModuleManager](https://github.com/sarbian/ModuleManager),
and later the mods each server needs. Owning the DLC (Making History, Breaking Ground) is fine; the server decides
which DLC everyone needs. [Getting started](getting-started.md) shows each step, and
[The launcher and mods](launcher.md) explains what it does and where mods come from.

Every player must have the same gameplay mods as the server, or the server refuses the connection and says why.

**Your own look-only mods.** Visual and sound mods (plumes, clouds, re-entry effects, engine sounds) are yours to add in
the launcher's *Personal mods*, on any server; other players do not need them. The quick list there shows mods
Conjunction knows are look-only, and *Tested client-side on X* for the ones tested in multiplayer. If CKAN offers a newer
version than the tested one, you see *Untested with that version; verified working on X* and can install X instead.
Anything not on the list gets a warning first: a mod that changes parts, vessels or physics can be refused by a server,
and if your vessel uses its parts the server says which of your mods they come from. Ground colliders that mods add
(Parallax rocks and trees) are turned off while you are connected, unless the server says every player has the same mod.

## 2. Start the game

Start Conjunction from the **Conjunction launcher**: pick a server, let it check your mods, and it starts KSP for you
([Getting started](getting-started.md) shows each step). If Harmony or ModuleManager is missing, Conjunction says which
one and does not connect. KSP started any other way (the plain exe, Steam) shows *Please start KSP from the Conjunction
launcher*.

![The Conjunction main menu: server name, players online and ping under the KSP logo, then Enter Universe](img/ingame-main-menu.jpg)
*The main menu. The server's address is never shown, only its name.*

The main menu has no Conjunction panel. Under the KSP logo you see the server you picked: its **name**, **players
online / maximum** and your **ping**. The buttons below it:

- **Enter Universe** (in place of *Start Game*): joins that server and loads its universe at the Space Center.
- **Settings** and **Credits**: KSP's own.
- **Return to Launcher** (in place of *Quit*): closes KSP; the launcher comes back so you can pick another server.

The store and community buttons of the stock menu are hidden.

## 3. Join a server

1. In the launcher, pick the server and press **Join server**; when your mods match, press **Start KSP**.
2. At the main menu press **Enter Universe**. The server's universe loads in place of a local save. There are no
   local saves in Conjunction.

If the server refuses you, Conjunction says why in a popup: different Conjunction version, KSP version, DLC or parts;
name taken; wrong password; server full; kicked or banned; or the server's identity changed (see *Your identity*).

If your connection drops, you stay in flight. Conjunction reconnects by itself and repairs any differences.

### Where things are

Conjunction puts most of what it adds into KSP's own screens:

| What | Where |
|---|---|
| Your nation (choose, manage) | **Nation** tab of the Conjunction window, any game mode and scene ([5. Nations](#5-nations)) |
| Players online, space race (career) | **Administration building** ([5. Nations](#5-nations)) |
| Sync to another player's time | The **Sync** button beside the time-warp control ([6. Time, ghosts and Sync](#6-time-ghosts-and-sync)) |
| Who may recover, terminate or fly a vessel | Right-click the vessel ([8. Permissions](#8-permissions)) |
| Space-race firsts, nation news, server notices | KSP's **message app** (the envelope on the toolbar) |
| Chat | The **`** key ([10. Content from other players](#10-content-from-other-players)) |
| Report an issue | **Esc** menu → *Report an Issue...* ([9. Reporting a problem](#9-reporting-a-problem)) |

**The Conjunction window** (toolbar button or **F8**) holds what fits nowhere else:

- **Players:** everyone online with their nation, where they are (Space Center, flying, ...) and how far ahead or
  behind you they are in time, and the **Chat** button.
- **Mods:** whether Harmony and ModuleManager are present, and what this install has.
- **Log:** joins, leaves and syncs.
- **Options:** window size (on top of KSP's own UI scale), the status strip (ping, who simulates a close approach, a
  red banner if the connection drops), [your identity](#4-your-identity), **Privacy and your data**, and **Disconnect**.

![The Conjunction window's Players tab at the Space Center](img/ingame-window-players.jpg)
*The Players tab. Player2 is 1 hour ahead, so their changed vessels are ghosts until you Sync.*

The toolbar button's light shows the connection: green connected, amber connecting, red lost.

Also worth knowing:

- **The game never pauses.** Esc, the KSC menu, buildings and dialogs leave the clock running, as it does for everyone
  else on the server.
- **Nothing sensitive is on screen.** Server addresses, passwords and keys are never shown in game, so streaming or
  sharing a screenshot is safe.
- **Settings survive updates.** They live in `%APPDATA%\Conjunction\client` (Linux `~/.config/conjunction/client`,
  macOS `~/Library/Application Support/Conjunction/client`), not in KSP. The chat key can be changed in `chat.cfg` there.
- **Tracking Station filters:** a second row under the stock filter bar shows All, Mine, My nation, one button per
  nation and a Player menu, each with a count. The list is grouped by nation and player, and the map's orbits follow
  it. Vessels another player sees in a different time are tagged "(ghost)".
- **The KSP window** shows the Conjunction icon and title, so you can tell it apart from plain KSP. Nothing on disk
  changes.

### Privacy and your data

**Options → Privacy and your data** lists everything Conjunction keeps on this PC and in which folder (folder names
only, never your Windows user path, a key or a password), and how long issue reports are kept. **Delete my local
Conjunction data** removes your identity key, known server keys, settings, window layout and chat choices (and, if
you tick them, your identity backups and reports) after a confirmation. Without an exported backup a deleted identity
cannot be recovered. Servers keep their own copy of your account; see [PRIVACY.md](../PRIVACY.md).

![Options, Privacy and your data: what Conjunction keeps on this PC](img/ingame-privacy.jpg)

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

On your first join you either **found your own nation** (name, colour, and who can join: anyone, or only players with
your password) or **join an existing one**. Both are equal ways to play. You cannot change nation yourself afterwards; only the server owner can move you,
and a founder can remove members from their nation.

- **Founder controls**, any time from **Manage my nation...** on the **Nation** tab of the Conjunction window (toolbar
  button or **F8**; at the Space Center, in flight or in the Tracking Station) or in the Administration building: rename, change the colour,
  lock the nation with a password (only friends you give it to can join) or open it to everyone, remove members, and
  hand the nation to another member. Joining a locked nation asks
  for the password. The server keeps only a hash of it: nobody, the server owner included, can read it. Locking does not
  remove anyone already in.
- **Removing a member:** they keep their ships and astronauts and can found or join another nation, but not yours again
  until you let them back in (same window).

The choice pops up the first time you reach the Space Center without a nation (*Later* puts it off); after that,
**Choose your nation...** is on the **Nation** tab of the Conjunction window. That tab works in sandbox, science and career
and shows your nation, its founder, whether it is open or locked, its members and the other nations. In career the
same is also in the **Administration building** (sandbox and science have none): your nation,
everyone online and the space-race board, in the panel on the right of the
strategy screen; when you select a strategy its details take that place, and the *Multiplayer* tab under it brings the
panel back. Its three pages: **Nation** (members and your nation's firsts), **Players** (everyone online, their nation,
where they are and their time gap) and **Space race**.

![The nation choice popup at the Space Center](img/ingame-nation-choice.jpg)
*Choose your nation: join one (with its member count) or found one with a name and colour. Each asks you to confirm.*

![The Multiplayer panel in the Administration building](img/ingame-admin-panel.jpg)
*The Administration building's right-hand panel shows Conjunction's Nation, Players and Space race pages.*

- **Progress is per nation.** Funds, science, reputation and the tech tree are shared by everyone in your nation.
  Research a node and your nation-mates have it too.
- **Space-race board:** milestones such as first orbit or first Mun landing are credited to the first nation to reach
  them, and everyone sees a feed line.
- Vessels and orbit lines are coloured by nation.
- **News arrives in KSP's message app** (the envelope on the toolbar): space-race firsts, nations founded or joined,
  refunds, warnings and the server admin's notices. Warnings and admin notices also show briefly on screen.

![A server notice in KSP's message app](img/ingame-notices.jpg)

## 6. Time, ghosts and Sync

Everyone has their **own clock** and may time-warp whenever they like. **Time only moves forward**; nobody is ever
pulled back.

- A vessel flown by someone at a different time, or changed in your future, is a **ghost**. It is drawn and labelled
  with the time gap, but it has no collisions, and you cannot dock with it, board it or switch to it.
- **Sync** (the button beside KSP's time-warp arrows; in flight right of the clock) jumps your clock forward to another
  player's time. Their ghosts become real for you. Press it for a list of the other players, nearest first in flight,
  each with how far ahead or behind you they are. Players more than 2 minutes ahead have a button; pressing it asks
  you to confirm the jump. Sync never jumps by itself. Its tooltip says how many players are ahead of you.
  Sync advances your own flights too, so check your manoeuvre nodes first.

![The Sync button beside the time-warp control and its list of players](img/ingame-sync.jpg)
*Sync at the Space Center: Player2 is an hour ahead.*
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
- To change them, right-click the vessel's command part in flight: the part menu has a *Vessel access* group with
  **Recover** and **Terminate** (click to cycle *Only me*, *My nation*, *Anyone*) and **Who may use it...**. In the
  Tracking Station, right-click the vessel's row in the list. Only the owner can change them; everyone else sees the
  owner, the nation and their own level.
- **Who may use it...** opens the access dialog: Recover and Terminate, and one row per group (Everyone, each nation)
  with *default*, *Hidden*, *Can see*, *Dock-board* or *Can fly*. The current choice is shown in bold green.

![The Vessel access group in a command part's menu](img/ingame-vessel-access-menu.jpg)
*Right-click a command part: Vessel access.*

![The vessel access dialog](img/ingame-vessel-access-dialog.jpg)
*The access dialog for the owner. Other players see the same rows as labels only.*
- The server enforces these, not your game.
- A hidden vessel can still be found by flying within physics range of it, and physical acts like ramming or grabbing
  it with the Klaw are never blocked.
- Astronauts belong to the player who hired them and follow the same rules on EVA.

## 9. Reporting a problem

The quickest way: press **Esc** in flight or at the Space Center and choose **Report an Issue...** (under
*Settings*). Type one line about what went wrong and press **Save report and open GitHub**. Conjunction saves a
diagnostics zip (names, addresses, paths and passwords removed) and opens a prefilled GitHub bug form; you attach the
zip and press Submit. Nothing is sent by itself. The game keeps running while the dialog is open (it never pauses in
multiplayer), but your keys do not reach the ship while you type.

![Report an Issue in the Esc menu](img/ingame-esc-report.jpg)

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

**Chat.** Press **`** (or **Chat** on the Players tab of the Conjunction window). **Global** is everyone on the server,
**Nation** your nation's members. Type and press **Enter** to send; **Esc** leaves the text box. While you type, your
keys do not reach the ship or the game. The first time, a notice explains that chat is not moderated. Click a name to
mute that player for yourself. **Options** in the chat window: hide swear words (on by default), show new messages on
screen while the chat is closed, and the players you muted (unmute them there). Chat is not saved by your game or by
the server. Lines are at most 200 characters, and the server limits how fast you can send.

![The chat window with Global and Nation tabs](img/ingame-chat.jpg)
*Chat at the Space Center. Hidden swear words show as asterisks.*

