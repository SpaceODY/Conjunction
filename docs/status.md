# Feature status

*Updated 2026-12-08. The latest release is **0.13.1-b** (network protocol 20). It plays only with 0.13.1-b servers: server,
launcher and game must be the same release ([compatibility](compatibility.md)). The `dev` branch holds
fixes that are not in a release yet. Update this page first when a feature lands or a bug is found.*

| State | Meaning |
|---|---|
| **Working** | In the 0.13.1-b release and tested in game |
| **Fixed in 0.13.1-b** | Fixed and tested in game; in the 0.13.1-b release |
| **Fixed in 0.13.0-b** | Fixed and tested in game; in the 0.13.0-b release |
| **Fixed on dev** | Fixed and tested in game on `dev`; arrives with the next release |
| **Untested** | Built, but not yet checked in game |
| **Known issue** | Broken or unreliable right now |
| **Planned** | Designed or agreed; not built yet |

Testing in game is done by SpaceODY on test setups, including simulated lag. "Working" means it passed there, not
that it has been through many real sessions.

## Known issues

Close-range play between two players (docking, formation flying, handing control between players) is **for testing
only** in 0.13.0-b. The issues below came from the first two-player sessions.

| Issue | State |
|---|---|
| Other player's plane stutters or jumps while both clocks differ ([#12](https://github.com/SpaceODY/Conjunction/issues/12)) | Fixed in 0.13.0-b |
| A plane on the runway is hidden from a player who sat in the hangar ([#11](https://github.com/SpaceODY/Conjunction/issues/11)) | Fixed in 0.13.0-b |
| Fast formation flight hands control to the other PC and lags ([#14](https://github.com/SpaceODY/Conjunction/issues/14)) | Fixed in 0.13.0-b: no hand-over inside an atmosphere |
| Far-away ships drawn in the wrong place, such as under the ground ([#15](https://github.com/SpaceODY/Conjunction/issues/15)) | Fixed in 0.13.0-b |
| Another player's time warp pulls your clock ([#16](https://github.com/SpaceODY/Conjunction/issues/16)) | Fixed in 0.13.0-b |
| RCS and gauges as a guest on another player's ship ([#17](https://github.com/SpaceODY/Conjunction/issues/17)) | Fixed in 0.13.0-b |
| Control does not follow the player aboard ([#19](https://github.com/SpaceODY/Conjunction/issues/19)) | Fixed in 0.13.0-b |
| Undocking loses a half or docks it again; the wrong player owns a half | Fixed in 0.13.0-b (40 dock and undock cycles in a row) |
| A guest's EVA kerbal jumps back to the ship, or one kerbal sits in two ships | Fixed in 0.13.0-b |
| Jet engines flame out when control is handed back ([#13](https://github.com/SpaceODY/Conjunction/issues/13)) | Untested: fix in 0.13.0-b, not yet checked in game |
| Part menu or steering lost after swapping control ([#18](https://github.com/SpaceODY/Conjunction/issues/18)) | Not reproduced in testing; waiting for a real session |
| Planes in formation are drawn 12 to 21 m behind where they really are | Fixed in 0.13.0-b |
| In close formation, a nearby ship jumps 20 to 30 cm every few seconds | Fixed in 0.13.1-b |
| A rover or lander parked near another player is thrown up by terrain mods such as Parallax ([#22](https://github.com/SpaceODY/Conjunction/issues/22)) | Fixed in 0.13.1-b |
| No way to choose a nation in sandbox ([#23](https://github.com/SpaceODY/Conjunction/issues/23)) | Fixed in 0.13.1-b: Nation tab in the Conjunction window |
| A ship in your future can't be flown, with no way to catch up ([#21](https://github.com/SpaceODY/Conjunction/issues/21)) | Fixed in 0.13.1-b: Sync to the player ahead |
| Web admin shows the old version after a server upgrade ([#24](https://github.com/SpaceODY/Conjunction/issues/24)) | Fixed in 0.13.1-b |
| After a second EVA from the same ship, a guest's kerbal cannot grab the ladder | Known issue |

## Gameplay

| Feature | State | Notes |
|---|---|---|
| Shared persistent universe on a dedicated server | Working | |
| Reconnect without leaving flight, desync repair, backups | Working | |
| Close-range physics: one PC simulates the bubble | Working, testing only | Two-player play still has the issues above |
| Docking and undocking between players | Working, testing only | More fixes in 0.13.0-b |
| Formation flying | Working, testing only | No hand-over in atmosphere since 0.13.0-b; 20 to 30 cm jumps fixed in 0.13.1-b |
| EVA near other players (jetpack, ladders, boarding), crew transfer | Working, testing only | Second-EVA ladder grab: known issue |
| Klaw, staging, rovers, Breaking Ground robotics and deployed science | Working | |
| 3 or more players in one bubble | Working | |
| Vessel collisions setting (off: ships pass through each other) | Fixed in 0.13.0-b | New server setting |
| Per-player time, ghosts and Sync | Working | |
| Landed anchor (parked ships never creep) | Working | |
| Nations, per-nation career, space-race board | Working | On dev: admin rename, colour, merge, delete; founder rename, colour, password lock, member removal, hand-over |
| Vessel and astronaut permissions | Working | |
| Restart Flight (replaces Revert) | Working | |
| Chat (Global and Nation) | Working | Not moderated by SpaceODY |
| Multiplayer in KSP's own screens (main menu, Administration building, Tracking Station, Esc menu) | Working | |
| Ghost markers for ships under physics, a warning before Sync skips a manoeuvre node | Planned | |
| Group warp ("warp with me") | Planned | |
| Ownership transfer, per-nation permission defaults | Planned | |
| *Base mode* (ship held in place while flown) | Planned | |
| Shared control of one vessel (pilot, engineer roles) | Planned | |
| Air combat with BDArmory | Planned | BDArmory stays unsupported until then |

## Launcher

| Feature | State | Notes |
|---|---|---|
| Install, self-update with signed releases | Working | |
| Public server list, saved servers, direct connect | Working | |
| Join check and mod install through CKAN's index | Working | |
| Server's dependencies not flagged as extras; no "Update mods" on every join ([#6](https://github.com/SpaceODY/Conjunction/issues/6), [#7](https://github.com/SpaceODY/Conjunction/issues/7)) | Fixed in 0.13.0-b | |
| Loose .cfg files in Personal GameData ([#9](https://github.com/SpaceODY/Conjunction/issues/9)), leftover dependency folders ([#10](https://github.com/SpaceODY/Conjunction/issues/10)) | Fixed in 0.13.0-b | |
| Pick several Personal mods and install them together ([#20](https://github.com/SpaceODY/Conjunction/issues/20)) | Fixed in 0.13.0-b | |
| Official badge and demo server card | Untested | In 0.12.1-b; not yet checked against the live signed list |
| Optional diagnostics on the official server (off unless you say yes) | Fixed in 0.13.0-b | On dev (protocol 19); tested in game against a local server marked official for the test; not yet on the live demo server. See [PRIVACY.md](../PRIVACY.md#optional-diagnostics-official-server-only) |
| Identity key pair, encrypted connection, server key pinning | Working | |

## Hosting

| Feature | State | Notes |
|---|---|---|
| Server for Windows and Linux (x64 and arm64) | Working | |
| Web admin page | Working | |
| Server modpack (`modpack.ckan`) | Working | |
| Public server list | Working | |
| Server on .NET 10 | Planned | Self-contained builds need no .NET install either way |
| TCP fallback for networks that block UDP | Planned | |

## Mod support

Mod support is best effort. Stock KSP is always tested first, and a mod that works today is not guaranteed to keep
working. See *What to expect* in the [README](../README.md#what-to-expect).

| Mod | State |
|---|---|
| Stock KSP 1.12.5, Making History, Breaking Ground | Working |
| Harmony, ModuleManager | Required |
| Kerbal Joint Reinforcement Continued (3.9.0.0) | Working: needed by every player when a server lists it; settings held at the mod's defaults |
| FreeIVA (0.2.20.2) | Working: each player's own choice; needed by every player on a server that uses B9PartSwitch |
| Scatterer, EVE, MechJeb, Kerbal Engineer Redux, Atmosphere Autopilot | Planned (tested first) |
| Others | Request them in [Issues](https://github.com/SpaceODY/Conjunction/issues/new/choose) |
