using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Tether.App.Media.Reverse;
using Tether.Core.Media.Http;

namespace Tether.Media.Tests;

/// <summary>
/// Checks the reverse half of the link: the tablet posts its screen and its
/// microphone to the same server and the same port the picture and the sound
/// already use. Every case starts its own server on a free port, so the checks
/// never depend on each other or on a tablet being connected.
/// </summary>
public static class ReverseStreamTests
{
    /// <summary>The checks of this class, in the order they run.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("a chunked request gives one piece per chunk", ChunkedBodyGivesOnePiecePerChunk),
        ("a chunked body without a length is accepted", ChunkedBodyNeedsNoLength),
        ("POST /tablet/screen keeps the last picture", ScreenRouteKeepsFrame),
        ("GET /tablet/frame answers the last picture", ScreenRouteServesFrame),
        ("POST /tablet/mic measures the level", MicRouteMeasuresLevel),
        ("GET /tablet/status reports both streams", StatusReportsBothStreams),
        ("GET /tablet/screen is refused", ScreenRouteRefusesGet),
        ("RefreshRoute on off mic receiver is safe", RefreshRouteWhenOffIsSafe),
    };

    private static void ChunkedBodyGivesOnePiecePerChunk()
    {
        int port = FreePort();
        var pieces = new List<byte[]>();
        var done = new ManualResetEventSlim();

        using var server = new MediaHttpServer(port);
        server.Start(async (request, response, token) =>
        {
            if (request.Body is null)
            {
                await response.WriteBodyAsync(Array.Empty<byte>(), token);
                return;
            }

            while (true)
            {
                MediaHttpChunk? chunk = await request.Body.ReadChunkAsync(token);
                if (chunk is null) break;

                MediaHttpChunk piece = chunk.Value;
                try
                {
                    pieces.Add(piece.Buffer.AsSpan(0, piece.Length).ToArray());
                }
                finally
                {
                    piece.Return();
                }
            }

            await response.WriteBodyAsync(Encoding.ASCII.GetBytes("ok"), token);
            done.Set();
        });

        string answer = PostChunked(port, "/tablet/screen",
            new byte[] { 1, 2, 3 },
            new byte[] { 4, 5, 6, 7 });

        Assert(done.Wait(3000), "the server should finish the chunked body");
        Assert(pieces.Count == 2, "two chunks should arrive, got " + pieces.Count);
        Assert(pieces[0].Length == 3 && pieces[0][0] == 1 && pieces[0][2] == 3,
            "the first piece should be the first chunk");
        Assert(pieces[1].Length == 4 && pieces[1][0] == 4 && pieces[1][3] == 7,
            "the second piece should be the second chunk");
        Assert(answer.Contains("200 OK", StringComparison.Ordinal),
            "the answer should be 200, was " + answer);
    }

    private static void ChunkedBodyNeedsNoLength()
    {
        int port = FreePort();
        int length = -1;

        using var server = new MediaHttpServer(port);
        server.Start(async (request, response, token) =>
        {
            if (request.Body is not null)
            {
                byte[] body = await request.Body.ReadAllAsync(4096, token);
                Volatile.Write(ref length, body.Length);
            }

            await response.WriteBodyAsync(Array.Empty<byte>(), token);
        });

        PostChunked(port, "/tablet/mic", new byte[] { 9, 8 }, new byte[] { 7 });

        Assert(SpinWait.SpinUntil(() => Volatile.Read(ref length) >= 0, 3000),
            "the server should read the body");
        Assert(Volatile.Read(ref length) == 3, "the body should be three bytes, was " + length);
    }

    private static void ScreenRouteKeepsFrame()
    {
        int port = FreePort();
        using var reverse = new TabletReverseServer();
        using var server = Serve(port, reverse);

        byte[] first = { 0xFF, 0xD8, 0xFF, 0xE0, 0x11, 0x22, 0x33, 0xD9 };
        byte[] second = { 0xFF, 0xD8, 0xFF, 0xE0, 0x44, 0x55 };

        PostChunked(port, "/tablet/screen", first, second);

        Assert(SpinWait.SpinUntil(() => reverse.Screen.TotalFrames == 2, 3000),
            "both pictures should arrive, got " + reverse.Screen.TotalFrames);
        Assert(reverse.Screen.IsReceiving, "the screen should count as live");
        Assert(reverse.Screen.LastFrame is { Length: 6 },
            "the newest picture should be kept, was " + (reverse.Screen.LastFrame?.Length ?? 0) + " bytes");
        Assert(reverse.Screen.LastFrame![4] == 0x44,
            "the newest picture should replace the older one");
    }

    private static void ScreenRouteServesFrame()
    {
        int port = FreePort();
        using var reverse = new TabletReverseServer();
        using var server = Serve(port, reverse);

        byte[] picture = { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 };
        PostChunked(port, "/tablet/screen", picture);

        Assert(SpinWait.SpinUntil(() => reverse.Screen.LastFrame is not null, 3000),
            "the picture should arrive first");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        byte[] answer = http.GetByteArrayAsync("http://127.0.0.1:" + port + "/tablet/frame")
            .GetAwaiter().GetResult();

        Assert(answer.Length == picture.Length, "the whole picture should come back, was " + answer.Length + " bytes");
        Assert(answer[0] == 0xFF && answer[1] == 0xD8, "the answer should be the JPEG");
    }

    private static void MicRouteMeasuresLevel()
    {
        int port = FreePort();
        using var reverse = new TabletReverseServer();
        using var server = Serve(port, reverse);

        // Six blocks of 20 ms: a quiet block, then a loud one.
        byte[] quiet = new byte[1920];
        byte[] loud = new byte[1920];
        for (var i = 0; i < loud.Length; i += 2)
        {
            loud[i] = 0x00;
            loud[i + 1] = 0x40;
        }

        PostChunked(port, "/tablet/mic", quiet, loud, loud);

        Assert(SpinWait.SpinUntil(() => reverse.Mic.TotalBlocks == 3, 3000),
            "all blocks should arrive, got " + reverse.Mic.TotalBlocks);
        Assert(reverse.Mic.IsReceiving, "the microphone should count as live");
        Assert(reverse.Mic.Level > 0.1, "the level of the loud block should be high, was " + reverse.Mic.Level);
        Assert(reverse.Mic.Route == TabletMicOutput.Off,
            "the default route should stay off in a test, was " + reverse.Mic.Route);
    }

    private static void StatusReportsBothStreams()
    {
        int port = FreePort();
        using var reverse = new TabletReverseServer();
        using var server = Serve(port, reverse);

        PostChunked(port, "/tablet/screen", new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
        PostChunked(port, "/tablet/mic", new byte[1920]);

        Assert(SpinWait.SpinUntil(() => reverse.Screen.IsReceiving && reverse.Mic.IsReceiving, 3000),
            "both streams should be live before the status is read");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        string status = http.GetStringAsync("http://127.0.0.1:" + port + "/tablet/status")
            .GetAwaiter().GetResult();

        Assert(status.Contains("\"screen\":true", StringComparison.Ordinal), "the status should say the screen is live");
        Assert(status.Contains("\"mic\":true", StringComparison.Ordinal), "the status should say the microphone is live");
        Assert(status.Contains("\"frames\":1", StringComparison.Ordinal), "the status should count the picture");
        Assert(status.Contains("\"micRoute\":\"off\"", StringComparison.Ordinal), "the status should name the route");
    }

    private static void ScreenRouteRefusesGet()
    {
        int port = FreePort();
        using var reverse = new TabletReverseServer();
        using var server = Serve(port, reverse);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        HttpResponseMessage answer = http.GetAsync("http://127.0.0.1:" + port + "/tablet/screen")
            .GetAwaiter().GetResult();

        Assert((int)answer.StatusCode == 405, "a GET should answer 405, was " + (int)answer.StatusCode);
    }

    private static void RefreshRouteWhenOffIsSafe()
    {
        using var mic = new TabletMicReceiver();
        mic.RefreshRoute();
        Assert(mic.Route == TabletMicOutput.Off, "RefreshRoute must leave an Off route off");
    }

    private static MediaHttpServer Serve(int port, TabletReverseServer reverse)
    {
        var server = new MediaHttpServer(port);
        server.Start((request, response, token) => reverse.HandleAsync(request, response, token));
        Assert(server.IsRunning, "the test server should listen: " + server.LastError);
        return server;
    }

    /// <summary>Sends a chunked POST with a raw socket and returns the whole answer.</summary>
    private static string PostChunked(int port, string path, params byte[][] chunks)
    {
        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, port);
        client.ReceiveTimeout = 5000;

        using NetworkStream stream = client.GetStream();
        byte[] head = Encoding.ASCII.GetBytes(
            "POST " + path + " HTTP/1.1\r\n"
            + "Host: 127.0.0.1\r\n"
            + "Transfer-Encoding: chunked\r\n"
            + "\r\n");
        stream.Write(head, 0, head.Length);

        foreach (byte[] chunk in chunks)
        {
            WriteChunk(stream, chunk);
        }

        byte[] end = Encoding.ASCII.GetBytes("0\r\n\r\n");
        stream.Write(end, 0, end.Length);
        stream.Flush();

        using var collected = new MemoryStream();
        var buffer = new byte[1024];
        try
        {
            while (true)
            {
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;
                collected.Write(buffer, 0, read);
            }
        }
        catch (IOException)
        {
            // The answer ended with the socket; that is the normal close.
        }

        return Encoding.ASCII.GetString(collected.ToArray());
    }

    private static void WriteChunk(NetworkStream stream, byte[] data)
    {
        byte[] size = Encoding.ASCII.GetBytes(data.Length.ToString("X") + "\r\n");
        stream.Write(size, 0, size.Length);
        stream.Write(data, 0, data.Length);
        stream.Write(new byte[] { (byte)'\r', (byte)'\n' }, 0, 2);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
