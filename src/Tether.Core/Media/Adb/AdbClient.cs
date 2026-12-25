using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Tether.Core.Media.Adb;

/// <summary>
/// The managed Android Debug Bridge client: the single entry point the app UI
/// uses to talk to a tablet. It owns one <see cref="AdbConnection"/> to the
/// device, reconnects on its own when the socket drops and turns the raw ADB
/// services into plain C# calls.
/// </summary>
/// <remarks>
/// <para>
/// The client speaks the ADB wire protocol over plain TCP. The external
/// external tool is no longer needed on the PC. The tablet has to run
/// <c>adb tcpip 5555</c> once (or be started with wireless debugging turned
/// on) and then answers on the given host and port.
/// </para>
/// <para>
/// The connection is kept open between the calls, because every command wakes
/// the tablet. A lookup of several properties uses one shell command, so it
/// costs one round trip and not one per property. When the socket really died
/// the client opens a new one exactly once and repeats the command; a tablet
/// that is switched off is not hammered, because a failed connect waits before
/// the next attempt.
/// </para>
/// <para>
/// Every command honours its timeout: when the deadline passes the call ends
/// with a <see cref="TimeoutException"/> that names the command. A cancellation
/// the caller asked for stays a <see cref="OperationCanceledException"/>.
/// </para>
/// </remarks>
public sealed class AdbClient : IAsyncDisposable
{
    /// <summary>How long the initial TCP connect and handshake may take.</summary>
    /// <summary>
    /// How long a connection may take. The window is generous because a device
    /// that does not know our key yet shows an "allow debugging" prompt and
    /// waits for a person to tap it.
    /// </summary>
    private const int ConnectTimeoutSeconds = 600;

    /// <summary>How long <c>pm install</c> may take; sideloading a big APK is slow.</summary>
    private const int InstallTimeoutSeconds = 300;

    /// <summary>How long <c>pm uninstall</c> may take.</summary>
    private const int UninstallTimeoutSeconds = 90;

    /// <summary>How long the plain property reads may take.</summary>
    private const int PropertyTimeoutSeconds = 30;

    /// <summary>The ADB service that runs a command and merges stderr into stdout.</summary>
    private const string ShellService = "shell:";

    /// <summary>The ADB service that runs a command and returns stdout only.</summary>
    private const string ExecOutService = "exec-out:";

    /// <summary>The ADB service that carries the file sync protocol.</summary>
    private const string SyncService = "sync:";

    /// <summary>The folder on the device where a pushed APK waits for its install.</summary>
    private const string RemoteTempDirectory = "/data/local/tmp";

    /// <summary>The mode a pushed APK gets on the device (0644).</summary>
    private const int PushedFileMode = 420;

    /// <summary>
    /// The marker the device prints between two values of a multi property
    /// read. It is a shell builtin, so it costs no process on the tablet.
    /// </summary>
    private const string ValueSeparator = "--tether--";

    /// <summary>The wait after the first failed connect.</summary>
    private static readonly TimeSpan ConnectBackoffBase = TimeSpan.FromSeconds(2);

    /// <summary>The longest wait between two connect attempts.</summary>
    private static readonly TimeSpan ConnectBackoffLimit = TimeSpan.FromSeconds(30);

    /// <summary>The size of the buffer that reads the answer of a command.</summary>
    private const int ReadBufferSize = 16 * 1024;

    /// <summary>The size of the buffer the file of an install is read in.</summary>
    private const int PushBufferSize = 1024 * 1024;

    /// <summary>The properties a device description is made of.</summary>
    private static readonly string[] DescriptionProperties =
    {
        "ro.product.model",
        "ro.build.version.release"
    };

    /// <summary>
    /// The wait before the app talks to a device again. It belongs to the
    /// device and not to the client, because the pages that look for a tablet
    /// build a new client for every attempt. Without it a tablet that is
    /// switched off would be knocked on again and again.
    /// </summary>
    private static readonly ConcurrentDictionary<string, DeviceBackoff> Backoffs = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _host;
    private readonly int _port;
    private readonly AdbKey? _key;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DeviceBackoff _backoff;

    private AdbConnection? _connection;
    private AdbConnection? _pending;
    private volatile bool _connected;
    private int _connectAttempts;
    private int _disposed;

