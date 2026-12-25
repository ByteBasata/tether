using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using Tether.App.Media.Screen;
using Tether.Core.Media.Audio;

namespace Tether.Media.Tests;

/// <summary>
/// Checks the address the one media server reports. The address has to be
/// the one that really answers: the LAN address while the listener is open on
/// every interface, the loopback address when this PC has no network. The
/// screen and the sound share that one address and that one port.
/// </summary>
public static class ServerUrlTests
{
    /// <summary>The checks of this class, in the order they run.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("the one server reports the address it really bound", ServerReportsItsBoundAddress),
        ("the screen link the server reports answers", ScreenLinkAnswers),
        ("the sound link answers on the same address and port", AudioLinkAnswersOnTheSamePort)
    };

    /// <summary>
    /// The server has to report the address that matches the listener it got,
    /// and the address has to carry the one port.
    /// </summary>
    private static void ServerReportsItsBoundAddress()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        int port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.Listen();

        Check(server.IsListening, "the server did not listen: " + server.LastError);
        Check(server.Url.Contains(":" + PortText(port) + "/", StringComparison.Ordinal),
            "the url has to carry the port, was " + server.Url);
        Check(server.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase),
            "the url has to be an http address, was " + server.Url);

        if (server.IsNetworkReachable)
        {
            Console.WriteLine("      (the listener is open on every interface, the lan address is the one that works)");
            Check(Host(server.Url).Length > 0, "the wide listener has to report a reachable host, was " + server.Url);
            return;
        }

        Check(server.Url.Contains("localhost", StringComparison.OrdinalIgnoreCase),
            "a loopback listener has to report the loopback address, was " + server.Url);
    }

    /// <summary>
    /// The link the server reports has to answer: the page, the sound page and
    /// the health probe all work on the address the app shows.
    /// </summary>
    private static void ScreenLinkAnswers()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        int port = FreePort();
        using var server = new ScreenStreamServer(capture, port);
        server.Start();

        Check(server.IsRunning, "the server did not start: " + server.LastError);

        using var client = Client();
        int status = Status(client, server.Url);
        Check(status == 200, "the reported link has to answer 200, said " + status + " on " + server.Url);

        int health = Status(client, server.Url + "health");
        Check(health == 200, "the health probe has to answer 200, said " + health + " on " + server.Url);
    }

    /// <summary>
    /// The sound has no port of its own: it answers on the address and the
    /// port of the screen server.
    /// </summary>
    private static void AudioLinkAnswersOnTheSamePort()
    {
        using var capture = new ScreenCapture(320, 180, 4, 40);
        using var audioCapture = new WasapiLoopbackCapture();
        using var audio = new BrowserAudioServer(audioCapture);
        int port = FreePort();
        using var server = new ScreenStreamServer(capture, port, audio);
        server.Listen();
        audio.Start();

        Check(server.IsListening, "the server did not listen: " + server.LastError);

        using var client = Client();
        int page = Status(client, server.Url + "audio");
        Check(page == 200, "the sound page has to answer 200, said " + page + " on " + server.Url + "audio");

        int health = Status(client, server.Url + "audio/health");
        Check(health == 200, "the sound probe has to answer 200, said " + health);

        int status = Status(client, server.Url + "audio/status");
        Check(status == 200, "the sound status has to answer 200, said " + status);
    }

    /// <summary>The host part of a url, without the scheme and the port.</summary>
    private static string Host(string url)
    {
        var text = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? url[7..] : url;
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        if (slash >= 0) text = text[..slash];
        var colon = text.LastIndexOf(':');
        if (colon >= 0) text = text[..colon];
        return text;
    }

    /// <summary>The status code of an address, or zero when it does not answer.</summary>
    private static int Status(HttpClient client, string url)
    {
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = client.GetAsync(url, cancel.Token).GetAwaiter().GetResult();
            return (int)response.StatusCode;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>A port that is free right now.</summary>
    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    /// <summary>A client that talks to the server without a proxy in between.</summary>
    private static HttpClient Client() =>
        new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>The port as text.</summary>
    private static string PortText(int port) => port.ToString(CultureInfo.InvariantCulture);

    /// <summary>Fails the check with a readable message.</summary>
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
