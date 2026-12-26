# Tether Technical Architecture & API Reference (v1.0.1 / Tablet v1.0.1)

Complete technical reference covering system topology, the full HTTP/UDP/ADB protocol contract, module-by-module file ownership across all four projects, security boundaries, and local storage paths.

## 1. System Topology & Data Flows

```mermaid
flowchart LR
    PC["Tether Desktop (WPF .NET 10)"]
    SRV["MediaHttpServer TCP 8099"]
    UDP["MediaDiscovery UDP 8097"]
    ADB["TabletLink / AdbService TCP 5555"]
    WEB["Web Player HUD (Browser / WebView)"]
    AND["Android Companion v1.0.1"]

    PC --> SRV
    PC --> UDP
    PC --> ADB
    UDP <--> AND
    ADB <--> AND
    SRV <--> WEB
    SRV <--> AND
```

### Four Communication Planes
1. **Forward Media Plane (PC -> Tablet, `TCP 8099`)**:
   - Video: `ScreenCapture` grabs the active monitor or isolated Win32 window (`PrintWindow`), encodes JPEG (`Sharp` 1080p/30/Q90, `Balanced` 720p/30/Q86, `Smooth` 720p/60/Q72, `Low` 540p/20/Q65), and streams multipart MJPEG on `/stream` (or single JPEG on `/frame`). Socket write times feed back into `ScreenCapture.ReportNetworkWrite()` for adaptive Wi-Fi JPEG quality control.
   - Audio: `WasapiLoopbackCapture` captures Windows default render mix (30 ms WASAPI buffer), converts to 48 kHz 16-bit stereo PCM in a 250 ms ring (`BrowserAudioServer`), and serves WAV on `/audio/stream` (for desktop browsers) and raw PCM on `/audio/pcm` (for Android native `PcmAudioClient`, which blocks `/audio/stream` to prevent echo).
2. **Control, Telemetry & Drop Plane (Bidirectional JSON/Binary, `TCP 8099`)**:
   - Unified HTTP/1.1 Keep-Alive endpoints for `/status`, `/control`, `/sources`, `/input`, `/windows`, `/window`, `/open-url`, `/volume`, `/clipboard`, `/screenshot`, `/files/*`, `/auth`, `/ping`.
