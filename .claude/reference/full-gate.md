# Full gate: AiDevHelpers.IdeHelpers (local)

Run from the repo root. Fix every error and warning, then re-run until clean.

1. Sync: `git pull --ff-only origin wip`
2. Outdated: `dotnet list AiDevHelpers.IdeHelpers.slnx package --outdated` (report only; bump only if asked)
3. Clean: `dotnet clean AiDevHelpers.IdeHelpers.slnx`
4. Build: `dotnet build AiDevHelpers.IdeHelpers.slnx --no-incremental -m:1` (must show 0 warnings)
5. Test: `dotnet test AiDevHelpers.IdeHelpers.slnx --no-build -m:1` (every test project must report Failed: 0)

Notes:
- The solution includes net48 and net10.0-windows targets; the Vs projects need the .NET Framework SDK.
- CI builds the library projects only (see the Release and CI workflows); this gate builds everything.
