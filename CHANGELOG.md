# Changelog

All notable changes to Tether are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.1] - 2026-12-26

Hardening release: signed builds, automated security checks, and site polish.

### Added

- **Release automation** (`.github/workflows/release.yml`): tag-driven build of the
  Android APK and Windows installer, signing of both, SPDX 2.3 SBOM,
  SHA-256 checksums, build provenance attestations, and GitHub Release publishing.
- **CodeQL workflow** for C# and Java/Kotlin (`security-extended` queries) on pushes,
  pull requests, and a weekly schedule.
- **CI hardening**: Android APK build and signature verification, installer build,
  vulnerability audit, version consistency check, embedded Web Player JS check,
  locked NuGet restore, and least-privilege permissions with concurrency cancellation.
- **Signing tooling**: `tools/sign-installer.ps1` (Authenticode), environment-driven
  APK release signing, and a public release certificate (`docs/assets/tether-code-signing.cer`).
- **SBOM generator** (`tools/generate-sbom.ps1`) covering NuGet dependencies and
  bundled third-party components.
- **Community files**: `.editorconfig`, `.gitattributes`, `CODEOWNERS`,
  `global.json`, and per-project `packages.lock.json`.
- **Website**: `robots.txt`, `sitemap.xml`, a styled `404.html`, JSON-LD metadata,
  mobile navigation toggle, and a responsive lightbox close button.

### Changed

- Version bumped to `1.0.1` across Desktop, Setup, CLI, Android (`versionCode 2`),
  installer fallback, and docs.
- Third-party notices now include NAudio (MIT) and the verbatim VB-CABLE licence.
- Toolchain bootstrap pins and verifies SHA-1 checksums for Android build-tools 34
  and platform 29, and the Android build verifies the bundled ZXing JAR checksum.
- CI and release workflows pin GitHub Actions to commit SHAs.
- Updated developer policies for lock files, warnings-as-errors, and release checks.

### Fixed

- Lightbox close button no longer clips outside the dialog on small screens.
- Mobile navigation exposes primary links through an accessible menu button.

### Security

- Enabled Dependabot alerts, dependency graph, automated security fixes, private
  vulnerability reporting, secret scanning push protection, tag protection ruleset,
  branch auto-delete, and GitHub Actions SHA pinning policy.
- Added Windows installer Authenticode signing (self-signed `ByteBasata` release
  certificate, published in the repo) and consistent Android release signing key.
- `NuGetAudit` runs in all projects with locked dependency versions.

## [1.0.0] - 2026-12-25

First public release of Tether as a single, professionally packaged product:
Windows desktop app, Android companion, headless CLI, and a custom installer.

### Added

- **Tether Desktop (WPF, .NET 10)** with acrylic glass shell, Light / Dark / System
  palettes, tray persistence, and procedural in-memory UI sound effects.
- **One-port local server (TCP 8099)** serving the live MJPEG stream, 48 kHz stereo
  audio, the offline Web Player HUD, remote control, file drop, and APK download.
- **Offline Web Player HUD** in pure ES5 JavaScript with a 4-tab Pro Deck
  (Deck / Apps / Stream / Drop), Vibe Modes, `Ctrl+K` command palette, live screen
  draw, Zen mode, pinch-to-zoom, and PC master volume.
- **Android Companion (`tether.companion`, pure Java, zero Gradle)** with native
  48 kHz `PcmAudioClient`, zero-churn MJPEG preview, QR scanner, spring animations,
  and procedural UI sounds. Echo-free by design: WebView `/audio/stream` is blocked
  with `204` while `?nativeAudio=1` is active.
- **Forward streaming**: live quality presets (Sharp / Balanced / Smooth / Low),
  adaptive Wi-Fi governor, specific monitor or single-window capture, independent
  screen and sound switches (Sound-Only stage).
- **Remote control suite**: touch-to-mouse, Unicode Arabic/English keyboard, wireless
  touchpad, 14 quick macros, live WASAPI master volume, window manager, Open URL on PC,
  system telemetry (CPU / RAM / battery / uptime), clipboard sync, full-resolution
  screenshot, and LAN file drop (256 MB cap, traversal-safe).
- **Reverse streaming**: tablet screen and 48 kHz mono microphone to the PC, with
  optional VB-CABLE virtual microphone support.
- **Security**: LAN-only by construction, Windows Firewall rules that block public
  internet egress, View-Only gate (`403`), optional 4-6 digit pairing PIN with
  HttpOnly `SameSite=Strict` cookie and escalating lockout, strict browser hardening
  headers, and foreign `Host` / `Origin` rejection.
- **Tether Setup**: custom WPF glass installer / updater / uninstaller packed as a
  fast `zlib` self-extracting executable (`TetherSetup-1.0.0.exe`).
- **Tether CLI** (`tether`): headless `discover`, `info`, and `version` commands.
- **Test suite**: 205 automated unit, HTTP, audio, ADB, firewall, and security tests
  across 23 test files, plus a Windows CI workflow that builds, tests, and validates
  the embedded Web Player JavaScript with `node --check`.
- **Documentation**: README, architecture reference, design system, product guide,
  contributor and security policies, and a GitHub Pages showcase site.

### Known limitations

- Traffic between the PC and the tablet or browser is plain HTTP on the local
  network; transport encryption is planned for a future release.
- The Windows network profile must be Private for other devices to reach the PC.
- Android companion requires Android 5.0 (API 21) or newer.

[1.0.1]: https://github.com/ByteBasata/tether/releases/tag/v1.0.1
[1.0.0]: https://github.com/ByteBasata/tether/releases/tag/v1.0.0
