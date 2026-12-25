using Tether.Core.Media.Adb;

namespace Tether.Core.Media;

/// <summary>
/// The outcome of one adb operation: <see cref="Ok"/> says whether it worked and
/// <see cref="Output"/> carries the text the tool printed before it was replaced.
/// </summary>
public sealed record AdbResult(bool Ok, string Output);

/// <summary>
/// The small adb surface the Media pages need: which tablet is reachable, and the two
/// APK installs Tether performs itself instead of asking for a manual sideload.
/// <para>
/// The service speaks the ADB protocol itself over a TCP socket to the device's
/// <c>adb tcpip</c> port (5555 by default). Android Platform Tools are no longer needed:
/// nothing is resolved, launched or installed on this machine any more.
/// </para>
/// <para>
/// Every public method is safe to call: a missing file, a closed socket or a tablet that
/// is switched off is reported through <see cref="LastError"/> or a false result, never
/// through an exception.
/// </para>
/// </summary>
public sealed class AdbService : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AdbClient? _client;
    private string? _clientHost;
    private int _clientPort;
    private bool _ownsClient = true;
    private string? _host;
    private int _port = 5555;
    private bool _disposed;

    /// <summary>
    /// Creates the service for one tablet.
    /// </summary>
    /// <param name="host">
    /// The device address - an IP address or a host name. A "host:port" form is accepted
    /// and sets <see cref="Port"/> as well. <c>null</c> means no tablet is configured, and
    /// the service then reports no devices instead of throwing.
    /// </param>
    /// <param name="port">The tablet's adb tcpip port. 5555 unless the tablet says otherwise.</param>
    public AdbService(string? host = null, int port = 5555)
    {
        _port = port > 0 && port < 65536 ? port : 5555;
        Link = new TabletLink(CreateClient);
        MayConnect = () => Link.State != TabletLinkState.WaitingForApproval;
        SharedClient = () => Link.Client;
        Host = host;
    }

    /// <summary>
    /// The live link to the tablet. It keeps trying to reach the device and says
    /// what is happening: the tablet is asking to be allowed, nothing answered at
    /// the address, or the tablet is there and described itself.
    /// </summary>
    /// <remarks>
    /// The link is owned by the service and lives beside the one shot calls:
    /// <see cref="DevicesAsync"/>, <see cref="InstallAsync"/> and
    /// <see cref="UninstallAsync"/> work exactly as before, with or without a
    /// running link.
    /// </remarks>
    public TabletLink Link { get; }

    /// <summary>
    /// The device address the service talks to: an IP address or a host name, optionally
    /// with ":port". Setting it drops the cached connection, so the next call opens a new
    /// one. <c>null</c> means no tablet is configured.
    /// </summary>
    public string? Host
    {
        get => _host;
        set
        {
            var (host, port) = SplitHost(value);
            _host = host;
            if (port is { } number) Port = number;
            Invalidate();
        }
    }

    /// <summary>
    /// The tablet's adb tcpip port. 5555 unless the tablet says otherwise. Setting it
    /// drops the cached connection.
    /// </summary>
    public int Port
    {
        get => _port;
        set
        {
            var port = value > 0 && value < 65536 ? value : 5555;
            if (port == _port) return;
            _port = port;
            Invalidate();
        }
    }

    /// <summary>
    /// The last failure in words a person can act on, such as "Could not reach
    /// 192.168.1.5:5555". Null after a successful call.
    /// </summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// A gate that says whether a new connection to the tablet may be opened.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A tablet that does not know this computer yet shows one "Allow USB
    /// debugging?" prompt for every connection that asks for the key. The live
    /// link already holds such a connection, so a second one would put a
    /// second prompt on the screen of the tablet - and the person would tap
    /// the wrong one, and the link would never come up.
    /// </para>
    /// <para>
    /// The application sets this gate to the state of the live link, so the
    /// commands wait until the tablet has allowed this computer.
    /// </para>
    /// </remarks>
    public Func<bool>? MayConnect { get; set; }

    /// <summary>
    /// The client another part of the app keeps open. When it hands out a
    /// live connection, the service uses that one instead of opening a second.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A tablet serves one adb connection at a time, so a second connection
    /// does not come through. The live link owns that connection, and the
    /// service has to work with it.
    /// </para>
    /// </remarks>
    public Func<AdbClient?>? SharedClient { get; set; }

    /// <summary>
    /// What the tablet says about itself - model and Android version - as read by the last
    /// successful <see cref="DevicesAsync"/>. Null when no tablet answered yet.
    /// </summary>
    public string? DeviceDescription { get; private set; }

    /// <summary>
    /// Finds the tablet. The service connects to <see cref="Host"/> over TCP, asks the
    /// device to describe itself and returns the device identifiers it found - an empty
    /// array means "no tablet reachable", never an exception. The connection is kept, so a
    /// second call is cheap, and a dropped connection is opened again on the next call.
    /// </summary>
    public async Task<string[]> DevicesAsync(CancellationToken token = default)
    {
        LastError = null;
        var endpoint = Endpoint();
        var client = await EnsureClientAsync(endpoint, token).ConfigureAwait(false);
        if (client is null) return Array.Empty<string>();
        try
        {
            DeviceDescription = await client.DescribeAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            LastError = "The tablet did not answer in time.";
            return Array.Empty<string>();
        }
        catch (Exception ex)
        {
            LastError = "The tablet answered but did not describe itself: " + ex.Message;
        }
        return new[] { endpoint.Text };
    }

    /// <summary>
    /// The device list in the shape the removed tool printed it, so the page keeps reading
    /// it the same way. A failure is reported through <see cref="LastError"/>.
    /// </summary>
    public async Task<AdbResult> ReportAsync(CancellationToken token = default)
    {
        var devices = await DevicesAsync(token).ConfigureAwait(false);
        if (devices.Length == 0) return new AdbResult(false, LastError ?? "No tablet is reachable.");
        var lines = new List<string> { "List of devices attached" };
        foreach (var device in devices) lines.Add(device + "\tdevice");
        return new AdbResult(true, string.Join(Environment.NewLine, lines));
    }

    /// <summary>
    /// Reads the device lines out of an adb listing. The listing the service produces has
    /// the same shape as the one the removed tool printed, so this keeps working for both.
    /// </summary>
    public static string[] ParseDevices(string output) => output
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(line => !line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) && !line.StartsWith("*", StringComparison.Ordinal))
        .ToArray();

    /// <summary>
    /// Installs an APK on the tablet. The file is pushed over the ADB connection and
    /// installed with "pm install -r". Returns false - and fills <see cref="LastError"/> -
    /// when the APK is missing or the tablet cannot be reached.
    /// </summary>
    /// <param name="apk">The APK on this machine.</param>
    /// <param name="token">Cancels the push and the install.</param>
    public Task<bool> InstallAsync(string apk, CancellationToken token) =>
        InstallCoreAsync(apk, Endpoint(), token);

    /// <summary>
    /// Installs an APK and reports the outcome the way the removed tool did.
    /// </summary>
    /// <param name="apk">The APK on this machine.</param>
    /// <param name="serial">
    /// Historical argument. It used to pick one of several attached devices; it now
    /// carries the device address, so a caller that still has one keeps working. Pass
    /// null to use <see cref="Host"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the push and the install.</param>
    public async Task<AdbResult> InstallAsync(string apk, string? serial = null, CancellationToken cancellationToken = default)
    {
        var ok = await InstallCoreAsync(apk, Address(serial), cancellationToken).ConfigureAwait(false);
        return new AdbResult(ok, ok ? "Installed " + Path.GetFileName(apk) : LastError ?? "The install failed.");
    }

    /// <summary>
    /// Removes a package from the tablet. Returns false - and fills <see cref="LastError"/> -
    /// when the tablet cannot be reached or does not know the package.
    /// </summary>
    /// <param name="package">The package name, for example "com.example.receiver".</param>
    /// <param name="token">Cancels the removal.</param>
    public Task<bool> UninstallAsync(string package, CancellationToken token) =>
        UninstallCoreAsync(package, Endpoint(), token);

    /// <summary>
    /// Removes a package from the tablet and reports the outcome the way the removed tool did.
    /// </summary>
    /// <param name="package">The package name, for example "com.example.receiver".</param>
    /// <param name="serial">
    /// Historical argument. It used to pick one of several attached devices; it now
    /// carries the device address, so a caller that still has one keeps working. Pass
    /// null to use <see cref="Host"/>.
    /// </param>
    /// <param name="cancellationToken">Cancels the removal.</param>
    public async Task<AdbResult> UninstallAsync(string package, string? serial = null, CancellationToken cancellationToken = default)
    {
        var ok = await UninstallCoreAsync(package, Address(serial), cancellationToken).ConfigureAwait(false);
        return new AdbResult(ok, ok ? "Removed " + package : LastError ?? "The removal failed.");
    }

    /// <summary>Closes the ADB connection. The service cannot be used afterwards.</summary>
    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        Link.Dispose();
        await DropClientAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    /// <summary>
    /// Builds the client the link uses for one attempt. A new client is built
    /// for every attempt, so a broken connection never poisons the next one.
    /// </summary>
    private static AdbClient CreateClient(string host, int port) => new(host, port);

    private async Task<bool> InstallCoreAsync(string apk, DeviceEndpoint endpoint, CancellationToken token)
    {
        LastError = null;
        if (string.IsNullOrWhiteSpace(apk))
        {
            LastError = "No APK path was given.";
            return false;
        }
        if (!File.Exists(apk))
        {
            LastError = "APK not found: " + apk;
            return false;
        }
        return await RunAsync(endpoint, token, client => client.InstallAsync(apk, true, token)).ConfigureAwait(false);
    }

    private async Task<bool> UninstallCoreAsync(string package, DeviceEndpoint endpoint, CancellationToken token)
    {
        LastError = null;
        if (string.IsNullOrWhiteSpace(package))
        {
            LastError = "No package name was given.";
            return false;
        }
        return await RunAsync(endpoint, token, client => client.UninstallAsync(package, token)).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a command on the tablet and hands back what it printed. The live
    /// link is used, so the command goes out over the connection that is
    /// already open - the tablet never sees a second connection.
    /// </summary>
    /// <param name="command">The command line to run on the tablet.</param>
    /// <param name="timeoutSeconds">How long the command may run.</param>
    /// <param name="token">Cancels the work.</param>
    /// <returns>What the tablet answered, and whether it answered at all.</returns>
    public async Task<AdbResult> ShellAsync(string command, int timeoutSeconds = 20, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            LastError = "No command was given.";
            return new AdbResult(false, LastError);
        }

        var endpoint = Endpoint();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var client = await EnsureClientAsync(endpoint, token).ConfigureAwait(false);
            if (client is null) return new AdbResult(false, LastError ?? "The tablet is not reachable.");
            try
            {
                string output = await client.ShellAsync(command, timeoutSeconds, token).ConfigureAwait(false);
                return new AdbResult(true, output);
            }
            catch (OperationCanceledException)
            {
                LastError = "The command was cancelled.";
                return new AdbResult(false, LastError);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                await DropClientAsync().ConfigureAwait(false);
            }
        }

        return new AdbResult(false, LastError ?? "The tablet did not answer.");
    }

    /// <summary>
    /// Opens a web link on the tablet with whatever app the tablet has for
    /// it.
    /// </summary>
    /// <param name="url">The link to open, for example the browser audio page.</param>
    /// <param name="token">Cancels the work.</param>
    /// <returns>
    /// What happened: the output of the tablet, or the reason it did not work.
    /// </returns>
    public async Task<AdbResult> OpenUrlAsync(string url, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            LastError = "No link was given.";
            return new AdbResult(false, LastError);
        }

        string quoted = QuoteShellArg(url);
        AdbResult result = await ShellAsync(
            "am start -a android.intent.action.VIEW -d " + quoted + " 2>&1",
            25,
            token).ConfigureAwait(false);

        if (!result.Ok) return result;

        string output = result.Output ?? "";
        if (output.Contains("Error", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Activity not started", StringComparison.OrdinalIgnoreCase)
            || output.Contains("no activity", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Unable to resolve", StringComparison.OrdinalIgnoreCase))
        {
            LastError = "No app on the tablet can open a web link: " + output.Trim();
            return new AdbResult(false, LastError);
        }

        return new AdbResult(true, output);
    }

    /// <summary>
    /// Opens a web link on the tablet in the Tether app of the tablet, so the
    /// link always lands in the same place and never in a chooser. When the
    /// app is not on the tablet, the link is opened with whatever the tablet
    /// has for it.
    /// </summary>
    /// <param name="url">The link to open, for example the screen of the PC.</param>
    /// <param name="token">Cancels the work.</param>
    /// <returns>
    /// What happened: the output of the tablet, or the reason it did not work.
    /// </returns>
    public async Task<AdbResult> OpenUrlInTetherAppAsync(string url, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            LastError = "No link was given.";
            return new AdbResult(false, LastError);
        }

        // MainActivity uses launchMode=singleTop and handles onNewIntent, so
        // starting it with VIEW delivers the new link without killing any
        // active reverse screen share or microphone stream.
        string quoted = QuoteShellArg(url);
        AdbResult result = await ShellAsync(
            "am start -n tether.companion/.MainActivity -a android.intent.action.VIEW -d " + quoted + " 2>&1",
            25,
            token).ConfigureAwait(false);

        // The app is not on the tablet: the link goes to whatever can open it.
        if (!result.Ok || (result.Output ?? "").Contains("Error", StringComparison.OrdinalIgnoreCase))
        {
            return await OpenUrlAsync(url, token).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Runs one action against the tablet. A dropped connection is opened again and the
    /// action is tried a second time.
    /// </summary>
    private async Task<bool> RunAsync(DeviceEndpoint endpoint, CancellationToken token, Func<AdbClient, Task<bool>> action)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var client = await EnsureClientAsync(endpoint, token).ConfigureAwait(false);
            if (client is null) return false;
            try
            {
                var ok = await action(client).ConfigureAwait(false);
                if (!ok)
                {
                    LastError = string.IsNullOrWhiteSpace(client.LastInstallOutput)
                        ? "The tablet refused the request."
                        : client.LastInstallOutput;
                }
                return ok;
            }
            catch (OperationCanceledException)
            {
                LastError = "The request was cancelled.";
                return false;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                await DropClientAsync().ConfigureAwait(false);
            }
        }
        return false;
    }

    /// <summary>
    /// Opens the connection when it is missing or points at another tablet, and keeps it
    /// for the next call.
    /// </summary>
    private async Task<AdbClient?> EnsureClientAsync(DeviceEndpoint endpoint, CancellationToken token)
    {
        if (_disposed)
        {
            LastError = "The adb service is closed.";
            return null;
        }
        if (endpoint.Host.Length == 0)
        {
            LastError = "No device address is configured.";
            return null;
        }
        if (MayConnect is not null && !MayConnect())
        {
            // Another connection is already asking the tablet to allow this
            // computer. A second one would put a second prompt on the tablet.
            LastError = "The tablet is already being asked to allow this computer.";
            return null;
        }
        try
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            LastError = "The adb request was cancelled.";
            return null;
        }
        catch (ObjectDisposedException)
        {
            LastError = "The adb service is closed.";
            return null;
        }
        try
        {
            if (_client is not null && _clientHost == endpoint.Host && _clientPort == endpoint.Port && _client.IsConnected)
                return _client;

            // The live link may already hold the one connection the tablet
            // serves. That client is used, and it is never disposed here - it
            // belongs to the link.
            AdbClient? shared = SharedClient?.Invoke();
            if (shared is not null && shared.IsConnected)
            {
                _client = shared;
                _clientHost = endpoint.Host;
                _clientPort = endpoint.Port;
                _ownsClient = false;
                LastError = null;
                return shared;
            }

            await DropClientAsync().ConfigureAwait(false);
            var client = new AdbClient(endpoint.Host, endpoint.Port);
            try
            {
                await client.ConnectAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await QuietDisposeAsync(client).ConfigureAwait(false);
                LastError = "The connection to " + endpoint.Text + " was cancelled.";
                return null;
            }
            catch (Exception ex)
            {
                await QuietDisposeAsync(client).ConfigureAwait(false);
                LastError = "Could not reach " + endpoint.Text + ": " + ex.Message;
                return null;
            }
            _client = client;
            _clientHost = endpoint.Host;
            _clientPort = endpoint.Port;
            _ownsClient = true;
            LastError = null;
            return client;
        }
        finally
        {
            try
            {
                _gate.Release();
            }
            catch (ObjectDisposedException)
            {
                // The service was closed while the call was running.
            }
        }
    }

    private async Task DropClientAsync()
    {
        var client = _client;
        _client = null;
        _clientHost = null;
        _clientPort = 0;
        bool owns = _ownsClient;
        _ownsClient = false;
        // A client that belongs to the live link is left alone: the link owns
        // it and disposes it when it goes.
        if (client is not null && owns) await QuietDisposeAsync(client).ConfigureAwait(false);
    }

    private static async Task QuietDisposeAsync(AdbClient client)
    {
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // A socket that is already gone is fine.
        }
    }

    private void Invalidate()
    {
        var client = _client;
        bool owns = _ownsClient;
        _client = null;
        _clientHost = null;
        _clientPort = 0;
        _ownsClient = false;
        // Never dispose a client borrowed from the live TabletLink: the link owns it.
        if (client is not null && owns) _ = QuietDisposeAsync(client);
    }

    /// <summary>POSIX single-quoting so $, backticks and semicolons cannot be expanded by Android sh.</summary>
    internal static string QuoteShellArg(string value) =>
        "'" + value.Replace("'", "'\\''") + "'";

    private DeviceEndpoint Endpoint() => Address(Host);

    private DeviceEndpoint Address(string? address)
    {
        var (host, port) = SplitHost(address);
        return new DeviceEndpoint(host ?? "", port ?? Port);
    }

    /// <summary>
    /// Splits "host:port" into its two parts. Anything that is not a plain port number
    /// stays part of the address.
    /// </summary>
    private static (string? Host, int? Port) SplitHost(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return (null, null);
        var text = value.Trim();
        if (text.StartsWith("adb://", StringComparison.OrdinalIgnoreCase)) text = text[6..];
        else if (text.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase)) text = text[6..];
        var colon = text.LastIndexOf(':');
        if (colon > 0 && colon < text.Length - 1)
        {
            var head = text[..colon];
            var tail = text[(colon + 1)..];
            var bracketed = head.StartsWith("[", StringComparison.Ordinal) && head.EndsWith("]", StringComparison.Ordinal);
            // A bare IPv6 address has several colons; only a bracketed one carries a port.
            if ((bracketed || !head.Contains(':')) && int.TryParse(tail, out var port) && port > 0 && port < 65536)
                return (bracketed ? head[1..^1] : head, port);
        }
        return (text, null);
    }

    /// <summary>One tablet: where it listens and how it is written down.</summary>
    private readonly record struct DeviceEndpoint(string Host, int Port)
    {
        public string Text => Host.Contains(':') ? "[" + Host + "]:" + Port : Host + ":" + Port;
    }
}
