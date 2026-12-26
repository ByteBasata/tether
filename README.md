# Tether

[![Release](https://img.shields.io/github/v/release/ByteBasata/tether?style=flat-square&label=release&color=d2688c)](https://github.com/ByteBasata/tether/releases/latest)
[![CI](https://github.com/ByteBasata/tether/actions/workflows/ci.yml/badge.svg)](https://github.com/ByteBasata/tether/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-5fe0be?style=flat-square)](LICENSE)
[![Website](https://img.shields.io/badge/website-bytebasata.github.io%2Ftether-d2688c?style=flat-square)](https://bytebasata.github.io/tether/)

![Tether preview: your PC on your tablet over your own Wi-Fi](docs/assets/social-preview.png)

**Website:** [bytebasata.github.io/tether](https://bytebasata.github.io/tether/) &nbsp;·&nbsp; **Download:** [v1.0.1 release](https://github.com/ByteBasata/tether/releases/tag/v1.0.1)

Tether turns a Windows PC and an Android tablet on the same local Wi-Fi into a fast, zero-cloud, bidirectional second screen, audio bridge, and remote control deck.

It is built from four managed, self-contained components in one repository:
- **Tether Desktop (`src/Tether.App`)**: C# / WPF on `.NET 10` with real Windows acrylic glass, Light/Dark/System palettes, tray persistence, procedural studio UI sound effects, and spring micro-animations.
- **Tether Core (`src/Tether.Core`)**: pure managed HTTP/1.1 Keep-Alive server, WASAPI loopback audio server, UDP LAN discovery, pure C# ADB protocol/sync client, QR generator, Windows Firewall manager, and the embedded offline Web Player HUD.
- **Tether Setup (`src/Tether.Setup`)**: custom WPF glass installer/updater/uninstaller matching Desktop's exact design system, packed as a fast `zlib` self-extracting executable (`TetherSetup-1.0.1.exe`).
- **Tether CLI (`src/Tether.Cli`)**: headless `tether` tool (`discover`, `info`, `version`) built on Core.
- **Tether Tablet (`src/Tether.Tablet`)**: pure Android SDK 29 Java companion (`tether.companion`, `v1.0.1` / `versionCode 2`) with native 48 kHz PCM audio playback, zero-churn MJPEG preview, QR scanner, tactile spring animations, procedural UI sounds, and full PC control.

No ffmpeg, no scrcpy, no cloud, no account, and no external binaries.

## Capabilities (v1.0.1 / Tablet v1.0.1)

### Forward Streaming (PC to Tablet)
- **One server, one port (`TCP 8099`)**: live video, 48 kHz stereo audio, player HUD, remote control, file drop, and APK download all run on one LAN-only listener.
- **Independent Screen & Sound switches**: pause video to enter the frosted **Sound-Only** stage with live animated bars while 48 kHz audio continues uninterrupted.
- **Specific Monitor or App Window capture**: share any monitor or isolate a single Windows app via Win32 `PrintWindow` (with automatic fallback to the primary monitor if the window closes).
- **Live Quality Presets + Adaptive Wi-Fi Governor**: switch live between `Sharp` (`1080p 30fps`), `Balanced` (`720p 30fps`), `Smooth` (`720p 60fps`), and `Low` (`540p 20fps`); the adaptive governor measures real socket write latency and trims/restores JPEG quality automatically during Wi-Fi congestion.
- **Echo-Free Native Android Audio**: on the Android companion (`?nativeAudio=1`), `PcmAudioClient` streams raw 48 kHz stereo PCM via `/audio/pcm` while `MainActivity` blocks duplicate WebView `/audio/stream` requests with `204`.

### Gen-Z UX & Remote Control Suite
- **1-Tap Vibe Modes**: `Gaming` (`60fps + Sound`), `Cinema` (`1080p + Sound + Zen Mode`), `Study` (`1080p + 1-Finger Scroll`), and `Present` (`Laser Pointer`) across Desktop, Fullscreen Web HUD, and Android Companion.
- **Spotlight Command Palette (`Ctrl+K`)**: fuzzy-search open PC windows (Focus or Stream), Vibe Modes, macros, draw/zen modes, or paste any URL to open on PC.
- **4-Tab Pro Deck (`Deck` / `Apps` / `Stream` / `Drop`)**:
  - **Deck**: Vibe Modes, media keys, **Live Windows WASAPI Master Volume Slider** (`/volume`), 14 quick macros (`Alt+Tab`, `Win+D`, `Task Mgr`, `Desk ←/→`, `Snip`, `F11`, browser navigation/tabs, zoom), and **Open Link on PC**.
  - **Apps**: live **PC Health** gauges (`CPU %`, `RAM % & GB`, AC/Battery) and **Live Window Manager** (`Focus`, `Snap Left`, `Snap Right`, `Maximize`, `Minimize`, `Stream`, `Close`).
  - **Stream**: live capture source switcher, quality presets, `Auto Wi-Fi` toggle, **4 Touch Modes** (`Click`, `Scroll`, `Laser`, `Draw`), screen zoom (`1x–2.5x`), and trackpad sensitivity slider.
  - **Drop**: 1-tap full-resolution PNG PC screenshot (with camera flash + shutter sound), bidirectional LAN File Drop (`Downloads\Tether`, 256 MB cap, traversal-safe), bidirectional Unicode Arabic/English clipboard sync, and PC Power (`Screen Off`, 2-tap `Lock PC`, 2-tap `Sleep PC`).
- **Live Screen Draw / Annotate (`Draw`)**: neon glowing strokes (`Rose`, `Mint`, `Gold`, `White`) right over the live PC stream with `Undo` and `Clear`.
- **Direct Gestures**: Touch-to-Mouse (tap, double-tap, long-press right-click, drag), **Native 2-Finger Pinch-to-Zoom + Pan**, 2-finger scroll, **3-Finger Tap for Zen Mode** (pure edge-to-edge screen), Unicode Arabic/English keyboard bar, and wireless touchpad with acceleration.
- **Tactile Polish**: procedural in-memory studio UI sound effects (Desktop, Web, Android) + haptics + spring press micro-motion on every button, honoring `prefers-reduced-motion`.

### Reverse Streaming (Tablet to PC) & Security
- **Tablet Screen & Mic to PC**: mirror tablet screen back to PC (`POST /tablet/screen`) and stream 48 kHz mono tablet mic (`POST /tablet/mic`) into PC speakers or a bundled VB-CABLE virtual microphone (`tools/driver/VBCABLE_Driver_Pack43.zip`).
- **Local-Only by Construction**: `LocalOnly` and `MediaHttpServer.IsSameLan` reject any non-LAN/loopback client; Windows Firewall rules allow TCP `8099`, TCP `5555`, UDP `8097` on LAN and block public internet egress.
- **View-Only Gate & Optional 4-6 Digit Pairing PIN**: toggle remote input on/off anytime (`403` when off); enable optional PIN protection (`PinGuard`, generated 6-digit PIN, HttpOnly `SameSite=Strict` session cookie, `X-Tether-Pin` header, escalating per-IP `429` lockout with `Retry-After`).

## Quick Start

1. Open **Tether** on the PC (or install via `TetherSetup-1.0.1.exe`).
2. Open **Tether** (`v1.0.1`) on the Android tablet on the same Wi-Fi — it discovers the PC automatically over UDP `8097`. On a PC you can also run `tether discover` from the CLI.
3. Alternatively, tap **Scan QR code** on the tablet or open `http://<pc-ip>:8099/` in any LAN browser.

## HTTP Routes (`TCP 8099`)

| Route | Method | Access | Purpose |
| --- | --- | --- | --- |
| `/` and `/audio` | `GET` | Public | Offline single-file Web Player HUD |
| `/health`, `/ping`, `/audio/health` | `GET` | Public | Liveness & RTT latency probes |
| `/apk`, `/install` | `GET` | Public | Signed Android APK (`v1.0.1`) & mobile install page |
| `/auth` | `POST` | Public | Verify 4-6 digit PIN & issue HttpOnly session cookie |
| `/stream`, `/frame` | `GET` | Auth | Live MJPEG stream & single JPEG frame |
| `/audio/stream`, `/audio/pcm`, `/audio/status` | `GET` | Auth | 48 kHz stereo WAV stream, raw PCM stream, audio JSON |
| `/status` | `GET` | Auth | Full live JSON (video, audio, CPU/RAM/battery, volume, files, reverse) |
| `/sources` | `GET` | Auth | List capture monitors and open app windows |
| `/control` | `POST` | Auth | Toggle screen/sound/adaptive/micRoute, switch source/quality |
| `/input` | `POST` | Auth + Control | Mouse, touch, scroll, Unicode text, keys & shortcuts |
| `/windows`, `/window` | `GET` / `POST` | Auth (+ Control) | List open PC windows; focus/snap/max/min/close/capture |
| `/open-url` | `POST` | Auth + Control | Launch validated `http`/`https` URL in PC browser |
| `/volume` | `GET` / `POST` | Auth (+ Control) | Read/set Windows WASAPI master volume (`0..100`) & mute |
| `/clipboard` | `GET` / `POST` | Auth | Read/write PC Unicode clipboard |
| `/screenshot` | `POST` | Auth | Capture full-res PNG into `Downloads\Tether` |
| `/files`, `/files/upload`, `/files/download`, `/files/delete` | `GET` / `POST` | Auth | List, stream-upload (256 MB cap), download & delete shared files |
| `/tablet/screen`, `/tablet/mic`, `/tablet/frame`, `/tablet/status` | `POST` / `GET` | Auth | Reverse tablet screen & mic streaming |

Full JSON schemas and security rules are documented in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Repository Layout

```text
src/Tether.Core           Managed HTTP/1.1, WASAPI, ADB, discovery, firewall, QR, PlayerPage
src/Tether.App            WPF Desktop shell, capture, Win32 remote control, telemetry, theme
src/Tether.Cli            Headless `tether` CLI (`discover`, `info`, `version`)
src/Tether.Setup          Custom WPF glass installer / updater / uninstaller
src/Tether.Tablet         Pure Android SDK 29 Java companion (versionCode 2)
tests/Tether.Media.Tests  205 automated unit & integration tests across 23 test files
tools                     APK builder, ZLIB SFX installer builder, brand generator, VB-CABLE zip
artifacts                 Signed tether-tablet.apk (+ .idsig)
assets                    Source Tether brand marks
docs/ARCHITECTURE.md      Deep technical architecture & complete HTTP API specification
docs/index.html           GitHub Pages showcase (real screenshots, features, download links)
docs/screenshots          Real captures of the built desktop app used on the website
AGENTS.md                 AI coding-agent guardrails, invariants & extension recipes
HANDOFF.md                Current verified state, device setup & operational handoff
DESIGN.md                 "Projection Booth at Dusk" visual design specification
PRODUCT.md                Product purpose, users, scope & brand commitments
```

## Build, Test & Package

> **Important:** Run `dotnet` commands sequentially (never concurrently in the same workspace) to avoid `NETSDK1047` asset-file locks.

```powershell
# 1. Build entire solution (Release)
dotnet build Tether.slnx -c Release --nologo

# 2. Run all 205 tests
dotnet run --project tests\Tether.Media.Tests\Tether.Media.Tests.csproj -c Release --no-build

# 3. Rebuild signed Android Companion APK (artifacts\tether-tablet.apk)
powershell -ExecutionPolicy Bypass -File tools\build-tablet-app.ps1

# 4. Package fast Windows ZLIB SFX installer onto Desktop (TetherSetup-1.0.1.exe)
powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1 -Version 1.0.1
```

## License

MIT — see [LICENSE](LICENSE). Third-party notices are in [LICENSE-THIRD-PARTY.md](LICENSE-THIRD-PARTY.md).
Security policy and disclosure steps are in [SECURITY.md](SECURITY.md).

## Documentation Index

| Document | Audience | Contents |
| --- | --- | --- |
| [AGENTS.md](AGENTS.md) | AI agents & contributors | Hard invariants, test guards, pitfalls, where-to-edit recipes |
| [HANDOFF.md](HANDOFF.md) | Next engineer / session | Verified state, exact hardware ADB procedure, open items |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Systems engineers | Diagrams, full HTTP API spec, file-by-file map, security model |
| [DESIGN.md](DESIGN.md) | UI/UX designers | Visual language, tokens, glass surfaces, typography, motion |
| [PRODUCT.md](PRODUCT.md) | Product owners | Positioning, user workflows, brand rules & accessibility |
| [LICENSE-THIRD-PARTY.md](LICENSE-THIRD-PARTY.md) | Legal / distribution | NAudio, ZXing, Lucide, VB-CABLE third-party notices |
| [CHANGELOG.md](CHANGELOG.md) | Users & maintainers | Release history and v1.0.1 notes |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Contributors | Local build, test gates, and pull request flow |
| [SECURITY.md](SECURITY.md) | Security researchers | Supported versions and private disclosure steps |
| [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) | Community | Contributor Covenant 2.1 expectations |
