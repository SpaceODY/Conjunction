# Identity and encryption

*Describes Conjunction 0.12.x, network protocol 17. Subject to change: see [the Developer Docs notice](README.md).*

How a player proves who they are, how the server proves who it is, and how traffic is protected. The wire format is in
[protocol.md](protocol.md#handshake); the wider trust model is in [security-model.md](security-model.md).

## Goals

1. A player is a **key**, not a name. Nothing a server, or anyone on the network, sees can be used to join any server
   as that player.
2. The **server proves its identity** to the client too, so a stranger's server cannot pose as a known one.
3. **All traffic is encrypted and authenticated**: no password, chat-like feed, name or vessel crosses the network
   readable, and nothing can be altered or replayed.
4. It runs inside KSP 1.12.5 (Unity 2019.4, Mono, .NET Framework 4.7.2) and on the .NET server, from the same source.

## Primitives

| Use | Algorithm |
|---|---|
| Player and server identity | Ed25519 (RFC 8032) |
| Key exchange, one per session | X25519 (RFC 7748), ephemeral on both sides |
| Key derivation | HKDF-SHA256 (RFC 5869), one key per direction |
| Packet encryption | ChaCha20-Poly1305 (RFC 8439), 96-bit nonce from a 64-bit packet counter |
| Password proof | HMAC-SHA256 |
| Exported identity with a password | PBKDF2-HMAC-SHA256 (310 000 iterations) + ChaCha20-Poly1305 |

Mono and .NET Framework 4.7.2 have none of Ed25519, X25519 or ChaCha20-Poly1305, and KSP's `Managed` folder cannot take
extra assemblies safely, so the needed parts of **BouncyCastle C# 2.6.2** are vendored as source in
`third_party/BouncyCastle` and compiled into both the plugin and the server (see its `README-CONJUNCTION.md`). Hashes,
HMAC and random numbers come from `System.Security.Cryptography`. The test suite checks the RFC test vectors against both
builds (the plugin's net472 copy is loaded and run as well), and that the two builds interoperate byte for byte.

## Session set-up

```
client                                                   server
  KX1  ephemeral X25519 key, 32 random bytes, padding  ->
                                                       <-  KX2  ephemeral X25519 key, 32 random bytes,
                                                                server identity key, Ed25519 signature over transcript
  [check signature; compare server key with the pinned one]
  [both: keys = HKDF(X25519 secret, salt = transcript)]
  ===== everything from here is sealed with ChaCha20-Poly1305 =====
  connect request: name, player key, Sign(player key, "conjunction-login-v1" | transcript | name),
                   password proof = HMAC(SHA-256(password), transcript)                               ->
                                                       <-  accept or refuse (sealed)
```

The **transcript** is SHA-256 of a label, the protocol version, both ephemeral keys, both random values and the
server's identity key. It is the challenge: the server's random value makes it fresh, and it names the server.

- **No replay.** A login signature verifies only against the transcript of the session it was made for.
- **No relay.** A malicious server that receives a player's login cannot use it on another server: the other server's
  transcript has a different server key and different random values.
- **No secret on the wire.** The private key never leaves the player's PC. The server password is proved with an HMAC
  over the transcript; it is never sent, and the proof is useless outside the session.
- **Forward secrecy.** Session keys come from ephemeral X25519 keys that are thrown away; a stolen identity key does not
  decrypt recorded traffic.

## Server identity (trust on first use)

The server makes `server-identity.key` (Ed25519) in its data folder on first start and signs every key exchange with
it. The client remembers the key per address in `known_servers.txt` the first time it connects successfully. A
different key at that address later is **refused before the player logs in** ("the server has a different identity
than last time"). *Forget server key* in the window clears the pin, for a host who really reinstalled. The fingerprint
(16 bytes of SHA-256 of the key, as hex in groups of four) is shown on the server console and in the client once
connected, so players can compare it with what the host tells them.

Honest limit: on the very first connection there is nothing to compare with. Someone able to intercept that first
connection could pose as the server to that player (and test passwords against the proof offline), but still cannot
log in elsewhere as the player.

## The packet layer

`SecureLayer` is a LiteNetLib `PacketLayerBase`, so it wraps every datagram, including LiteNetLib's own connect, ack,
ping and MTU packets:

- Sealed packet: `[0xC5][counter, 8 bytes little-endian][ciphertext][16-byte tag]`, 25 bytes of overhead. The marker
  and counter are authenticated as associated data.
- Clear packet: `[0xC0][LiteNetLib packet]`, accepted only for LiteNetLib unconnected messages (the key exchange), and
  on the client only before its session exists. An endpoint that has not completed a key exchange cannot reach
  LiteNetLib at all.
- Replay protection: a 1024-packet sliding window per direction; older or repeated counters are dropped.
- Server side, sessions are per address and port. A finished key exchange is *pending* until the first packet opens
  with it, so a forged key exchange from a spoofed address cannot replace a live session. Unused key exchanges expire
  after 30 s, idle sessions after 2 min; both are capped in number.
- Key exchanges cost the server two curve operations, so they are rate limited per source address and in total, and
  the answer (`KX2`, 166 bytes) is smaller than the request (`KX1`, 256 bytes): no amplification.

## Accounts

The server's `universe.json` keeps players by name, each with its `PublicKey`. The key is the account; the name is a
label:

- Joining with a known key under a **new, free** name renames the account everywhere it is referenced (vessel owners,
  grants and finds, astronauts, nation founder, race board, bans). A taken name keeps the old label and tells the player.
- A name that belongs to another key is refused (`WrongSecret`).
- **Bans** record the key (`BanRecord.Identities` entry `key:<public key>`) as well as the name, so a new name does not
  help. Bans made before 0.11 hold `secret:<hash>` and still refuse that player. IP and machine bans work as before.
- Admin commands: `identities`, `rename <player> <new>`, `release <player>`.

## Moving 0.10 accounts (protocol 15)

Protocol 15 identified a player by a random secret, sent raw to every server, which stored its hash. On first start
0.11 moves that secret out of `GameData/.../settings.cfg` into the identity file as `legacy`. A 0.11 server that has
the name with only a secret hash refuses the first join with `LegacyProof`; the client then reconnects once with a
proof: an HMAC of the session transcript and the name, keyed by the hash of the old secret (the value the server
already stores). The secret itself never leaves the PC, so a server that asks for it, honest or not, learns nothing it
can use on another server. The server checks the proof, binds the key to the account and deletes the hash.
Honest limit: every 0.10 server the player ever joined received the raw secret, so its operator could still claim
that player's not-yet-moved accounts on other servers. Hosts can `release` a name, and a moved account is safe.

## The identity file

`identity.cjid` (per test profile `identity-<profile>.cjid`) in `%APPDATA%\Conjunction`, `~/.config/conjunction`
(or `$XDG_CONFIG_HOME/conjunction`), or `~/Library/Application Support/Conjunction`; `CONJUNCTION_HOME` overrides it.
It is text: format version, public key, private key (the 32-byte Ed25519 seed), creation time, and the 0.10 secret if
there was one. On Linux and macOS it is written with mode 0600. An export with a password replaces the private key
with `kdf`, `iterations`, `salt`, `nonce` and `sealed` (the seed sealed with a key from PBKDF2, the public key as
associated data). Import checks that the private key matches the public key and keeps the replaced file.

## What the client accepts from a server

The client treats the server as untrusted: messages have size caps, counts are bounded by the message size, compressed
data is capped before and after inflating, vessel and astronaut data is parsed as data only, and no file path or code is
taken from a server. The server cannot reach the identity file: nothing in the protocol reads or writes local files.

## Cost

Measured by the test suite on the .NET 8 server build (a desktop PC):

| What | Cost |
|---|---|
| One join (key exchange, login signature and its check, both sides together) | about 0.7 ms CPU |
| Seal and open a 64-byte packet | about 2.6 us |
| Seal and open a 1200-byte packet | about 9 us (about 140 MB/s) |
| Bandwidth | 25 bytes per datagram |

The plugin runs the same code on Mono, which is slower than .NET 8 but far inside a frame at Conjunction's packet rates.
