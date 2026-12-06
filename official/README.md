# Official servers

`official-servers.txt` lists the servers SpaceODY runs itself (the official demo server). The launcher reads it from
this repository's `main` branch and shows the **Official** badge and the demo server card only for servers listed here.

- The file is signed with a SpaceODY key that is built into the launcher, so an edited copy is ignored.
- A server counts as official by its identity key, not its name.
- A signed file with no `server` lines means there is no official server right now: the launcher shows no demo card.
- Whether the server is up right now comes from the public server list, not from this file.

Format: `docs/dev` covers the protocol; see `src/Conjunction.Shared/OfficialServers.cs`.

# Mod compatibility data

`mod-compat.txt` is the list of mods Conjunction knows about: mods a server refuses, mods every player needs (such as
Kerbal Joint Reinforcement), look-only mods with the version each was tested on, the personal-mods quick list, and the
defaults for gameplay settings a server leaves on "auto" (terrain detail, ground colliders that mods add).

- Signed with the same SpaceODY key as the official list; an edited copy is ignored.
- Launchers and servers read it from this repository's `main` branch at start and keep a copy. Every build also carries
  the copy it was built with. The newest valid copy (by its `issued` time) is used, so a mod's status can change without
  a new launcher or server.
- A mod version newer than the tested one is shown as "Untested with <version>; verified working on <tested>", and the
  player can install the tested version instead.

Format: `src/Conjunction.Shared/ModCompatData.cs`.
