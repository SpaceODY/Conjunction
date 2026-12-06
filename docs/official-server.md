# The official demo server

*For players. Describes the official server as of Conjunction 0.12.x.*

> **In testing:** the server and the **Official** badge are being set up for the first beta. Until then this page
> describes the plan.

![Official demo server status](https://conjunction-list.spaceody.workers.dev/v1/official/badge.svg)

Want to try Conjunction without a friend or a server of your own? SpaceODY runs one public server that anyone can
join. Look for it in the launcher's public server list.

## What it is

- **Open around the clock**, as far as the hosting allows (see [Limits](#limits)). There is no uptime promise.
- **Close to stock.** It runs stock KSP 1.12.5 in **sandbox** mode. It may add a few small mods that make messing
  around more fun. If it does, the launcher lists them and installs them for you before you join.
- **Up to 12 players** at a time. If it is full, try again later.
- **The world resets every week**, on Monday at 10:00 UTC (4 AM US Central). Players on the server get a warning
  10 minutes before. Anything you build there is temporary: it's a place to try things out, not to keep a career.

## Is it up right now?

The badge at the top of this page is live. It shows **online** (with the number of players), **offline**, or
**not available** when there is no official server at the moment. The launcher shows the same status on its official demo server card.
If it says offline, nothing is wrong with your Conjunction: the server is down for now, so try again later or pick
another server from the public list.

> **In testing:** the status badge and the launcher card.

## How to tell it's really ours

Anyone can name their server anything, so **don't go by the name.** In the launcher, the official server carries an
**Official** badge. The badge is tied to the server's identity key, not its name, and the launcher checks it again when
you join, so another server can't copy it. Servers that aren't SpaceODY's can't use "Official" or "SpaceODY" in their
names on the public list.

> **In testing:** the Official badge in the launcher.

## Limits

- It runs on Oracle Cloud's free tier, so it is **subject to Oracle's limits, capacity and bandwidth at any moment.**
  It can be slow, full or offline, and Oracle may stop or reclaim it without notice.
- It's a small machine. Huge stations or hundreds of pieces of debris may be removed to keep it playable.
- SpaceODY may kick or ban players who wreck the server for others.
- If it's down, see the [public server list](getting-started.md) for other servers, or
  [host your own](host-guide.md).

## What the server sees

Like any Conjunction server, it sees your player name, your identity key, your vessels and your IP address (to send
you data). It keeps rolling backups of the world for a few hours, a daily copy for two weeks, and an archive of each
week's world for eight weeks. Its logs, including the addresses of players who joined, are kept for about a week.
See [PRIVACY.md](../PRIVACY.md) for how Conjunction handles your data in general.
