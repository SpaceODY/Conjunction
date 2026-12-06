# Privacy

*Plain-English notice for Conjunction, a free multiplayer mod for Kerbal Space Program. It is not legal advice.
Last updated 2026-12-06 for Conjunction 0.12.*

Conjunction has no accounts, no analytics and no tracking. SpaceODY does not run game servers and does not receive
your game data. What there is to know is below: what stays on your PC, what a server you join sees, and the few
outside services involved.

- [Summary for players](#summary-for-players)
- [Summary for server hosts](#summary-for-server-hosts)
- [For players](#for-players)
- [For server hosts](#for-server-hosts)
- [The public server list](#the-public-server-list)
- [Outside services](#outside-services)
- [Children](#children)
- [Changes and contact](#changes-and-contact)

---

## Summary for players

*The launcher shows this text on first run.*

> Conjunction connects your game to servers run by other players, not by us. A server you join sees your player name,
> your identity key, your IP address and an anonymous ID of your PC (used only for bans), and keeps your vessels and
> progress. Everything you do in that universe can be seen by the server's host and, depending on permissions, by
> other players. Your identity key stays on your PC: back it up and never share it. Downloads of mods come straight
> from each mod's own website. Read the full privacy notice: https://github.com/SpaceODY/Conjunction/blob/HEAD/PRIVACY.md

## Summary for server hosts

*The web admin page shows this text on first sign-in.*

> Running a Conjunction server means you hold data about the people who play on it: player names, identity keys, IP
> addresses, anonymous PC IDs for bans, ban history, logs and everything they build. That data stays on your machine;
> you are responsible for it and should tell your players what you keep. If you list your server publicly, its name,
> address, player count and mod list become visible to anyone, and an address set to "auto" or "punch" shows your
> internet IP. Read the full privacy notice: https://github.com/SpaceODY/Conjunction/blob/HEAD/PRIVACY.md

---

## For players

### What stays on your PC

| What | Where |
|---|---|
| Settings: your player name, the last server, a server password if you saved one, window layout | Windows `%APPDATA%\Conjunction\client\`, Linux `~/.config/conjunction/client/`, macOS `~/Library/Application Support/Conjunction/client/` |
| Identity key: your private key (`identity.cjid`), and the keys of servers you have joined (`known_servers.txt`) | Windows `%APPDATA%\Conjunction\`, Linux `~/.config/conjunction/`, macOS `~/Library/Application Support/Conjunction/` |
| Launcher settings: your server list and KSP folder | Windows `%APPDATA%\Conjunction\launcher.json` |
| Launcher download cache | Windows `%LOCALAPPDATA%\Conjunction\cache\` |
| Issue reports you create | `reports\` in the settings folder |

These are the default places, used when you press **Accept** on the launcher's first-run notice. Nothing is written
before you choose. If you press **Decline** and choose **Keep my data in the KSP folder**, all of it (launcher
settings, download cache, identity key, known server keys and Conjunction's settings) is kept in
`GameData\Conjunction\PluginData\` inside the KSP folder you use for Conjunction, and nowhere else on your PC. Deleting
that KSP folder then deletes your identity key too. **About and privacy** in the launcher moves the data either way
(it never overwrites files that are already there) and opens the data folder.

In game, **Options > Privacy and your data** lists each of these with its folder (shown as `%APPDATA%\Conjunction\...`,
never your user path), sets how long issue reports are kept (until you delete them, 30 days or 7 days), and **Delete my
local Conjunction data** removes your identity key, known server keys, settings, window layout and chat choices,
and if you tick them your identity backups and issue reports. The launcher's own files are managed in the launcher.

Your **identity key** is what makes you *you* on every server. Anyone who has the file can play as you, so back it up
and never send it to anyone. Conjunction never shows it, its path or your user name in the game or in `KSP.log`.

### What a server you join sees

When you join, you send the server:

- your **player name** and your **public identity key**, with a signature that proves you hold the private key. The
  private key itself never leaves your PC;
- your Conjunction, KSP and DLC versions and a fingerprint of your installed parts;
- an **anonymous PC ID**: a one-way hash of the device ID that Unity gives the game. The raw device ID never leaves
  your PC, and the server hashes it again with its own random salt, so the value means nothing on another server. It is
  used only for bans;
- your **IP address**, as with any online game.

While you play, the server receives and keeps your vessels, astronauts, nation membership and progress, your game time,
and the scene you are in. It keeps your name, last IP address and PC ID for as long as the host keeps the universe,
so that bans can work. The server's host can see all of this.

**Chat:** the server passes each chat line on to the players it is for (everyone, or your nation), with your player
name and nation, never your address. Servers do not write chat to disk: the last 100 lines are kept in the server's
memory, so its admin can deal with abuse, and are gone when the server stops. Chat mutes are also kept in memory only.
Your game does not save chat either; it keeps only your chat choices (word filter on or off, players you muted) in
`chat.cfg`. The word filter is an offline list: nothing is sent anywhere to check messages. Like everything else on a
server, the host can see chat.

**Encryption:** the game connection is encrypted, and the server proves its identity with its own key, so others on
the network cannot read or change your traffic.

### What other players see

Your player name, nation, ping, how far ahead or behind you are in game time, the scene you are in, and the vessels and
astronauts your permissions let them see. Vessel names, nation names and other text you type are visible to them too.

### Reporting an issue

*Report an issue* builds a zip of your Conjunction log lines. Before saving, it removes player names, passwords, the
server address, IP addresses, e-mail addresses, user folders in paths, and long tokens. Nothing is sent automatically:
it opens a GitHub form for you, and you choose whether to attach the zip. Open it first if you want to check it.
GitHub issues are public.

### The launcher

- Reads the list of mods from CKAN's open mod index on GitHub, and downloads each mod directly from its author's own
  download site. Those sites see your IP address, as with any download.
- Asks servers on your list for their status (name, player count, version) before you join. Those servers see your IP
  address. The same goes for servers in the public server list while you have it open.
- **Update check:** once each time it starts, asks GitHub's public releases API whether a newer Conjunction release is
  out (GitHub sees your IP address and the launcher's version). Nothing is downloaded unless you press Update.
- **Tested-mods list:** once each time it starts, downloads SpaceODY's signed list of mods tested with Conjunction
  from this project's GitHub repository (GitHub sees your IP address).
- Shows the public server list, if you open it ([below](#the-public-server-list)).

---

## For server hosts

### You are responsible for your server's data

Conjunction gives you the software; the data your server collects is yours, not SpaceODY's. Depending on where you and
your players live, privacy laws may apply to you as the person running the server. In plain terms: keep only what you
need, keep it safe, and **tell your players** what your server keeps and who can see it. You can link them to this page.

### What your server stores

Everything is in the server's data folder: the folder given with `--data`, otherwise `data/servers/main` next to the
server program.

| Data | Kept |
|---|---|
| Player names, public identity keys, first and last seen times | As long as the universe exists |
| Each player's last IP address and salted PC ID, for bans | As long as the universe exists |
| Vessels, astronauts, nations, progress, space-race records | As long as the universe exists; removed vessels are kept in `vessels/removed/` |
| The server's own identity key (`server-identity.key`); keep it private and in your backups | Until you delete it |
| Bans and kicks with reasons, and a history of the last 500 ban events | In `bans.json` until removed |
| Automatic backups | The newest `BackupKeep` (default 12); upgrade snapshots keep 3 |
| Server log | On screen or in your service log (for example the systemd journal), and in `command-output.txt` until the next start. It includes player names, and IP addresses of refused connections |
| Issue reports you create in the web admin | In `reports/` until you delete them; scrubbed like player reports |

To remove one player's data, use **Forget player** on the web admin's Players page (the player must be offline). It
deletes their record: name, identity key, last IP address, PC ID and progress, and their name wherever the universe
still holds it. What they built stays in the game, owned by nobody. Bans, logs and backups are not changed: lift a ban
separately, and backups keep their copies until they are rotated out.

### Your own privacy as a host

- Players connecting directly see your server's **IP address**. Port forwarding exposes your home IP; a playit.gg
  tunnel or Tailscale does not.
- The **web admin page** listens only on your own machine by default, and masks IP addresses until you click *Show*,
  so it is safer to show on stream.
- Anyone can ask your game port for its status: server name, player count, maximum players, version, and whether a
  password is set. Player names are not included.
- **Update check:** the server asks GitHub's public releases API for a newer version at most every 6 hours. GitHub sees
  your IP address. Turn it off with `UpdateCheck = false`.
- **Mod search** in the web admin downloads CKAN's open mod index from GitHub.
- **Tested-mods list:** at each start the server downloads SpaceODY's signed list of mods tested with Conjunction from
  this project's GitHub repository. GitHub sees your IP address.

### The public server list

Listing is **off unless you turn it on** (`Public = true` and a `PublicAddress`). A private server never contacts the
list.

When listed, your server sends a signed entry to the list service every few minutes. **Anyone on the internet can read
it.** It contains:

- the server name, the address and port players should use, player count and maximum, game mode, Conjunction version,
  whether a password is set, and the IDs of up to 24 required mods;
- the server's public identity key, and a timestamp.

**Your address and your home IP:**

- If `PublicAddress` is a playit.gg address or a domain, that is what is shown.
- If it is `auto`, the list shows the IP address your server connects from. For a home server, that is **your home
  IP address**.
- If it is `punch` (connecting without port forwarding), the list shows your home IP address and the port your router
  opened, and the list service relays connection requests to your server.
- The server's log warns you at start when `auto` or `punch` will publish your IP.

**Who runs the list:** SpaceODY, on Cloudflare Workers (`conjunction-list.spaceody.workers.dev`). Cloudflare processes
the IP address of every request, as it does for any website it serves. The list keeps only a salted hash of the source
IP for rate limiting, not the IP itself. An entry disappears about 10 minutes after the last heartbeat, or at once
when the server shuts down. SpaceODY does not review or moderate entries; it may remove an entry that breaks the law
or abuses the list, but is not obliged to. Hosts are responsible for their server's name and what it shows.

---

## Outside services

| Service | Used by | When | What it sees |
|---|---|---|---|
| GitHub (CKAN-meta archive) | Launcher, web admin | Refreshing the mod index | Your IP address |
| Each mod's download host | Launcher | Installing a mod you need | Your IP address |
| GitHub releases API | Server | Update check, unless turned off | The server's IP address |
| GitHub releases API | Launcher | Update check, at each start | Your IP address, launcher version |
| GitHub (this project's repository) | Launcher, server | Tested-mods list, at each start | Your IP address |
| GitHub issues | Players and hosts | Only when you open the form yourself | What you choose to submit |
| Cloudflare (public server list) | Launcher, listed servers | Browsing the list; heartbeats from listed servers | IP addresses, the entries above |
| Servers on your list or the public list | Launcher | Status checks before you join | Your IP address |
| Cloudflare STUN | Servers and players using `punch` | Joining or hosting with punch | IP address and port |
| playit.gg, Tailscale | Hosts and players who choose them | Always, while in use | Their own privacy policies apply |

Each service has its own privacy policy.

## Children

Conjunction does not knowingly collect personal data from children under 13. SpaceODY collects no personal data
from players; the public server list holds only what listed servers publish. Server hosts run their own communities
and are responsible for who plays on their servers and for following the rules that apply to them.

## Changes and contact

This notice changes with Conjunction; the date at the top says when.

- **General questions:** open an [issue](https://github.com/SpaceODY/Conjunction/issues). Issues are public.
- **Anything private** (a privacy request, a report about a public server list entry, or a security problem): use
  GitHub's [private report form](https://github.com/SpaceODY/Conjunction/security/advisories/new). Only the
  maintainers can see it. See [SECURITY.md](SECURITY.md).
- **Data on a server** is held by that server's host, not by SpaceODY. To have it removed, ask the host; they can use
  *Forget player*.
