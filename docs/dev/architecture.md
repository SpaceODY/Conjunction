# Architecture

*Describes Conjunction 0.10.x.*

## The pieces

```
 Launcher (in testing) ── starts ──> KSP + Conjunction.dll ──┐
                                                               ├── UDP 7654 ──> ConjunctionServer ── TCP 7655 (local) ── web admin
 Other players: KSP + Conjunction.dll ────────────────────────┘                 (.NET, no KSP, no physics)
```

| Program | Source | Runtime |
|---|---|---|
| Client plugin `Conjunction.dll` | `src/Conjunction.Client` | .NET Framework 4.7.2 inside KSP 1.12.5 (Unity 2019.4, Mono) |
| Server `ConjunctionServer` | `src/Conjunction.Server` | .NET 8 console app, self-contained single file, Windows and Linux x64 |
| Shared code | `src/Conjunction.Shared` | Compiled into both. No Unity or KSP types allowed |
| Networking | `third_party/LiteNetLib` | Vendored source, compiled into both; small patches listed in its `README-CONJUNCTION.md` |
| Cryptography | `third_party/BouncyCastle` | Vendored subset (Ed25519, X25519, ChaCha20-Poly1305), compiled into both; see [security.md](security.md) |
| Launcher (in testing) | `src/Conjunction.Launcher` | WPF, .NET Framework 4.7.2, Windows |

### Client files (`src/Conjunction.Client`)

| File | Role |
|---|---|
| `ConjunctionAddon.cs` | Entry point (KSPAddon), the window, settings, scene flow |
| `Requirements.cs` | Checks Harmony and ModuleManager are present |
| `UniverseSync.cs` | Entering the universe, vessel updates and removals, reconnect and reconcile, Sync |
| `BubbleSync.cs` | Puppets, relative placement, delegation, time sync inside a bubble, landed anchor |
| `PilotActions.cs` | Harmony patches that capture or apply pilot actions (staging, part buttons, fields) |
| `EvaSync.cs`, `CrewSync.cs` | EVA kerbals and crew transfer between players |
| `ServoSync.cs` | Breaking Ground robotics poses |
| `Ghosts.cs` | Ghost classification and the patches that refuse switching to, recovering or docking with ghosts |
| `NationView.cs`, `ProgressSync.cs`, `RaceBoard.cs` | Nations, per-nation career, space-race board |
| `Permissions.cs` | Vessel access levels on the client side |
| `RestartFeature.cs` | Restart Flight in place of Revert |

### Server files (`src/Conjunction.Server`)

| File | Role |
|---|---|
| `Program.cs` | Main loop, console input, `commands.txt` |
| `ServerHost.cs` | Connections, handshake, message handling, vessels, persistence, backups |
| `ServerHost.Admin.cs`, `Commands.cs` | Admin actions and the console command dispatcher (shared by console, file and web) |
| `ServerData.cs` | `config.json`, `universe.json` |
| `Proximity.cs` | Whether a player is close enough (2.5 km) to find a hidden vessel |
| `VesselTools.cs` | Admin repairs (clone, nudge) |
| `WebAdmin.cs`, `WebAdmin/` | The admin page's HTTP server and embedded page |

## Design rules

These hold everywhere. A change that breaks one needs a very good reason in its pull request.

1. **Game state is touched on Unity's main thread only.** The network library runs on its own thread. Packets are
   time-stamped there and queued; they are applied at one fixed point in the frame (`ClientSession.Update()` on the
   client, `ServerHost.Tick()` on the server). The only exception is clock packets, which touch nothing but the clock
   estimator.
2. **Relative frames near other players.** Close to another player, positions are exchanged relative to an anchor
   vessel, not as absolute coordinates. A 25 ms clock error then costs about 2.5 cm at 1 m/s of relative speed instead
   of tens of metres at orbital speed. See [authority-and-contact.md](authority-and-contact.md).
3. **One authority decides contact.** Exactly one machine simulates any physical contact, and that role never switches
   while contact is going on.
4. **Time never moves backwards** for any player. See [time-and-ghosts.md](time-and-ghosts.md).
5. **The server is the record** for everything except live physics: vessels, ownership, permissions, nations,
   progress, astronauts, and the order of structural events.
6. **Change stock behaviour with Harmony at load time.** Never write KSP files on disk, never ship patched game
   assemblies. When stock behaviour fights multiplayer, replace it with a Harmony patch rather than working around it.
7. **Original code.** LunaMultiplayer and DarkMultiPlayer showed which problems KSP multiplayer must solve; Conjunction
   shares no code or architecture with them, and contributions must not copy from them.

## Harmony in practice

- Harmony (`000_Harmony`) and ModuleManager are hard requirements; the client refuses to connect without them.
- **Install each patch in its own try/catch.** A single bad patch (for example a prefix argument whose name does not
  match the target method's parameter) throws at patch time; if all patches share one try, every patch after it is
  silently missing. The client logs how many patches failed at load.
- Very small KSP methods may be inlined by the JIT; patch their caller instead.
- Harmony cannot add fields to KSP classes. Keep side tables keyed by object (for example `ConditionalWeakTable`).
- A prefix that returns `false` replaces the stock method; use it when stock must not run at all (for example
  `Vessel.GoOffRails` for a vessel simulated on another machine).

## What the server does not do

The server never runs physics. KSP physics is part modules plus Unity PhysX and only works inside a KSP scene; a
server doing it would need a full KSP per 2.5 km bubble. Instead the server chooses which client simulates each bubble.
This keeps the server small enough to run on a spare PC or a cheap VPS.

## Logging

- Client lines in `KSP.log` start with `[Conjunction]`.
- The server logs to its console (or the systemd journal) and keeps the last 2000 lines for the admin page.
- Never log secrets, passwords or the admin password.
