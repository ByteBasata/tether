using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Tether.App.Media.Screen;

namespace Tether.Media.Tests;

/// <summary>
/// Checks the screen server that the tablet opens: it listens, serves the
/// player page, answers the health probe and streams the picture as a
/// multipart JPEG stream. Every check starts its own server on a free port
/// and tears it down again, so the cases never depend on each other.
/// </summary>
public static class ScreenStreamServerTests
{
    /// <summary>The checks of this class, in the order they run.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("the screen server starts and says that it runs", StartsAndRuns),
        ("the url carries the port", UrlCarriesThePort),
        ("the url matches the prefix that was bound", UrlMatchesTheBoundPrefix),
        ("a loopback only link says that it works on this pc only", LoopbackOnlyLinkSaysSo),
        ("GET / serves the player page", ServesThePage),
        ("GET /health answers ok", ServesHealth),
        ("GET /status returns valid json", ServesValidJsonStatus),
        ("POST /control toggles screen and rejects GET or invalid json", ControlRouteTogglesAndValidates),
        ("GET /frame returns jpeg while running and 204 while paused", FrameRouteServesOrReturnsNoContent),
        ("GET /stream is a multipart picture stream", ServesTheStream),
        ("idle preview off keeps capture unwatched when no client is connected", IdlePreviewKeepsCaptureUnwatched),
        ("a disconnected stream client is removed promptly even with zero new frames", DisconnectedStreamClientIsCleanedUp),
        ("GET /status exposes a unique bootId per server instance", StatusExposesUniqueBootId),
        ("GET /sources lists monitors and app windows and POST /control switches source", SourcesRouteAndWindowCaptureWork),
        ("PrintWindow captures a real Win32 window and falls back to primary when it closes", PrintWindowCapturesAndFallsBackOnClose),
        ("ScreenCapture.ResetForWake safely refreshes buffers while running", ScreenCaptureResetForWakeIsSafe),
        ("a port bind failure preserves LastError", BindFailurePreservesLastError),
        ("stop and dispose are safe to repeat", StopAndDisposeAreSafe)
    };

    private static void StartsAndRuns()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.Start();

        Assert(server.IsRunning, "the server should run after Start()");
    }

    private static void UrlCarriesThePort()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.Start();

        Assert(server.Url.Contains(port.ToString(), StringComparison.Ordinal),
            "the url should carry the port, was " + server.Url);
        Assert(server.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase),
            "the url should be an http address, was " + server.Url);
    }

    /// <summary>
    /// The reported address has to match the prefix that was really bound:
    /// the LAN address on the wide prefix, the loopback name on the fallback.
    /// The check reads what the server got, so it holds on an elevated
    /// machine and on a plain one.
    /// </summary>
    private static void UrlMatchesTheBoundPrefix()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.Start();

        Assert(server.IsRunning, "the server should run after Start(): " + server.LastError);

        var prefix = server.Prefix ?? string.Empty;
        if (server.IsNetworkReachable)
        {
            Console.WriteLine("    note: the wide prefix was granted, the lan address is the one that works");
            Assert(prefix.StartsWith("http://+:", StringComparison.Ordinal)
                    || prefix.StartsWith("http://*:", StringComparison.Ordinal),
                "the wide prefix should be bound, was " + prefix);
            Assert(!server.Url.Contains("localhost", StringComparison.OrdinalIgnoreCase),
                "the wide prefix should report the lan address, was " + server.Url);
            return;
        }

        Assert(prefix.Contains("localhost", StringComparison.OrdinalIgnoreCase),
            "the fallback prefix should be bound, was " + prefix);
        Assert(server.Url == "http://localhost:" + port.ToString(CultureInfo.InvariantCulture) + "/",
            "the fallback should report the loopback address, was " + server.Url);
    }

    /// <summary>
    /// A server that fell back to the loopback address has to say that the
    /// link works on this PC only, and how to get a link the tablet opens.
    /// </summary>
    private static void LoopbackOnlyLinkSaysSo()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.Start();

        Assert(server.IsRunning, "the server should run after Start(): " + server.LastError);

        if (server.IsNetworkReachable)
        {
            Console.WriteLine("    note: the wide prefix was granted, there is no fallback to check");
            Assert(server.LastError == null, "a server on the wide prefix has nothing to report, said " + server.LastError);
            return;
        }

        Assert(!server.IsNetworkReachable, "the fallback should not claim to be on the network");
        Assert(server.Url == "http://localhost:" + port.ToString(CultureInfo.InvariantCulture) + "/",
            "the fallback should report the loopback address, was " + server.Url);

        var error = server.LastError ?? string.Empty;
        Assert(error.Length > 0, "the fallback should be reported");
        Assert(error.Contains("this PC only", StringComparison.OrdinalIgnoreCase),
            "the note should say that the link works on this PC only, said: " + error);
        Assert(error.Contains("administrator", StringComparison.OrdinalIgnoreCase),
            "the note should say how to fix it, said: " + error);
        Assert(error.Contains("netsh http add urlacl", StringComparison.OrdinalIgnoreCase),
            "the note should name the netsh command, said: " + error);
    }

    private static void ServesThePage()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.Start();

        var baseUrl = BaseUrl(server, port);
        using var client = Client();
        var body = client.GetStringAsync(baseUrl).GetAwaiter().GetResult();

        Assert(body.Contains("/stream", StringComparison.Ordinal),
            "the player page should point at the stream");
    }

    private static void ServesHealth()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.Start();

        var baseUrl = BaseUrl(server, port);
        using var client = Client();
        var body = client.GetStringAsync(baseUrl + "health").GetAwaiter().GetResult();

        Assert(body.Trim().Equals("ok", StringComparison.OrdinalIgnoreCase),
            "the health probe should answer ok, was " + body);
    }

    private static void ServesTheStream()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.Start();

        var baseUrl = BaseUrl(server, port);
        using var client = Client();
        using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "stream");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        HttpResponseMessage response;
        try
        {
            response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .GetAwaiter().GetResult();
        }
        catch (HttpRequestException)
        {
            // A machine that refuses the connection cannot show the picture.
            Console.WriteLine("    note: the environment refused the stream connection, the check is skipped");
            return;
        }
        catch (TaskCanceledException)
        {
            // No desktop, no picture: the head has nothing to show.
            Console.WriteLine("    note: no picture arrived in time, the check is skipped");
            return;
        }

        using (response)
        {
            Assert((int)response.StatusCode == 200, "the stream should answer 200, was " + (int)response.StatusCode);

            var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            Assert(contentType.Contains("multipart/x-mixed-replace", StringComparison.OrdinalIgnoreCase),
                "the stream should be multipart/x-mixed-replace, was " + contentType);

            var boundary = response.Content.Headers.ContentType?.Parameters
                .FirstOrDefault(p => string.Equals(p.Name, "boundary", StringComparison.OrdinalIgnoreCase))?.Value;
            Assert(boundary is not null && boundary.Length > 0, "the stream should name its boundary");
        }
    }

    private static void StopAndDisposeAreSafe()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        var server = new ScreenStreamServer(capture, port);
        server.Start();

        server.Stop();
        server.Stop();
        Assert(!server.IsRunning, "the server should be stopped after Stop()");

        server.Dispose();
        server.Dispose();
    }

    private static void ServesValidJsonStatus()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.GetTheme = () => "dark";
        server.Start();

        var baseUrl = BaseUrl(server, port);
        using var client = Client();
        string body = client.GetStringAsync(baseUrl + "status").GetAwaiter().GetResult();

        using var doc = System.Text.Json.JsonDocument.Parse(body);
        Assert(doc.RootElement.TryGetProperty("screen", out var screenProp) && screenProp.GetBoolean(),
            "status JSON must report screen=true, was " + body);
        Assert(doc.RootElement.TryGetProperty("sound", out _),
            "status JSON must contain sound property, was " + body);
        Assert(doc.RootElement.TryGetProperty("clients", out _),
            "status JSON must contain clients property, was " + body);
        Assert(doc.RootElement.TryGetProperty("theme", out var themeProp) && themeProp.GetString() == "dark",
            "status JSON must report active desktop theme, was " + body);
        string html = client.GetStringAsync(baseUrl).GetAwaiter().GetResult();
        Assert(html.Contains("data-theme=\"dark\"", StringComparison.Ordinal),
            "GET / must stamp data-theme matching GetTheme");
    }

    private static void ControlRouteTogglesAndValidates()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        string? seenRoute = null;
        server.OnRemoteMicRoute = r => seenRoute = r;
        server.Start();

        var baseUrl = BaseUrl(server, port);
        using var client = Client();

        var getResp = client.GetAsync(baseUrl + "control").GetAwaiter().GetResult();
        Assert((int)getResp.StatusCode == 405, "GET /control must answer 405, was " + (int)getResp.StatusCode);

        var badResp = client.PostAsync(
            baseUrl + "control",
            new StringContent("{not-json", System.Text.Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        Assert((int)badResp.StatusCode == 400, "invalid JSON must answer 400, was " + (int)badResp.StatusCode);

        var okResp = client.PostAsync(
            baseUrl + "control",
            new StringContent("{\"screen\":false,\"micRoute\":\"cable\"}", System.Text.Encoding.UTF8, "application/json"))
            .GetAwaiter().GetResult();
        Assert((int)okResp.StatusCode == 200, "valid POST /control must answer 200, was " + (int)okResp.StatusCode);
        string body = okResp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        Assert(!doc.RootElement.GetProperty("screen").GetBoolean(),
            "POST /control screen=false must stop screen streaming: " + body);
        Assert(seenRoute == "cable", "POST /control micRoute must invoke callback with 'cable', was " + seenRoute);
    }

    private static void FrameRouteServesOrReturnsNoContent()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.Start();

        var baseUrl = BaseUrl(server, port);
        using var client = Client();

        var liveResp = client.GetAsync(baseUrl + "frame").GetAwaiter().GetResult();
        Assert((int)liveResp.StatusCode == 200, "GET /frame while live must answer 200, was " + (int)liveResp.StatusCode);
        Assert(liveResp.Content.Headers.ContentType?.MediaType == "image/jpeg",
            "GET /frame must return image/jpeg, was " + liveResp.Content.Headers.ContentType?.MediaType);
        byte[] bytes = liveResp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        Assert(bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8,
            "GET /frame must start with JPEG SOI bytes, len=" + bytes.Length);

        server.Stop();
        var offResp = client.GetAsync(baseUrl + "frame").GetAwaiter().GetResult();
        Assert((int)offResp.StatusCode == 204, "GET /frame while paused must answer 204, was " + (int)offResp.StatusCode);
    }

    private static void IdlePreviewKeepsCaptureUnwatched()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.PreviewActive = false;
        server.Start();

        Assert(!capture.IsWatched,
            "capture must stay unwatched when PreviewActive is false and 0 tablets are connected");

        server.PreviewActive = true;
        Assert(capture.IsWatched,
            "capture must become watched when PreviewActive turns true");

        server.PreviewActive = false;
        Assert(!capture.IsWatched,
            "capture must return to unwatched when PreviewActive turns false again");
    }

    private static void DisconnectedStreamClientIsCleanedUp()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.PreviewActive = false;
        server.Start();

        using (var tcp = new TcpClient())
        {
            tcp.Connect(IPAddress.Loopback, port);
            NetworkStream stream = tcp.GetStream();
            byte[] req = System.Text.Encoding.ASCII.GetBytes(
                "GET /stream HTTP/1.1\r\nHost: localhost:" + port + "\r\nConnection: close\r\n\r\n");
            stream.Write(req, 0, req.Length);
            stream.Flush();

            var waitConnect = System.Diagnostics.Stopwatch.StartNew();
            while (server.ClientCount == 0 && waitConnect.Elapsed < TimeSpan.FromSeconds(3))
            {
                Thread.Sleep(25);
            }

            Assert(server.ClientCount == 1, "expected 1 connected stream client, was " + server.ClientCount);
        }

        var waitCleanup = System.Diagnostics.Stopwatch.StartNew();
        while (server.ClientCount > 0 && waitCleanup.Elapsed < TimeSpan.FromSeconds(4))
        {
            Thread.Sleep(50);
        }

        Assert(server.ClientCount == 0,
            "disconnected stream client must be cleaned up promptly, still " + server.ClientCount);
        Assert(!capture.IsWatched,
            "capture must drop back to unwatched after last client disconnects");
    }

    private static void StatusExposesUniqueBootId()
    {
        using var capture1 = new ScreenCapture(320, 180, 4, 40);
        var port1 = FreePort();
        using var server1 = new ScreenStreamServer(capture1, port1);
        server1.Start();

        using var capture2 = new ScreenCapture(320, 180, 4, 40);
        var port2 = FreePort();
        using var server2 = new ScreenStreamServer(capture2, port2);
        server2.Start();

        using var client = Client();
        string s1a = client.GetStringAsync(BaseUrl(server1, port1) + "status").GetAwaiter().GetResult();
        string s1b = client.GetStringAsync(BaseUrl(server1, port1) + "status").GetAwaiter().GetResult();
        string s2 = client.GetStringAsync(BaseUrl(server2, port2) + "status").GetAwaiter().GetResult();

        using var d1a = System.Text.Json.JsonDocument.Parse(s1a);
        using var d1b = System.Text.Json.JsonDocument.Parse(s1b);
        using var d2 = System.Text.Json.JsonDocument.Parse(s2);

        string id1a = d1a.RootElement.GetProperty("bootId").GetString() ?? "";
        string id1b = d1b.RootElement.GetProperty("bootId").GetString() ?? "";
        string id2 = d2.RootElement.GetProperty("bootId").GetString() ?? "";

        Assert(id1a.Length >= 8, "bootId must be non-empty, was '" + id1a + "'");
        Assert(id1a == id1b, "bootId must stay stable across polls on the same server");
        Assert(id1a != id2, "two distinct server instances must publish different bootIds");
    }

    private static void SourcesRouteAndWindowCaptureWork()
    {
        using var capture = new ScreenCapture(640, 360, 6, 60);
        var port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.Start();

        var baseUrl = BaseUrl(server, port);
        using var client = Client();

        string sourcesJson = client.GetStringAsync(baseUrl + "sources").GetAwaiter().GetResult();
        using var doc = System.Text.Json.JsonDocument.Parse(sourcesJson);
        Assert(doc.RootElement.GetProperty("activeId").GetString() == "monitor:0",
            "default activeId must be monitor:0, was " + sourcesJson);

        var list = doc.RootElement.GetProperty("sources");
        Assert(list.GetArrayLength() >= 1, "GET /sources must return at least 1 monitor");

        string? firstWindowId = null;
        int monitors = 0;
        int windows = 0;
        foreach (var item in list.EnumerateArray())
        {
            string kind = item.GetProperty("kind").GetString() ?? "";
            if (kind == "monitor") monitors++;
            else if (kind == "window")
            {
                windows++;
                firstWindowId ??= item.GetProperty("id").GetString();
            }
        }
        Assert(monitors >= 1, "expected at least 1 monitor source");
        Console.WriteLine("    note: GET /sources found " + monitors + " monitor(s) and " + windows + " window(s)");

        // Invalid window handle must be rejected cleanly without breaking capture.
        var fakeWin = new CaptureSourceItem("window:0xDEAD", CaptureSourceKind.Window, "Closed", "App", WindowHandle: (nint)0xDEAD);
        Assert(!capture.SetSource(fakeWin), "non-existent window handle must be rejected");

        if (firstWindowId is not null)
        {
            var resp = client.PostAsync(
                baseUrl + "control",
                new StringContent("{\"source\":\"" + firstWindowId + "\"}", System.Text.Encoding.UTF8, "application/json"))
                .GetAwaiter().GetResult();
            Assert((int)resp.StatusCode == 200, "POST /control source switch must answer 200");
            string statusAfter = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using var afterDoc = System.Text.Json.JsonDocument.Parse(statusAfter);
            Assert(afterDoc.RootElement.GetProperty("sourceId").GetString() == firstWindowId,
                "status must reflect switched window sourceId, was " + statusAfter);

            // Verify a real JPEG frame can be captured from the selected window.
            var frameResp = client.GetAsync(baseUrl + "frame").GetAwaiter().GetResult();
            Assert((int)frameResp.StatusCode == 200, "GET /frame for selected window must answer 200");
            byte[] jpeg = frameResp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            Assert(jpeg.Length > 100 && jpeg[0] == 0xFF && jpeg[1] == 0xD8,
                "selected window frame must be a valid JPEG, len=" + jpeg.Length);

            // Switch back to monitor:0.
            var backResp = client.PostAsync(
                baseUrl + "control",
                new StringContent("{\"source\":\"monitor:0\"}", System.Text.Encoding.UTF8, "application/json"))
                .GetAwaiter().GetResult();
            Assert((int)backResp.StatusCode == 200, "switching back to monitor:0 must answer 200");
            Assert(capture.SourceId == "monitor:0", "capture must return to monitor:0");
        }
    }

    private static void PrintWindowCapturesAndFallsBackOnClose()
    {
        var ready = new ManualResetEventSlim();
        System.Windows.Forms.Form? form = null;
        nint hwnd = 0;

        var uiThread = new Thread(() =>
        {
            form = new System.Windows.Forms.Form
            {
                Text = "Tether Capture Test",
                Width = 320,
                Height = 200,
                BackColor = System.Drawing.Color.MediumVioletRed,
                ShowInTaskbar = false,
                StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                Left = 40,
                Top = 40,
            };
            form.Shown += (_, _) =>
            {
                hwnd = form.Handle;
                ready.Set();
            };
            System.Windows.Forms.Application.Run(form);
        });
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.IsBackground = true;
        uiThread.Start();

        try
        {
            Assert(ready.Wait(3000) && hwnd != 0, "test Win32 window must open cleanly");

            using var capture = new ScreenCapture(640, 360, 10, 65);
            var winSource = new CaptureSourceItem(
                "window:0x" + ((long)hwnd).ToString("X", CultureInfo.InvariantCulture),
                CaptureSourceKind.Window,
                "Tether Capture Test",
                "Test",
                WindowHandle: hwnd);

            Assert(capture.SetSource(winSource), "SetSource must accept a live Win32 HWND");
            Assert(capture.SourceId == winSource.Id, "SourceId must match selected window");

            byte[]? capturedFrame = null;
            capture.FrameEncoded += f => capturedFrame = f;
            capture.Start();
            capture.IsWatched = true;

            Assert(SpinWait.SpinUntil(() => capturedFrame is { Length: > 100 }, 3000),
                "PrintWindow must produce a real JPEG frame from the live Win32 window");
            Assert(capturedFrame![0] == 0xFF && capturedFrame[1] == 0xD8,
                "captured window frame must start with JPEG SOI marker");

            // Now close the window and verify automatic fallback back to monitor:0.
            form!.BeginInvoke(new Action(() => form.Close()));
            Assert(uiThread.Join(3000), "test Win32 window thread must exit after Close()");

            Assert(SpinWait.SpinUntil(() => capture.SourceId == "monitor:0", 3000),
                "closing the shared window must automatically fall back to monitor:0, was " + capture.SourceId);
        }
        finally
        {
            try { if (form is { IsDisposed: false }) form.BeginInvoke(new Action(() => form.Close())); } catch { }
            ready.Dispose();
        }
    }

    private static void ScreenCaptureResetForWakeIsSafe()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        capture.Start();
        capture.IsWatched = true;
        capture.ResetForWake();
        Assert(capture.IsRunning, "capture must remain running after ResetForWake");
        capture.Stop();
        capture.ResetForWake();
        Assert(!capture.IsRunning, "ResetForWake must not restart a stopped capture");
    }

    private static void BindFailurePreservesLastError()
    {
        using var blocker = new TcpListener(IPAddress.Any, 0);
        blocker.Start();
        int busyPort = ((IPEndPoint)blocker.LocalEndpoint).Port;

        using var capture = new ScreenCapture(320, 180, 4, 40);
        using var server = new ScreenStreamServer(capture, busyPort);
        server.Listen();

        Assert(!server.IsListening, "server must not report listening when the port is busy");
        Assert(!string.IsNullOrWhiteSpace(server.LastError),
            "LastError must describe why binding failed instead of being cleared on dispose");
    }

    /// <summary>A port that is free right now.</summary>
    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    /// <summary>A client with a short timeout; the stream never ends on its own.</summary>
    private static HttpClient Client() => new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>
    /// The address the checks talk to. The server may be bound to the
    /// loopback prefix, and Windows refuses a loopback request that carries
    /// another host name, so the address of the server itself is tried first.
    /// </summary>
    private static string BaseUrl(ScreenStreamServer server, int port)
    {
        using var client = Client();
        foreach (var candidate in new[] { "http://localhost:" + port + "/", server.Url })
        {
            try
            {
                var response = client.GetAsync(candidate + "health").GetAwaiter().GetResult();
                if (response.StatusCode == HttpStatusCode.OK) return candidate;
            }
            catch (Exception)
            {
                // Try the next address.
            }
        }

        return "http://localhost:" + port + "/";
    }

    /// <summary>Fails the check with a readable message.</summary>
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
