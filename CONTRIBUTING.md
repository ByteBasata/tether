# Contributing to Tether

Read `AGENTS.md` first: it lists the non-negotiable test guards and platform
pitfalls (zero external process dependencies, offline Web Player rules, the
echo-free Android audio contract, Keep-Alive vs chunked uploads, local-only
security, and sequential `dotnet` commands).

## Setup

1. Install the .NET 10 SDK matching `global.json`.
2. For the Android companion: `powershell -ExecutionPolicy Bypass -File tools\setup-toolchain.ps1`.
3. Build and test (dependencies are locked by `packages.lock.json`):

```powershell
dotnet restore Tether.slnx --locked-mode
dotnet build Tether.slnx -c Release --no-restore --nologo
dotnet run --project tests\Tether.Media.Tests\Tether.Media.Tests.csproj -c Release --no-build
```

If you intentionally change a NuGet dependency, update the lock file with
`dotnet restore Tether.slnx --force-evaluate` and commit the changed
`packages.lock.json`.

## Versioning

The single source of truth for the release version is `<Version>` in
`Directory.Build.props`. A release bump must update `SetupEngine.cs`
(`ProductVersion` and `DisplayVersion`), `AndroidManifest.xml` (`versionName`
and `versionCode`) and add a matching `CHANGELOG.md` section; CI fails if these
drift.

## Pull request checklist

- `dotnet build` finishes with `0 Warning(s), 0 Error(s)` (warnings are errors).
- Every test passes (`0 failed`); add or update tests for the change.
- Locked restore (`dotnet restore Tether.slnx --locked-mode`) succeeds.
- Any change to `PlayerPage.cs` passes `node --check` on all scripts.
- Security-sensitive routes keep auth, View-Only and local-only checks.
- Android changes build with `tools\build-tablet-app.ps1` and pass `apksigner verify`.
- Temporary files are removed before opening the PR.

## Commit style

Conventional Commits (`feat:`, `fix:`, `security:`, `docs:`, `chore:`), one
focused change per commit, no secrets or signing keys in history. Do not commit
PFX files, keystores, or passwords; release signing keys live in GitHub Actions
secrets only.
