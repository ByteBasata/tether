# AGENTS.md — Engineering & AI Handoff Guide for Tether

Read this file first before modifying any code in the Tether repository. Every rule below corresponds to either an automated test guard in `tests/Tether.Media.Tests` or a hard-won hardware/platform constraint verified on Windows 11 and an Android 10 hardware tablet.

## 1. Repository Map at a Glance

```mermaid
flowchart LR
    Core["Tether.Core (.NET 10)"] --> App["Tether.App (WPF Desktop)"]
    Core --> Setup["Tether.Setup (WPF Installer)"]
    App --> Tests["Tether.Media.Tests (205 tests)"]
    Tablet["Tether.Tablet (Android SDK 29 Java)"] --> Apk["artifacts/tether-tablet.apk"]
    Apk --> App
    App --> Exe["TetherSetup-1.0.1.exe (ZLIB SFX)"]
    Setup --> Exe
```

| Project / Folder | Stack | Responsibility |
| --- | --- | --- |
| `src/Tether.Core` | C# `.NET 10` (platform-neutral library) | HTTP/1.1 server, WASAPI loopback audio, pure C# ADB client/sync, UDP discovery, Windows Firewall manager, QR encoder, `MediaStore`, and embedded offline Web Player (`PlayerPage.cs`) |
| `src/Tether.App` | C# WPF `.NET 10` (`net10.0-windows10.0.19041.0`) | Desktop acrylic glass shell, `MediaWorkspace*.cs`, `ScreenCapture`, `ScreenStreamServer*.cs`, Win32 remote control/volume/telemetry/SFX, reverse tablet receivers, Light/Dark/System theme tokens |
| `src/Tether.Setup` | C# WPF `.NET 10` | Custom glass installer, updater, and uninstaller sharing Desktop's `TetherTokens.xaml`, palettes, icons, and `WindowGlass.cs` |
| `src/Tether.Cli` | C# `.NET 10` console (`tether`) | Headless LAN discovery (`discover`), link info (`info`), and version commands built on Core |
| `src/Tether.Tablet` | Pure Android Java (SDK 29, minSdk 21, zero AndroidX/Gradle) | Native companion dashboard, WebView fullscreen host, native 48 kHz `PcmAudioClient`, zero-churn `MjpegPreviewClient`, `ReverseShare`, `QrScannerView` (ZXing), procedural `TetherSounds`, vector `TetherIcons`, spring animations (`TetherUi`) |
| `tests/Tether.Media.Tests` | C# custom test runner (`Program.cs`) | 205 unit, HTTP, audio, ADB, firewall, security, and static-guard regression tests |
| `tools/` | PowerShell 5.1 & NSIS | `build-tablet-app.ps1`, `build-installer.ps1`, `tether-sfx.nsi`, `generate-brand.ps1`, `rebuild.ps1`, `setup-toolchain.ps1`, `driver/VBCABLE_Driver_Pack43.zip` |

## 2. Non-Negotiable Automated Test Guards (NEVER Break)

### A. Zero External Process Guard (`tests/Tether.Media.Tests/NoExternalDependencyTests.cs`)
- **NEVER** call or even mention `Process.Start`, `ProcessStartInfo`, `cmd.exe`, `powershell`, `ffmpeg`, `scrcpy`, or `adb.exe` inside `src/Tether.Core/Media/**` or `src/Tether.App/Media/**`.
- Use pure Win32 P/Invoke or managed .NET APIs instead:
  - Opening URLs: `ShellExecuteW` (`shell32.dll`) in `RemoteControlEngine.OpenUrlOnPc`.
  - PC Sleep: `SetSuspendState` (`powrprof.dll`) in `RemoteControlEngine`.
  - PC Volume: `NAudio.CoreAudioApi.MMDeviceEnumerator` (`PcVolumeController.cs`).
  - System Telemetry: `GetSystemTimes`, `GlobalMemoryStatusEx`, `GetSystemPowerStatus`, `GetTickCount64` (`SystemMonitor.cs`).
  - UI Sounds: in-memory RIFF/WAVE synthesis + `System.Media.SoundPlayer` (`TetherSoundFx.cs`).

