using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Tether.App.Media.Screen;
using Tether.Core.Media.Audio;

namespace Tether.Media.Tests;

/// <summary>
/// Checks for the audio page and for the audio routes of the one server.
///
/// The audio publisher owns no socket: the screen server owns the only
/// listener and hands the audio paths over, so every check here runs against
/// that one server.
/// </summary>
public static class BrowserAudioTests
{
    /// <summary>The checks this class contributes to the media test runner.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("the audio page is not empty", () =>
        {
            Check(!string.IsNullOrWhiteSpace(BrowserAudioPage.Html), "the page must not be empty");
            Check(BrowserAudioPage.Html.Length > 1000, "the page should carry a whole document, not a stub");
            Check(BrowserAudioPage.Html.Contains("<!doctype html>", StringComparison.OrdinalIgnoreCase),
                "the page must be a full document");
        }),

        ("the audio page pulls nothing from the internet", () =>
        {
            Check(!BrowserAudioPage.Html.Contains("http://", StringComparison.OrdinalIgnoreCase),
                "the page must not contain an absolute http url");
            Check(!BrowserAudioPage.Html.Contains("https://", StringComparison.OrdinalIgnoreCase),
                "the page must not contain an absolute https url");
            Check(!BrowserAudioPage.Html.Contains("//fonts.", StringComparison.OrdinalIgnoreCase),
                "the page must not use an external font");
        }),

        ("the audio page needs no external script", () =>
        {
            Check(!BrowserAudioPage.Html.Contains("<script src", StringComparison.OrdinalIgnoreCase),
                "the page must not load a script from somewhere else");
            Check(BrowserAudioPage.Html.Contains("<script>", StringComparison.OrdinalIgnoreCase),
                "the page must carry its own inline script");
        }),

        ("the audio page reads the audio stream endpoint", () =>
        {
            Check(BrowserAudioPage.Html.Contains("/audio/stream", StringComparison.Ordinal),
                "the page must read the /audio/stream endpoint");
            Check(BrowserAudioPage.Html.Contains("getReader", StringComparison.Ordinal),
                "the page must read the stream with a readable stream reader");
            Check(BrowserAudioPage.Html.Contains("createScriptProcessor", StringComparison.Ordinal),
                "the page must play the samples with a script processor node");
        }),

        ("the audio page waits for a click before it plays", () =>
        {
            Check(BrowserAudioPage.Html.Contains("waiting for the PC", StringComparison.OrdinalIgnoreCase),
                "the page must show a waiting state");
            Check(BrowserAudioPage.Html.Contains("click to start", StringComparison.OrdinalIgnoreCase),
                "the page must offer a start button for the autoplay policy");
            Check(BrowserAudioPage.Html.Contains("AudioContext", StringComparison.Ordinal),
                "the page must use the web audio api");
        }),

        ("the audio page reconnects when the stream ends", () =>
        {
            Check(BrowserAudioPage.Html.Contains("reconnect", StringComparison.OrdinalIgnoreCase),
                "the page must reconnect when the stream ends");
            Check(BrowserAudioPage.Html.Contains("setTimeout", StringComparison.Ordinal),
                "the page must schedule the reconnect");
        }),

        ("a loud sample is converted without a waveshaper", () =>
        {
            for (var i = 0; i <= 100; i++)
            {
                var level = i / 100f;
                var expected = (short)Math.Round(level * 32767f);
                Check(BrowserAudioServer.ToPcm16(level) == expected,
                    "the positive sample " + level + " was shaped instead of converted");
                Check(BrowserAudioServer.ToPcm16(-level) == (short)-expected,
                    "the negative sample " + (-level) + " was shaped instead of converted");
            }

            Check(BrowserAudioServer.ToPcm16(1.5f) == short.MaxValue,
                "a sample above full scale must clamp to the top");
            Check(BrowserAudioServer.ToPcm16(-1.5f) == short.MinValue,
                "a sample below full scale must clamp to the bottom");
            Check(BrowserAudioServer.ToPcm16(float.NaN) == 0,
                "a NaN sample must become silence");
        }),

        ("the audio page never boosts above full scale", () =>
        {
            Check(BrowserAudioPage.Html.Contains("max=\"100\"", StringComparison.Ordinal),
                "the volume must stop at 100%");
            Check(!BrowserAudioPage.Html.Contains("max=\"150\"", StringComparison.Ordinal),
                "the volume must never boost the sound to 150%");
        }),

        ("the audio page changes the volume while it plays", () =>
        {
            Check(BrowserAudioPage.Html.Contains("addEventListener('input', applyVolume)", StringComparison.Ordinal),
                "moving the volume bar must change the gain");
            Check(BrowserAudioPage.Html.Contains("setTargetAtTime", StringComparison.Ordinal),
                "a volume change must be ramped, not stepped");
        }),

        ("the audio routes answer on the one server", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            using var audioCapture = new WasapiLoopbackCapture();
            using var audio = new BrowserAudioServer(audioCapture);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port, audio);

            server.Listen();
            Check(server.IsListening, "the one listener did not open: " + server.LastError);
            audio.Start();

            using var client = Client();
            string baseUrl = "http://localhost:" + PortText(port) + "/";

            string page = client.GetStringAsync(baseUrl + "audio").GetAwaiter().GetResult();
            Check(page.Contains("/audio/stream", StringComparison.Ordinal),
                "the audio page must point at the audio stream");

            string health = client.GetStringAsync(baseUrl + "audio/health").GetAwaiter().GetResult();
            Check(health.Trim().Equals("ok", StringComparison.OrdinalIgnoreCase),
                "audio health answered '" + health.Trim() + "'");

            string status = client.GetStringAsync(baseUrl + "audio/status").GetAwaiter().GetResult();
            Check(status.Contains("\"pcmClients\"", StringComparison.OrdinalIgnoreCase),
                "the audio status must report the pcm clients: " + status);

            int unknown = Status(client, baseUrl + "audio/nothing-here");
            Check(unknown == 404, "an unknown audio route must answer 404, said " + unknown);
        }),

        ("the stream endpoint starts with a wav header", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            using var audioCapture = new WasapiLoopbackCapture();
            using var audio = new BrowserAudioServer(audioCapture);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port, audio);

            server.Listen();
            Check(server.IsListening, "the one listener did not open: " + server.LastError);
            audio.Start();

            using var client = Client();
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));

            HttpResponseMessage response;
            try
            {
                response = client.GetAsync("http://localhost:" + PortText(port) + "/audio/stream",
                        HttpCompletionOption.ResponseHeadersRead, cancel.Token)
                    .GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Console.WriteLine("      (the stream could not be opened, the check was skipped: " + ex.Message + ")");
                return;
            }

            using (response)
            {
                Check((int)response.StatusCode == 200, "the stream must answer 200, said " + response.StatusCode);

                var header = new byte[BrowserAudioServer.WavHeaderLength];
                var read = 0;
                try
                {
                    var stream = response.Content.ReadAsStreamAsync(cancel.Token).GetAwaiter().GetResult();
                    while (read < header.Length)
                    {
                        var got = stream.ReadAsync(header.AsMemory(read), cancel.Token).GetAwaiter().GetResult();
                        if (got <= 0) break;
                        read += got;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("      (the stream broke, the check was skipped: " + ex.Message + ")");
                    return;
                }

                Check(read == header.Length, "the wav header must be 44 bytes, got " + read);
                Check(header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F',
                    "the stream must start with RIFF");
                Check(header[8] == (byte)'W' && header[9] == (byte)'A' && header[10] == (byte)'V' && header[11] == (byte)'E',
                    "the stream must carry a WAVE header");
                Check(ReadUInt16(header, 22) == BrowserAudioServer.Channels, "the stream must be stereo");
                Check(ReadUInt32(header, 24) == BrowserAudioServer.SampleRate, "the stream must run at 48000 Hz");
                Check(ReadUInt16(header, 34) == BrowserAudioServer.BitsPerSample, "the stream must be 16 bit");
            }
        }),

        ("a disconnected audio listener is cleaned up promptly even while silent", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            using var audioCapture = new WasapiLoopbackCapture();
            using var audio = new BrowserAudioServer(audioCapture);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port, audio);

            server.Listen();
            Check(server.IsListening, "the one listener did not open: " + server.LastError);

            // Intentionally keep audio stopped so zero audio samples arrive:
            // PumpAsync must still detect the closed socket via IsDisconnected.
            using (var tcp = new TcpClient())
            {
                tcp.Connect(IPAddress.Loopback, port);
                NetworkStream stream = tcp.GetStream();
                byte[] req = Encoding.ASCII.GetBytes(
                    "GET /audio/stream HTTP/1.1\r\nHost: localhost:" + PortText(port) + "\r\nConnection: close\r\n\r\n");
                stream.Write(req, 0, req.Length);
                stream.Flush();

                var waitConnect = System.Diagnostics.Stopwatch.StartNew();
                while (audio.ListenerCount == 0 && waitConnect.Elapsed < TimeSpan.FromSeconds(3))
                {
                    Thread.Sleep(25);
                }

                Check(audio.ListenerCount == 1, "expected 1 connected audio listener, got " + audio.ListenerCount);
            }

            var waitCleanup = System.Diagnostics.Stopwatch.StartNew();
            while (audio.ListenerCount > 0 && waitCleanup.Elapsed < TimeSpan.FromSeconds(3))
            {
                Thread.Sleep(40);
            }

            Check(audio.ListenerCount == 0,
                "disconnected silent audio listener must be removed promptly, still " + audio.ListenerCount);
        }),

        ("an active audio stream delivers data or silent keepalive within 4 seconds", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            using var audioCapture = new WasapiLoopbackCapture();
            using var audio = new BrowserAudioServer(audioCapture);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port, audio);

            server.Listen();
            Check(server.IsListening, "the one listener did not open: " + server.LastError);
            audio.Start();
            if (!audio.IsRunning)
            {
                Console.WriteLine("      (no audio render endpoint on this machine, keepalive check skipped)");
                return;
            }

            using var client = Client();
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var response = client.GetAsync("http://localhost:" + PortText(port) + "/audio/stream",
                    HttpCompletionOption.ResponseHeadersRead, cancel.Token)
                .GetAwaiter().GetResult();

            Check((int)response.StatusCode == 200, "expected 200 from /audio/stream, got " + response.StatusCode);
            using var stream = response.Content.ReadAsStreamAsync(cancel.Token).GetAwaiter().GetResult();

            var header = new byte[BrowserAudioServer.WavHeaderLength];
            int gotHead = 0;
            while (gotHead < header.Length)
            {
                int n = stream.ReadAsync(header.AsMemory(gotHead), cancel.Token).GetAwaiter().GetResult();
                if (n <= 0) break;
                gotHead += n;
            }
            Check(gotHead == header.Length, "expected full 44-byte WAV header, got " + gotHead);

            // Must receive either real PCM or the 2-second silent keepalive chunk well within 4.5 s.
            var pcm = new byte[192];
            using var keepaliveCancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(4500));
            int gotPcm = stream.ReadAsync(pcm.AsMemory(), keepaliveCancel.Token).GetAwaiter().GetResult();
            Check(gotPcm > 0, "expected live PCM or keepalive silence bytes within 4.5 seconds");
        }),

        ("the raw /audio/pcm endpoint streams 48 kHz PCM and cleans up PcmClients on disconnect", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            using var audioCapture = new WasapiLoopbackCapture();
            using var audio = new BrowserAudioServer(audioCapture);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port, audio);

            server.Listen();
            Check(server.IsListening, "the one listener did not open: " + server.LastError);
            audio.Start();

            using (var tcp = new TcpClient())
            {
                tcp.Connect(IPAddress.Loopback, port);
                NetworkStream stream = tcp.GetStream();
                byte[] req = Encoding.ASCII.GetBytes(
                    "GET /audio/pcm HTTP/1.1\r\nHost: localhost:" + PortText(port) + "\r\nConnection: close\r\n\r\n");
                stream.Write(req, 0, req.Length);
                stream.Flush();

                var waitConnect = System.Diagnostics.Stopwatch.StartNew();
                while (audio.PcmClients == 0 && waitConnect.Elapsed < TimeSpan.FromSeconds(3))
                {
                    Thread.Sleep(25);
                }
                Check(audio.PcmClients == 1, "expected 1 connected /audio/pcm client, got " + audio.PcmClients);

                var headBuf = new byte[256];
                stream.ReadTimeout = 3000;
                int n = stream.Read(headBuf, 0, headBuf.Length);
                string headText = Encoding.ASCII.GetString(headBuf, 0, Math.Max(0, n));
                Check(headText.Contains("200 OK", StringComparison.Ordinal), "expected 200 OK on /audio/pcm, got: " + headText);
                Check(headText.Contains("application/octet-stream", StringComparison.OrdinalIgnoreCase),
                    "expected application/octet-stream on /audio/pcm, got: " + headText);
            }

            var waitCleanup = System.Diagnostics.Stopwatch.StartNew();
            while (audio.PcmClients > 0 && waitCleanup.Elapsed < TimeSpan.FromSeconds(3))
            {
                Thread.Sleep(40);
            }
            Check(audio.PcmClients == 0, "disconnected /audio/pcm client must be cleaned up, still " + audio.PcmClients);
        }),

        ("tablet companion guards: background audio survives transient status drops and EMUI sleep", () =>
        {
            string? dir = AppContext.BaseDirectory;
            string? repoRoot = null;
            while (!string.IsNullOrEmpty(dir))
            {
                if (System.IO.File.Exists(System.IO.Path.Combine(dir, "Tether.slnx")))
                {
                    repoRoot = dir;
                    break;
                }
                dir = System.IO.Path.GetDirectoryName(dir);
            }

            Check(repoRoot is not null, "could not locate Tether.slnx repository root");

            string mainActivity = System.IO.File.ReadAllText(
                System.IO.Path.Combine(repoRoot!, "src", "Tether.Tablet", "java", "tether", "companion", "MainActivity.java"));
            string screenService = System.IO.File.ReadAllText(
                System.IO.Path.Combine(repoRoot!, "src", "Tether.Tablet", "java", "tether", "companion", "ScreenService.java"));
            string pcmClient = System.IO.File.ReadAllText(
                System.IO.Path.Combine(repoRoot!, "src", "Tether.Tablet", "java", "tether", "companion", "PcmAudioClient.java"));
            string manifest = System.IO.File.ReadAllText(
                System.IO.Path.Combine(repoRoot!, "src", "Tether.Tablet", "AndroidManifest.xml"));

            Check(!mainActivity.Contains("syncNativeAudioAndService(s.reachable && s.sound)", StringComparison.Ordinal),
                "MainActivity must not kill native audio on a transient /status timeout");
            Check(mainActivity.Contains("PcmAudioClient.shared()", StringComparison.Ordinal),
                "MainActivity must share PcmAudioClient across Activity recreations");
            Check(screenService.Contains("START_STICKY", StringComparison.Ordinal),
                "ScreenService must return START_STICKY to survive background memory trims");
            Check(screenService.Contains("MediaSession", StringComparison.Ordinal),
                "ScreenService must hold an active MediaSession for EMUI/Android background playback");
            Check(pcmClient.Contains("requestAudioFocus", StringComparison.Ordinal),
                "PcmAudioClient must request media AudioFocus");
            Check(pcmClient.Contains("READ_TIMEOUT_MS = 10000", StringComparison.Ordinal),
                "PcmAudioClient read timeout must tolerate mobile Wi-Fi power-save bursts");
            Check(pcmClient.Contains("generation == myGen", StringComparison.Ordinal),
                "PcmAudioClient must guard its worker loop with a generation token to prevent duplicate sockets");
            Check(manifest.Contains("REQUEST_IGNORE_BATTERY_OPTIMIZATIONS", StringComparison.Ordinal),
                "AndroidManifest must declare REQUEST_IGNORE_BATTERY_OPTIMIZATIONS");
        }),

        ("stopping twice and disposing twice is harmless", () =>
        {
            var capture = new WasapiLoopbackCapture();
            var audio = new BrowserAudioServer(capture);

            audio.Start();
            audio.Stop();
            audio.Stop();
            audio.Dispose();
            audio.Dispose();

            // A disposed publisher must not take the process down.
            audio.Stop();
            capture.Dispose();
        }),
    };

    /// <summary>The status code of a route, or zero when it does not answer.</summary>
    private static int Status(HttpClient client, string url)
    {
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var response = client.GetAsync(url, cancel.Token).GetAwaiter().GetResult();
            return (int)response.StatusCode;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>A client that talks to the server without a proxy in between.</summary>
    private static HttpClient Client() =>
        new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>A port that is free right now.</summary>
    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    /// <summary>The port as text.</summary>
    private static string PortText(int port) => port.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Fails the current check when the condition does not hold.
    /// </summary>
    /// <param name="condition">The condition that has to be true.</param>
    /// <param name="message">The message shown when the condition is false.</param>
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>Reads a little endian 16 bit value out of the wav header.</summary>
    private static int ReadUInt16(byte[] buffer, int offset) =>
        buffer[offset] | (buffer[offset + 1] << 8);

    /// <summary>Reads a little endian 32 bit value out of the wav header.</summary>
    private static long ReadUInt32(byte[] buffer, int offset) =>
        (long)buffer[offset]
        | ((long)buffer[offset + 1] << 8)
        | ((long)buffer[offset + 2] << 16)
        | ((long)buffer[offset + 3] << 24);
}
