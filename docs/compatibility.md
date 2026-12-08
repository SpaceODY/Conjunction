# Which client works with which server

Conjunction has two version numbers:

- The **release** (for example 0.12.0-b; a "-b" marks a beta, official releases drop it) is the download you install.
- The **protocol** is the language the game and the server speak to each other. It only changes when what they send each other, or a gameplay rule both sides must share, changes. A fix that touches only the game or only the server keeps the protocol, so nobody has to update for it.

**From 0.13.1-b on, the server, the launcher and Conjunction in KSP are one set: a game joins only a server of the exact
same release.** While Conjunction is in beta, mixing versions is not supported, and it may stay that way. A server on
another release refuses the game and says which one to install; the launcher marks such a server "Other version".
Updating the launcher updates Conjunction in your KSP, so keeping the launcher current is all a player needs to do.
Server hosts should update when a release comes out.

Before 0.13.1-b, each release spoke a range of protocols, and a game and a server worked together when their ranges
overlapped. The table keeps that history.

| Release | Protocol | Speaks protocols | Notes |
|---|---|---|---|
| 0.10.0 | 15 | 15 | First test release |
| 0.10.1 | 15 | 15 | Fixes only: works with 0.10.0 |
| 0.11.0 | 16 | 16 | Player identity keys and encrypted connections |
| 0.12.0-b | 18 | 18 | Facilities, server-decided bubbles, chat, per-ship Recover and Terminate settings, launch bubbles. From here on, each side advertises its range |
| 0.12.1-b | 18 | 18 | Launcher: Official badge and official demo server card. Same protocol and data format: plays with 0.12.0-b |
| 0.13.0-b | 19 | 18 to 19 | Optional player diagnostics, nation passwords and founder controls, flight fixes. Same data format: plays with 0.12.0-b and 0.12.1-b in both directions |
| 0.13.1-b | 20 | 20 | Same release only from here on: plays only with a 0.13.1-b server and game. Same data format as 0.13.0-b |

Releases before 0.12.0 only speak one protocol each, so they work only with a server on the same protocol.

## Release numbers and channels

- `X.Y.Z` is an official release, `X.Y.Z-b` a beta of it. The official release sorts after its own beta.
- The launcher offers its own update when a newer release is out: official launchers are offered official releases only,
  beta launchers betas and official releases. The new launcher updates Conjunction in your KSP on its next start; an older
  launcher never replaces a newer Conjunction there (`GameData/Conjunction/install.json` records the installed release).
- The server's web admin shows new releases the same way and can install them (see the host guide, Updates).

## Server data format

The server's data folder records its format in `data-version.json`. Every release up to 0.12.x is format 1.

| Data format | First release | Change |
|---|---|---|
| 1 | 0.10.0 | universe.json, config.json, bans.json, vessels/, server-identity.key (stamped from 0.12.0) |

- A newer release upgrades an older folder after copying it to `upgrade-backups/`. An interrupted upgrade is redone from
  that copy on the next start.
- A release refuses a folder in a newer format than it knows, and changes nothing in it.
- Within one format, fields and file contents a release does not know are kept when it saves, so going back one release
  and forward again loses nothing.
- `diagnostics/` (optional player diagnostics, from protocol 19) is not world data: it is optional, never in backups or
  upgrade copies, and an older release ignores it. It does not change the format.

Protocol 19 (0.13.0-b) only adds the optional diagnostics messages. Its range is 18 to 19, so it plays
with 0.12.0-b and 0.12.1-b in both directions; diagnostics are used only when both sides speak 19. Nation passwords and
founder controls (also 0.13.0-b) need no new protocol: an older game can still join open nations, and is told a locked one
needs its password; an older server simply has no locked nations. A nation's password is a new saved field that is
empty (open) when missing, so it is not a format change.
