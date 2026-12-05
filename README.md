# Conjunction

A multiplayer mod for Kerbal Space Program 1.12.5: a shared, persistent universe on a dedicated server, with real-time
physics between players who fly near each other (docking, formation flight, collisions) and a clock that never runs backwards.

**Status:** in development, not yet released. Bug reports and mod-support suggestions are welcome in
[Issues](../../issues).

## Requirements (players)
- KSP 1.12.5
- Harmony and ModuleManager

## Source layout
- `src/Conjunction.Client`: the KSP plugin (.NET Framework 4.7.2), installs to `GameData/Conjunction/Plugins`
- `src/Conjunction.Server`: the dedicated server (.NET 8 console app)
- `src/Conjunction.Shared`: the wire protocol and code shared by both
- `third_party/LiteNetLib`: networking library (MIT), vendored with small patches listed in `README-CONJUNCTION.md`

## Building
Needs the .NET 8 SDK and a KSP 1.12.5 install with Harmony, for the reference assemblies (those are never committed here).
```
dotnet build src/Conjunction.Client -c Release -p:KspDir="C:/path/to/Kerbal Space Program"
dotnet publish src/Conjunction.Server -c Release -r win-x64
```

## Credits
Created by SpaceODY, developed together with Claude (Anthropic), credited as co-author on commits.
LiteNetLib by RevenantX and contributors (MIT).

## License
MIT, see LICENSE. LiteNetLib keeps its own MIT license in third_party/LiteNetLib/LICENSE.txt.
