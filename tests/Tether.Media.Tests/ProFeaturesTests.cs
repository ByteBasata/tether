using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tether.App.Media.Control;
using Tether.App.Media.Screen;
using Tether.Core.Media;

namespace Tether.Media.Tests;

/// <summary>
/// Regression tests for the 5-feature Pro Open-Source Suite:
/// live quality presets, pure Win32 touch-to-mouse coordinate mapping and View-Only gate,
/// bidirectional Unicode clipboard sync, LAN file drop streaming &amp; traversal defense,
/// and the fullscreen Web Player touch/keyboard/touchpad/remote HUD.
/// </summary>
public static class ProFeaturesTests
{
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("quality presets switch resolution, fps and quality live without stopping capture", () =>
        {
            using var capture = new ScreenCapture(1280, 720, 30, 86);
            Check(capture.QualityPresetId == "balanced", "initial preset should be balanced, got " + capture.QualityPresetId);

            Check(capture.SetQualityPreset("sharp"), "sharp preset should succeed");
            Check(capture.QualityPresetId == "sharp", "expected sharp, got " + capture.QualityPresetId);
            Check(capture.FramesPerSecond == 30 && capture.Quality == 90, "sharp must use 30 fps / Q90");

            Check(capture.SetQualityPreset("smooth"), "smooth preset should succeed");
            Check(capture.QualityPresetId == "smooth", "expected smooth, got " + capture.QualityPresetId);
            Check(capture.FramesPerSecond == 60 && capture.Quality == 72, "smooth must use 60 fps / Q72");

            Check(capture.SetQualityPreset("low"), "low preset should succeed");
            Check(capture.QualityPresetId == "low", "expected low, got " + capture.QualityPresetId);
            Check(capture.FramesPerSecond == 20 && capture.Quality == 65, "low must use 20 fps / Q65");
            Check(capture.Width <= 960 && capture.Height <= 540, "low preset must fit within 960x540");

            Check(!capture.SetQualityPreset("ultra-9000"), "unknown preset must be rejected");
            Check(capture.QualityPresetId == "low", "rejected preset must not overwrite active preset");
        }),

        ("remote control maps letterboxed window coordinates accurately and blocks invalid numbers", () =>
        {
            // Simulated 800x600 window at desktop (100, 50) fitted inside 1280x720 with horizontal pillarbox
            var engine = new RemoteControlEngine(
                () => new Rectangle(100, 50, 800, 600),
                () => new Rectangle(160, 0, 960, 720),
                () => (1280, 720));

            // Center of frame (0.5, 0.5) must land in center of window (100 + 400, 50 + 300)
            Check(engine.TryMapFramePoint(0.5, 0.5, out int cx, out int cy), "center point must map");
            Check(Math.Abs(cx - 500) <= 1 && Math.Abs(cy - 350) <= 1, $"expected ~(500,350), got ({cx},{cy})");

            // Left edge of pillarbox content is x = 160 / 1280 = 0.125 -> desktop X = 100
            Check(engine.TryMapFramePoint(0.125, 0.0, out int lx, out int ly), "top-left letterbox edge must map");
            Check(lx == 100 && ly == 50, $"expected (100,50), got ({lx},{ly})");

            // Right edge of pillarbox content is x = (160+960) / 1280 = 0.875 -> desktop X = 100 + 799 = 899
            Check(engine.TryMapFramePoint(0.875, 1.0, out int rx, out int ry), "bottom-right edge must map");
            Check(rx == 899 && ry == 649, $"expected (899,649), got ({rx},{ry})");

            // NaN / Infinity must be safely rejected
            Check(!engine.TryMapFramePoint(double.NaN, 0.5, out _, out _), "NaN X must fail");
            Check(!engine.TryMapFramePoint(0.5, double.PositiveInfinity, out _, out _), "Infinity Y must fail");

            // Virtual key resolution covers arrows, enter, escape, letters and rejects gibberish
            Check(RemoteControlEngine.ResolveVirtualKey("enter") == 0x0D, "enter key code mismatch");
            Check(RemoteControlEngine.ResolveVirtualKey("esc") == 0x1B, "esc key code mismatch");
            Check(RemoteControlEngine.ResolveVirtualKey("left") == 0x25, "left arrow key code mismatch");
            Check(RemoteControlEngine.ResolveVirtualKey("a") == 'A', "letter key code mismatch");
            Check(RemoteControlEngine.ResolveVirtualKey("no_such_key") == 0, "unknown key must resolve to 0");
        }),