### B. Offline Web Player Guards (`ScreenPlayerTests.cs`, `BrowserAudioTests.cs`, `ProFeaturesTests.cs`)
Inside `src/Tether.Core/Media/PlayerPage.cs`:
- **Forbidden literals (NEVER appear anywhere in `PlayerPage.Html`, not even in comments or placeholders):**
  - `http://`
  - `https://`
  - `//fonts.`
  - `<script src`
  - `max="150"`
  - `refreshScreen(false)`
  - *Tip:* If JS needs to prepend a scheme to a user-typed domain, use `/^https?:/i.test(raw)` and `'ht' + 'tps://' + raw`.
- **Pure ES5 JavaScript only** (outside the AudioWorklet string): use `var` and `function` — **no** `let`, `const`, arrow functions `=>`, template literals `` `...` ``, or `async`/`await` so Android API 21–29 WebViews run cleanly.
- **Required hooks and markup (asserted by tests — preserve verbatim):**
  - `waiting for the PC`, `click to start`, `AudioContext`, `getReader`, `createScriptProcessor`, `max="100"`, `addEventListener('input', applyVolume)`, `setTargetAtTime`
  - `__tetherSetTheme`, `__tetherThemeLocked`, `__tetherWake`, `__tetherNativeAudio`, `__tetherSyncVolume`, `__tetherSyncProState`, `setAudioVolume`, `onPcSoundState`, `blockWakeClick`, `showDashboard`
  - CSS rules: `html.sound-only #screen { visibility: hidden; }`, `html.idle:not(.sound-only)`, `transparent 60%), var(--bg)`, and `@media (prefers-reduced-motion: reduce)`.
- **Always run `node --check`** on both `<script>` blocks inside `PlayerPage.cs` after every edit.

### C. Echo-Free Android Audio Contract
- On Android, `MainActivity.java` opens the player with `?nativeAudio=1`, starts native `PcmAudioClient` on `/audio/pcm`, and **hard-blocks** WebView requests to `/audio/stream` with HTTP `204` inside `WebViewClient.shouldInterceptRequest`.
- **NEVER** remove that `/audio/stream` intercept or `?nativeAudio=1` — otherwise WebView WebAudio and native `AudioTrack` will play simultaneously and create an audio echo.

### D. HTTP/1.1 Keep-Alive vs Chunked Reverse Uploads
- `MediaHttpServer.cs` enables HTTP/1.1 Keep-Alive **only** when `!chunked` (`bool keepAlive = isHttp11 && !chunked;`), and `TabletReverseServer.cs` explicitly sets `response.KeepAlive = false;`.
- **NEVER** keep sockets alive on `Transfer-Encoding: chunked` POST streams (`/tablet/screen`, `/tablet/mic`) — clients reading until EOF will hang until the 15-second idle timeout and fail `ReverseStreamTests`.

### E. Strict Local-Only & Security Rules
- Every server route must pass `LocalOnly` / `MediaHttpServer.IsSameLan` (loopback + RFC1918/link-local subnets only).
- Every Android URL must pass `HostAddressValidator` / `MainActivity.isPrivateHost`.
- Every new private endpoint must sit **after** `_pinGuard.IsAuthorized(request)` in `ScreenStreamServer.cs`.
- Every route that mutates PC state (mouse/keys, window control, open-URL, PC master volume) must check `_remoteControl.InputEnabled` and return HTTP `403` in View-Only mode.
- Every file route must resolve through `FileDropStore` (strict filename sanitization, 256 MB cap, collision suffixing, path traversal returns `404`).
- `OpenUrlOnPc` must ONLY allow `http` and `https` URIs (never `file://`, `javascript:`, or executables).

## 3. Build, Shell & Environment Pitfalls

