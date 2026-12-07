# Contributing to Conjunction

Thanks for wanting to help. Conjunction is a multiplayer mod for KSP 1.12.5, made by SpaceODY / ODY Studios and
licensed under [MIT](LICENSE). It is in **beta**: the systems underneath are still changing, so talk to us before
starting anything large.

**Pull requests and suggestions are preferred over forks.** Open an issue or a pull request here and the change
reaches every player. Forks are allowed under the MIT license, but must not use the ODY / SpaceODY names, logo or
wordmark, or claim to be official (see [TRADEMARKS.md](TRADEMARKS.md)).

Read first: the [Developer Docs](docs/dev/README.md), especially [architecture.md](docs/dev/architecture.md) and its
design rules.

## Ways to help

- **Play and report bugs.** Good bug reports are the most useful contribution right now.
- **Request or test mod support.** Tell us which mods you play with and what breaks.
- **Improve the docs.** Corrections and clearer wording are always welcome.
- **Code.** Fixes and features, after an issue has been discussed (see below).

## Issues

Use the [issue templates](https://github.com/SpaceODY/Conjunction/issues/new/choose).

**Bug reports** need:
- what happened and what you expected;
- exact steps (craft, scene, what other players were doing);
- the Conjunction version (shown in the in-game window) and whether it is the client, the server or both;
- your other mods (or "stock only");
- `KSP.log` (lines with `[Conjunction]` matter most) and, for hosts, the server log.

Check logs before you attach them: `KSP.log` can contain your user name in file paths. **Never attach
`identity.cjid`**: it is your identity key.

**Mod support requests** need the mod, its version and link, and what goes wrong in multiplayer.

**Feature ideas:** describe the problem it solves for players or hosts, not only the solution. Check
[status.md](docs/status.md) first; it may already be planned.

**Security problems:** do not post details in public. Use the [private report form](https://github.com/SpaceODY/Conjunction/security/advisories/new); see [SECURITY.md](SECURITY.md).

## Pull requests

1. **Open or comment on an issue first** for anything beyond a small fix, so we agree on the approach before you
   write it.
2. Branch from **`dev`** and open the pull request against **`dev`**. `main` only receives tested releases.
3. Keep a pull request to one change. Separate refactors from behaviour changes.
4. Fill in the pull request template: what changed, why, how you tested it, and what you did not test.

Before you open it:

- [ ] Builds with **0 errors** ([building.md](docs/dev/building.md)).
- [ ] Tested in game on a clean KSP 1.12.5 copy, or the PR says clearly that it was not.
- [ ] Follows the design rules: game state on the main thread only, one authority for contact, time never moves
      backwards, stock behaviour changed only through Harmony (one patch per try/catch), no KSP files written.
- [ ] Any change to the wire format bumps `Protocol.Version` ([protocol.md](docs/dev/protocol.md#versioning)).
- [ ] Docs updated: the player or host guide if users see the change, the developer docs if a system changed, and
      [status.md](docs/status.md) if a feature's state changed.
- [ ] No personal data: no real names, e-mail addresses or local paths in code, comments, logs or commits.

## Code style

- C#, matching the surrounding code: clear names, comments that say *why*, not *what*.
- Shared code (`src/Conjunction.Shared`) must not use Unity or KSP types.
- The plugin targets .NET Framework 4.7.2 on KSP's Mono: no new third-party DLLs or framework references without
  checking they load in KSP.
- No new dependencies on the server without discussing it first.

## Original work only

Conjunction is original code. Do not copy code from other KSP multiplayer mods (such as LunaMultiplayer or
DarkMultiPlayer), from KSP itself, or from any source whose license does not allow it under MIT. Ideas are fine; code
is not. If you include third-party code with a compatible license, keep it in `third_party/` with its license.

## License and names

By contributing you agree that your contribution is licensed under the [MIT license](LICENSE). The project's names
and logos are not part of the license: see [TRADEMARKS.md](TRADEMARKS.md).

Conjunction is developed with the help of Claude (Anthropic), credited as a co-author on commits. AI-assisted
contributions are welcome under the same rules as any other: you are responsible for understanding and testing what
you submit.
