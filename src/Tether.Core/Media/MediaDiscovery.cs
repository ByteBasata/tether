using System.Net;
using System.Net.Sockets;
using System.Text;
using Tether.Core.Network;

namespace Tether.Core.Media;

/// <summary>
/// Lets the tablet find this PC without anyone typing an address: the tablet
/// broadcasts one short question on the local network and the PC answers with
/// the one address it serves the screen, the sound and the app on.
/// </summary>
/// <remarks>
/// <para>
/// Only a plain UDP broadcast inside the same subnet is answered. The reply
/// names the address of the interface the question came in on, so a PC with a
/// cable, Wi-Fi and a virtual adapter still hands out the address that works.
/// </para>
/// <para>
/// The question is a broadcast, so Windows Firewall has to allow the one UDP
/// port; <see cref="MediaFirewall"/> carries that rule. Every problem is
/// reported through <see cref="LastError"/> and never thrown: a PC whose
/// discovery is blocked still works with a typed address.
/// </para>
/// </remarks>
public sealed class MediaDiscovery : IDisposable
{
    /// <summary>The UDP port the tablet asks on.</summary>
    public const int Port = 8097;

    /// <summary>The exact question the tablet broadcasts.</summary>
    public const string Question = "TETHER?";

    /// <summary>The first line of the answer, so a stray datagram is never mistaken for the PC.</summary>
    public const string AnswerPrefix = "TETHER!";

    /// <summary>How long a socket waits for its work before it looks for a cancel.</summary>
    private const int ReceiveTimeout = 1000;

    private readonly object _gate = new();
    private readonly int _streamPort;
    private readonly int _listenPort;
    private UdpClient? _socket;
    private CancellationTokenSource? _work;
    private Task? _loop;
    private volatile bool _disposed;

    /// <summary>Creates the responder for the one media port.</summary>
    /// <param name="streamPort">The TCP port the tablet opens after it heard the answer.</param>
    public MediaDiscovery(int streamPort = MediaFirewall.DefaultScreenPort)
        : this(streamPort, Port)
    {
    }

    /// <summary>
    /// Creates a responder on a chosen UDP port. The production responder uses
    /// <see cref="Port"/>; the tests pick their own port so a running Tether on
    /// the same machine never answers the test's question instead.
    /// </summary>
    internal MediaDiscovery(int streamPort, int listenPort)
    {
        if (streamPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(streamPort), streamPort, "The port must be between 1 and 65535.");
        }

        if (listenPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(listenPort), listenPort, "The port must be between 1 and 65535.");
        }

        _streamPort = streamPort;
        _listenPort = listenPort;
    }

    /// <summary>True while the responder listens.</summary>
    public bool IsRunning => _socket is not null;

    /// <summary>Why the responder could not start, or <c>null</c> when it is healthy.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Raised with the tablet's address whenever a tablet on the local network
    /// asks for this PC, so the device link can follow the tablet when its
    /// address changes without the person typing it again.
    /// </summary>
    public event Action<string>? TabletSeen;

    /// <summary>The answer the PC sends back, for one address of this machine.</summary>
    /// <param name="address">The address of the interface the question arrived on.</param>
    /// <returns>The answer, one field per line, so a plain reader can parse it.</returns>
    public string Answer(string address) =>
        $"{AnswerPrefix}\nhost={address}\nport={_streamPort}\nname={Environment.MachineName}";

    /// <summary>Parses the answer text of <see cref="Answer"/> back into its fields.</summary>
    /// <param name="text">The raw datagram text received from a PC.</param>
    /// <returns>The parsed answer, or <c>null</c> when the text is not a Tether answer.</returns>
    public static DiscoveryAnswer? ParseAnswer(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length < 4 || !lines[0].Trim().Equals(AnswerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string host = string.Empty;
        string name = string.Empty;
        int port = 0;
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim();
            if (key.Equals("host", StringComparison.OrdinalIgnoreCase)) host = value;
            else if (key.Equals("port", StringComparison.OrdinalIgnoreCase))
                int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port);
            else if (key.Equals("name", StringComparison.OrdinalIgnoreCase)) name = value;
        }

        if (!IPAddress.TryParse(host, out _)) return null;
        if (port is < 1 or > 65535) return null;
        return new DiscoveryAnswer(host, port, name);
    }

    /// <summary>Opens the one UDP port and starts answering. Calling it twice is harmless.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _socket is not null) return;

            try
            {
                var socket = new UdpClient(AddressFamily.InterNetwork);
                socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.Client.Bind(new IPEndPoint(IPAddress.Any, _listenPort));
                socket.Client.ReceiveTimeout = ReceiveTimeout;

                _socket = socket;
                _work = new CancellationTokenSource();
                LastError = null;
                _loop = Task.Run(() => LoopAsync(socket, _work.Token));
            }
            catch (Exception ex)
            {
                LastError = "Discovery could not listen on UDP " + _listenPort + ": " + ex.Message;
                _socket = null;
            }
        }
    }

    /// <summary>Closes the one UDP port. Calling it twice is harmless.</summary>
    public void Stop()
    {
        UdpClient? socket;
        CancellationTokenSource? work;
        Task? loop;

        lock (_gate)
        {
            socket = _socket;
            work = _work;
            loop = _loop;
            _socket = null;
            _work = null;
            _loop = null;
        }

        try { work?.Cancel(); } catch (Exception) { /* already gone */ }
        try { socket?.Dispose(); } catch (Exception) { /* already gone */ }

        if (loop is not null)
        {
            try { loop.Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { /* the loop ends with the socket */ }
        }

        work?.Dispose();
    }

    private async Task LoopAsync(UdpClient socket, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await socket.ReceiveAsync(token).ConfigureAwait(false);
                string question = Encoding.UTF8.GetString(result.Buffer).Trim();
                if (!question.Equals(Question, StringComparison.OrdinalIgnoreCase)) continue;

                // Answer on the address of the interface the question came in
                // on, so the tablet gets the address that really reaches it.
                string? address = LocalAddressFor(result.RemoteEndPoint.Address);
                if (address is null) continue;

                try { TabletSeen?.Invoke(result.RemoteEndPoint.Address.ToString()); } catch { /* the answer still goes out */ }

                byte[] answer = Encoding.UTF8.GetBytes(Answer(address));
                await socket.SendAsync(answer, answer.Length, result.RemoteEndPoint).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                LastError = "Discovery: " + ex.Message;
            }
        }
    }

    /// <summary>
    /// The address of this machine that shares the subnet of the sender: the
    /// one address the tablet can reach. Delegates to <see cref="LocalOnly"/>
    /// so every part of Tether shares one subnet rule.
    /// </summary>
    /// <param name="remote">The address the question came from.</param>
    /// <returns>The address, or <c>null</c> when no interface shares that subnet.</returns>
    public static string? LocalAddressFor(IPAddress remote) => LocalOnly.LocalAddressFor(remote);

    /// <summary>Stops the responder and frees the port.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}

/// <summary>One parsed discovery answer received from a PC on the local network.</summary>
/// <param name="Host">The LAN address that serves the link.</param>
/// <param name="Port">The TCP port of the media server.</param>
/// <param name="Name">The machine name the PC reported.</param>
public sealed record DiscoveryAnswer(string Host, int Port, string Name);
