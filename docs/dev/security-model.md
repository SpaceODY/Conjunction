# Security model

*Describes Conjunction 0.10.x. Subject to change: see [the Developer Docs notice](README.md).*

This page describes the design at a high level. It is not an audit, and it leaves out specific limits that would only
help an attacker.

## Goal

A server should be safe to host for strangers: a modified client must not be able to crash the server, damage the
universe, take things it has no rights to, or reach the host machine.

## What the server trusts

| From a client | Trusted? |
|---|---|
| Live physics in a bubble it simulates | **Yes.** No design that keeps KSP off the server can avoid this |
| Its own vessel's state while it pilots it | Yes, for that vessel only |
| Anything about vessels it has no rights to | No: refused |
| Career gains | Within limits: capped per player over time |
| Its clock reports | Within limits: bounded by how fast its time could really have moved |
| Its handshake (version, parts) | For catching mistakes, not cheating: a modified client can lie about its install |

## What the server checks

- **It never runs code it receives.** Vessel data is treated as data. Compressed data has a size cap before and after
  inflating, so "zip bombs" are refused.
- **Permissions are enforced on the server.** A player who may not see a vessel is never sent it. A client cannot
  change, delete or fly a vessel it has no rights to, whatever it sends.
- **Message validation and limits:** size caps on every message, caps on vessels per player and on progress entries,
  per-player rate limits. A client that keeps sending malformed messages is disconnected (`MaxBadMessages`).
- **Identity:** a player name is tied to an identity secret; the server stores only its hash. Bans match the name and
  the identity, so a new name does not help.
- **Password:** optional; only a hash is sent.
- **Unconnected queries** (in testing: status ping, modpack) are rate-limited and never answer with more bytes than
  they received, so the port cannot be used to amplify traffic.
- **Fuzzing:** the server is tested against large amounts of random and malformed packets.

## Web admin page

- Its own TCP port, separate from the game, listening on `127.0.0.1` only unless the host chooses another address.
- The admin password is stored as a salted PBKDF2 hash. A random one is generated on first start and printed to the
  console only.
- Session cookie is HttpOnly and SameSite=Strict, with idle and absolute timeouts.
- Every change needs a per-session CSRF token and a same-origin request.
- The page only answers to its own host names, which blocks DNS rebinding.
- Repeated wrong passwords lock the address out for a growing time.
- A strict Content-Security-Policy; no inline scripts; player-supplied text is never inserted as HTML.
- It is plain HTTP by design: run it on loopback, over an SSH tunnel, or on a private network such as Tailscale.

## Client side

- The client changes KSP only in memory, through Harmony; it writes no game files.
- The identity secret is stored in the client's settings file and sent only to servers the player joins.

> **Planned:** the identity key pair. The client will keep a private key and prove it holds it, so servers never see
> anything that would let them act as the player elsewhere.

## Reporting a vulnerability

Please do not post details publicly. Open an [issue](https://github.com/SpaceODY/Conjunction/issues) that only says
*security*, and you will be contacted for the details.
