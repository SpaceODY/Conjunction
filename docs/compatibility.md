# Which client works with which server

Conjunction has two version numbers:

- The **release** (for example 0.12.0-b; a "-b" marks a beta, official releases drop it) is the download you install.
- The **protocol** is the language the game and the server speak to each other. It only changes when what they send each other, or a gameplay rule both sides must share, changes. A fix that touches only the game or only the server keeps the protocol, so nobody has to update for it.

Each release speaks a range of protocols, from its oldest to its newest. A game and a server work together when their ranges overlap, and they use the newest protocol both speak. When the ranges do not overlap, the server says which release it runs, and the launcher marks it "Other version".

| Release | Protocol | Speaks protocols | Notes |
|---|---|---|---|
| 0.10.0 | 15 | 15 | First test release |
| 0.10.1 | 15 | 15 | Fixes only: works with 0.10.0 |
| 0.11.0 | 16 | 16 | Player identity keys and encrypted connections |
| 0.12.0-b | 18 | 18 | Facilities, server-decided bubbles, chat, per-ship Recover and Terminate settings, launch bubbles. From here on, each side advertises its range |

Releases before 0.12.0 only speak one protocol each, so they work only with a server on the same protocol.
