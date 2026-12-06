# Official servers

`official-servers.txt` lists the servers SpaceODY runs itself (the official demo server). The launcher reads it from
this repository's `main` branch and shows the **Official** badge and the demo server card only for servers listed here.

- The file is signed with a SpaceODY key that is built into the launcher, so an edited copy is ignored.
- A server counts as official by its identity key, not its name.
- A signed file with no `server` lines means there is no official server right now: the launcher shows no demo card.
- Whether the server is up right now comes from the public server list, not from this file.

Format: `docs/dev` covers the protocol; see `src/Conjunction.Shared/OfficialServers.cs`.