1. **Sequential `dotnet` commands only:** Never run two `dotnet build` / `dotnet run` / `dotnet publish` commands in parallel in this repo — they collide on `obj/project.assets.json` (`NETSDK1047`).
2. **Windows PowerShell 5.1:** Do not use `&&` or `||`. Chain with `; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }`.
3. **Avoid `using Control = System.Windows.Controls.Control;`:** Inside `Tether.App.Media`, namespace `Tether.App.Media.Control` exists; qualify `System.Windows.Controls.Control` explicitly to prevent CS0104 collisions.
4. **Running `Tether.exe` locks `Tether.Core.dll`:** If `dotnet build` fails with `MSB3027`, stop `Tether.exe` or run `tools\rebuild.ps1`.
5. **Android build is Gradle-free:** `tools\build-tablet-app.ps1` compiles resources (`aapt2`), Java (`javac` target 1.8 against SDK 29 `android.jar` + `zxing-core-3.5.3.jar`), `d8`, `zipalign`, and `apksigner` into `artifacts\tether-tablet.apk`. Bump `android:versionCode` in `src/Tether.Tablet/AndroidManifest.xml` on every tablet release.
6. **Android Tablet ADB Discipline:** Target only the physical Android 10 test tablet (read its serial from `adb devices`; keep it out of commits). Never touch MuMuPlayer (`127.0.0.1:16384` / `7555`). Always separate `adb push` -> `Start-Sleep -Milliseconds 1500` -> one single `adb shell "pm install -r ... && rm -f ... && dumpsys ... && am start ..."`.
7. **Fast Installer (`tools/tether-sfx.nsi` + `tools/build-installer.ps1`):** Keep `SetCompressor zlib` (not `/SOLID lzma`), `-p:PublishReadyToRun=false`, `-p:SatelliteResourceLanguages=en`, `AllowSetForegroundWindow(i -1)`, and `SetupWindow.BringToForeground()` so `TetherSetup-1.0.1.exe` launches in ~3s at `Z_RANK=1` instead of 11.4s in the background.

## 4. Extension Cookbook ("Where to Add What")

| Task | Files to Edit | Required Verification |
| --- | --- | --- |
| Add a new PC HTTP route | Route dispatch in `src/Tether.App/Media/Screen/ScreenStreamServer.cs`, handler in `ScreenStreamServer.ProRoutes.cs` | Add HTTP + View-Only `403` + bad-input `400` tests in `tests/Tether.Media.Tests/ProFeaturesTests.cs` |
| Add a PC shortcut or macro | `ExecuteShortcut` / `ResolveVirtualKey` in `src/Tether.App/Media/Control/RemoteControlEngine.cs` | Unit check in `ProFeaturesTests.cs`; wire button in `PlayerPage.cs` and/or `MainActivity.java` |
| Add a persisted Desktop option | Property + `Normalize` in `src/Tether.Core/Media/MediaStore.cs`, wire in `MediaWorkspace*.cs` | Persistence & normalization round-trip test in `ProFeaturesTests.cs` |
| Add a Web Player HUD feature | CSS + HTML + ES5 JS in `src/Tether.Core/Media/PlayerPage.cs` | `node --check` + forbidden-string scan + `ProFeaturesTests` + live browser click-through & screenshot check |
| Add a Desktop icon or control | Geometry in `src/Tether.App/Theme/Icons.xaml`, style in `TetherTokens.xaml`, view in `MediaWorkspace.StreamView.cs` or `MediaWorkspace.TabletView.cs` | `dotnet build Tether.slnx -c Release` (`0 Warning(s), 0 Error(s)`) |
| Add an Android Companion feature | Model/HTTP in `PcClient.java`, icon in `TetherIcons.java`, UI + `TetherUi.attachSpringPress` in `MainActivity.java`, bump `versionCode` in `AndroidManifest.xml` | `tools\build-tablet-app.ps1` + deploy & verify `versionCode` on the physical tablet (`adb -s <serial>`) |
| Ship a full release | Rebuild APK -> Build Release -> Run 205+ tests -> `tools\build-installer.ps1 -Version 1.0.1` | Verify `TetherSetup-1.0.1.exe` + APK size/versionCode + `SHA256SUMS.txt` + git status clean |

## 5. Verification Checklist Before Finishing Any Task

1. `node --check` passes on all `<script>` blocks in `PlayerPage.cs` with zero forbidden strings.
2. `powershell -ExecutionPolicy Bypass -File tools\build-tablet-app.ps1` succeeds (if Android changed).
3. `dotnet build Tether.slnx -c Release --nologo` succeeds with **`0 Warning(s), 0 Error(s)`**.
4. `dotnet run --project tests\Tether.Media.Tests\Tether.Media.Tests.csproj -c Release --no-build` passes with **`0 failed`**.
5. Any visual Web HUD changes are opened and clicked through in a real browser with `0` console errors and screenshot inspected.
6. Temporary files (`.ai/`, scratch scripts, `/data/local/tmp/*.apk`) are swept cleanly and never committed.
