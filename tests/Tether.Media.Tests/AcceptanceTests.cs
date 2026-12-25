using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using Tether.App.Media.Screen;
using Tether.Core.Media;
using Tether.Core.Media.Audio;
using NaudioFormat = NAudio.Wave.WaveFormat;
using NaudioOutput = NAudio.Wave.WasapiOut;
using NaudioSource = NAudio.Wave.RawSourceWaveStream;

namespace Tether.Media.Tests;

/// <summary>
/// The end-to-end checks of the one-server media stack: the real capture, the
/// real sound publisher and the real HTTP server on one port.
/// </summary>
public static class AcceptanceTests
{
    /// <summary>The checks the media test runner executes.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("single server: the screen, the sound, the tablet app and the health probe answer on one port",
            UnifiedServerServesEverything),
        ("single server: the screen stream carries real jpeg pictures",
            ScreenStreamCarriesPictures),
        ("firewall: four rules, stable names and a clear answer when the process is not elevated",
            FirewallManagesRules),
        ("self-contained: the media stack starts no external program and keeps no removed stack",
            MediaStackStaysSelfContained),
    };

    /// <summary>
    /// Starts the one server and asks it for every route a tablet uses. The
    /// sound capture may fail on a machine without a render endpoint; the
    /// routes still answer with silence.
    /// </summary>
    private static void UnifiedServerServesEverything()
    {
        using var playback = SilentPlayback.Start();
        using var capture = new ScreenCapture(320, 180, 8, 40);
        using var audioCapture = new WasapiLoopbackCapture();
        using var audio = new BrowserAudioServer(audioCapture);
        int port = FreeTcpPort();
        using var server = new ScreenStreamServer(capture, port, audio);

        // The listener opens before the picture starts, so the link and the
        // health probe work from the first moment the app runs.
        server.Listen();
        Assert(server.IsListening, "the listener did not open: " + server.LastError);
        Assert(!server.IsRunning, "the picture must not run before Start");

        string baseUrl = "http://localhost:" + PortText(port) + "/";
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };

        string health = client.GetStringAsync(baseUrl + "health").GetAwaiter().GetResult();
        Assert(health.Trim().Equals("ok", StringComparison.OrdinalIgnoreCase),
            "health answered '" + health.Trim() + "' instead of ok");

        audio.Start();
        server.Start();
        Assert(server.IsRunning, "the server did not start: " + server.LastError);

        // 1. The screen page.
        string page = client.GetStringAsync(baseUrl).GetAwaiter().GetResult();
        Assert(page.Contains("<html", StringComparison.OrdinalIgnoreCase), "the root did not answer with a page");
        Assert(page.Contains("/stream", StringComparison.Ordinal), "the player page does not point at the stream");

        // 2. The sound page and its health probe.
        string audioPage = client.GetStringAsync(baseUrl + "audio").GetAwaiter().GetResult();
        Assert(audioPage.Contains("<html", StringComparison.OrdinalIgnoreCase), "the audio page is missing");
        Assert(audioPage.Contains("/audio/stream", StringComparison.Ordinal),
            "the audio page does not point at the sound stream");

        string audioHealth = client.GetStringAsync(baseUrl + "audio/health").GetAwaiter().GetResult();
        Assert(audioHealth.Trim().Equals("ok", StringComparison.OrdinalIgnoreCase),
            "audio health answered '" + audioHealth.Trim() + "'");

        // 3. The status of the one server.
        string status = client.GetStringAsync(baseUrl + "status").GetAwaiter().GetResult();
        Assert(status.Contains("\"screen\":true", StringComparison.OrdinalIgnoreCase),
            "the status does not say the screen streams: " + status);
        Assert(server.ClientCount == 0, "no client opened the picture stream yet");

        // 4. The one port is the port of the published link.
        Assert(server.Url.Contains(PortText(port), StringComparison.Ordinal),
            "the link does not name the listening port: " + server.Url);

        // 5. The tablet app route answers: the apk, or a clear 404 before it is built.
        using HttpResponseMessage apk = client.GetAsync(baseUrl + "apk").GetAwaiter().GetResult();
        Assert((int)apk.StatusCode is 200 or 404, "the apk route answered " + (int)apk.StatusCode);

        // 6. The sound stream is a WAV header and then chunked samples.
        using (var tcp = new TcpClient())
        {
            tcp.Connect(IPAddress.Loopback, port);
            using (tcp)
            {
                NetworkStream network = tcp.GetStream();
                byte[] request = Encoding.ASCII.GetBytes(
                    "GET /audio/stream HTTP/1.1\r\nHost: localhost:" + PortText(port) + "\r\nConnection: close\r\n\r\n");
                network.Write(request, 0, request.Length);
                network.Flush();

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                string head = ReadHead(network, timeout.Token);
                Assert(head.StartsWith("HTTP/1.1 200", StringComparison.OrdinalIgnoreCase),
                    "the sound stream answered '" + FirstLine(head) + "'");
                Assert(head.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase),
                    "the sound stream is not chunked:\n" + head);

                byte[] body = ReadChunkedBytes(network, timeout.Token, BrowserAudioServer.WavHeaderLength,
                    TimeSpan.FromSeconds(3));
                Assert(body.Length >= BrowserAudioServer.WavHeaderLength,
                    "the sound stream carried only " + body.Length + " bytes");
                Assert(body[0] == (byte)'R' && body[1] == (byte)'I' && body[2] == (byte)'F' && body[3] == (byte)'F',
                    "the sound stream does not start with RIFF");
                Assert(ReadUInt32(body, 24) == BrowserAudioServer.SampleRate, "the sound must run at 48000 Hz");
                Assert(ReadUInt16(body, 22) == BrowserAudioServer.Channels, "the sound must be stereo");
            }
        }

        Note("one server on port " + port + ": page, health, audio page, audio health and a "
            + BrowserAudioServer.WavHeaderLength + " byte wav header over the same listener");
    }

    /// <summary>Starts the real capture and reads one complete JPEG from the stream.</summary>
    private static void ScreenStreamCarriesPictures()
    {
        using var capture = new ScreenCapture(320, 180, 8, 40);
        int port = FreeTcpPort();
        using var server = new ScreenStreamServer(capture, port);
        server.Start();
        Assert(server.IsRunning, "the screen server did not start: " + server.LastError);

        string baseUrl = "http://localhost:" + PortText(port) + "/";
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };

        using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "stream");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using HttpResponseMessage response = client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .GetAwaiter()
            .GetResult();

        Assert((int)response.StatusCode == 200, "the stream answered " + (int)response.StatusCode);
        string contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        Assert(contentType.Contains("multipart/x-mixed-replace", StringComparison.OrdinalIgnoreCase),
            "the stream answered '" + contentType + "'");

        byte[] block = ReadPictureBlock(response, timeout.Token);
        int start = IndexOf(block, block.Length, 0xFF, 0xD8);
        int end = IndexOf(block, block.Length, 0xFF, 0xD9);
        Assert(start >= 0 && end > start, "the stream delivered no complete jpeg");
        Note("screen: " + block.Length + " bytes, jpeg from " + start + " to " + end + ", "
            + capture.EncodedFrames + " pictures encoded");
    }

    /// <summary>Proves the firewall helper never throws and manages exactly four rules.</summary>
    private static void FirewallManagesRules()
    {
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            MediaFirewallResult cancelled = MediaFirewall
                .EnsureAsync(45131, 45133, cancel.Token)
                .GetAwaiter()
                .GetResult();
            Assert(!string.IsNullOrWhiteSpace(cancelled.Message), "a cancelled call must explain itself");
        }

        MediaFirewallResult refused = MediaFirewall.EnsureAsync(0, 0).GetAwaiter().GetResult();
        Assert(!refused.Success, "a port outside 1..65535 cannot be opened");
        Assert(refused.Message.Contains("port", StringComparison.OrdinalIgnoreCase),
            "the refusal does not talk about the port: " + refused.Message);

        Assert(MediaFirewall.DefaultScreenPort == 8099, "the one server runs on 8099");
        Assert(MediaFirewall.DefaultDevicePort == 5555, "the device link defaults to 5555");
        Assert(MediaFirewall.ScreenRuleName(45124).Contains("45124", StringComparison.Ordinal),
            "the stream rule names its port");
        Assert(MediaFirewall.DeviceRuleName(45125).Contains("45125", StringComparison.Ordinal),
            "the device rule names its port");

        if (MediaFirewall.IsElevated)
        {
            Note("firewall: the process runs elevated, the not elevated answer was not checked");
            return;
        }

        MediaFirewallResult result = MediaFirewall.EnsureAsync(45131, 45133).GetAwaiter().GetResult();
        Assert(!result.Success, "a process that is not administrator cannot change the firewall");
        Assert(result.Message.Contains("firewall", StringComparison.OrdinalIgnoreCase), result.Message);
        Assert(result.Message.Contains("administrator", StringComparison.OrdinalIgnoreCase), result.Message);
        int expected = string.IsNullOrWhiteSpace(Environment.ProcessPath) ? 3 : 4;
        Assert(result.RuleNames.Count == expected,
            "the helper manages " + expected + " rules, but named " + result.RuleNames.Count);

        Note("firewall: not elevated, " + expected + " rules named, the answer says what to do");
    }

    /// <summary>Proves the media stack is managed code only and keeps no removed engine.</summary>
    private static void MediaStackStaysSelfContained()
    {
        string root = RequireRepositoryRoot();
        var offenders = new List<string>();
        string[] removed = { "Concentus", "As2p", "OpusEncoder", "8098", "MediaDiagnostics", "MediaLink" };

        foreach (string file in MediaSourceFiles(root))
        {
            string[] lines = File.ReadAllLines(file);
            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index];
                string where = Relative(root, file) + ":" + (index + 1).ToString(CultureInfo.InvariantCulture);

                if (line.Contains("Process.Start", StringComparison.Ordinal) ||
                    line.Contains("ProcessStartInfo", StringComparison.Ordinal))
                {
                    offenders.Add(where + ": starts a process - " + line.Trim());
                    continue;
                }

                foreach (string name in removed)
                {
                    if (!line.Contains(name, StringComparison.OrdinalIgnoreCase)) continue;
                    offenders.Add(where + ": names the removed stack (" + name + ") - " + line.Trim());
                    break;
                }
            }
        }

        Assert(offenders.Count == 0, "the media stack is not self-contained:\n  " + string.Join("\n  ", offenders));
        Note("self-contained: no external process and no removed engine in the media sources");
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static string RequireRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Tether.slnx"))) return current.FullName;
            current = current.Parent;
        }

        string? named = Environment.GetEnvironmentVariable("TETHER_REPOSITORY_ROOT");
        if (!string.IsNullOrWhiteSpace(named) && File.Exists(Path.Combine(named, "Tether.slnx")))
            return named;

        throw new InvalidOperationException("repository root not found above '" + AppContext.BaseDirectory + "'");
    }

    private static IEnumerable<string> MediaSourceFiles(string root)
    {
        string[] folders =
        {
            Path.Combine(root, "src", "Tether.App", "Media"),
            Path.Combine(root, "src", "Tether.Core", "Media"),
        };

        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            foreach (string file in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                    file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    continue;
                }

                yield return file;
            }
        }
    }

    private static string Relative(string root, string file) =>
        Path.GetRelativePath(root, file).Replace('\\', '/');

    private static int FreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string PortText(int port) => port.ToString(CultureInfo.InvariantCulture);

    private static string FirstLine(string head)
    {
        int end = head.IndexOf("\r\n", StringComparison.Ordinal);
        return end < 0 ? head : head[..end];
    }

    private static string ReadHead(NetworkStream stream, CancellationToken token)
    {
        var bytes = new List<byte>(512);
        var one = new byte[1];
        while (bytes.Count < 65536)
        {
            token.ThrowIfCancellationRequested();
            int read = stream.Read(one, 0, 1);
            if (read <= 0) break;
            bytes.Add(one[0]);

            int count = bytes.Count;
            if (count >= 4 &&
                bytes[count - 4] == '\r' && bytes[count - 3] == '\n' &&
                bytes[count - 2] == '\r' && bytes[count - 1] == '\n')
            {
                break;
            }
        }

        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private static byte[] ReadChunkedBytes(NetworkStream stream, CancellationToken token, int minimum, TimeSpan window)
    {
        var body = new MemoryStream();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(window);

        try
        {
            while (body.Length < minimum)
            {
                string line = ReadLine(stream, limit.Token);
                if (line.Length == 0) break;
                int size = int.Parse(line.Split(';')[0].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (size == 0) break;

                var chunk = new byte[size];
                ReadExactly(stream, chunk, limit.Token);
                body.Write(chunk, 0, chunk.Length);
                ReadLine(stream, limit.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // The window closed with whatever arrived: the caller checks the minimum.
        }

        return body.ToArray();
    }

    private static string ReadLine(NetworkStream stream, CancellationToken token)
    {
        var bytes = new List<byte>(32);
        var one = new byte[1];
        while (bytes.Count < 4096)
        {
            token.ThrowIfCancellationRequested();
            if (stream.Read(one, 0, 1) <= 0) break;
            if (one[0] == '\n')
            {
                int count = bytes.Count;
                if (count > 0 && bytes[count - 1] == '\r') bytes.RemoveAt(count - 1);
                break;
            }
            bytes.Add(one[0]);
        }

        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private static void ReadExactly(NetworkStream stream, byte[] buffer, CancellationToken token)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            token.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read <= 0) throw new EndOfStreamException("the stream ended early");
            offset += read;
        }
    }

    private static byte[] ReadPictureBlock(HttpResponseMessage response, CancellationToken token)
    {
        using Stream stream = response.Content.ReadAsStream(token);
        var body = new MemoryStream();
        var buffer = new byte[8192];
        while (body.Length < 256 * 1024)
        {
            int read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0) break;
            body.Write(buffer, 0, read);
            byte[] current = body.GetBuffer();
            if (IndexOf(current, (int)body.Length, 0xFF, 0xD9) > 0) break;
        }

        return body.ToArray();
    }

    private static int IndexOf(byte[] buffer, int length, byte first, byte second)
    {
        for (int i = 0; i < length - 1; i++)
        {
            if (buffer[i] == first && buffer[i + 1] == second) return i;
        }
        return -1;
    }

    private static int ReadUInt16(byte[] buffer, int offset) =>
        buffer[offset] | (buffer[offset + 1] << 8);

    private static long ReadUInt32(byte[] buffer, int offset) =>
        (uint)(buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));

    private static void Note(string message) => Console.WriteLine("      " + message);

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

#pragma warning disable CS0618
    private sealed class SilentPlayback : IDisposable
    {
        private readonly NaudioOutput? _output;

        private SilentPlayback(NaudioOutput? output) => _output = output;

        public static SilentPlayback Start()
        {
            try
            {
                var format = new NaudioFormat(48000, 16, 2);
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var output = new NaudioOutput(device, AudioClientShareMode.Shared, true, 200);
                var buffer = new byte[format.AverageBytesPerSecond * 30];
                output.Init(new NaudioSource(new MemoryStream(buffer, writable: false), format));
                output.Play();
                return new SilentPlayback(output);
            }
            catch (Exception)
            {
                return new SilentPlayback(null);
            }
        }

        public void Dispose()
        {
            var output = _output;
            if (output is null) return;
            try { output.Stop(); } catch { /* the device is going away anyway */ }
            try { output.Dispose(); } catch { /* the device is going away anyway */ }
        }
    }
#pragma warning restore CS0618
}