        ("HTTP /status, /control quality, and /input enforce view-only safety and validation", () =>
        {
            using var capture = new ScreenCapture(1280, 720, 30, 86);
            int port = FreePort();
            string tempDir = Path.Combine(Path.GetTempPath(), "tether-test-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                using var server = new ScreenStreamServer(capture, port, null, new FileDropStore(tempDir));
                server.Listen();
                Check(server.IsListening, "server failed to listen: " + server.LastError);

                using var client = Client();
                string baseUrl = "http://localhost:" + PortText(port);

                // 1. /status exposes quality, inputEnabled, fileCount
                string stJson = client.GetStringAsync(baseUrl + "/status").GetAwaiter().GetResult();
                using (JsonDocument stDoc = JsonDocument.Parse(stJson))
                {
                    Check(stDoc.RootElement.GetProperty("quality").GetString() == "balanced", "status quality mismatch");
                    Check(stDoc.RootElement.GetProperty("inputEnabled").GetBoolean(), "inputEnabled should default true");
                    Check(stDoc.RootElement.GetProperty("fileCount").GetInt32() == 0, "fileCount should start 0");
                }

                // 2. POST /control switches quality live
                using (var resp = PostJson(client, baseUrl + "/control", "{\"quality\":\"smooth\"}"))
                {
                    Check((int)resp.StatusCode == 200, "quality control returned " + (int)resp.StatusCode);
                    string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    using var doc = JsonDocument.Parse(body);
                    Check(doc.RootElement.GetProperty("quality").GetString() == "smooth", "quality did not switch to smooth");
                }

                // 3. GET /input returns 405 Method Not Allowed
                using (var getIn = client.GetAsync(baseUrl + "/input").GetAwaiter().GetResult())
                {
                    Check((int)getIn.StatusCode == 405, "GET /input must return 405, got " + (int)getIn.StatusCode);
                }

                // 4. Zero-delta relmove / scroll succeeds with 200 without disturbing the desktop
                using (var okMove = PostJson(client, baseUrl + "/input", "{\"type\":\"relmove\",\"dx\":0,\"dy\":0}"))
                {
                    Check((int)okMove.StatusCode == 200, "zero relmove must return 200, got " + (int)okMove.StatusCode);
                }
                using (var badType = PostJson(client, baseUrl + "/input", "{\"type\":\"teleport\"}"))
                {
                    Check((int)badType.StatusCode == 400, "unknown input type must return 400, got " + (int)badType.StatusCode);
                }

                // 5. View-Only mode blocks mouse/keyboard/system shortcuts with 403
                server.RemoteControl.InputEnabled = false;
                using (var blockedMove = PostJson(client, baseUrl + "/input", "{\"type\":\"relmove\",\"dx\":0,\"dy\":0}"))
                {
                    Check((int)blockedMove.StatusCode == 403, "view-only relmove must return 403, got " + (int)blockedMove.StatusCode);
                }
                using (var blockedLock = PostJson(client, baseUrl + "/input", "{\"type\":\"shortcut\",\"key\":\"lock_pc\"}"))
                {
                    Check((int)blockedLock.StatusCode == 403, "view-only lock_pc must return 403, got " + (int)blockedLock.StatusCode);
                }
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }),

        ("HTTP /clipboard round-trips Arabic and English Unicode text cleanly", () =>
        {
            string previous = ClipboardBridge.ReadText();
            using var capture = new ScreenCapture(320, 180, 4, 40);
            int port = FreePort();
            try
            {
                using var server = new ScreenStreamServer(capture, port);
                server.Listen();
                using var client = Client();
                string baseUrl = "http://localhost:" + PortText(port);

                string sample = "Tether Pro \u0623\u0647\u0644\u0627\u064b \u064a\u0627 \u0623\u062d\u0645\u062f 123";
                string payload = JsonSerializer.Serialize(new { text = sample });
                using (var postResp = PostJson(client, baseUrl + "/clipboard", payload))
                {
                    Check((int)postResp.StatusCode == 200, "POST /clipboard returned " + (int)postResp.StatusCode);
                }

                string gotJson = client.GetStringAsync(baseUrl + "/clipboard").GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(gotJson);
                string echoed = doc.RootElement.GetProperty("text").GetString() ?? string.Empty;
                Check(echoed == sample, $"clipboard round-trip mismatch: got '{echoed}'");
            }
            finally
            {
                ClipboardBridge.WriteText(previous);
            }
        }),

        ("LAN file drop streams uploads and downloads with exact bytes, collision safety and traversal defense", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            int port = FreePort();
            string tempDir = Path.Combine(Path.GetTempPath(), "tether-drop-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var store = new FileDropStore(tempDir);
                using var server = new ScreenStreamServer(capture, port, null, store);
                server.Listen();
                using var client = Client();
                string baseUrl = "http://localhost:" + PortText(port);

                // Upload 180 KB deterministic binary payload with hostile traversal name
                byte[] original = new byte[180 * 1024];
                RandomNumberGenerator.Fill(original);

                string savedName1;
                using (var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/files/upload"))
                {
                    req.Headers.Add("X-File-Name", Uri.EscapeDataString("../../evil/report \u0639\u0631\u0628\u064a.bin"));
                    req.Content = new ByteArrayContent(original);
                    using var resp = client.SendAsync(req).GetAwaiter().GetResult();
                    Check((int)resp.StatusCode == 200, "upload 1 returned " + (int)resp.StatusCode);
                    using var doc = JsonDocument.Parse(resp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                    savedName1 = doc.RootElement.GetProperty("name").GetString() ?? "";
                    Check(!savedName1.Contains("..") && !savedName1.Contains('/') && !savedName1.Contains('\\'),
                        "sanitized name must never contain traversal chars: " + savedName1);
                    Check(savedName1 == "report \u0639\u0631\u0628\u064a.bin", "unexpected sanitized name: " + savedName1);
                }

                // Uploading the same name a second time must never overwrite; must produce " (1)"
                using (var req2 = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/files/upload?name=" + Uri.EscapeDataString(savedName1)))
                {
                    req2.Content = new ByteArrayContent(Encoding.UTF8.GetBytes("second copy"));
                    using var resp2 = client.SendAsync(req2).GetAwaiter().GetResult();
                    Check((int)resp2.StatusCode == 200, "upload 2 returned " + (int)resp2.StatusCode);
                    using var doc2 = JsonDocument.Parse(resp2.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                    string savedName2 = doc2.RootElement.GetProperty("name").GetString() ?? "";
                    Check(savedName2.Contains("(1)", StringComparison.Ordinal), "collision should suffix (1), got " + savedName2);
                }

                // GET /files lists both files
                string listJson = client.GetStringAsync(baseUrl + "/files").GetAwaiter().GetResult();
                using (var listDoc = JsonDocument.Parse(listJson))
                {
                    Check(listDoc.RootElement.GetProperty("files").GetArrayLength() == 2, "expected 2 files in /files");
                }

                // GET /files/download streams back exact byte-for-byte match
                byte[] downloaded = client.GetByteArrayAsync(baseUrl + "/files/download?name=" + Uri.EscapeDataString(savedName1))
                    .GetAwaiter().GetResult();
                Check(downloaded.Length == original.Length, "downloaded length mismatch");
                Check(downloaded.AsSpan().SequenceEqual(original), "downloaded bytes do not match uploaded payload");

                // Path traversal on download must return 404
                using (var trav = client.GetAsync(baseUrl + "/files/download?name=" + Uri.EscapeDataString("..\\..\\Windows\\win.ini")).GetAwaiter().GetResult())
                {
                    Check((int)trav.StatusCode == 404, "traversal download must return 404, got " + (int)trav.StatusCode);
                }
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }),

        ("the fullscreen player embeds touch, keyboard, touchpad, media remote and clipboard HUD cleanly", () =>
        {
            string html = ScreenPlayer.Html;
            Check(html.Contains("id=\"touchBtn\"", StringComparison.Ordinal), "missing Touch toggle button");
            Check(html.Contains("id=\"kbBar\"", StringComparison.Ordinal), "missing Unicode keyboard bar");
            Check(html.Contains("id=\"padOverlay\"", StringComparison.Ordinal), "missing Wireless Touchpad overlay");
            Check(html.Contains("id=\"remotePop\"", StringComparison.Ordinal), "missing Remote popover");
            Check(html.Contains("id=\"srcSelect\"", StringComparison.Ordinal), "missing in-fullscreen source switcher");
            Check(html.Contains("id=\"shotBtn\"", StringComparison.Ordinal), "missing 1-tap screenshot button");
            Check(html.Contains("id=\"fileSendBtn\"", StringComparison.Ordinal), "missing in-fullscreen file upload");
            Check(html.Contains("id=\"pinOverlay\"", StringComparison.Ordinal), "missing pairing PIN unlock overlay");
            Check(html.Contains("id=\"netStat\"", StringComparison.Ordinal), "missing live RTT/FPS status pill");
            Check(html.Contains("'/input'", StringComparison.Ordinal), "missing /input POST hook");
            Check(html.Contains("'/clipboard'", StringComparison.Ordinal), "missing /clipboard sync hook");
            Check(html.Contains("'/ping'", StringComparison.Ordinal), "missing /ping RTT probe");
            Check(html.Contains("'/auth'", StringComparison.Ordinal), "missing /auth PIN verification");
            Check(html.Contains("'/screenshot'", StringComparison.Ordinal), "missing /screenshot endpoint call");
            Check(html.Contains("'/files/delete", StringComparison.Ordinal), "missing /files/delete call");
            Check(html.Contains("applyZoom", StringComparison.Ordinal), "missing screen zoom/pan engine");
            Check(html.Contains("mapScreenPoint", StringComparison.Ordinal), "missing object-fit coordinate mapper");
            Check(html.Contains("__tetherSyncProState", StringComparison.Ordinal), "missing live pro status sync hook");
            Check(html.Contains("id=\"deckTabs\"", StringComparison.Ordinal), "missing 4-tab Pro Deck header");
            Check(html.Contains("id=\"pane-deck\"", StringComparison.Ordinal) && html.Contains("id=\"pane-apps\"", StringComparison.Ordinal)
                && html.Contains("id=\"pane-stream\"", StringComparison.Ordinal) && html.Contains("id=\"pane-drop\"", StringComparison.Ordinal),
                "missing 4 Pro Deck panes");
            Check(html.Contains("playUiSound", StringComparison.Ordinal), "missing procedural Web Audio UI sound engine");
            Check(html.Contains("id=\"sfxBtn\"", StringComparison.Ordinal), "missing UI sound toggle button");
            Check(html.Contains("id=\"laserDot\"", StringComparison.Ordinal), "missing presentation laser pointer overlay");
            Check(html.Contains("id=\"camFlash\"", StringComparison.Ordinal), "missing screenshot shutter flash overlay");
            Check(html.Contains("id=\"winList\"", StringComparison.Ordinal) && html.Contains("'/windows'", StringComparison.Ordinal)
                && html.Contains("'/window'", StringComparison.Ordinal), "missing live window manager HUD hooks");
            Check(html.Contains("id=\"urlInput\"", StringComparison.Ordinal) && html.Contains("'/open-url'", StringComparison.Ordinal),
                "missing open-URL-on-PC HUD hooks");
            Check(html.Contains("id=\"sysCpuBar\"", StringComparison.Ordinal) && html.Contains("id=\"sysRamBar\"", StringComparison.Ordinal),
                "missing live CPU/RAM health bars");
            Check(html.Contains("id=\"adaptBtn\"", StringComparison.Ordinal) && html.Contains("id=\"sleepPcBtn\"", StringComparison.Ordinal)
                && html.Contains("id=\"padSens\"", StringComparison.Ordinal), "missing adaptive toggle, sleep button, or trackpad speed slider");
            Check(html.Contains("id=\"cmdBtn\"", StringComparison.Ordinal) && html.Contains("id=\"cmdOverlay\"", StringComparison.Ordinal)
                && html.Contains("openCmdPalette", StringComparison.Ordinal), "missing Spotlight Command Palette (Ctrl+K)");
            Check(html.Contains("id=\"zenBtn\"", StringComparison.Ordinal) && html.Contains("id=\"zenExit\"", StringComparison.Ordinal)
                && html.Contains("setZenMode", StringComparison.Ordinal), "missing Zen Mode toggle and exit pill");
            Check(html.Contains("id=\"inkCanvas\"", StringComparison.Ordinal) && html.Contains("id=\"inkBar\"", StringComparison.Ordinal)
                && html.Contains("data-tm=\"draw\"", StringComparison.Ordinal), "missing live screen draw/annotate canvas");
            Check(html.Contains("data-vibe=\"gaming\"", StringComparison.Ordinal) && html.Contains("applyVibe", StringComparison.Ordinal),
                "missing 1-tap Vibe Modes");
            Check(html.Contains("id=\"pcVolSlider\"", StringComparison.Ordinal) && html.Contains("'/volume'", StringComparison.Ordinal),
                "missing live PC master volume slider");
            Check(html.Contains("pinchDist0", StringComparison.Ordinal), "missing native 2-finger pinch-to-zoom");
            Check(!html.Contains("http://", StringComparison.OrdinalIgnoreCase) && !html.Contains("https://", StringComparison.OrdinalIgnoreCase),
                "offline PlayerPage.Html must never embed external http:// or https:// literals");
        }),

        ("HTTP/1.1 Keep-Alive reuses a single TCP connection across multiple sequential requests", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port);
            server.Listen();
            Check(server.IsListening, "server failed to listen");

            using var tcp = new TcpClient();
            tcp.Connect(IPAddress.Loopback, port);
            tcp.ReceiveTimeout = 3000;
            NetworkStream net = tcp.GetStream();

            string postBody = "{\"type\":\"relmove\",\"dx\":0,\"dy\":0}";
            string[] requests =
            {
                "GET /ping HTTP/1.1\r\nHost: localhost\r\nConnection: keep-alive\r\n\r\n",
                "GET /status HTTP/1.1\r\nHost: localhost\r\nConnection: keep-alive\r\n\r\n",
                $"POST /input HTTP/1.1\r\nHost: localhost\r\nConnection: keep-alive\r\nContent-Length: {Encoding.UTF8.GetByteCount(postBody)}\r\n\r\n{postBody}",
                "GET /health HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n",
            };

            for (int i = 0; i < requests.Length; i++)
            {
                byte[] reqBytes = Encoding.ASCII.GetBytes(requests[i]);
                net.Write(reqBytes, 0, reqBytes.Length);
                net.Flush();

                (string head, string body) = ReadHttpResponse(net);
                Check(head.StartsWith("HTTP/1.1 200 OK", StringComparison.Ordinal), $"req #{i + 1} failed: {head}");
                if (i < requests.Length - 1)
                {
                    Check(head.Contains("Connection: keep-alive", StringComparison.OrdinalIgnoreCase),
                        $"req #{i + 1} should return Connection: keep-alive, got: {head}");
                }
                else
                {
                    Check(body.Trim() == "ok", $"final health check body mismatch: '{body}'");
                }
            }
        }),

        ("adaptive Wi-Fi quality governor steps down on slow writes and recovers when clear", () =>
        {
            using var capture = new ScreenCapture(1280, 720, 30, 86);
            Check(capture.AdaptiveQualityEnabled, "adaptive quality should default true");
            Check(capture.EffectiveQuality == 86, "initial effective quality should match target 86");

            // 3 consecutive slow socket writes (>75ms) must step quality down
            capture.ReportNetworkWrite(110);
            capture.ReportNetworkWrite(120);
            capture.ReportNetworkWrite(115);
            int lowered = capture.EffectiveQuality;
            Check(lowered < 86 && lowered >= 42, "effective quality should drop under congestion, got " + lowered);
            Check(capture.AverageNetworkWriteMs > 50, "average latency should be tracked");

            // 10 consecutive fast writes (<30ms) must begin stepping quality back up
            for (int i = 0; i < 10; i++) capture.ReportNetworkWrite(10);
            Check(capture.EffectiveQuality > lowered, "effective quality should recover when Wi-Fi clears");

            // Turning adaptive mode off restores full target quality immediately
            capture.AdaptiveQualityEnabled = false;
            Check(capture.EffectiveQuality == 86, "disabling adaptive mode must restore full target quality");
        }),

        ("pairing PIN protects private endpoints, issues session cookies, rate-limits brute force and revokes on rotate", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port);
            server.Security.Configure(enabled: true, pin: "4829");
            server.Listen();
            Check(server.IsListening, "server failed to listen");

            using var client = Client();
            string baseUrl = "http://localhost:" + PortText(port);

            // Public routes stay open
            Check((int)client.GetAsync(baseUrl + "/ping").GetAwaiter().GetResult().StatusCode == 200, "/ping must stay public");
            Check((int)client.GetAsync(baseUrl + "/").GetAwaiter().GetResult().StatusCode == 200, "/ player page must stay public");

            // Protected routes return 401 without PIN
            Check((int)client.GetAsync(baseUrl + "/status").GetAwaiter().GetResult().StatusCode == 401, "/status must require PIN");
            Check((int)client.GetAsync(baseUrl + "/files").GetAwaiter().GetResult().StatusCode == 401, "/files must require PIN");

            // X-Tether-Pin header unlocks protected routes
            using (var authedReq = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/status"))
            {
                authedReq.Headers.Add(PinGuard.PinHeaderName, "4829");
                using var resp = client.SendAsync(authedReq).GetAwaiter().GetResult();
                Check((int)resp.StatusCode == 200, "valid X-Tether-Pin header must authorize /status");
            }

            // POST /auth with valid PIN returns 200 and Set-Cookie
            string cookieVal = "";
            using (var authOk = PostJson(client, baseUrl + "/auth", "{\"pin\":\"4829\"}"))
            {
                Check((int)authOk.StatusCode == 200, "POST /auth with valid PIN returned " + (int)authOk.StatusCode);
                if (authOk.Headers.TryGetValues("Set-Cookie", out var cookies))
                {
                    foreach (string c in cookies)
                    {
                        if (c.StartsWith(PinGuard.AuthCookieName + "=", StringComparison.Ordinal))
                        {
                            cookieVal = c.Split(';')[0];
                        }
                    }
                }
            }
            Check(!string.IsNullOrEmpty(cookieVal), "POST /auth must set HttpOnly auth cookie");

            // Auth cookie unlocks /status
            using (var cookieReq = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/status"))
            {
                cookieReq.Headers.Add("Cookie", cookieVal);
                using var resp = client.SendAsync(cookieReq).GetAwaiter().GetResult();
                Check((int)resp.StatusCode == 200, "valid auth cookie must authorize /status");
            }

            // Rotating PIN immediately revokes the old cookie
            string rotated = server.Security.RegeneratePin();
            Check(rotated.Length == 6, "regenerated PIN must be 6 digits");
            using (var staleReq = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/status"))
            {
                staleReq.Headers.Add("Cookie", cookieVal);
                using var resp = client.SendAsync(staleReq).GetAwaiter().GetResult();
                Check((int)resp.StatusCode == 401, "rotating PIN must revoke old session cookie");
            }

            // 5 wrong attempts trigger 429 rate limiting
            int lastCode = 0;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                using var bad = PostJson(client, baseUrl + "/auth", "{\"pin\":\"0000\"}");
                lastCode = (int)bad.StatusCode;
            }
            Check(lastCode == 429, "repeated wrong PINs must trigger 429 Too Many Requests, got " + lastCode);
        }),

        ("file delete removes shared files safely and blocks path traversal", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            int port = FreePort();
            string tempDir = Path.Combine(Path.GetTempPath(), "tether-del-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var store = new FileDropStore(tempDir);
                SharedFileEntry saved = store.SaveBytes("sample.png", new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
                using var server = new ScreenStreamServer(capture, port, null, store);
                server.Listen();
                using var client = Client();
                string baseUrl = "http://localhost:" + PortText(port);

                // Traversal delete must return 404
                using (var trav = client.PostAsync(baseUrl + "/files/delete?name=..%2F..%2Fwin.ini", null).GetAwaiter().GetResult())
                {
                    Check((int)trav.StatusCode == 404, "traversal delete must return 404");
                }

                // Real file delete returns 200 and removes it from disk
                using (var del = client.PostAsync(baseUrl + "/files/delete?name=" + Uri.EscapeDataString(saved.Name), null).GetAwaiter().GetResult())
                {
                    Check((int)del.StatusCode == 200, "valid file delete returned " + (int)del.StatusCode);
                }
                Check(store.ListFiles().Count == 0, "deleted file must no longer exist in store");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }),

        ("MediaStore persists and normalizes quality, remote control, adaptive and PIN preferences", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "tether-opts-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var store = new MediaStore(tempDir);
                store.Save(new MediaOptions
                {
                    QualityPreset = "smooth",
                    RemoteControlEnabled = false,
                    AdaptiveQuality = false,
                    RequirePin = true,
                    SecurityPin = "9137",
                    UiSoundsEnabled = false,
                });

                MediaOptions loaded = store.Load();
                Check(loaded.QualityPreset == "smooth", "QualityPreset did not persist");
                Check(!loaded.RemoteControlEnabled, "RemoteControlEnabled did not persist");
                Check(!loaded.AdaptiveQuality, "AdaptiveQuality did not persist");
                Check(loaded.RequirePin && loaded.SecurityPin == "9137", "PIN preferences did not persist");
                Check(!loaded.UiSoundsEnabled, "UiSoundsEnabled did not persist");

                // Normalization repairs invalid values safely
                MediaOptions repaired = MediaOptions.Normalize(new MediaOptions
                {
                    QualityPreset = "ultra-8k",
                    SecurityPin = "12ab",
                });
                Check(repaired.QualityPreset == "balanced", "invalid quality must normalize to balanced");
                Check(repaired.SecurityPin == "", "non-4-6-digit PIN must normalize to empty");
                Check(MediaOptions.Normalize(new MediaOptions { SecurityPin = "482913" }).SecurityPin == "482913",
                    "6-digit PIN must be preserved by normalization");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }),

        ("SystemMonitor reports real Win32 CPU, RAM, battery and uptime telemetry in /status", () =>
        {
            var monitor = new SystemMonitor();
            SystemTelemetrySnapshot snap = monitor.Read();
            Check(snap.CpuPercent >= 0 && snap.CpuPercent <= 100, "CPU % out of range: " + snap.CpuPercent);
            Check(snap.RamPercent >= 0 && snap.RamPercent <= 100, "RAM % out of range: " + snap.RamPercent);
            Check(snap.RamTotalGb > 0.5 && snap.RamUsedGb >= 0 && snap.RamUsedGb <= snap.RamTotalGb + 0.5,
                $"RAM GB invalid: {snap.RamUsedGb}/{snap.RamTotalGb}");
            Check(snap.UptimeMinutes >= 0, "uptime minutes must be non-negative");

            using var capture = new ScreenCapture(320, 180, 4, 40);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port);
            server.Listen();
            using var client = Client();
            string stJson = client.GetStringAsync("http://localhost:" + PortText(port) + "/status").GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(stJson);
            Check(doc.RootElement.TryGetProperty("cpuPct", out var cpuProp) && cpuProp.GetInt32() >= 0, "missing cpuPct");
            Check(doc.RootElement.TryGetProperty("ramPct", out var ramProp) && ramProp.GetInt32() >= 0, "missing ramPct");
            Check(doc.RootElement.TryGetProperty("ramTotalGb", out var totProp) && totProp.GetDouble() > 0.5, "missing ramTotalGb");
            Check(doc.RootElement.TryGetProperty("onAc", out _), "missing onAc");
            Check(doc.RootElement.TryGetProperty("uptimeMin", out _), "missing uptimeMin");
        }),

        ("TetherSoundFx synthesizes valid in-memory RIFF/WAVE studio cues for every TetherCue", () =>
        {
            foreach (TetherCue cue in Enum.GetValues<TetherCue>())
            {
                ReadOnlyMemory<byte> wav = TetherSoundFx.GetCueWav(cue);
                Check(wav.Length > 200, $"cue {cue} WAV too small: {wav.Length}");
                ReadOnlySpan<byte> span = wav.Span;
                Check(span[0] == (byte)'R' && span[1] == (byte)'I' && span[2] == (byte)'F' && span[3] == (byte)'F',
                    $"cue {cue} missing RIFF header");
                Check(span[8] == (byte)'W' && span[9] == (byte)'A' && span[10] == (byte)'V' && span[11] == (byte)'E',
                    $"cue {cue} missing WAVE marker");
            }
            bool prev = TetherSoundFx.Enabled;
            try
            {
                TetherSoundFx.Enabled = false;
                TetherSoundFx.Play(TetherCue.Click);
            }
            finally
            {
                TetherSoundFx.Enabled = prev;
            }
        }),

        ("HTTP /windows, /window, and /open-url validate inputs strictly and honor view-only mode", () =>
        {
            Check(RemoteControlEngine.ResolveVirtualKey("plus") == 0xBB, "plus key mismatch");
            Check(RemoteControlEngine.ResolveVirtualKey("minus") == 0xBD, "minus key mismatch");
            Check(RemoteControlEngine.ResolveVirtualKey("period") == 0xBE, "period key mismatch");

            using var capture = new ScreenCapture(320, 180, 4, 40);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port);
            server.Listen();
            using var client = Client();
            string baseUrl = "http://localhost:" + PortText(port);

            // GET /windows returns JSON with a windows array
            string winJson = client.GetStringAsync(baseUrl + "/windows").GetAwaiter().GetResult();
            using (var doc = JsonDocument.Parse(winJson))
            {
                Check(doc.RootElement.TryGetProperty("windows", out var arr) && arr.ValueKind == JsonValueKind.Array,
                    "GET /windows must return a JSON windows array");
            }

            // POST /window rejects missing/invalid IDs and unknown actions safely
            using (var badWin = PostJson(client, baseUrl + "/window", "{\"id\":\"window:999999999\",\"action\":\"focus\"}"))
            {
                Check((int)badWin.StatusCode == 400 || (int)badWin.StatusCode == 404,
                    "bogus window id should return 400/404, got " + (int)badWin.StatusCode);
            }
            using (var badAct = PostJson(client, baseUrl + "/window", "{\"id\":\"window:123\",\"action\":\"explode\"}"))
            {
                Check((int)badAct.StatusCode == 400, "unknown window action must return 400, got " + (int)badAct.StatusCode);
            }

            // POST /open-url blocks non-http(s) schemes and executable strings with 400
            string[] hostile = { "file:///C:/Windows/win.ini", "javascript:alert(1)", "calc.exe", "", "ftp://127.0.0.1/a" };
            foreach (string u in hostile)
            {
                using var badUrl = PostJson(client, baseUrl + "/open-url", JsonSerializer.Serialize(new { url = u }));
                Check((int)badUrl.StatusCode == 400, $"hostile URL '{u}' must return 400, got {(int)badUrl.StatusCode}");
            }
            using (var getUrl = client.GetAsync(baseUrl + "/open-url").GetAwaiter().GetResult())
            {
                Check((int)getUrl.StatusCode == 405, "GET /open-url must return 405, got " + (int)getUrl.StatusCode);
            }

            // View-Only mode blocks both /window and /open-url with 403
            server.RemoteControl.InputEnabled = false;
            using (var blockedWin = PostJson(client, baseUrl + "/window", "{\"id\":\"window:123\",\"action\":\"focus\"}"))
            {
                Check((int)blockedWin.StatusCode == 403, "view-only /window must return 403, got " + (int)blockedWin.StatusCode);
            }
            using (var blockedUrl = PostJson(client, baseUrl + "/open-url", "{\"url\":\"https://example.com\"}"))
            {
                Check((int)blockedUrl.StatusCode == 403, "view-only /open-url must return 403, got " + (int)blockedUrl.StatusCode);
            }
        }),

        ("HTTP /volume reads live WASAPI master volume, validates inputs, and honors view-only mode", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port);
            server.Listen();
            using var client = Client();
            string baseUrl = "http://localhost:" + PortText(port);

            // GET /volume and /status both report pcVol / pcMuted cleanly
            string volJson = client.GetStringAsync(baseUrl + "/volume").GetAwaiter().GetResult();
            using (var doc = JsonDocument.Parse(volJson))
            {
                Check(doc.RootElement.TryGetProperty("volume", out var vp) && vp.GetInt32() >= -1 && vp.GetInt32() <= 100,
                    "GET /volume value out of range");
                Check(doc.RootElement.TryGetProperty("muted", out _), "GET /volume missing muted field");
            }
            string stJson = client.GetStringAsync(baseUrl + "/status").GetAwaiter().GetResult();
            using (var st = JsonDocument.Parse(stJson))
            {
                Check(st.RootElement.TryGetProperty("pcVol", out _), "/status missing pcVol");
                Check(st.RootElement.TryGetProperty("pcMuted", out _), "/status missing pcMuted");
            }

            // Invalid payloads return 400 without touching real speaker volume
            using (var badType = PostJson(client, baseUrl + "/volume", "{\"volume\":\"loud\"}"))
            {
                Check((int)badType.StatusCode == 400, "non-numeric volume must return 400, got " + (int)badType.StatusCode);
            }
            using (var emptyObj = PostJson(client, baseUrl + "/volume", "{}"))
            {
                Check((int)emptyObj.StatusCode == 400, "empty /volume object must return 400, got " + (int)emptyObj.StatusCode);
            }

            // View-Only mode blocks POST /volume with 403
            server.RemoteControl.InputEnabled = false;
            using (var blockedVol = PostJson(client, baseUrl + "/volume", "{\"volume\":50}"))
            {
                Check((int)blockedVol.StatusCode == 403, "view-only /volume must return 403, got " + (int)blockedVol.StatusCode);
            }
        }),
    };

    private static (string Head, string Body) ReadHttpResponse(NetworkStream stream)
    {
        var headBuf = new MemoryStream();
        int matched = 0;
        byte[] one = new byte[1];
        while (true)
        {
            int n = stream.Read(one, 0, 1);
            if (n <= 0) throw new EndOfStreamException("Unexpected EOF reading HTTP headers");
            headBuf.WriteByte(one[0]);
            if ((matched == 0 || matched == 2) && one[0] == '\r') matched++;
            else if ((matched == 1 || matched == 3) && one[0] == '\n') matched++;
            else matched = one[0] == '\r' ? 1 : 0;
            if (matched == 4) break;
        }

        string head = Encoding.ASCII.GetString(headBuf.ToArray());
        int contentLength = 0;
        foreach (string line in head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(line["Content-Length:".Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength);
            }
        }

        byte[] bodyBytes = new byte[contentLength];
        int read = 0;
        while (read < contentLength)
        {
            int n = stream.Read(bodyBytes, read, contentLength - read);
            if (n <= 0) throw new EndOfStreamException("Unexpected EOF reading HTTP body");
            read += n;
        }
        return (head, Encoding.UTF8.GetString(bodyBytes));
    }

    private static HttpResponseMessage PostJson(HttpClient client, string url, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return client.PostAsync(url, content).GetAwaiter().GetResult();
    }

    private static HttpClient Client() =>
        new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static string PortText(int port) => port.ToString(CultureInfo.InvariantCulture);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
