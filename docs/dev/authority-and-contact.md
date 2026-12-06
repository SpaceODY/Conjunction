# Authority and contact

*Describes Conjunction 0.10.x.*

KSP multiplayer mods have historically broken at close range: docking explodes, ships jitter, two machines disagree
about a collision. The root causes are absolute coordinates under clock error, two machines each simulating the same
contact, and moving rigidbodies by teleporting them. Conjunction's answer is one rule: **for anything physical, exactly
one machine decides.**

## Who is the record for what

| What | Decided by |
|---|---|
| Vessel existence, ownership, permissions, nations, progress, astronauts | Server |
| Order of structural events (dock, undock, decouple, part destroyed, EVA, crew transfer) | Server numbers them; everyone applies them in that order |
| A vessel's latest saved state and `changedUT` | Server (refuses writes older than what it holds) |
| Live physics of a lone player's vessels | That player's client |
| Live physics of everything in a close approach | The bubble's **simulator** (one client) |

## Puppets and relative placement

Another player's vessel on your machine is a **puppet**: kept packed (on rails), so your KSP never simulates it, and
placed every physics step from network state.

- The pilot sends `State` for the vessel they fly: every physics step when someone is near, otherwise 5 per second.
- State has an **absolute** part (orbital or surface position, velocity, attitude) and a **relative** part: the
  difference from the bubble's **anchor** vessel as the sender sees it.
- Receivers place the anchor from its absolute part and everyone else at *anchor + relative offset*. A clock error then
  costs (relative speed × error) instead of (orbital speed × error). One anchor per group, never pairwise offsets,
  because pairwise offsets have no fixed point and drift.
- Orbits are stamped with the **sender's** UT, and KSP evaluates them at the viewer's UT, so no clock mapping enters
  absolute placement.
- Attitude is sent as forward and up vectors (the frame conversion is a reflection, so quaternions are avoided).
- Puppets have their colliders off and are never unpacked (a Harmony prefix on `Vessel.GoOffRails` refuses for any
  vessel simulated elsewhere).

## The simulator

When players come close (the hand-over is at about **150 m**), physical contact has to be simulated in one place.

- Each client reports a **speed score** every 2 s in flight (achieved vs expected physics steps, plus frame rate).
- The server keeps a ranking and sends it in the roster. Two neighbours swap only after the lower one has been more
  than 20 % faster for 10 s, and **never while a close approach is running**.
- In a close approach, the **fastest** PC simulates. A slower PC never holds back a faster one. A lone player always
  simulates their own vessels.
- The simulator's clock leads: it never jumps or slows down for the pilots it simulates for.

## Delegation

1. A guest whose vessel comes within ~150 m of a better-ranked player's vessel sends `Delegate(myVessel → thatPlayer)`.
   The server records it and tells everyone.
2. The **guest** keeps its own vessel packed and places it from the simulator's state, stops sending its own state,
   and sends its pilot's controls (`Input`: stick, RCS, throttle, wheels, action-group states as bits, SAS mode) every
   physics step. Discrete acts (staging, part buttons, EVA, crew transfer, part field changes) go as `Command`.
3. The **simulator** unpacks the guest's vessel, turns its colliders on, and feeds the guest's controls in through
   `OnFlyByWire`. Axes go neutral if no input arrives for 1 s; throttle holds. It sends state and full vessel updates for
   both vessels.
4. The guest leaves when the simulator's vessel is more than ~220 m away or gone (`Delegate → 0`), and KSP unpacks its
   vessel with the velocity it has been keeping current.

The server accepts `State` for a vessel only from its pilot while not delegated, and only from its delegate while
delegated. Vessel updates and removals are accepted from the pilot or the delegate.

Because both vessels are real physics objects on one machine, **stock docking, port magnets and collisions work
unmodified**. Stock docking cannot happen against a packed vessel at all, which is why the puppet approach alone could
never dock.

Three or more players, and chains of players spread across a bubble, use the same rules: each guest delegates to the
best-ranked player near it.

## Unflown vessels and custody

Debris, parked craft and dropped stages near players need one owner too. Each unflown vessel has a **custodian**: the
machine that was simulating it when its pilot left, or the first player to report it while custody is free. Only the
custodian may update or remove it; other players treat it as a puppet. Custody frees up when the custodian leaves or
stops reporting the vessel for 12 s (it went out of their range).

A landed vessel that nobody is driving is **anchored**: kept on rails, so parked planes and bases never creep or get
kicked when players come and go. It wakes on its pilot's input, when a moving ship comes within 40 m, and stays awake
10 s after the last activity. A player's own active vessel is never held.

> **Planned:** a *base mode* that keeps a vessel held even while flown.

## Structural events

Dock, undock, decouple, part destroyed, EVA and crew transfer are performed by the simulating client. The server gives
each a sequence number and every client applies them in the same order. A full vessel resend is used when a client's
copy has drifted (see the digest in [time-and-ghosts.md](time-and-ghosts.md#reconnect-and-repair)).

Astronauts belong to the player who hired them; a kerbal is only ever lost on its owner's simulation.

## Effects

Engine plumes and other effects of vessels simulated elsewhere are driven from the simulator's state, so every player
sees them.

## Honest limit

The simulating player's game is trusted for what happens physically in its bubble. This is true of every KSP
multiplayer design that does not run KSP on the server. Everything that is not live physics is checked by the server
([security-model.md](security-model.md)).

## Planned

- **Shared control of one vessel:** several players on one craft with roles (pilot, engineer, observer), built on the
  same guest pipeline, with per-axis ownership and server-checked roles.
- **Air combat with BDArmory:** the shooter's PC decides each hit against its own view of the target; damage is
  applied once, by the target vessel's simulator. BDArmory stays unsupported until this ships.
