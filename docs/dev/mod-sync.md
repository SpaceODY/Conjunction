# Mod sync

*Describes Conjunction 0.10.x. Subject to change: see [the Developer Docs notice](README.md). Most of this page is
**in testing** on the launcher branch.*

## Principles

- **The server publishes, never hosts, mods.** Most mod licenses forbid redistribution. Every file is fetched from its
  author's own download host.
- **Built on [CKAN](https://github.com/KSP-CKAN/CKAN) metadata.** CKAN's client is MIT and its index of mods (NetKAN)
  is CC0. A server's mod list is a CKAN metapackage, so hosts can make one with tools they already know.
- **Visual-only mods** (such as Scatterer and EVE, once supported) are each player's choice and are not enforced.
- **Known-incompatible mods block, with no override.** A blocked mod stops the server from starting and the client
  from connecting, naming the mod.
- **Verified mods.** Conjunction ships a list of mods and versions tested with it. An unverified mod, or one newer than
  the newest verified version, gives a warning, not a refusal.

## Today (available)

The join check compares KSP version, DLC and a hash of the loaded part names (after ModuleManager) with the reference
install. `PartsCheck` sets refuse / warn / off. It cannot see module changes made by patches or code-only mods.

## The modpack (in testing)

- The host puts a CKAN metapackage at `data/modpack.ckan` (exact `depends` versions). CKAN's *Export modpack* produces
  one.
- No file: the stock pack (Conjunction at the server's version, Harmony, ModuleManager, KSP 1.12.5).
- A broken pack, or one that contains a blocked mod: the server refuses to start.
- Clients fetch it with an unconnected query on the game port (paged, compressed JSON), before KSP starts.

## The launcher (in testing)

The Conjunction launcher (`src/Conjunction.Launcher`, Windows) is planned to become the only way to start Conjunction.

1. A server list with status and ping, like a game server browser.
2. Joining: fetch the server's modpack, scan the player's KSP install (CKAN's registry first, then other `GameData`
   folders and DLL versions), and compare.
   - **Block:** KSP version differs; a blocked mod is installed or in the pack; a required mod is missing or a
     different version. Versions compare numerically, ignoring a `v` prefix, CKAN epochs, build metadata and trailing
     `.0`.
   - **Warn:** a mod not on the server's list (and not visual-only), unverified, or newer than verified.
3. If every block can be fixed by installing or replacing a required mod, the launcher offers **Install with CKAN**,
   running CKAN's command line headless against the player's KSP folder. Mods a player installed by hand are not
   touched; the launcher asks the player to remove them.
4. It writes a short-lived, one-use launch ticket and starts KSP with the server as a launch argument. The plugin
   accepts the ticket, and the main menu's *Start Game* becomes **Enter Universe**.

The ticket is a "please use the launcher" gate, not a security measure: the server-side checks are what stop cheating.

## Planned

- A wider join check: hashes of every gameplay DLL in `GameData` (Squad excluded, visual-only exempt) and of the
  ModuleManager result, so the server can refuse naming the exact mod that differs. A modified client can still lie;
  this catches mistakes.
- Updating Conjunction itself from a GitHub release (Conjunction is not in CKAN).
- Mods not in CKAN: the launcher shows the author's link for a manual download.
