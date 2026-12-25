# Contributing to Tether

Read `AGENTS.md` first: it lists the non-negotiable test guards and platform
pitfalls (zero external process dependencies, offline Web Player rules, the
echo-free Android audio contract, Keep-Alive vs chunked uploads, local-only
security, and sequential `dotnet` commands).

## Setup

1. Install the .NET 10 SDK.
2. For the Android companion: `powershell -ExecutionPolicy Bypass -File tools\setup-toolchain.ps1`.
3. Build and test:

```powershell
dotnet build Tether.slnx -c Release --nologo
dotnet run --project tests\Tether.Media.Tests\Tether.Media.Tests.csproj -c Release --no-build
```

## Pull request checklist

- `dotnet build` finishes with `0 Warning(s), 0 Error(s)`.
- Every test passes (`0 failed`); add or update tests for the change.
- Any change to `PlayerPage.cs` passes `node --check` on all scripts.
- Security-sensitive routes keep auth, View-Only and local-only checks.
- Temporary files are removed before opening the PR.

## Commit style

Conventional Commits (`feat:`, `fix:`, `security:`, `docs:`, `chore:`), one
focused change per commit, no secrets or signing keys in history.
