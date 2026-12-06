# Network protocol

*Describes network protocol 17 (Conjunction 0.12.x). Source of truth: `src/Conjunction.Shared/Protocol.cs`.*

## Transport

- **UDP**, default port 7654, through [LiteNetLib](https://github.com/RevenantX/LiteNetLib) (MIT), vendored as source.
- Two kinds of delivery:
  - **Reliable ordered** for events: joins, vessel updates and removals, structural events, nations, progress.
  - **Unreliable sequenced** for fast state: vessel state, pilot input, robotics poses, clock packets. A lost packet is
    simply replaced by the next one; it never stalls the others. This is why Conjunction does not use TCP.
- **Encrypted:** every datagram is encrypted and authenticated (ChaCha20-Poly1305, keys from a per-session X25519
  exchange signed by the server's identity key); see [Handshake](#handshake) and [security.md](security.md).
- The connection times out after 10 s without traffic; the client then reconnects by itself
  ([time-and-ghosts.md](time-and-ghosts.md) covers what happens to the clock, the Player Guide covers what players see).

> **Planned:** a TCP fallback for networks that block UDP.

## Handshake

Protocol 16 first sets up an encrypted session, then joins.

**Key exchange** (LiteNetLib unconnected messages, the only packets ever sent in the clear):

| Message | Contents |
|---|---|
| `KX1` client to server | `CJX1`, protocol version, client X25519 ephemeral key, 32 random bytes, zero padding to 256 bytes |
| `KX2` server to client | `CJX2`, protocol version, server X25519 ephemeral key, 32 random bytes, server Ed25519 identity key, signature |
| `KXV` server to client | `CJXV`, server protocol and mod version (sent instead of `KX2` when the versions differ) |

The transcript hash is SHA-256 over a label, the version, both ephemeral keys, both random values and the server's
identity key; the server signs it. Each direction gets its own key: HKDF-SHA256 of the X25519 secret, salted with the
transcript. The client checks the signature and compares the server key with the one remembered for that address
(trust on first use). `KX2` is smaller than `KX1`, so the port cannot amplify traffic.

**Packet layer** (`SecureLayer`, a LiteNetLib `PacketLayerBase`): from then on every packet between the two endpoints,
including LiteNetLib's own connect, ack and ping packets, is `[0xC5][counter, 8 bytes][ChaCha20-Poly1305 ciphertext
and tag]`, 25 bytes of overhead. The nonce is the counter; the first 9 bytes are authenticated. Replays are dropped
with a sliding window. An endpoint without a session can reach LiteNetLib only with the key exchange.

**Join.** The join data then travels inside LiteNetLib's (now encrypted) connect request (`HelloInfo`):

| Field | Purpose |
|---|---|
| Protocol version | Must equal the server's `Protocol.Version` exactly |
| Conjunction version | Informational (`Protocol.ModVersion`) |
| KSP version, DLC list | Must match the reference install |
| Part count, part-list hash | SHA-256 of the sorted loaded part names after ModuleManager; compared per `PartsCheck` |
| Player name | 1 to 24 characters. A label: the account is the key |
| Player key | Ed25519 public key: the player's identity |
| Login signature | Signature over a label, the session transcript and the name: proves the key, for this server and session only |
| Password proof | HMAC-SHA256 of the transcript, keyed by a hash of the server password; empty when none was typed |
| Old-secret proof | Empty, except once after a `LegacyProof` refusal: HMAC-SHA256 of the transcript and name, keyed by the SHA-256 of the 0.10 secret the server already stores. The secret itself is never sent |
| Machine id | Optional, last: a hash of the game's device id, for machine bans (the server salts it again before storing). Client-reported, so a deterrent only |

A refusal carries a `RefuseReason` and readable text: `BadRequest`, `ProtocolMismatch`, `KspVersionMismatch`,
`DlcMismatch`, `PartsMismatch`, `BadName`, `NameInUse`, `WrongSecret` (the name belongs to another key), `ServerFull`,
`WrongPassword`, `Banned`, `LegacyProof` (a 0.10 account: prove the old secret once), `BadIdentity` (no session, or the
signature does not verify).

The **reference install** is the first player who ever joins; it is stored in `universe.json` and cleared with the
`reset-reference` console command.

> **Planned:** the part hash sees added and removed parts, not module changes made by patches, and not code-only mods.
> A wider check (hashes of gameplay DLLs and of the ModuleManager result, naming the mod that differs) comes with mod
> sync ([mod-sync.md](mod-sync.md)).

## Clock sync

- Only monotonic clocks (`Stopwatch`, microseconds). Server time is the server's monotonic clock since start.
- NTP-style exchange (`TimeReq` / `TimeRep`, four timestamps). The server answers on its network thread, so there is no
  tick delay. 10 samples at 100 ms, then one per second.
- Estimate: the offset of the lowest round-trip sample among the last 8. The published value moves 25 % toward it per
  sample, and snaps if more than 50 ms off.
- Known limit: a link slower one way than the other shifts the estimate by half the difference. No NTP-style method
  can see that, which is one reason vessels near each other use relative frames.
- This clock is wall time shared with the server. It is separate from each player's **game** time (UT), which is per
  player.

## Messages

Every message starts with one `MsgType` byte. C = client, S = server.

| # | Name | Direction | Delivery | Content |
|---|---|---|---|---|
| 1 | `Welcome` | S→C | reliable | Your player id, server name, players online |
| 2 / 3 | `TimeReq` / `TimeRep` | C→S / S→C | unreliable | Clock sync |
| 4 / 5 | `PlayerJoined` / `PlayerLeft` | S→C | reliable | Roster changes |
| 6 | `Status` | C→S | reliable | Your current scene |
| 7 | `Roster` | S→C | reliable | Everyone's scene, ping, UT, simulator ranking (periodic) |
| 8 | `Feed` | S→C | reliable | Event feed lines |
| 10 | `EnterReq` | C→S | reliable | Ask for the universe snapshot |
| 11 / 12 | `SnapshotBegin` / `SnapshotEnd` | S→C | reliable | Snapshot framing (universe time, vessel count) |
| 13 | `LeaveUniverse` | C→S | reliable | Back at the main menu |
| 14 | `VesselUpdate` | both | reliable | Vessel id, name, `changedUT`, compressed vessel data |
| 15 | `VesselRemove` | both | reliable | Vessel id |
| 16 | `Control` | C→S | reliable | The vessel I am flying (or none) |
| 17 | `ControlState` | S→C | reliable | Map of vessel → pilot |
| 18 | `TimeReport` | C→S | reliable | My UT (the server never lowers it) |
| 20 | `State` | both | sequenced | Live state of a flown vessel, absolute plus relative to the anchor |
| 21 | `Delegate` | C→S | reliable | "Player N simulates the vessel I fly" (0 = myself again) |
| 22 | `Input` | C→S→simulator | sequenced | A guest pilot's controls |
| 23 | `Command` | C→S→simulator | reliable | Staging, part buttons, EVA, crew moves, field changes by a guest |
| 24 | `Perf` | C→S | reliable | Physics speed score, every 2 s in flight |
| 25 | `Digest` | C→S | reliable | (id, `changedUT`) of every vessel held; the server replies with repairs |
| 26 / 27 | `NationJoin` / `Nations` | C→S / S→C | reliable | Found or join a nation / all nations and memberships |
| 28 | `VesselMeta` | S→C | reliable | Owner, nation and permission rules per vessel |
| 29 / 30 | `Achieved` / `Board` | C→S / S→C | reliable | Progress milestone reached / the space-race board |
| 31 / 32 / 33 | `Currency` / `Tech` / `Progress` | C→S, C→S, S→C | reliable | Per-nation funds, science, reputation and tech |
| 34 | `VesselRules` | C→S | reliable | New permission rules (owner only) |
| 35 / 36 | `Kerbals` / `KerbalReport` | S→C / C→S | reliable | Astronauts and their owners |
| 37 | `Poses` | both | sequenced | Breaking Ground robotics positions |
| 38 | `PlayerScenario` | both | reliable | A player's own game state kept by the server (deployed science) |

Vessel data is the vessel's KSP `ConfigNode` text, deflate-compressed, with a size cap before and after inflating.

### Unconnected queries

> **In testing:** the launcher and server list use unconnected UDP queries on the game port that need no connection:
> a status ping (name, players, version) and a paged modpack query. Replies are never larger than the request and are
> rate-limited, so the port cannot be used to amplify traffic. These do not change the protocol version.
> From protocol 16 they pass through the same `SecureLayer` as everything else (client mode, before any session): marked
> clear, never sealed. A raw LiteNetLib packet without the layer's marker is dropped, so an old launcher gets no answer.

## Versioning

- `Protocol.Version` (a `ushort`) must change with **any** change to the wire format or to the meaning of a message.
  Client and server must match exactly; there is no negotiation.
- `Protocol.ModVersion` is the Conjunction release version (`0.12.0-b`; "-b" = beta, dropped for official releases), shown to players.
- A protocol bump means the server must be updated together with the clients. Say so in the release notes.
- New message types take the next free number. Never reuse a number.