3. **Reverse Media Plane (Tablet -> PC, `TCP 8099`)**:
   - Chunked POST uploads (`Connection: close` by design): `POST /tablet/screen` (one JPEG per chunk, displayed in Desktop's live card & fullscreen viewer) and `POST /tablet/mic` (48 kHz mono 16-bit PCM routed to PC speakers or VB-CABLE virtual microphone via `TabletMicReceiver`).
4. **Discovery & Device Management Plane**:
   - `UDP 8097`: Android broadcasts `TETHER?`; `MediaDiscovery` replies with the exact LAN IPv4 interface that received the packet.
   - `TCP 5555`: Pure managed C# ADB client (`AdbProtocol`, `AdbConnection`, `AdbKey`, `AdbSyncService`, `TabletLink`) manages one shared connection with exponential backoff for wireless APK install/launch.

## 2. Complete HTTP API Specification (`TCP 8099`)

> **Network Scope:** Every route enforces `LocalOnly` / `MediaHttpServer.IsSameLan` (loopback + local LAN subnets only).
> **Auth Column:** `Public` = always open on LAN; `PIN` = requires valid `X-Tether-Pin` header or `tether_auth` HttpOnly cookie when Pairing PIN is enabled (`401` otherwise); `+Control` = also requires `RemoteControlEnabled == true` (`403` in View-Only mode).

### Public Routes

| Method & Path | Response | Notes |
| --- | --- | --- |
| `GET /`, `GET /audio` | `200 text/html` | Complete offline Web Player HUD (`PlayerPage.Html`). Accepts `?theme=dark\|light`, `?nativeAudio=1`, `?mode=gaming\|cinema\|study\|present`. |
| `GET /health`, `GET /audio/health` | `200 text/plain` (`ok`) | Server & audio liveness probes. |
| `GET /ping` | `200 text/plain` (`pong`) | Lightweight RTT latency probe (polled every 4s by Web HUD). |
| `GET /apk` | `200 application/vnd.android.package-archive` | Streams signed `tether-tablet.apk` (`v1.0.1`). |
| `GET /install` | `200 text/html` | Clean mobile browser page to download and install the Android APK. |
| `POST /auth` | `200` / `401` / `429` JSON | Body `{"pin":"1234"}`. On `200`, sets `Set-Cookie: tether_auth=...; HttpOnly; SameSite=Strict`. 5 wrong attempts trigger `429` for 30 seconds. |

### Protected Media & Status Routes

| Method & Path | Auth | Request / Response |
| --- | --- | --- |
| `GET /stream` | `PIN` | `multipart/x-mixed-replace; boundary=frame` live MJPEG stream. |
| `GET /frame` | `PIN` | Single `image/jpeg` snapshot (`204` while screen capture is paused). |
| `GET /audio/stream` | `PIN` | Infinite WAV header + 48 kHz 16-bit stereo PCM (blocked with `204` inside Android WebView). |
| `GET /audio/pcm` | `PIN` | Raw 48 kHz 16-bit stereo PCM frames (consumed by `PcmAudioClient.java`). |
| `GET /audio/status` | `PIN` | JSON: `{ running, sampleRate, channels, clients, ... }`. |
| `GET /status` | `PIN` | Full live JSON snapshot (see schema below). |
| `GET /sources` | `PIN` | JSON: `{ activeId, sources: [{ id, kind, label, detail }] }`. |
| `POST /control` | `PIN` | Body subset of `{ screen, sound, adaptive, quality, source, micRoute }`. Returns updated `/status` JSON. |

**`GET /status` JSON Schema:**
```json
{
  "screen": true,
  "clients": 1,
  "fps": 30.0,
  "kbPerSecond": 1420,
  "sound": true,
  "tabletScreen": false,
  "tabletMic": false,
  "tabletFps": 0.0,
  "micLevel": 0.0,
  "hostName": "DESKTOP-PC",
  "screenHeight": 720,
  "micRoute": "off",
  "micDevice": "",
  "micHasCable": false,
  "sourceId": "monitor:0",
  "sourceLabel": "Primary screen",
  "quality": "balanced",
  "effectiveQuality": 86,
  "adaptiveQuality": true,
  "latencyMs": 4.2,
  "encodeMs": 6.1,
  "cpuPct": 18,
  "ramPct": 54,
  "ramUsedGb": 8.6,
  "ramTotalGb": 16.0,
  "batteryPct": -1,
  "onAc": true,
  "uptimeMin": 145,
  "pcVol": 72,
  "pcMuted": false,
  "inputEnabled": true,
  "pinRequired": false,
  "fileCount": 2,
  "theme": "dark",
  "bootId": "a1b2c3d4e5f6"
}
```

### Protected Remote Control, Window, Volume & File Routes

| Method & Path | Auth | Request Body / Query | Response Codes |
| --- | --- | --- | --- |
| `POST /input` | `PIN + Control` | `{"type":"click\|dblclick\|rclick\|down\|up\|move","x":0..1,"y":0..1,"button":"left\|right"}` or `{"type":"relmove","dx":int,"dy":int}` or `{"type":"scroll","dx":int,"dy":int}` or `{"type":"text","text":"..."}` or `{"type":"key","key":"enter\|..."}` or `{"type":"shortcut","key":"media_play\|task_mgr\|..."}` | `200`, `400`, `403`, `405` |
| `GET /windows` | `PIN` | — | `200` `{ "windows": [{ "id", "title", "app", "capturing" }] }` |
| `POST /window` | `PIN + Control` | `{"id":"window:12345","action":"focus\|minimize\|maximize\|restore\|snap_left\|snap_right\|close\|capture"}` (`capture` works even if View-Only, switches stream source) | `200`, `400`, `403`, `404` |
| `POST /open-url` | `PIN + Control` | `{"url":"https://..."}` (strictly `http`/`https`, max 2048 chars) | `200`, `400`, `403`, `405` |
| `GET /volume` | `PIN` | — | `200` `{"ok":true,"volume":0..100,"muted":false}` |
| `POST /volume` | `PIN + Control` | `{"volume":0..100}` and/or `{"muted":true\|false}` | `200`, `400`, `403`, `503` |
| `GET /clipboard` | `PIN` | — | `200` `{"text":"..."}` |
| `POST /clipboard` | `PIN` | `{"text":"..."}` (max 128 KB JSON, full Unicode Arabic/English) | `200`, `400`, `503` |
| `POST /screenshot` | `PIN` | — | `200` `{"ok":true,"name":"screenshot-...png","size":...}` |
| `GET /files` | `PIN` | — | `200` `{"files":[{"name","size","modifiedUtc"}]}` |
| `POST /files/upload` | `PIN` | `?name=...` or `X-File-Name` header + raw body (streaming, 256 MB cap) | `200`, `400`, `413` |
| `GET /files/download` | `PIN` | `?name=...` (sanitized filename only) | `200` stream, `404` |
| `POST` / `DELETE /files/delete` | `PIN` | `?name=...` or JSON `{"name":"..."}` | `200`, `404`, `405` |
| `POST /tablet/screen` | `PIN` | Chunked JPEG stream (`Connection: close`) | `200` |
| `POST /tablet/mic` | `PIN` | Chunked 48 kHz mono 16-bit PCM stream (`Connection: close`) | `200` |
| `GET /tablet/frame` | `PIN` | — | `200 image/jpeg`, `204` |
| `GET /tablet/status` | `PIN` | — | `200` `{ screenReceiving, micReceiving, fps, micLevel, micRoute, ... }` |

## 3. Module-by-Module Codebase Index

### `src/Tether.Core` (Managed Library)
- `Media/Http/MediaHttpServer.cs`, `MediaHttpBody.cs`: Zero-dependency TCP HTTP/1.1 Keep-Alive server with chunked request reader and LAN subnet enforcement.
- `Media/Audio/WasapiLoopbackCapture.cs`, `BrowserAudioServer.cs`, `BrowserAudioPage.cs`: WASAPI loopback capture, device-change recovery, 250 ms stereo PCM ring, WAV & raw PCM streaming.
- `Media/PlayerPage.cs`: Self-contained offline HTML/CSS/ES5-JS Web Player (4-Tab Pro Deck, Vibe Modes, `Ctrl+K` Command Palette, Live Draw `#inkCanvas`, Zen Mode, Pinch-to-Zoom, Web Audio UI SFX, touch/keyboard/touchpad, PIN modal, wake/stall watchdogs).
- `Media/Adb/*`, `AdbService.cs`, `TabletLink.cs`: Pure managed ADB protocol, RSA key signing, chunked APK sync push, single-connection approval wait with exponential backoff.
- `Media/MediaDiscovery.cs`: UDP `8097` responder returning the exact LAN interface IP.
- `Media/MediaFirewall.cs`: Manages 4 named Windows Firewall rules (TCP `8099`, TCP `5555`, UDP `8097` LAN-only inbound, plus public internet outbound block).
- `Media/MediaStore.cs`: Atomic JSON persistence (`media.json`) with normalization for all user options.
- `Media/QrCode.cs`: Pure managed QR code matrix generator.
- `Network/LocalOnly.cs`, `TcpClientExtensions.cs`: Strict loopback/RFC1918/link-local IP validator.

### `src/Tether.App` (Windows Desktop WPF)
- `App.xaml.cs`, `MainWindow.xaml(.cs)`, `TrayHelper.cs`, `FirewallLaunch.cs`: Single-instance shell, tray icon persistence, elevated firewall helper (`--firewall`).
- `Media/MediaWorkspace.cs`, `.StreamView.cs`, `.TabletView.cs`, `.Device.cs`, `.Ui.cs`: Main 2-tab workspace (`Stream` + `Tablet`), live hero preview + 5-column Facts bar (`PC HEALTH`), Quick Vibe bar, quality/source pickers, Pairing PIN card, File Drop card, reverse tablet preview & mic routing.
- `Media/Screen/ScreenCapture.cs`, `CaptureSource.cs`, `CaptureExclusion.cs`: Monitor & Win32 `PrintWindow` capture, live quality preset switching, adaptive Wi-Fi quality governor, full-res PNG screenshot, window capture exclusion.
- `Media/Screen/ScreenStreamServer.cs`, `.ProRoutes.cs`, `.InstallPage.cs`: Unified TCP `8099` router, `/status` JSON builder, all Pro control/window/volume/clipboard/file/auth routes, and mobile `/install` page.
- `Media/Control/RemoteControlEngine.cs`: Pure Win32 `SendInput` (letterbox-accurate touch-to-mouse, Unicode text, keys, 30+ shortcuts/macros), `ControlWindow` (focus/snap/max/min/close), `OpenUrlOnPc` (`ShellExecuteW`), `SetSuspendState`.
- `Media/Control/PcVolumeController.cs`: Thread-safe WASAPI `AudioEndpointVolume` reader/writer.
- `Media/Control/SystemMonitor.cs`: Pure Win32 CPU %, RAM % / GB, battery/AC, and uptime monitor (800 ms cache).
- `Media/Control/TetherSoundFx.cs`: In-memory 44.1 kHz studio WAV synthesizer (7 cues).
- `Media/Control/PinGuard.cs`: 4-digit Pairing PIN guard, HttpOnly cookie validation, pin rotation revocation, and 5-attempt `429` rate limiter.
- `Media/Control/FileDropStore.cs`, `ClipboardBridge.cs`: Streaming 256 MB file drop with traversal defense & STA Unicode clipboard bridge.
- `Media/Reverse/TabletReverseServer.cs`, `TabletScreenReceiver.cs`, `TabletMicReceiver.cs`: Receives reverse tablet JPEG & 48 kHz mono PCM streams and routes mic to speakers or VB-CABLE.
- `Theme/TetherTokens.xaml`, `Palette.Dark.xaml`, `Palette.Light.xaml`, `Icons.xaml`, `ThemeManager.cs`, `WindowGlass.cs`: Acrylic glass backdrop, dynamic Light/Dark/System palettes, Lucide SVG geometries, spring press button template.
- `Setup/MicrophoneDriver.cs`: Unpacks bundled `VBCABLE_Driver_Pack43.zip` unchanged for manual user installation.

### `src/Tether.Setup` (Custom Glass Installer)
- `App.xaml(.cs)`, `SetupWindow.xaml(.cs)`, `SetupEngine.cs`: Custom glass install/update/repair/uninstall wizard, CLI flags (`--source`, `--dir`, `--silent`, `--uninstall`, `--theme`, `--screenshot`), async payload measurement, `BringToForeground()` (`SW_SHOWNORMAL` + `SwitchToThisWindow` + `SetWindowPos`).
- Packed by `tools/build-installer.ps1` + `tools/tether-sfx.nsi` (`SetCompressor zlib`, `AllowSetForegroundWindow`).

### `src/Tether.Tablet` (Android Companion v1.0.1)
- `MainActivity.java`: Responsive landscape/portrait dashboard matching Desktop's design system, WebView fullscreen host (`?nativeAudio=1&mode=...`), echo-blocking `/audio/stream` interceptor, JS bridge (`TetherNative`), 1-tap Vibe Mode launcher, Live PC Master Volume `SeekBar`, Window Manager, Send URL, Macros, Power, File Drop, Clipboard, PIN dialog, UI sounds preference.
- `PcClient.java`: LAN-only HTTP client for `/status`, `/control`, `/sources`, `/input`, `/clipboard`, `/files/*`, `/screenshot`, `/windows`, `/window`, `/open-url`, `/volume`, `/auth`.
- `PcmAudioClient.java`: Native 48 kHz stereo `AudioTrack` client streaming `/audio/pcm` with live RMS/Peak meter pushed to WebView.
- `MjpegPreviewClient.java`: Zero-churn MJPEG preview decoder reusing `byte[]` and `StringBuilder`.
- `ReverseShare.java`, `ScreenService.java`: Android `MediaProjection` + `AudioRecord` reverse streamers inside a foreground service.
- `Discovery.java`, `QrScannerView.java`, `HostAddressValidator.java`, `TabletFileHelper.java`: UDP `8097` auto-discovery, ZXing QR camera scanner, private-LAN validator, Scoped-Storage/Downloads file helper.
- `TetherSounds.java`, `TetherIcons.java`, `TetherUi.java`, `TetherPalette.java`, `TetherBackdropView.java`, `TetherSwitchView.java`, `SoundOnlyBarsView.java`: Procedural 48 kHz `AudioTrack` UI sound synthesizer + haptics, 33 crisp vector icons, spring-press touch physics, animated backdrop, switches, and sound-only equalizer.

### `tests/Tether.Media.Tests` (23 Files, 205 Tests)
- `AcceptanceTests.cs`, `NoExternalDependencyTests.cs`, `LocalOnlyTests.cs`, `MediaFirewallTests.cs`, `ServerUrlTests.cs`, `DiscoveryTests.cs`, `QrCodeTests.cs`, `MicrophoneDriverTests.cs`
- `ScreenCaptureTests.cs`, `ScreenPlayerTests.cs`, `ScreenStreamServerTests.cs`, `WasapiCaptureTests.cs`, `BrowserAudioTests.cs`, `ReverseStreamTests.cs`
- `AdbClientTests.cs`, `AdbKeyTests.cs`, `AdbProtocolTests.cs`, `AdbServiceTests.cs`, `AdbSyncTests.cs`, `AdbTransportTests.cs`
- `SecurityHardeningTests.cs` (rate limits, header PIN, Host/Origin, security headers) (quality presets, coordinate mapping, View-Only, clipboard, file drop + traversal, Keep-Alive, adaptive governor, PIN auth + 429 + rotation, file delete, `MediaStore`, `SystemMonitor`, `TetherSoundFx`, `/windows`, `/window`, `/open-url`, `/volume`, Web HUD Wave 1–4 assertions).

## 4. Security, Privacy & Local Persistence

| Data / Artifact | Location | Notes |
| --- | --- | --- |
| Desktop Options | `%AppData%\Tether\Media\media.json` | Quality, remote control, adaptive, PIN, mic route, UI sounds, saved tablet host |
| Desktop Theme | `%AppData%\Tether\Media\appearance.json` | `system`, `light`, or `dark` |
| Shared LAN Files & Screenshots | `%UserProfile%\Downloads\Tether\` | 256 MB cap per file; sanitized filenames only |
| Installed Desktop App | `%LocalAppData%\Programs\Tether\` | Per-user install; registers Windows Uninstall pointing to `TetherSetupUI.exe` |
| Android Preferences | `SharedPreferences("tether_tablet")` | `address`, `theme_mode`, `auto_open`, `keep_awake`, `ui_sounds`, `pairing_pin` |
| Local Signing Key (gitignored) | `src/Tether.Tablet/signing/*.keystore` | Never committed to Git (`.gitignore`) |
