using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tether.Core.Media;
using Tether.Core.Media.Adb;

namespace Tether.Media.Tests;

/// <summary>
/// Tests for the adb service and for the live link to the tablet.
/// </summary>
/// <remarks>
/// <para>
/// There is no tablet in CI, so the checks talk to a fake one: a small TCP
/// server that speaks the ADB wire protocol and behaves the way a tablet
/// behaves - it answers the handshake at once, it asks for the key and waits
/// for the person, or it stays silent.
/// </para>
/// <para>
/// The timings are shortened through <see cref="TabletLinkOptions"/>, and the
/// clock of the link is replaced by a fake one, so the backoff can be checked
/// without waiting for it.
/// </para>
/// </remarks>
public static class AdbServiceTests
{
    /// <summary>The checks the media test runner executes.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("the tablet link is idle before it starts", LinkIsIdleBeforeItStarts),
        ("the tablet link reports a tablet that answers nothing", LinkReportsUnreachableTablet),
        ("the tablet link asks the person to allow the tablet", LinkAsksForApproval),
        ("the tablet link is ready when the tablet completes the handshake", LinkBecomesReady),
        ("the tablet link waits longer and longer between two attempts", LinkBackoffGrows),
        ("stopping the tablet link stops the retries", StoppingTheLinkStopsTheRetries),
        ("the adb service still finds the tablet while the link is idle", ServiceWorksWithoutTheLink),
        ("the adb service waits while the link holds the approval", ServiceWaitsWhileTheLinkAsks),
        ("the adb service opens a link on the tablet", ServiceOpensALinkOnTheTablet),
        ("the adb service never opens a second connection while the link waits", ServiceKeepsOneConnection),
        ("the link hands out its connection so the commands use it", LinkHandsOutItsConnection),
        ("the tablet link stops asking after the approval is ignored", LinkGivesUpAfterIgnoredApproval),
        ("the tablet link keeps asking after an ignored approval by default", LinkKeepsAskingAfterIgnoredApproval),
        ("changing host on AdbService does not dispose a shared link client", InvalidateDoesNotDisposeSharedClient),
        ("shell arguments are safely single-quoted against shell metacharacters", ShellArgQuotingEscapesMetacharacters),
    };

    private static void LinkIsIdleBeforeItStarts()
    {
        using var tablet = new FakeTablet(TabletMode.Silent);
        using var link = new TabletLink((host, port) => new AdbClient(host, port));

        Assert(link.State == TabletLinkState.Idle,
            "the link is idle before it starts but says " + link.State + ".");
        Assert(link.Detail is null,
            "a link that did not start has nothing to say: " + link.Detail);
        Assert(link.DeviceDescription is null,
            "no tablet answered, so there is no description.");
        Assert(link.ConnectedUtc is null,
            "no tablet answered, so nothing is connected.");
    }

    private static void LinkReportsUnreachableTablet()
    {
        using var tablet = new FakeTablet(TabletMode.Silent);
        using var link = new TabletLink((host, port) => new AdbClient(host, port), FastOptions());

        link.StartAsync(tablet.Host, tablet.Port).GetAwaiter().GetResult();

        TabletLinkState state = WaitForState(link, TabletLinkState.Unreachable, TimeSpan.FromSeconds(20));
        Assert(state == TabletLinkState.Unreachable,
            "the link says " + state + " instead of Unreachable.");

        string detail = link.Detail ?? string.Empty;
        Assert(detail.Contains(tablet.Host, StringComparison.Ordinal),
            "the detail does not name the address: " + detail);
        Assert(detail.Contains(tablet.Port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
            "the detail does not name the port: " + detail);
    }

    private static void LinkAsksForApproval()
    {
        using var tablet = new FakeTablet(TabletMode.Asking);
        using var link = new TabletLink((host, port) => new AdbClient(host, port), FastOptions());

        link.StartAsync(tablet.Host, tablet.Port).GetAwaiter().GetResult();

        TabletLinkState state = WaitForState(link, TabletLinkState.WaitingForApproval, TimeSpan.FromSeconds(20));
        Assert(state == TabletLinkState.WaitingForApproval,
            "the link says " + state + " instead of WaitingForApproval.");

        string detail = link.Detail ?? string.Empty;
        Assert(detail.Contains("allow", StringComparison.OrdinalIgnoreCase),
            "the detail does not say that the tablet asks to allow this computer: " + detail);
        Assert(detail.Contains("Allow", StringComparison.Ordinal),
            "the detail does not tell the person to tap Allow: " + detail);

        // The prompt belongs to one connection. A second one would replace it
        // and the person would see the question twice.
        Assert(tablet.Connections == 1,
            "the tablet saw " + tablet.Connections + " connections while it was asking to allow this computer.");
        Thread.Sleep(400);
        Assert(tablet.Connections == 1,
            "the link opened another connection while the approval prompt was open.");
    }

    private static void LinkBecomesReady()
    {
        using var tablet = new FakeTablet(TabletMode.Trusted);
        using var link = new TabletLink((host, port) => new AdbClient(host, port), FastOptions());

        link.StartAsync(tablet.Host, tablet.Port).GetAwaiter().GetResult();

        TabletLinkState state = WaitForState(link, TabletLinkState.Ready, TimeSpan.FromSeconds(30));
        Assert(state == TabletLinkState.Ready,
            "the link says " + state + " instead of Ready.");
        Assert((link.DeviceDescription ?? string.Empty).Contains("Pixel Tablet", StringComparison.Ordinal),
            "the link does not name the tablet: " + link.DeviceDescription);
        Assert((link.Detail ?? string.Empty).Contains("Pixel Tablet", StringComparison.Ordinal),
            "the detail does not name the tablet: " + link.Detail);
        Assert(link.ConnectedUtc is not null,
            "the link does not remember when the tablet answered.");
    }

    private static void LinkBackoffGrows()
    {
        var waits = new List<TimeSpan>();
        TabletLinkOptions options = FastOptions();
        options.Delay = (delay, token) =>
        {
            lock (waits) waits.Add(delay);
            return Task.Delay(TimeSpan.FromMilliseconds(5), token);
        };

        using var tablet = new FakeTablet(TabletMode.Silent);
        using var link = new TabletLink((host, port) => new AdbClient(host, port), options);

        link.StartAsync(tablet.Host, tablet.Port).GetAwaiter().GetResult();

        WaitFor(() => { lock (waits) return waits.Count >= 6; }, TimeSpan.FromSeconds(30));

        TimeSpan[] seen;
        lock (waits) seen = waits.ToArray();

        Assert(seen.Length >= 6, "the link only waited " + seen.Length + " times.");

        TimeSpan[] expected =
        {
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(8),
            TimeSpan.FromSeconds(16),
            TimeSpan.FromSeconds(30),
            TimeSpan.FromSeconds(30),
        };

        for (int index = 0; index < expected.Length; index++)
        {
            Assert(seen[index] == expected[index],
                "the wait " + index + " was " + seen[index] + " instead of " + expected[index] + ".");
        }

        Assert(seen.All(wait => wait <= TimeSpan.FromSeconds(30)),
            "the link waited longer than the cap of 30 s.");
    }

    private static void StoppingTheLinkStopsTheRetries()
    {
        var attempts = 0;
        TabletLinkOptions options = FastOptions();
        options.Delay = (delay, token) =>
        {
            Interlocked.Increment(ref attempts);
            return Task.Delay(TimeSpan.FromMilliseconds(5), token);
        };

        using var tablet = new FakeTablet(TabletMode.Silent);
        using var link = new TabletLink((host, port) => new AdbClient(host, port), options);

        link.StartAsync(tablet.Host, tablet.Port).GetAwaiter().GetResult();

        WaitFor(() => Volatile.Read(ref attempts) >= 2, TimeSpan.FromSeconds(30));

        link.StopAsync().GetAwaiter().GetResult();

        int after = Volatile.Read(ref attempts);
        Thread.Sleep(500);
        Assert(Volatile.Read(ref attempts) == after,
            "the link kept trying after it was stopped: " + after + " -> " + Volatile.Read(ref attempts) + ".");
        Assert(link.State == TabletLinkState.Idle,
            "the link says " + link.State + " after it was stopped.");
    }

    private static void ServiceWorksWithoutTheLink()
    {
        using var tablet = new FakeTablet(TabletMode.Trusted);
        AdbService service = new(tablet.Host, tablet.Port);
        try
        {
            string[] devices = service.DevicesAsync().GetAwaiter().GetResult();
            Assert(devices.Length == 1, "the service found " + devices.Length + " devices.");
            Assert((service.DeviceDescription ?? string.Empty).Contains("Pixel Tablet", StringComparison.Ordinal),
                "the service does not describe the tablet: " + service.DeviceDescription);
            Assert(service.Link.State == TabletLinkState.Idle,
                "the link of the service is idle until the app starts it, but it says " + service.Link.State + ".");
        }
        finally
        {
            service.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// While the live link waits for the Allow tap, the service must not open
    /// a second connection: a tablet shows one prompt per connection, and two
    /// prompts mean the person taps the wrong one.
    /// </summary>
    private static void ServiceWaitsWhileTheLinkAsks()
    {
        using var tablet = new FakeTablet(TabletMode.Trusted);
        AdbService service = new(tablet.Host, tablet.Port);
        try
        {
            service.MayConnect = () => false;

            string[] devices = service.DevicesAsync().GetAwaiter().GetResult();
            Assert(devices.Length == 0,
                "the service found " + devices.Length + " devices while the gate was closed.");
            Assert((service.LastError ?? string.Empty).Contains("allow", StringComparison.OrdinalIgnoreCase),
                "the error has to say that the tablet is already being asked: " + service.LastError);
        }
        finally
        {
            service.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// The action that opens a link on the tablet runs a command over the
    /// device link and hands back what the tablet said.
    /// </summary>
    private static void ServiceOpensALinkOnTheTablet()
    {
        using var tablet = new FakeTablet(TabletMode.Trusted);
        AdbService service = new(tablet.Host, tablet.Port);
        try
        {
            AdbResult result = service.OpenUrlAsync("http://192.168.1.2:8099/").GetAwaiter().GetResult();
            Assert(result.Ok,
                "the link did not open on the tablet: " + result.Output + " / " + service.LastError);
            Assert(result.Output.Contains("Pixel Tablet", StringComparison.Ordinal),
                "the answer of the tablet is missing: " + result.Output);

            AdbResult empty = service.OpenUrlAsync("  ").GetAwaiter().GetResult();
            Assert(!empty.Ok, "an empty link must not be sent to the tablet.");
        }
        finally
        {
            service.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// The service keeps one connection open: the second call reuses it, so
    /// the tablet only ever sees one connection from this app.
    /// </summary>
    private static void ServiceKeepsOneConnection()
    {
        using var tablet = new FakeTablet(TabletMode.Trusted);
        AdbService service = new(tablet.Host, tablet.Port);
        try
        {
            service.DevicesAsync().GetAwaiter().GetResult();
            int afterFirst = tablet.Connections;

            service.DevicesAsync().GetAwaiter().GetResult();
            service.DevicesAsync().GetAwaiter().GetResult();

            Assert(tablet.Connections == afterFirst,
                "the tablet saw " + (tablet.Connections - afterFirst) + " extra connections.");
        }
        finally
        {
            service.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// The link keeps the connection it opened and hands it out, so the
    /// commands of the program do not open a second one: a tablet serves one
    /// adb connection at a time.
    /// </summary>
    private static void LinkHandsOutItsConnection()
    {
        using var tablet = new FakeTablet(TabletMode.Trusted);
        using var link = new TabletLink((host, port) => new AdbClient(host, port), FastOptions());

        link.StartAsync(tablet.Host, tablet.Port).GetAwaiter().GetResult();
        TabletLinkState state = WaitForState(link, TabletLinkState.Ready, TimeSpan.FromSeconds(20));

        Assert(state == TabletLinkState.Ready,
            "the link says " + state + " instead of Ready.");
        Assert(link.Client is not null,
            "a link that is ready has to hand out its connection.");
        Assert(link.Client is not null && link.Client.IsConnected,
            "the connection of the link has to be alive.");
    }

    private static void LinkGivesUpAfterIgnoredApproval()
    {
        using var tablet = new FakeTablet(TabletMode.Refusing);
        var options = new TabletLinkOptions
        {
            ProbeTimeout = TimeSpan.FromMilliseconds(500),
            ApprovalGiveUpAfter = 1,
            ReadyRecheck = TimeSpan.FromMilliseconds(250),
        };
        using var link = new TabletLink((host, port) => new AdbClient(host, port), options);

        link.StartAsync(tablet.Host, tablet.Port).GetAwaiter().GetResult();
        TabletLinkState state = WaitForState(link, TabletLinkState.ApprovalIgnored, TimeSpan.FromSeconds(15));

        Assert(state == TabletLinkState.ApprovalIgnored,
            "the link must transition to ApprovalIgnored after an ignored approval, was " + state);
    }

    private static void LinkKeepsAskingAfterIgnoredApproval()
    {
        using var tablet = new FakeTablet(TabletMode.Refusing);
        var options = new TabletLinkOptions
        {
            ProbeTimeout = TimeSpan.FromMilliseconds(500),
            ApprovalBackoff = TimeSpan.FromMilliseconds(40),
            ApprovalBackoffCap = TimeSpan.FromMilliseconds(80),
            ApprovalRecheck = TimeSpan.FromMilliseconds(40),
            ReadyRecheck = TimeSpan.FromMilliseconds(100),
        };
        using var link = new TabletLink((host, port) => new AdbClient(host, port), options);

        int approvals = 0;
        link.Changed += state =>
        {
            if (state == TabletLinkState.WaitingForApproval) Interlocked.Increment(ref approvals);
        };

        link.StartAsync(tablet.Host, tablet.Port).GetAwaiter().GetResult();
        WaitFor(() => Volatile.Read(ref approvals) >= 2, TimeSpan.FromSeconds(15));

        Assert(Volatile.Read(ref approvals) >= 2,
            "the link stopped asking after " + Volatile.Read(ref approvals) + " approval prompt(s).");
        Assert(link.State != TabletLinkState.ApprovalIgnored,
            "the default link must not give up after an ignored prompt, was " + link.State + ".");
    }

    private static void InvalidateDoesNotDisposeSharedClient()
    {
        using var tablet = new FakeTablet(TabletMode.Trusted);
        using var link = new TabletLink((host, port) => new AdbClient(host, port), FastOptions());
        link.StartAsync(tablet.Host, tablet.Port).GetAwaiter().GetResult();
        Assert(WaitForState(link, TabletLinkState.Ready, TimeSpan.FromSeconds(20)) == TabletLinkState.Ready,
            "link did not reach Ready");

        var service = new AdbService(tablet.Host, tablet.Port)
        {
            SharedClient = () => link.Client,
        };
        try
        {
            string[] devices = service.DevicesAsync().GetAwaiter().GetResult();
            Assert(devices.Length == 1, "service must find the fake tablet via shared client");

            // Changing Host invalidates service's cache; it must NOT dispose link.Client!
            service.Host = "127.0.0.1";
            service.Port = tablet.Port + 1;

            Assert(link.Client is not null && link.Client.IsConnected,
                "changing AdbService.Host must not dispose the borrowed TabletLink client");
        }
        finally
        {
            service.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static void ShellArgQuotingEscapesMetacharacters()
    {
        string quoted = AdbService.QuoteShellArg("http://192.168.1.5:8099/?a=$(id)&b=`uname`;c='hi'");
        Assert(quoted == "'http://192.168.1.5:8099/?a=$(id)&b=`uname`;c='\\''hi'\\'''",
            "unexpected quoted shell argument: " + quoted);
    }

    /// <summary>The timings that keep the checks fast.</summary>
    private static TabletLinkOptions FastOptions() => new()
    {
        ProbeTimeout = TimeSpan.FromMilliseconds(250),
        ReadyRecheck = TimeSpan.FromMilliseconds(250),
    };

    /// <summary>Waits until the link reaches the wanted state.</summary>
    private static TabletLinkState WaitForState(TabletLink link, TabletLinkState state, TimeSpan timeout)
    {
        WaitFor(() => link.State == state, timeout);
        return link.State;
    }

    /// <summary>Waits until the condition holds or the time is up.</summary>
    private static void WaitFor(Func<bool> condition, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (condition()) return;
            Thread.Sleep(10);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>How the fake tablet answers the handshake.</summary>
    private enum TabletMode
    {
        /// <summary>The tablet accepts the connection but never answers.</summary>
        Silent,

        /// <summary>The tablet knows this computer and says hello right away.</summary>
        Trusted,

        /// <summary>The tablet asks for the key and waits for the person to tap Allow.</summary>
        Asking,

        /// <summary>The tablet asks for the key, then closes the socket as if the prompt was dismissed.</summary>
        Refusing
    }

    /// <summary>
    /// A fake tablet that listens on the loopback interface and speaks the ADB
    /// wire protocol, so the link can be checked without a device being
    /// attached.
    /// </summary>
    private sealed class FakeTablet : IDisposable
    {
        /// <summary>The tablet asks the host to sign a challenge.</summary>
        private const uint AuthToken = 1;

        /// <summary>The host hands its public key to the tablet.</summary>
        private const uint AuthRsaPublicKey = 3;

        /// <summary>The protocol version the tablet announces.</summary>
        private const uint ProtocolVersion = 0x01000000u;

        /// <summary>The largest payload the tablet accepts in one message.</summary>
        private const uint MaxPayload = 0x00100000u;

        /// <summary>The id the tablet uses for its service channels.</summary>
        private const uint DeviceId = 42;

        /// <summary>The answer of the tablet to the property lookup.</summary>
        private const string DescribeAnswer = "Pixel Tablet\n--tether--\n14\n";

        private static readonly byte[] Challenge = Enumerable.Range(0, 20).Select(index => (byte)(index * 3 + 5)).ToArray();
        private static readonly byte[] SecondChallenge = Enumerable.Range(0, 20).Select(index => (byte)(index * 5 + 11)).ToArray();
        private static readonly byte[] Banner = Encoding.ASCII.GetBytes("device::ro.product.name=fake\0");

        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly TabletMode _mode;
        private int _connections;

        public FakeTablet(TabletMode mode)
        {
            _mode = mode;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        /// <summary>The address of the fake tablet.</summary>
        public string Host => "127.0.0.1";

        /// <summary>The port the fake tablet listens on.</summary>
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <summary>How many connections the tablet accepted.</summary>
        public int Connections => Volatile.Read(ref _connections);

        public void Dispose()
        {
            try { _stop.Cancel(); }
            catch (ObjectDisposedException)
            {
                // Already gone.
            }

            try { _listener.Stop(); }
            catch (Exception)
            {
                // The listener is going away anyway.
            }

            _stop.Dispose();
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }

                Interlocked.Increment(ref _connections);
                client.NoDelay = true;
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                NetworkStream stream = client.GetStream();

                while (!_stop.IsCancellationRequested)
                {
                    AdbMessage? message;
                    try
                    {
                        message = await ReadMessageAsync(stream, _stop.Token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        return;
                    }

                    if (message is null) return;

                    switch (message.Value.Command)
                    {
                        case AdbCommand.Cnxn:
                            if (_mode == TabletMode.Silent)
                            {
                                // The tablet stays silent: it never answers.
                                continue;
                            }

                            await SendAsync(stream,
                                new AdbMessage(AdbCommand.Auth, AuthToken, 0, Challenge), _stop.Token).ConfigureAwait(false);
                            break;

                        case AdbCommand.Auth:
                            if (message.Value.Arg0 == AuthRsaPublicKey)
                            {
                                // The host handed over its public key. A tablet
                                // that knows it says hello, a tablet that asks
                                // waits for the person to tap Allow.
                                if (_mode == TabletMode.Trusted)
                                {
                                    await SendAsync(stream,
                                        new AdbMessage(AdbCommand.Cnxn, ProtocolVersion, MaxPayload, Banner), _stop.Token)
                                        .ConfigureAwait(false);
                                }
                                else if (_mode == TabletMode.Refusing)
                                {
                                    await Task.Delay(150, _stop.Token).ConfigureAwait(false);
                                    return;
                                }

                                continue;
                            }

                            if (_mode == TabletMode.Trusted)
                            {
                                await SendAsync(stream,
                                    new AdbMessage(AdbCommand.Cnxn, ProtocolVersion, MaxPayload, Banner), _stop.Token)
                                    .ConfigureAwait(false);
                            }
                            else
                            {
                                // The signature is not known: the tablet asks
                                // again and waits for the person.
                                await SendAsync(stream,
                                    new AdbMessage(AdbCommand.Auth, AuthToken, 0, SecondChallenge), _stop.Token)
                                    .ConfigureAwait(false);
                            }

                            break;

                        case AdbCommand.Open:
                            await ServeAsync(stream, message.Value, _stop.Token).ConfigureAwait(false);
                            break;
                    }
                }
            }
        }

        /// <summary>Answers an opened service the way the daemon does.</summary>
        private async Task ServeAsync(NetworkStream stream, AdbMessage open, CancellationToken token)
        {
            await SendAsync(stream,
                new AdbMessage(AdbCommand.Okay, DeviceId, open.Arg0, Array.Empty<byte>()), token).ConfigureAwait(false);

            string service = Encoding.UTF8.GetString(open.Payload).TrimEnd('\0');
            if (service.StartsWith("shell:", StringComparison.Ordinal))
            {
                await SendAsync(stream,
                    new AdbMessage(AdbCommand.Write, DeviceId, open.Arg0, Encoding.UTF8.GetBytes(DescribeAnswer)), token)
                    .ConfigureAwait(false);
            }

            await SendAsync(stream,
                new AdbMessage(AdbCommand.Clse, DeviceId, open.Arg0, Array.Empty<byte>()), token).ConfigureAwait(false);
        }

        private static async Task SendAsync(NetworkStream stream, AdbMessage message, CancellationToken token)
        {
            await stream.WriteAsync(message.Encode(), token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }

        private static async Task<AdbMessage?> ReadMessageAsync(NetworkStream stream, CancellationToken token)
        {
            byte[] header = new byte[AdbMessage.HeaderLength];
            if (!await ReadExactAsync(stream, header, 0, header.Length, token).ConfigureAwait(false))
                return null;

            if (!AdbMessage.TryGetMessageLength(header, out int total))
                return null;

            byte[] buffer = new byte[total];
            header.CopyTo(buffer, 0);
            int payloadLength = total - AdbMessage.HeaderLength;
            if (payloadLength > 0 &&
                !await ReadExactAsync(stream, buffer, AdbMessage.HeaderLength, payloadLength, token).ConfigureAwait(false))
            {
                return null;
            }

            return AdbMessage.TryRead(buffer, out AdbMessage message, out _) ? message : null;
        }

        private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, int offset, int count, CancellationToken token)
        {
            int read = 0;
            while (read < count)
            {
                int chunk = await stream.ReadAsync(buffer.AsMemory(offset + read, count - read), token).ConfigureAwait(false);
                if (chunk == 0) return false;
                read += chunk;
            }

            return true;
        }
    }
}
