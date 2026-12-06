# Developer Docs

*Describes Conjunction 0.11.x, network protocol 16.*

> **Subject to change.** Conjunction is in beta. The approaches described here (physics authority, contact handling,
> time and ghosts, the network protocol, vessel and mod sync) are still evolving and may change substantially between
> versions, sometimes without compatibility with older saves or servers. These pages describe the current build;
> check the version line at the top of each page.

How Conjunction works inside, for contributors and the curious. Start with the architecture, then read whichever
topic you are changing.

| Page | Covers |
|---|---|
| [architecture.md](architecture.md) | The three programs, source layout, threading, Harmony, design rules |
| [protocol.md](protocol.md) | Transport, handshake, clock sync, message list, versioning |
| [authority-and-contact.md](authority-and-contact.md) | Who decides what; physics bubbles, the simulator, puppets, delegation, structural events |
| [time-and-ghosts.md](time-and-ghosts.md) | Per-player clocks, `changedUT`, ghosts, Sync, time inside a bubble |
| [security-model.md](security-model.md) | What the server trusts, what it checks, the admin page |
| [security.md](security.md) | Player and server identity keys, the encrypted session, accounts, moving 0.10 accounts, cost |
| [mod-sync.md](mod-sync.md) | Part checks today; the CKAN-based modpack and launcher (in testing) |
| [building.md](building.md) | Building the client, server and launcher; releases |

Contributing: [CONTRIBUTING.md](../../CONTRIBUTING.md).

## Words used throughout

| Term | Meaning |
|---|---|
| **Server** | The standalone .NET program. Holds the universe; never runs physics |
| **Client** | The KSP plugin `Conjunction.dll` |
| **Bubble** | Players within KSP's physics range (~2.5 km) of each other |
| **Simulator** | The one client that runs physics for the vessels in a close approach |
| **Guest** | A player in a close approach whose vessel is simulated by someone else |
| **Puppet** | Another player's vessel on your machine, kept on rails and placed from network state |
| **Anchor** | The vessel others in a bubble are placed relative to |
| **UT** | KSP universal time (game seconds). Each player has their own |
| **`changedUT`** | The UT at which a vessel was last changed, as stored by the server |
| **Ghost** | A vessel you can see but not touch, because it belongs to another time |
| **Reference install** | The first joiner's KSP version, DLC and parts; others must match |