    /// <summary>
    /// Creates a client for one tablet.
    /// </summary>
    /// <param name="host">The device address, for example <c>192.168.1.42</c>.</param>
    /// <param name="port">The port the tablet listens on, 5555 by default.</param>
    /// <param name="key">
    /// The RSA key used for the ADB handshake. When it is <c>null</c> the
    /// connection creates one of its own. The client never disposes a key it
    /// did not create.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="host"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="port"/> is not a usable TCP port.</exception>
    public AdbClient(string host, int port = 5555, AdbKey? key = null)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("A device host is required.", nameof(host));
        if (port is <= 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), port, "The device port must be between 1 and 65535.");

        _host = host.Trim();
        _port = port;
        _key = key;
        _backoff = Backoffs.GetOrAdd(_host + ":" + port.ToString(CultureInfo.InvariantCulture), static _ => new DeviceBackoff());
    }

    /// <summary>The last output printed by <c>pm install</c> or <c>pm uninstall</c>, for diagnostics.</summary>
    public string? LastInstallOutput { get; private set; }

    /// <summary>
    /// <c>true</c> while a connection to the device is up. It turns <c>false</c>
    /// again when the socket drops or the client is disposed.
    /// </summary>
    public bool IsConnected => _connected && _connection is not null;

    /// <summary>
    /// <c>true</c> while the tablet shows the Allow prompt for the handshake of
    /// this client. The connection stays open in that window, so the tap on the
    /// tablet completes the same handshake.
    /// </summary>
    public bool WaitingForApproval
    {
        get
        {
            AdbConnection? connection = Volatile.Read(ref _pending) ?? _connection;
            return connection?.WaitingForApproval ?? false;
        }
    }

    /// <summary>
    /// How often the client tried to open the TCP connection to the device. A
    /// tablet that is switched off is only tried again after a wait, so the
    /// device is not woken over and over.
    /// </summary>
    public int ConnectAttempts => Volatile.Read(ref _connectAttempts);

    /// <summary>
    /// Opens the connection to the device. Calling it again while the
    /// connection is up does nothing.
    /// </summary>
    /// <remarks>
    /// A device that did not answer is not tried again before the backoff is
    /// over. The call says how long the app has to wait instead of knocking on
    /// the door of a tablet that is switched off.
    /// </remarks>
    /// <param name="token">Cancels the attempt.</param>
    /// <exception cref="TimeoutException">The device did not answer in time.</exception>
    /// <exception cref="IOException">The device refused or dropped the connection.</exception>
    public async Task ConnectAsync(CancellationToken token = default)
    {
        ThrowIfDisposed();

        using var timeout = CreateTimeout(token, ConnectTimeoutSeconds);
        try
        {
            await EnsureConnectionAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException($"The ADB connection to {_host}:{_port} timed out after {ConnectTimeoutSeconds} s.");
        }
    }

    /// <summary>
    /// Runs a command on the device through the <c>shell:</c> service and
    /// returns its output as text.
    /// </summary>
    /// <param name="command">The command line, for example <c>getprop ro.product.model</c>.</param>
    /// <param name="timeoutSeconds">How long the command may take.</param>
    /// <param name="token">Cancels the command.</param>
    /// <returns>The decoded command output; it is not trimmed.</returns>
    /// <exception cref="TimeoutException">The command did not finish in time.</exception>
    public async Task<string> ShellAsync(string command, int timeoutSeconds = 30, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(command))
            throw new ArgumentException("A command is required.", nameof(command));

        byte[] output = await RunServiceAsync(ShellService + command, timeoutSeconds, token, command).ConfigureAwait(false);
        return Encoding.UTF8.GetString(output);
    }

    /// <summary>
    /// Runs a command on the device through the <c>exec-out:</c> service and
    /// returns its raw output bytes, for example the bytes of a pulled file.
    /// </summary>
    /// <param name="command">The command line.</param>
    /// <param name="timeoutSeconds">How long the command may take.</param>
    /// <param name="token">Cancels the command.</param>
    /// <returns>The raw stdout of the command.</returns>
    /// <exception cref="TimeoutException">The command did not finish in time.</exception>
    public async Task<byte[]> ShellBinaryAsync(string command, int timeoutSeconds = 30, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(command))
            throw new ArgumentException("A command is required.", nameof(command));

        return await RunServiceAsync(ExecOutService + command, timeoutSeconds, token, command).ConfigureAwait(false);
    }

    /// <summary>
    /// Sideloads an APK: the file is pushed to the device, installed with
    /// <c>pm install</c> and the copy on the device is removed again.
    /// </summary>
    /// <remarks>
    /// The apk is streamed from the disk in chunks, so a big file does not have
    /// to fit into the memory of this machine.
    /// </remarks>
    /// <param name="apkPath">The APK on this PC.</param>
    /// <param name="reinstall">
    /// <c>true</c> keeps an installed version and replaces it (<c>pm install -r</c>),
    /// <c>false</c> asks for a fresh install.
    /// </param>
    /// <param name="token">Cancels the install.</param>
    /// <returns><c>true</c> when the package manager reported a success.</returns>
    /// <exception cref="FileNotFoundException">The APK is not on this PC.</exception>
    /// <exception cref="TimeoutException">The install did not finish in time.</exception>
    public async Task<bool> InstallAsync(string apkPath, bool reinstall = true, CancellationToken token = default)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(apkPath))
            throw new ArgumentException("An APK path is required.", nameof(apkPath));
        if (!File.Exists(apkPath))
            throw new FileNotFoundException("The APK to install was not found: " + apkPath, apkPath);

        string remotePath = RemoteTempDirectory + "/tether-" + Guid.NewGuid().ToString("N") + ".apk";
        LastInstallOutput = null;

        bool pushed = false;
        try
        {
            using (var timeout = CreateTimeout(token, InstallTimeoutSeconds))
            {
                AdbConnection connection = await EnsureConnectionAsync(timeout.Token).ConfigureAwait(false);
                AdbStream? stream = null;
                try
                {
                    stream = await connection.OpenAsync(SyncService, timeout.Token).ConfigureAwait(false);

                    // The apk travels in chunks straight from the disk, so the
                    // memory of this machine stays small. The file is read
                    // through a buffer of its own, so the disk is not asked
                    // for every single chunk.
                    await using (var file = new FileStream(
                        apkPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        PushBufferSize,
                        useAsync: true))
                    {
                        await AdbSyncService.PushAsync(stream.Stream, remotePath, file, file.Length, PushedFileMode, timeout.Token)
                            .ConfigureAwait(false);
                    }
                }
                finally
                {
                    if (stream is not null)
                    {
                        try
                        {
                            await stream.DisposeAsync().ConfigureAwait(false);
                        }
                        catch
                        {
                            // The push already has its answer.
                        }
                    }
                }
            }

            pushed = true;
            string install = (reinstall ? "pm install -r " : "pm install ") + remotePath;
            string output = await ShellAsync(install, InstallTimeoutSeconds, token).ConfigureAwait(false);
            bool ok = output.Contains("Success", StringComparison.OrdinalIgnoreCase);
            LastInstallOutput = ok ? null : output.Trim();
            return ok;
        }
        finally
        {
            if (pushed)
            {
                try
                {
                    await ShellAsync("rm -f " + remotePath, PropertyTimeoutSeconds, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // The install already has its answer; a leftover temp file is not worth failing over.
                }
            }
        }
    }

    /// <summary>
    /// Reads a file from the tablet - a picture of its screen, for example.
    /// </summary>
    /// <param name="remotePath">The path of the file on the tablet.</param>
    /// <param name="token">Cancels the work.</param>
    /// <returns>
    /// The bytes of the file, or <c>null</c> when the tablet does not have it.
    /// </returns>
    public async Task<byte[]?> PullAsync(string remotePath, CancellationToken token = default)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(remotePath))
            throw new ArgumentException("A path is required.", nameof(remotePath));

        using var timeout = CreateTimeout(token, PropertyTimeoutSeconds);
        AdbConnection connection = await EnsureConnectionAsync(timeout.Token).ConfigureAwait(false);
        AdbStream? stream = null;
        try
        {
            stream = await connection.OpenAsync(SyncService, timeout.Token).ConfigureAwait(false);
            return await AdbSyncService.PullAsync(stream.Stream, remotePath, timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            if (stream is not null)
            {
                try { await stream.DisposeAsync().ConfigureAwait(false); }
                catch
                {
                    // The file already has its answer.
                }
            }
        }
    }

    /// <summary>
    /// Removes an installed package with <c>pm uninstall</c>.
    /// </summary>
    /// <param name="package">The package name, for example <c>com.example.app</c>.</param>
    /// <param name="token">Cancels the uninstall.</param>
    /// <returns><c>true</c> when the package manager reported a success.</returns>
    /// <exception cref="TimeoutException">The uninstall did not finish in time.</exception>
    public async Task<bool> UninstallAsync(string package, CancellationToken token = default)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(package))
            throw new ArgumentException("A package name is required.", nameof(package));

        LastInstallOutput = null;
        string output = await ShellAsync("pm uninstall " + package, UninstallTimeoutSeconds, token).ConfigureAwait(false);
        bool ok = output.Contains("Success", StringComparison.OrdinalIgnoreCase);
        LastInstallOutput = ok ? null : output.Trim();
        return ok;
    }

    /// <summary>
    /// Reads one system property with <c>getprop</c>.
    /// </summary>
    /// <param name="name">The property name, for example <c>ro.product.model</c>.</param>
    /// <param name="token">Cancels the read.</param>
    /// <returns>The trimmed value, or <c>null</c> when the property is empty or unknown.</returns>
    /// <exception cref="TimeoutException">The read did not finish in time.</exception>
    public async Task<string?> GetPropAsync(string name, CancellationToken token = default)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(name))
            return null;

        string output = await ShellAsync("getprop " + name.Trim(), PropertyTimeoutSeconds, token).ConfigureAwait(false);
        return CleanValue(output);
    }

    /// <summary>
    /// Reads several system properties with one shell command, so a lookup costs
    /// a single round trip instead of one per property. The tablet is only
    /// woken once.
    /// </summary>
    /// <param name="names">The property names, for example <c>ro.product.model</c>.</param>
    /// <param name="token">Cancels the read.</param>
    /// <returns>
    /// The value of every property that was asked for. A property that is empty
    /// or unknown has the value <c>null</c>.
    /// </returns>
    /// <exception cref="TimeoutException">The read did not finish in time.</exception>
    public async Task<IReadOnlyDictionary<string, string?>> GetPropsAsync(IReadOnlyList<string> names, CancellationToken token = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(names);

        var wanted = new List<string>(names.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;

            string trimmed = name.Trim();
            if (seen.Add(trimmed))
                wanted.Add(trimmed);
        }

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (wanted.Count == 0)
            return values;

        // One shell command for all the properties. The device prints the value
        // of every property between two markers, so the answer can be split
        // even when a property is empty.
        var command = new StringBuilder();
        for (var index = 0; index < wanted.Count; index++)
        {
            if (index > 0)
                command.Append("; echo ").Append(ValueSeparator).Append("; ");

            command.Append("getprop ").Append(wanted[index]);
        }

        string output = await ShellAsync(command.ToString(), PropertyTimeoutSeconds, token).ConfigureAwait(false);
        SplitValues(output, wanted, values);
        return values;
    }

    /// <summary>
    /// Describes the device in a short line a person can read, for example
    /// <c>Pixel Tablet (Android 14)</c>.
    /// </summary>
    /// <remarks>
    /// The model and the Android version are read with a single shell command,
    /// so the lookup costs one round trip and not two.
    /// </remarks>
    /// <param name="token">Cancels the read.</param>
    /// <returns>The model name and the Android version.</returns>
    /// <exception cref="TimeoutException">The read did not finish in time.</exception>
    public async Task<string> DescribeAsync(CancellationToken token = default)
    {
        ThrowIfDisposed();

        IReadOnlyDictionary<string, string?> properties = await GetPropsAsync(DescriptionProperties, token).ConfigureAwait(false);
        properties.TryGetValue("ro.product.model", out string? model);
        properties.TryGetValue("ro.build.version.release", out string? version);

        string name = string.IsNullOrWhiteSpace(model) ? "Unknown device" : model.Trim();
        string android = string.IsNullOrWhiteSpace(version) ? "unknown" : version.Trim();
        return name + " (Android " + android + ")";
    }

    /// <summary>
    /// Closes the connection to the device. Calling it more than once is safe.
    /// </summary>
    /// <returns>A task that finishes when the socket is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        AdbConnection? connection = null;
        AdbConnection? pending = Interlocked.Exchange(ref _pending, null);
        if (pending is not null)
        {
            await SafeDisposeAsync(pending).ConfigureAwait(false);
        }

        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                connection = _connection;
                _connection = null;
                _connected = false;
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (ObjectDisposedException)
        {
            // Another dispose already took the gate.
        }
        finally
        {
            _gate.Dispose();
        }

        if (connection is not null && !ReferenceEquals(connection, pending))
        {
            await SafeDisposeAsync(connection).ConfigureAwait(false);
        }
    }

    private static CancellationTokenSource CreateTimeout(CancellationToken token, int seconds)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, seconds)));
        return timeout;
    }

    /// <summary>
    /// Runs a service and reads its answer. When the socket dies while the
    /// command runs, the connection is closed and the command is tried once
    /// more on a new one.
    /// </summary>
    private async Task<byte[]> RunServiceAsync(string service, int timeoutSeconds, CancellationToken token, string description)
    {
        ThrowIfDisposed();

        using var timeout = CreateTimeout(token, timeoutSeconds);
        try
        {
            Exception? failure = null;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    return await RunServiceOnceAsync(service, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (IsTransportFailure(ex))
                {
                    // The socket died: it is closed completely and the command is
                    // tried once more on a fresh connection.
                    failure = ex;
                    await InvalidateConnectionAsync().ConfigureAwait(false);
                }
            }

            throw new IOException(
                $"The ADB connection to {_host}:{_port} failed while running '{description}': {failure?.Message}",
                failure);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException($"The ADB command timed out after {timeoutSeconds} s: {description}");
        }
        catch (Exception ex) when (IsTransportFailure(ex))
        {
            await InvalidateConnectionAsync().ConfigureAwait(false);
            throw new IOException($"The ADB connection to {_host}:{_port} failed while running '{description}': {ex.Message}", ex);
        }
    }

    /// <summary>Opens the service on the open connection and reads its answer.</summary>
    private async Task<byte[]> RunServiceOnceAsync(string service, CancellationToken token)
    {
        AdbConnection connection = await EnsureConnectionAsync(token).ConfigureAwait(false);
        AdbStream? stream = null;
        try
        {
            stream = await connection.OpenAsync(service, token).ConfigureAwait(false);
            return await ReadAllAsync(stream.Stream, token).ConfigureAwait(false);
        }
        finally
        {
            if (stream is not null)
            {
                try
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // A stream that cannot be closed must not hide the real error.
                }
            }
        }
    }

    /// <summary>
    /// Reads a service stream until it ends. The buffer comes from a pool and
    /// the answer is copied once into an array of its exact size, so a command
    /// costs almost no memory.
    /// </summary>
    private static async Task<byte[]> ReadAllAsync(Stream source, CancellationToken token)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
        try
        {
            MemoryStream? overflow = null;
            var used = 0;

            while (true)
            {
                int count = await source.ReadAsync(buffer.AsMemory(used, buffer.Length - used), token).ConfigureAwait(false);
                if (count == 0)
                    break;

                used += count;
                if (used == buffer.Length)
                {
                    // The answer does not fit into the buffer: the rest goes
                    // into a stream that grows as it is needed.
                    overflow ??= new MemoryStream();
                    await overflow.WriteAsync(buffer, token).ConfigureAwait(false);
                    used = 0;
                }
            }

            if (overflow is null)
                return buffer.AsSpan(0, used).ToArray();

            await overflow.WriteAsync(buffer.AsMemory(0, used), token).ConfigureAwait(false);
            return overflow.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Splits the answer of a multi property read into the values of the
    /// properties. The device prints a marker between two values; a device that
    /// does not is read one value per line.
    /// </summary>
    private static void SplitValues(string output, List<string> wanted, Dictionary<string, string?> values)
    {
        string[] parts = output.Split(ValueSeparator, StringSplitOptions.None);
        if (parts.Length == wanted.Count)
        {
            for (var index = 0; index < wanted.Count; index++)
                values[wanted[index]] = CleanValue(parts[index]);

            return;
        }

        string[] lines = output.Split('\n');
        for (var index = 0; index < wanted.Count; index++)
            values[wanted[index]] = index < lines.Length ? CleanValue(lines[index]) : null;
    }

    /// <summary>
    /// Takes the value out of the answer of a property. A device that prints an
    /// error keeps it on a line of its own, so the value is the last line.
    /// </summary>
    private static string? CleanValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string text = raw.Trim();
        int last = text.LastIndexOf('\n');
        string value = (last >= 0 ? text[(last + 1)..] : text).Trim();
        return value.Length == 0 ? null : value;
    }

    /// <summary>
    /// Returns the connection of the client, opening it when it is missing or
    /// when the socket died. The connection is kept between the calls, so the
    /// tablet is only woken once.
    /// </summary>
    private async Task<AdbConnection> EnsureConnectionAsync(CancellationToken token)
    {
        AdbConnection? existing = _connection;
        if (existing is not null && _connected && existing.IsAlive)
            return existing;

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(AdbClient));

            existing = _connection;
            if (existing is not null && _connected && existing.IsAlive)
                return existing;

            if (existing is not null)
            {
                // The socket died: it is closed completely, so no half open
                // connection is left behind.
                _connection = null;
                _connected = false;
                await SafeDisposeAsync(existing).ConfigureAwait(false);
            }

            // A tablet that is off is not knocked on again and again: the next
            // attempt waits until the backoff is over.
            TimeSpan wait = RemainingBackoff();
            if (wait > TimeSpan.Zero)
            {
                throw new IOException(
                    $"The tablet {_host}:{_port} did not answer; the next attempt is in {Math.Ceiling(wait.TotalSeconds)} s.");
            }

            var connection = new AdbConnection(_host, _port, _key);
            Volatile.Write(ref _pending, connection);
            Interlocked.Increment(ref _connectAttempts);
            try
            {
                await connection.ConnectAsync(token).ConfigureAwait(false);
            }
            catch
            {
                Volatile.Write(ref _pending, null);
                await SafeDisposeAsync(connection).ConfigureAwait(false);
                RegisterConnectFailure();
                throw;
            }

            Volatile.Write(ref _pending, null);
            _connection = connection;
            _connected = true;
            RegisterConnectSuccess();
            return connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Remembers that a connect failed and starts the backoff.</summary>
    private void RegisterConnectFailure()
    {
        int failures = Interlocked.Increment(ref _backoff.Failures);
        var wait = ConnectBackoffBase * Math.Pow(2, Math.Min(failures - 1, 5));
        if (wait > ConnectBackoffLimit)
            wait = ConnectBackoffLimit;

        Interlocked.Exchange(ref _backoff.NextAllowedTicks, DateTime.UtcNow.Add(wait).Ticks);
        PruneBackoffs();
    }

    /// <summary>Forgets the failed connects, because the device answered again.</summary>
    private void RegisterConnectSuccess()
    {
        Interlocked.Exchange(ref _backoff.Failures, 0);
        Interlocked.Exchange(ref _backoff.NextAllowedTicks, 0);
    }

    /// <summary>How long the app still has to wait before it tries the device again.</summary>
    private TimeSpan RemainingBackoff()
    {
        long ticks = Interlocked.Read(ref _backoff.NextAllowedTicks);
        if (ticks == 0)
            return TimeSpan.Zero;

        var remaining = new DateTime(ticks, DateTimeKind.Utc) - DateTime.UtcNow;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    /// <summary>Throws the devices that are not waited for away.</summary>
    private static void PruneBackoffs()
    {
        if (Backoffs.Count < 64)
            return;

        long now = DateTime.UtcNow.Ticks;
        foreach (var entry in Backoffs)
        {
            if (Interlocked.Read(ref entry.Value.NextAllowedTicks) < now)
                Backoffs.TryRemove(entry.Key, out _);
        }
    }

    private async Task InvalidateConnectionAsync()
    {
        AdbConnection? existing = null;
        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                existing = _connection;
                _connection = null;
                _connected = false;
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (existing is not null)
            await SafeDisposeAsync(existing).ConfigureAwait(false);
    }

    private static async Task SafeDisposeAsync(AdbConnection connection)
    {
        try
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // A broken socket cannot be closed twice.
        }
    }

    private static bool IsTransportFailure(Exception ex) =>
        ex is IOException or ObjectDisposedException or SocketException;

    /// <summary>
    /// How often the app may try a device that did not answer. The state
    /// belongs to the device, so a new client cannot knock on a tablet that is
    /// switched off over and over.
    /// </summary>
    private sealed class DeviceBackoff
    {
        /// <summary>How many connects failed in a row.</summary>
        public int Failures;

        /// <summary>The moment the next attempt is allowed.</summary>
        public long NextAllowedTicks;
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(AdbClient));
    }
}
