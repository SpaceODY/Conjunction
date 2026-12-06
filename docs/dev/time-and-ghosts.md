# Time and ghosts

*Describes Conjunction 0.10.x. Subject to change: see [the Developer Docs notice](README.md).*

## The model

- **Every player has their own universe time (UT)** and may time-warp whenever they like.
- **Time never moves backwards** for anyone. The server stores each player's highest reported UT and never lowers it.
- **No history.** The server keeps one state per vessel (the latest) plus `changedUT`, the UT at which it was last
  changed. There are no tables of past positions.

Why no history: with history, a player in the past could dock to a port that is already occupied in the future, and
there is no sane way to merge that. Under the rules below that case cannot happen.

## When a vessel is real for you

For each vessel, on each client, about once a second:

| Situation | For you it is |
|---|---|
| `changedUT` ≤ your UT, nobody flying it | **Real.** It has sat on rails since; you may fly, dock, board, recover (permissions allowing). Touching it sets `changedUT` to your UT |
| `changedUT` > your UT + 5 s (changed in your future) | **Ghost** |
| Flown right now by a player more than 120 s from your UT (ahead or behind) | **Ghost**, whatever `changedUT` says |

A ghost is drawn and labelled with the time gap, has **no colliders**, is never a bubble partner, and cannot be
switched to, recovered, docked with or boarded. Harmony prefixes on the stock entry points (switching vessel, *Fly*
and *Recover* in the tracking station) refuse with a message.

Where a ghost is drawn:

- in orbit: on its orbit at your UT;
- landed and still: at its spot;
- under physics (atmosphere, sub-orbital, moving on the ground): its position at your time cannot be known.

The server refuses a vessel write that is more than 5 s older than the `changedUT` it holds.

**Consequence to accept:** whoever is furthest ahead and touches a shared vessel makes it a ghost for everyone behind
until they sync.

## Sync

**Sync** jumps your UT forward to another player's (their reported UT, extrapolated by the report's age). In flight it
is done on rails and only when a jump is safe; elsewhere the clock is set and orbits refreshed. A `TimeReport` goes to
the server at once. A Sync that would move anyone backwards is refused.

## Time inside a bubble

Players within 120 s of each other are a **time group** and are kept together automatically:

- **Behind** by 0.25 s to 120 s: jump forward (on rails), when landed or above the atmosphere; not while flying in
  atmosphere or sub-orbital. 3 s cooldown.
- **Ahead** by 20 to 250 ms: the game runs slightly slower (time scale 0.9 to 1) until the other catches up.
- More than 120 s apart: left alone. That is a deliberate warp; Sync is the player's choice.

Nobody jumps back. The simulator of a close approach never adjusts its own clock for its guests.

## Reconnect and repair

- A lost link does not send the player to the main menu. The bubble is unhooked (everyone flies their own ships
  alone), and the client reconnects with the same address and identity, retrying every few seconds.
- On return the universe snapshot is **merged** into the running game: local loaded vessels keep their state and are
  re-sent; others are updated, added or removed to match the server. The snapshot's UT is ignored; the player's clock
  goes on.
- **Digest:** every 10 s the client sends (id, `changedUT`) of every vessel it holds. The server answers with the
  updates and removals that make the client's set equal its own.

## Planned

- A marker with the time gap for ghosts under physics in the map and tracking station, and an in-flight gap label.
- A tracking-station notice with a Sync button on ghosts ("changed at Y2 D100").
- A warning before Sync skips one of the player's manoeuvre nodes or SOI changes.
- Group warp ("warp with me") for a synced group.
