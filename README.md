# AiDevHelpers.IdeHelpers

Libraries for the IDE-facing code in AiDevHelpers: contracts, routing, the dotnet solution backend, the Visual Studio actions and the shared engines.

| Project | Holds | Targets |
| --- | --- | --- |
| `AiDevHelpers.IdeHelpers.Common` | Solution backend contracts (`ISolutionBackend`, `SolutionCreate`, `BackendResult`) | net48, net10.0-windows |
| `AiDevHelpers.IdeHelpers.Core` | Instance routing, backend selection, preferred-IDE files, custom backend registry and hash check | net48, net10.0-windows |
| `AiDevHelpers.IdeHelpers.Dotnet` | `dotnet new` solution backend, template list, plan and confirm | net10.0 |
| `AiDevHelpers.IdeHelpers.Engines` | Engine code shared by the Visual Studio bridge and the Roslyn helper | net48, net10.0-windows |
| `AiDevHelpers.IdeHelpers.Vs` | Visual Studio DTE actions and output slicing (loads in the VS 2026 extension host) | net48 |

## Status

Pre-release. Not published. The `Vs` project is the Visual Studio extension host code and is not packed into the NuGet package; it ships through the VSIX.

## Build and test

Check out the submodules first: `git submodule update --init --recursive`.

```
dotnet test AiDevHelpers.IdeHelpers.slnx
```

Each repo runs its own standards test (`StandardsTests`): every project it owns declares `Nullable` and `ImplicitUsings`, and targets an allowed framework. The net48 projects are listed with a reason in that test.

## Backends

A solution is created by one backend: `dotnet` (this repo), `vs` (Visual Studio, through its bridge), `vscode` (dotnet creates the file, VS Code opens the folder), or a custom backend registered in the user's global settings. Custom backends run only from a private copy whose SHA-256 matches the pinned hash.
