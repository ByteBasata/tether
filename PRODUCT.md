# Product

<!-- impeccable:product-schema 1 -->

## Platform

adaptive

Windows 10/11 desktop shell (`src/Tether.App`) and custom glass installer (`src/Tether.Setup`) built with WPF on `.NET 10`. The companion runs on Android tablets (API 21+, `src/Tether.Tablet`), complemented by an embedded zero-dependency Web Player HUD (`src/Tether.Core/Media/PlayerPage.cs`) for any LAN browser.

## Users

Students, creators, gamers, and developers who own an Android tablet and a Windows PC on the same local network and want a fast, tactile second screen, audio link, and remote control deck without cables, accounts, or laggy cloud relays. First-run clarity and Gen-Z speed (one-tap Vibe presets, `Ctrl+K` command search, direct touch/pinch/zen gestures) must work out of the box without a manual.

## Product Purpose

Tether turns a Windows PC's screen, sound, volume, windows, clipboard, and files into a responsive local surface on an Android tablet — and turns the tablet's screen and microphone back into live inputs on the PC. Success is automatic discovery (or one QR scan) followed immediately by crisp video, echo-free 48 kHz audio, and effortless remote control with zero cloud services or external executables.

## Positioning

The PC is the local server (`TCP 8099`) and the tablet is the control surface. Everything — video, audio, input, clipboard, file drop, window management, telemetry, and APK delivery — runs over one local-network address with no login, telemetry phone-home, or internet path.

## Operating Context

- Both devices sit on the same home Wi-Fi or on the PC's mobile hotspot.
- Users switch fluidly between watching (`Cinema` / `Zen Mode`), gaming (`Gaming` 60fps), studying (`Study` 1-finger scroll + live neon `Draw`), and presenting (`Present` laser pointer).
- Sound is captured from Windows WASAPI loopback and delivered echo-free via native `PcmAudioClient` (`/audio/pcm`) on Android or Web Audio on desktop browsers.
- Tablet companion updates install either via built-in ADB link (`TCP 5555` / USB) or direct browser download at `/install` & `/apk`.
- Desktop lives in the Windows notification area while streaming; closing the window keeps streams alive.
- Product UI language is English (with Arabic/English Unicode typing and clipboard support).

## Capabilities and Constraints

- **Capture & Adaptive Quality:** Monitor or single-window capture (`PrintWindow`) with live presets (`Sharp 1080p 30fps`, `Balanced 720p 30fps`, `Smooth 720p 60fps`, `Low 540p 20fps`) and automatic Wi-Fi congestion governor.
- **Audio & PC Volume:** 48 kHz 16-bit stereo WASAPI loopback stream plus live Windows master volume & mute control (`/volume`).
- **Gen-Z HUD & Remote Control:** 4-Tab Pro Deck (`Deck`, `Apps`, `Stream`, `Drop`), 1-tap Vibe Modes, `Ctrl+K` Spotlight Command Palette, Live Screen Draw/Annotate (`#inkCanvas`), Zen Mode (1-tap or 3-finger tap), native 2-finger pinch-to-zoom + pan, Unicode keyboard, wireless touchpad, live Window Manager, Open URL on PC, live CPU/RAM/Battery telemetry, 1-tap PNG screenshot, bidirectional clipboard, and 256 MB LAN file drop.
- **Tactile Feedback:** Procedural in-memory studio UI sound effects + haptics + spring press micro-motion across Desktop, Web HUD, and Android, respecting `prefers-reduced-motion`.
- **Reverse Streams:** Tablet screen mirroring and 48 kHz tablet mic routing to PC speakers or bundled VB-CABLE virtual microphone.
- **Local-Only Security:** LAN CIDR enforcement (`LocalOnly` & `HostAddressValidator`), Windows Firewall outbound internet block, View-Only mode (`403`), and optional 4-6 digit Pairing PIN (`401`/`429` lockout).
- **Preserve:** Tether name, rose dual-link mark, Lucide icon geometry, Segoe UI Variable, glass design system (`DESIGN.md`), tray behavior, and zero external process dependencies (`NoExternalDependencyTests`).

## Brand Commitments

- Name: Tether.
- Mark: the existing rounded dual-link Tether logo in Projection Rose. Do not redraw or recolour it.
- Voice: direct, calm, specific. Controls name their action; errors name the problem and recovery.
- Strictly local utility: never imply accounts, subscriptions, telemetry, or cloud relays.

## Evidence on Hand

- Desktop WPF app: `src/Tether.App` (`v1.0.0`, `.NET 10`).
- Custom WPF Installer: `src/Tether.Setup` + `tools/build-installer.ps1` -> `TetherSetup-1.0.0.exe` (fast `zlib` SFX, ~3s launch, foreground Z-order #1).
- Android Companion: `src/Tether.Tablet` -> signed `artifacts/tether-tablet.apk`, version `1.0.0` (`versionCode 1`).
- Verification suite: `tests/Tether.Media.Tests` (`205 passed, 0 failed`).
- Real runtime metrics (`fps`, `kbPerSecond`, `latencyMs`, `cpuPct`, `ramPct`, `pcVol`, `fileCount`) come directly from live servers.

## Product Principles

1. **One link is the whole setup.** Auto-discovery or one QR scan connects everything.
2. **Show the live truth.** Every gauge, badge, and toggle reads live server/hardware state.
3. **Local by construction.** Zero internet path; optional 4-digit PIN secures shared Wi-Fi.
4. **Stay out of the way.** One tap or three fingers enters Zen Mode; HUD fades cleanly when idle.
5. **Fast, tactile, zero friction.** Every tap responds immediately with crisp icons, spring motion, and optional studio audio cues.

## Accessibility & Inclusion

- Every interactive control is keyboard reachable (including `Ctrl+K` Command Palette) and carries accessible names/ARIA labels.
- Text and icons maintain legibility on both Dark (night booth) and Light (porcelain day) palettes.
- Motion and transitions honor `prefers-reduced-motion: reduce`; UI sound effects can be muted independently on every surface.
- Color is always paired with labels or icons for live, warning, and danger states.
