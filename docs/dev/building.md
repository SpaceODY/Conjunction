# Building

*Describes Conjunction 0.10.x.*

## Requirements

- **.NET 8 SDK** (builds every project, including the .NET Framework 4.7.2 plugin through reference assemblies).
- A **KSP 1.12.5** install with **Harmony** in `GameData/000_Harmony`. The plugin compiles against the assemblies in
  `KSP_x64_Data/Managed` and `0Harmony.dll`. These are never committed to this repository.

> **Planned:** the server moves to .NET 10. This page will list the new SDK when it does.

## Client plugin

```sh
dotnet build src/Conjunction.Client -c Release -p:KspDir="C:/path/to/Kerbal Space Program"
```

`KspDir` is the folder that contains `KSP_x64.exe`. The output is a single `Conjunction.dll` (the shared code and
LiteNetLib are compiled in). Install it as `GameData/Conjunction/Plugins/Conjunction.dll` in a KSP copy used only for
testing.

Rules for the plugin:

- It runs on KSP's Mono, which lacks some framework assemblies (for example `System.Runtime.Serialization`). Never add
  a third-party DLL or a framework reference without checking that every assembly it needs exists in KSP's `Managed`
  folder. This is why LiteNetLib is compiled in as source.
- Harmony and Unity references are `Private=false`: they are never copied into the output.

## Server

```sh
dotnet publish src/Conjunction.Server -c Release -r win-x64   --self-contained true -p:PublishSingleFile=true -p:DebugType=none
dotnet publish src/Conjunction.Server -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=none
```

The result is one self-contained file per platform; hosts need no .NET install. `linux-arm64` builds the same way and
is planned as an official target.

## Launcher (in testing)

`src/Conjunction.Launcher` is a WPF app (.NET Framework 4.7.2, Windows only) that builds to one
`ConjunctionLauncher.exe`. It lands with the launcher branch.

## Release builds

- `src/Directory.Build.props` makes builds deterministic and maps source paths, so built files carry no folder names
  from the build machine. Keep it that way: never commit a change that embeds local paths.
- Never commit built DLLs or EXEs, or any KSP or Squad file (`.gitignore` covers them).
- A release contains:
  - client: `GameData/Conjunction/` (plus links to Harmony and ModuleManager, which are not redistributed with it);
  - server: `ConjunctionServer.exe` and `ConjunctionServer` for each platform.

## Testing

The maintainer runs an automated test suite and scripted in-game scenarios before anything is merged to `main`; these
are not part of the public repository. For a contribution, please:

1. Build the client and server with **0 errors**.
2. Test in game on a clean KSP 1.12.5 copy with only Harmony, ModuleManager and Conjunction, ideally with two KSP
   instances on one PC connected to a local server (start the second with a different `-conj-profile <id>` argument so
   each has its own player name and identity).
3. Check `KSP.log` for lines with `[Conjunction]` and for exceptions.
4. Describe in the pull request what you tested and what you did not.
