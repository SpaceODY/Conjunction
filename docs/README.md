# Conjunction documentation

These pages are also published as a website: [spaceody.github.io/Conjunction](https://spaceody.github.io/Conjunction/).

## Service status

![Public server list status](https://img.shields.io/endpoint?url=https%3A%2F%2Fconjunction-list.spaceody.workers.dev%2Fv1%2Fhealth)
![Official demo server status](https://conjunction-list.spaceody.workers.dev/v1/official/badge.svg)

- **Server list:** the public server list in the launcher. If it's down, the launcher says so, and direct connect and
  your saved servers still work.
- **Official demo server:** up now; the badge shows whether it is online and how many players are on. See
  [The official demo server](official-server.md).

Pick the guide that fits you:

| You want to... | Read |
|---|---|
| Play for the first time | [Getting started](getting-started.md) |
| Try it right now on SpaceODY's public server | [The official demo server](official-server.md) |
| Learn how playing on a server works | [Player Guide](player-guide.md) |
| Understand the launcher, mod sync and personal mods | [The launcher and mods](launcher.md) |
| Run a server for your friends or community | [Server Host Guide](host-guide.md) |
| Understand how Conjunction works, or contribute code | [Developer Docs](dev/README.md) and [CONTRIBUTING.md](../CONTRIBUTING.md) |
| See what works today and what is still coming | [Feature status](status.md) |

The [main README](../README.md) is the short overview of the project.

## How these docs are kept up to date

Conjunction is in active development. To keep the docs honest:

- Every page says at the top which version it describes.
- Anything not in the current build is marked like this:

  > **Planned:** a short note on what is coming.

  or, for work that is built but not yet released:

  > **In testing:** what exists and what still has to be checked.

- [status.md](status.md) is the one list of features and their state. When a feature lands, its row changes there
  first, then the guides that mention it drop their *Planned* or *In testing* note.
