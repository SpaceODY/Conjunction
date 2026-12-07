# The official demo server

*For players. Describes the official server as of Conjunction 0.12.x.*

![Official demo server status](https://conjunction-list.spaceody.workers.dev/v1/official/badge.svg)

Want to try Conjunction without a friend or a server of your own? SpaceODY runs one public server that anyone can
join, and it is up now. Look for **Conjunction Official Demo** in the launcher's **Public** server list.

## What it is

- **Open around the clock**, as far as the hosting allows (see [Limits](#limits)). There is no uptime promise.
- **Sandbox** mode on KSP 1.12.5.
- **A few small mods** on top of stock: MechJeb2, Atmosphere Autopilot, Kerbal Joint Reinforcement Continued,
  FreeIVA and Hangar Extender Extended. The launcher lists them and installs them for you before you join.
  This server is modded. Modded installs aren't guaranteed to work; expect bugs and continue at your own risk.
- **Up to 30 players** at a time. If it is full, try again later.
- **Up to 8 vessels per player.** Debris, flags, EVA kerbals and deployed science don't count. To launch
  something new once you have 8, recover or terminate one first.
- **No scheduled world reset** right now. If that changes, resets will be announced on the server first. It is still
  a place to try things out: don't count on keeping anything you build there.

## Is it up right now?

The badge at the top of this page is live. It shows **online** (with the number of players), **offline**, or
**not available** when there is no official server at the moment. In the launcher, its row in the Public list shows the players and ping.
If it says offline, nothing is wrong with your Conjunction: the server is down for now, so try again later or pick
another server from the public list.

> **Planned:** a demo server card in the launcher with the same status.

## How to tell it's really ours

Anyone can name their server anything, so **don't go by the name.** In the launcher, the official server carries an
**Official** badge. The badge is tied to the server's identity key, not its name, and the launcher checks it again when
you join, so another server can't copy it. Servers that aren't SpaceODY's can't use "Official" or "SpaceODY" in their
names on the public list.

> **Planned:** the **Official** badge in the launcher. Until it lands, the name rule above is what tells the official
> server apart: only SpaceODY's server can be listed as "Conjunction Official Demo".

## Limits

- SpaceODY hosts it on a small rented VPS (RackNerd, Chicago: 2 vCPU, 2 GB RAM). It can be slow, full or offline,
  and may be taken down for maintenance without notice.
- It's a small machine. Huge stations or hundreds of pieces of debris may be removed to keep it playable.
- SpaceODY may kick or ban players who wreck the server for others.
- If it's down, see the [public server list](getting-started.md) for other servers, or
  [host your own](host-guide.md).

## What the server sees

Like any Conjunction server, it sees your player name, your identity key, your vessels and your IP address (to send
you data). It keeps a daily copy of the world for two weeks. Its logs, including the addresses of players who joined, are kept for about a week.
See [PRIVACY.md](../PRIVACY.md) for how Conjunction handles your data in general.
