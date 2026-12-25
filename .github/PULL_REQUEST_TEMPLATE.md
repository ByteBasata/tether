## Summary

<!-- What changed and why? Link the issue: Fixes #123 -->

## Type of change

- [ ] Bug fix
- [ ] New feature
- [ ] Security hardening
- [ ] Documentation
- [ ] Refactor / chore

## Verification

- [ ] `dotnet build Tether.slnx -c Release --nologo` finishes with `0 Warning(s), 0 Error(s)`
- [ ] `dotnet run --project tests\Tether.Media.Tests\Tether.Media.Tests.csproj -c Release --no-build` passes with `0 failed`
- [ ] `node --check` passes on every `<script>` block in `PlayerPage.cs` (if touched)
- [ ] `tools\build-tablet-app.ps1` succeeds (if Android changed)
- [ ] New or updated tests cover the change

## Guardrails

- [ ] No external process or binary dependencies added to `src/*/Media/**`
- [ ] Offline Web Player forbidden literals and ES5 rules preserved (if `PlayerPage.cs` touched)
- [ ] Android `/audio/stream` block and `?nativeAudio=1` contract preserved (if Android touched)
- [ ] New private routes sit after the PIN guard and respect View-Only mode
- [ ] No secrets, signing keys, or temporary files in the diff

## Screenshots / notes

<!-- Optional: before/after captures or anything reviewers should know. -->
