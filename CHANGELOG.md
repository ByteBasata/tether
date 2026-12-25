# Changelog

All notable changes to Tether are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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

[1.0.0]: https://github.com/ByteBasata/tether/releases/tag/v1.0.0
