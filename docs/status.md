# Feature status

*Describes Conjunction 0.12.x (network protocol 17). Update this table first when a feature lands.*

| State | Meaning |
|---|---|
| **Available** | In the current build and tested in game |
| **In testing** | Built on a development branch; not yet in a release |
| **Planned** | Designed or agreed; not built yet |

## Gameplay

| Feature | State | Notes |
|---|---|---|
| Shared persistent universe on a dedicated server | Available | |
| Close-range physics: docking, Klaw, staging, EVA, crew transfer, rovers, planes | Available | |
| 3 or more players in one physics bubble | Available | |
| Breaking Ground robotics and deployed science | Available | |
| Per-player time, ghosts and Sync | Available | Ghost markers for vessels under physics and a warning before Sync skips a manoeuvre node: Planned |
| Group warp ("warp with me") | Planned | |
| Nations, per-nation career, space-race board | Available | |
| Vessel and astronaut permissions | Available | Ownership transfer, per-nation defaults: Planned |
| Reconnect without leaving flight, desync repair | Available | |
| Restart Flight (replaces Revert) | Available | |
| Landed anchor (parked ships never creep) | Available | *Base mode* for ships held while flown: Planned |
| Shared control of one vessel (pilot, engineer roles) | Planned | |
| Air combat with BDArmory | Planned | BDArmory stays unsupported until then |

## Players

| Feature | State | Notes |
|---|---|---|
| In-game Conjunction window (F8) | Available | |
| Redesigned in-game window with tabs and toolbar button | In testing | Players, Mods, Log, Options |
| Multiplayer in KSP's own screens | In testing | Main menu (Enter Universe, Return to Launcher), Administration building panel and nation popup, Sync beside time warp, vessel access in the part menu and Tracking Station, notices in the message app, Report an Issue in the Esc menu |
| Privacy and your data (in-game) | In testing | Lists and deletes what Conjunction keeps on your PC |
| Chat (Global and Nation tabs) | In testing | Not moderated by SpaceODY; offline swear-word filter (on by default, can be turned off), local mute, admin mute/kick, host blocklist |
| Conjunction launcher: server list, mod check, start KSP | In testing | Will become the only way to start Conjunction |
| Mod install through CKAN from the launcher | In testing | |
| Identity as a key pair, encrypted connection, server key pinning | In testing (0.11) | See the Player Guide, *Your identity*; [dev/security.md](dev/security.md) |
| Release downloads | Planned | Build from source until the first release |

## Hosting

| Feature | State | Notes |
|---|---|---|
| Windows and Linux x64 server | Available | |
| Linux arm64 server | Planned | |
| Web admin page | Available | |
| Web admin redesign | In testing | |
| Server modpack (`modpack.ckan`) | In testing | Arrives with the launcher |
| Server on .NET 10 | Planned | Self-contained builds need no .NET install either way |
| TCP fallback for networks that block UDP | Planned | |

## Mod support

Mod support is best effort. Stock KSP is always tested first, and a mod that works today is not guaranteed to keep
working. See *What to expect* in the [README](../README.md#what-to-expect).

| Mod | State |
|---|---|
| Stock KSP 1.12.5, Making History, Breaking Ground | Available |
| Harmony, ModuleManager | Required |
| Kerbal Joint Reinforcement Continued (3.9.0.0) | Available: needed by every player when a server lists it; settings held at the mod's defaults |
| FreeIVA (0.2.20.2) | Available: each player's own choice; needed by every player on a server that uses B9PartSwitch |
| Scatterer, EVE, MechJeb, Kerbal Engineer Redux, Atmosphere Autopilot | Planned (tested first) |
| Others | Request them in [Issues](https://github.com/SpaceODY/Conjunction/issues/new/choose) |
