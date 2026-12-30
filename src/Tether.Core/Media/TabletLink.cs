using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tether.Core.Media.Adb;
using Tether.Core.Network;

namespace Tether.Core.Media;

/// <summary>
/// What the link to the tablet is doing right now.
/// </summary>
public enum TabletLinkState
{
    /// <summary>The link is not running.</summary>
    Idle,

    /// <summary>The link is trying to reach the tablet.</summary>
    Connecting,

    /// <summary>
    /// The tablet asks the person to allow this computer. The handshake stays
    /// open, so the tablet is picked up the moment "Allow" is tapped.
    /// </summary>
    WaitingForApproval,

    /// <summary>The tablet answered and the link is up.</summary>
    Ready,

    /// <summary>Nothing answered at the address.</summary>
    Unreachable,

    /// <summary>
    /// The tablet ignored the approval prompts. The link stopped asking, so the
    /// tablet is not disturbed again until the app starts the link once more.
    /// </summary>
    ApprovalIgnored
}

/// <summary>
/// The timings of the <see cref="TabletLink"/>. The defaults fit a real
/// tablet; a test shortens them so the checks stay fast.
/// </summary>
public sealed class TabletLinkOptions
{
    /// <summary>How long the link waits for the answer of the tablet.</summary>
    public TimeSpan ProbeTimeout { get; set; } = TabletLink.DefaultProbeTimeout;

    /// <summary>The wait after the first failed attempt.</summary>
    public TimeSpan BackoffBase { get; set; } = TabletLink.DefaultBackoffBase;

    /// <summary>The longest wait between two attempts.</summary>
    public TimeSpan BackoffCap { get; set; } = TabletLink.DefaultBackoffCap;

    /// <summary>How long the link waits before it looks at the tablet again.</summary>
    public TimeSpan ReadyRecheck { get; set; } = TabletLink.DefaultReadyRecheck;

    /// <summary>
    /// How long the link waits before it opens the next single connection while
    /// no approval prompt is pending.
    /// </summary>
    public TimeSpan ApprovalRecheck { get; set; } = TabletLink.DefaultApprovalRecheck;

    /// <summary>The first wait after an ignored approval prompt.</summary>
    public TimeSpan ApprovalBackoff { get; set; } = TabletLink.DefaultApprovalBackoff;

    /// <summary>The longest wait between two approval prompts.</summary>
    public TimeSpan ApprovalBackoffCap { get; set; } = TabletLink.DefaultApprovalBackoffCap;

    /// <summary>
    /// How many approval prompts the link puts on the tablet before it stops
    /// asking. Zero (the default) never stops: the link keeps asking with a
    /// growing wait, so the tablet is picked up again without anyone pressing
    /// a button when the person finally taps Allow.
    /// </summary>
    public int ApprovalGiveUpAfter { get; set; } = TabletLink.DefaultApprovalGiveUpAfter;

    /// <summary>
    /// Waits for the given time. A test hands in a fake clock here, so the
    /// backoff can be checked without waiting for it.
    /// </summary>
    public Func<TimeSpan, CancellationToken, Task>? Delay { get; set; }
}

/// <summary>
/// The live link to the tablet: it keeps trying to reach the device and tells
/// the app what is happening.
/// </summary>
/// <remarks>
/// <para>
/// The link is the difference between "the tablet is not there" and "the tablet
/// is there and waits for you". A background loop connects to the device, gives
/// up when nothing answers and comes back with a backoff that grows (2 s, 4 s,
/// 8 s, 16 s and 30 s at most). Nothing has to be restarted and no button has
/// to be pressed: the tablet is picked up the moment it answers, even when the
/// answer only comes after the person tapped "Allow" on the tablet.
/// </para>
/// <para>
/// The state says what the app has to show:
/// </para>
/// <list type="bullet">
/// <item><description>
/// <see cref="TabletLinkState.WaitingForApproval"/> - the tablet asks to allow
/// this computer; <see cref="Detail"/> tells the person to tap Allow on it.
/// </description></item>
/// <item><description>
/// <see cref="TabletLinkState.Unreachable"/> - nothing answered at the address;
/// <see cref="Detail"/> names the address and the port to check.
/// </description></item>
/// <item><description>
/// <see cref="TabletLinkState.Ready"/> - the tablet answered and
/// <see cref="DeviceDescription"/> says what it is.
/// </description></item>
/// </list>
/// <para>
/// The link never throws and never blocks the thread it is called from. Exactly
/// one connection is open at a time: while the tablet shows the Allow prompt
/// that connection stays open, and no second one can replace the prompt.
/// </para>
/// </remarks>
public sealed class TabletLink : IDisposable
{
    /// <summary>The wait after the first failed attempt.</summary>
    public static readonly TimeSpan DefaultBackoffBase = TimeSpan.FromSeconds(2);

    /// <summary>The longest wait between two attempts.</summary>
    public static readonly TimeSpan DefaultBackoffCap = TimeSpan.FromSeconds(30);

    /// <summary>How long the link waits before it looks at the tablet again.</summary>
    public static readonly TimeSpan DefaultReadyRecheck = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long the link waits before it opens the next single connection after
    /// an approval prompt closed without an answer.
    /// </summary>
    public static readonly TimeSpan DefaultApprovalRecheck = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The first wait after an ignored approval prompt. Each further ignored
    /// prompt doubles the wait, so the tablet is not asked again and again.
    /// </summary>
    public static readonly TimeSpan DefaultApprovalBackoff = TimeSpan.FromSeconds(30);

    /// <summary>The longest wait between two approval prompts.</summary>
    public static readonly TimeSpan DefaultApprovalBackoffCap = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How many approval prompts the link puts on the tablet before it stops
    /// asking. Zero means never give up: a missed prompt only makes the next
    /// ask wait longer (30 seconds, doubling up to 10 minutes), so the link
    /// recovers on its own instead of waiting for a manual "Try again".
    /// </summary>
    public const int DefaultApprovalGiveUpAfter = 0;

    /// <summary>How long the link waits for the answer of the tablet.</summary>
    public static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The protocol version the host announces.</summary>
    private const uint ProtocolVersion = 0x01000000u;

    /// <summary>The largest payload the host accepts in one message.</summary>
    private const uint MaxPayload = 0x00100000u;

    /// <summary>The tablet asks the host to sign a challenge.</summary>
    private const uint AuthToken = 1;

    /// <summary>The host answers a challenge with a signature.</summary>
    private const uint AuthSignature = 2;

    /// <summary>The identity the host announces, including the shell v2 feature flag.</summary>
    private static readonly byte[] HostBanner = Encoding.ASCII.GetBytes("host::features=shell_v2\0");

    private readonly Func<string, int, AdbClient> _factory;
    private readonly TabletLinkOptions _options;
    private readonly object _gate = new();

    private CancellationTokenSource? _run;
    private Task? _loop;
    private TabletLinkState _state = TabletLinkState.Idle;
    private string? _detail;
    private string? _description;
    private DateTime? _connectedUtc;
    private bool _disposed;
    private AdbClient? _client;

    /// <summary>
    /// Creates the link. Nothing is connected yet - <see cref="StartAsync"/>
    /// does that.
    /// </summary>
    /// <param name="factory">
    /// Builds the client for one tablet. The link asks for a new client on
    /// every attempt, so a broken connection never poisons the next one. A
    /// test hands in a factory that points at a fake device.
    /// </param>
    /// <param name="options">The timings of the link; the defaults fit a real tablet.</param>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <c>null</c>.</exception>
    public TabletLink(Func<string, int, AdbClient> factory, TabletLinkOptions? options = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _options = options ?? new TabletLinkOptions();
    }

    /// <summary>What the link is doing right now.</summary>
    public TabletLinkState State
    {
        get
        {
            lock (_gate) return _state;
        }
    }

    /// <summary>
    /// The client of the live connection, or <c>null</c> when there is none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A tablet serves one adb connection at a time, so the link owns the only
    /// connection this app has. Everything that wants to talk to the tablet -
    /// the commands, the diagnostics - has to use this client instead of
    /// opening a second one: a second connection does not come through, and
    /// on a tablet that does not know this computer yet it puts a second
    /// "Allow USB debugging?" prompt on the screen.
    /// </para>
    /// </remarks>
    public AdbClient? Client => Volatile.Read(ref _client);

    /// <summary>
    /// A sentence the app can show. It is <c>null</c> while the link is idle.
    /// </summary>
    public string? Detail
    {
        get
        {
            lock (_gate) return _detail;
        }
    }

    /// <summary>
    /// What the tablet says about itself - model and Android version - once it
    /// answered. <c>null</c> while no tablet answered.
    /// </summary>
    public string? DeviceDescription
    {
        get
        {
            lock (_gate) return _description;
        }
    }

    /// <summary>
    /// The moment the tablet answered the last time. <c>null</c> while no
    /// tablet answered.
    /// </summary>
    public DateTime? ConnectedUtc
    {
        get
        {
            lock (_gate) return _connectedUtc;
        }
    }

    /// <summary>
    /// Raised when the state or the detail changed. The event runs on the
    /// background thread of the link, so an app that draws has to hand the work
    /// over to its own thread.
    /// </summary>
    public event Action<TabletLinkState>? Changed;

    /// <summary>
    /// Starts the link. A background loop connects to the tablet and keeps
    /// trying until the link is stopped; the call returns at once and never
    /// throws.
    /// </summary>
    /// <param name="host">The address of the tablet, for example <c>192.168.1.42</c>.</param>
    /// <param name="port">The port the tablet listens on, 5555 by default.</param>
    /// <param name="token">Stops the link when it is cancelled.</param>
    public async Task StartAsync(string host, int port, CancellationToken token = default)
    {
        try
        {
            if (_disposed) return;
            if (string.IsNullOrWhiteSpace(host))
            {
                SetState(TabletLinkState.Unreachable, "No tablet address is configured.");
                return;
            }

            // A link that already runs is stopped first, so the tablet can move
            // to another address without a restart of the app.
            await StopAsync().ConfigureAwait(false);

            CancellationTokenSource run;
            Task loop;
            lock (_gate)
            {
                if (_disposed) return;
                run = CancellationTokenSource.CreateLinkedTokenSource(token);
                _run = run;
                loop = Task.Run(() => RunAsync(host.Trim(), port, run.Token));
                _loop = loop;
            }

            // The loop is not awaited by anybody: its answer arrives through
            // the state. Observing it keeps a dying loop from being reported as
            // an unhandled error long after the fact.
            _ = loop.ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            SetState(TabletLinkState.Unreachable, "The tablet link did not start: " + ex.Message);
        }
    }

    /// <summary>
    /// Stops the link: the retries end and the state goes back to
    /// <see cref="TabletLinkState.Idle"/>. The call never throws.
    /// </summary>
    public async Task StopAsync()
    {
        CancellationTokenSource? run;
        Task? loop;
        lock (_gate)
        {
            run = _run;
            loop = _loop;
            _run = null;
            _loop = null;
        }

        if (run is not null)
        {
            try { run.Cancel(); }
            catch (ObjectDisposedException)
            {
                // The link was already closed.
            }
        }

        if (loop is not null)
        {
            try { await loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                // The loop ends on its own; the page does not wait for it.
            }
            catch (Exception)
            {
                // The loop reports through the state.
            }
        }

        try { run?.Dispose(); }
        catch (ObjectDisposedException)
        {
            // Already gone.
        }

        // The live connection goes with the link.
        AdbClient? client = Interlocked.Exchange(ref _client, null);
        if (client is not null) await DisposeClientAsync(client).ConfigureAwait(false);

        SetState(TabletLinkState.Idle, null);
    }

    /// <summary>
    /// Stops the link and releases everything it owns. The call never throws
    /// and never waits for the background loop.
    /// </summary>
    public void Dispose()
    {
        CancellationTokenSource? run;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            run = _run;
            _run = null;
            _loop = null;
        }

        if (run is not null)
        {
            try { run.Cancel(); }
            catch (ObjectDisposedException)
            {
                // Already gone.
            }

            try { run.Dispose(); }
            catch (ObjectDisposedException)
            {
                // Already gone.
            }
        }

        AdbClient? client = Interlocked.Exchange(ref _client, null);
        if (client is not null) _ = DisposeClientAsync(client);

        Changed = null;
    }

    /// <summary>
    /// The loop of the link. It never dies: a tablet that misbehaves is only a
    /// failed attempt.
    /// </summary>
    private async Task RunAsync(string host, int port, CancellationToken token)
    {
        var failures = 0;
        var ignoredApprovals = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (State == TabletLinkState.Ready)
                {
                    ignoredApprovals = 0;
                    await RecheckAsync(host, port, token).ConfigureAwait(false);
                    continue;
                }

                if (State == TabletLinkState.WaitingForApproval)
                {
                    // The prompt of the previous connection was closed with it.
                    // Every ignored prompt makes the next one wait longer, so a
                    // tablet nobody is holding is not asked again every minute.
                    await DelayAsync(ApprovalWaitFor(ignoredApprovals), token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) return;
                    SetState(TabletLinkState.Connecting, ConnectingDetail(host, port));
                }

                AttemptResult result = await RunAttemptAsync(host, port, token).ConfigureAwait(false);
                if (result == AttemptResult.Ready)
                {
                    failures = 0;
                    ignoredApprovals = 0;
                    continue;
                }

                if (result == AttemptResult.WaitingForApproval)
                {
                    failures = 0;
                    if (ignoredApprovals < 30) ignoredApprovals++;
                    if (_options.ApprovalGiveUpAfter > 0 && ignoredApprovals >= _options.ApprovalGiveUpAfter)
                    {
                        // Only an explicit limit on prompts stops the link here.
                        // With the default of zero the loop below keeps waiting
                        // with a growing backoff and asks again on its own.
                        SetState(TabletLinkState.ApprovalIgnored, ApprovalIgnoredDetail(host, port));
                        return;
                    }
                    continue;
                }

                failures++;
                await DelayAsync(BackoffFor(failures), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                // A failed attempt is not the end of the link: the tablet may
                // come back at any moment.
                try
                {
                    failures++;
                    await DelayAsync(BackoffFor(failures), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Looks at the tablet again without waking it up: the probe only asks
    /// whether the device still answers, no command is sent to it.
    /// </summary>
    /// <remarks>
    /// While the connection lives there is nothing to ask. A tablet serves one
    /// adb connection at a time, and a second connection to a tablet that does
    /// not know this computer yet would bring up the approval request all over
    /// again - so the live connection is left alone.
    /// </remarks>
    private async Task RecheckAsync(string host, int port, CancellationToken token)
    {
        await DelayAsync(_options.ReadyRecheck, token).ConfigureAwait(false);
        if (token.IsCancellationRequested) return;

        AdbClient? live = Client;
        if (live is not null && live.IsConnected) return;

        ProbeOutcome outcome = await ProbeAsync(host, port, token).ConfigureAwait(false);
        switch (outcome)
        {
            case ProbeOutcome.Trusted:
                // The tablet is still there.
                break;
            case ProbeOutcome.AsksForApproval:
                SetState(TabletLinkState.WaitingForApproval, ApprovalDetail(host, port));
                break;
            default:
                SetState(TabletLinkState.Unreachable, UnreachableDetail(host, port));
                break;
        }
    }

    /// <summary>
    /// One attempt to reach the tablet: it connects, asks the tablet to
    /// describe itself and reports what happened.
    /// </summary>
    private async Task<AttemptResult> RunAttemptAsync(string host, int port, CancellationToken token)
    {
        AdbClient? client = null;
        try
        {
            SetState(TabletLinkState.Connecting, ConnectingDetail(host, port));

            try
            {
                client = _factory(host, port);
            }
            catch (Exception ex)
            {
                SetState(TabletLinkState.Unreachable, UnreachableDetail(host, port) + " (" + ex.Message + ")");
                return AttemptResult.Unreachable;
            }

            if (client is null)
            {
                SetState(TabletLinkState.Unreachable, UnreachableDetail(host, port));
                return AttemptResult.Unreachable;
            }

            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task<bool> connect = ConnectAsync(client, attempt.Token);

            // One connection, one prompt. The same socket is watched for the
            // moment the tablet is asked to allow this computer, so no second
            // connection ever puts a second prompt next to the first.
            long deadline = Environment.TickCount64 + (long)_options.ProbeTimeout.TotalMilliseconds;
            while (!connect.IsCompleted && !client.WaitingForApproval &&
                   Environment.TickCount64 < deadline)
            {
                await Task.Delay(25, token).ConfigureAwait(false);
            }

            if (token.IsCancellationRequested) return AttemptResult.Unreachable;

            if (!connect.IsCompleted && !client.WaitingForApproval)
            {
                // Nothing answered: give the attempt up instead of knocking on
                // a tablet that is switched off.
                attempt.Cancel();
                await connect.ConfigureAwait(false);
                SetState(TabletLinkState.Unreachable, UnreachableDetail(host, port));
                return AttemptResult.Unreachable;
            }

            bool asked = client.WaitingForApproval;
            if (asked && !connect.IsCompleted)
            {
                // The handshake stays open: the tap on the tablet completes this
                // same connection.
                SetState(TabletLinkState.WaitingForApproval, ApprovalDetail(host, port));
            }

            bool connected = await connect.ConfigureAwait(false);
            if (!connected)
            {
                if (token.IsCancellationRequested) return AttemptResult.Unreachable;

                if (asked)
                {
                    SetState(TabletLinkState.WaitingForApproval, ApprovalDetail(host, port));
                    return AttemptResult.WaitingForApproval;
                }

                SetState(TabletLinkState.Unreachable, UnreachableDetail(host, port));
                return AttemptResult.Unreachable;
            }

            string description = await DescribeAsync(client, attempt.Token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return AttemptResult.Unreachable;

            // The tablet serves one connection at a time, so the live one is
            // kept and handed out to the rest of the app.
            KeepClient(client);

            if (string.IsNullOrWhiteSpace(description))
            {
                SetState(TabletLinkState.Ready, "The tablet answered, but it did not describe itself.", connected: true);
                return AttemptResult.Ready;
            }

            SetState(TabletLinkState.Ready, "Connected to " + description + ".", description, connected: true);
            return AttemptResult.Ready;
        }
        catch (OperationCanceledException)
        {
            return AttemptResult.Unreachable;
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                SetState(TabletLinkState.Unreachable, UnreachableDetail(host, port) + " (" + ex.Message + ")");

            return AttemptResult.Unreachable;
        }
        finally
        {
            // The socket is released: the link keeps no connection open for
            // nothing. The live connection is the exception - it stays, because
            // the tablet serves one connection at a time and the rest of the
            // app needs it.
            if (!ReferenceEquals(Volatile.Read(ref _client), client))
                await DisposeClientAsync(client).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Keeps the live connection and hands out the old one, if there was one.
    /// </summary>
    /// <param name="client">The client of the connection that is now live.</param>
    private void KeepClient(AdbClient client)
    {
        AdbClient? previous = Interlocked.Exchange(ref _client, client);
        if (previous is not null && !ReferenceEquals(previous, client))
            _ = DisposeClientAsync(previous);
    }

    /// <summary>
    /// Asks the tablet whether it is there and whether it knows this computer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The probe is a short conversation on a socket of its own: the host says
    /// hello, the tablet answers with a challenge and the host signs it. A
    /// tablet that knows the key says hello back, a tablet that does not know
    /// it asks again - and that is the tablet that shows the prompt, so the
    /// person knows what to do.
    /// </para>
    /// <para>
    /// The probe never hands over the public key, so it never makes the tablet
    /// ask a second time.
    /// </para>
    /// </remarks>
    private async Task<ProbeOutcome> ProbeAsync(string host, int port, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(_options.ProbeTimeout);
            using var socket = new TcpClient();
            await socket.SafeConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            socket.NoDelay = true;
            NetworkStream stream = socket.GetStream();

            byte[] hello = new AdbMessage(AdbCommand.Cnxn, ProtocolVersion, MaxPayload, HostBanner).Encode();
            await stream.WriteAsync(hello, timeout.Token).ConfigureAwait(false);

            AdbMessage? first = await ReadMessageAsync(stream, timeout.Token).ConfigureAwait(false);
            if (first is null) return ProbeOutcome.Silent;
            if (first.Value.Command == AdbCommand.Cnxn) return ProbeOutcome.Trusted;
            if (first.Value.Command != AdbCommand.Auth) return ProbeOutcome.Silent;

            // The tablet wants to know who we are. A tablet that asks for the
            // public key right away does not know this computer either.
            if (first.Value.Arg0 != AuthToken) return ProbeOutcome.AsksForApproval;

            byte[]? signature = SignChallenge(first.Value.Payload);
            if (signature is null) return ProbeOutcome.AsksForApproval;

            byte[] answer = new AdbMessage(AdbCommand.Auth, AuthSignature, 0, signature).Encode();
            await stream.WriteAsync(answer, timeout.Token).ConfigureAwait(false);

            AdbMessage? second = await ReadMessageAsync(stream, timeout.Token).ConfigureAwait(false);
            if (second is null) return ProbeOutcome.Silent;

            return second.Value.Command == AdbCommand.Cnxn ? ProbeOutcome.Trusted : ProbeOutcome.AsksForApproval;
        }
        catch (OperationCanceledException)
        {
            return ProbeOutcome.Silent;
        }
        catch (SocketException)
        {
            return ProbeOutcome.Silent;
        }
        catch (IOException)
        {
            return ProbeOutcome.Silent;
        }
        catch (Exception)
        {
            // The probe is only a hint. An unexpected error says nothing about
            // the approval, so it must not put the person in front of a prompt
            // that will never come.
            return ProbeOutcome.Silent;
        }
    }

    /// <summary>
    /// Signs the challenge of the tablet with the key this computer uses for
    /// the connection.
    /// </summary>
    /// <param name="challenge">The bytes the tablet sent.</param>
    /// <returns>The signature, or <c>null</c> when no key could be used.</returns>
    private static byte[]? SignChallenge(byte[] challenge)
    {
        AdbKey? key = null;
        try
        {
            key = AdbKey.LoadDefault();
            return key.SignToken(challenge);
        }
        catch (Exception)
        {
            // Without a key the tablet cannot tell whether it knows this
            // computer, so the person is asked to allow it.
            return null;
        }
        finally
        {
            key?.Dispose();
        }
    }

    /// <summary>
    /// Reads one message of the tablet. Returns <c>null</c> when the tablet
    /// closed the connection or sent something broken.
    /// </summary>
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

    /// <summary>Fills the buffer completely.</summary>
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

    /// <summary>Connects the client and reports whether it worked.</summary>
    private static async Task<bool> ConnectAsync(AdbClient client, CancellationToken token)
    {
        try
        {
            await client.ConnectAsync(token).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            // A tablet that is not there is not an error of the link.
            return false;
        }
    }

    /// <summary>Reads what the tablet says about itself.</summary>
    private static async Task<string> DescribeAsync(AdbClient client, CancellationToken token)
    {
        try
        {
            return await client.DescribeAsync(token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>Closes a client without letting it throw on the way out.</summary>
    private static async Task DisposeClientAsync(AdbClient? client)
    {
        if (client is null) return;
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The socket is going away anyway.
        }
    }

    /// <summary>Waits for the given time, through the clock of the options.</summary>
    private Task DelayAsync(TimeSpan delay, CancellationToken token)
    {
        Func<TimeSpan, CancellationToken, Task>? custom = _options.Delay;
        if (custom is null) return Task.Delay(delay, token);

        try
        {
            return custom(delay, token) ?? Task.Delay(delay, token);
        }
        catch (OperationCanceledException)
        {
            return Task.FromCanceled(token);
        }
        catch (Exception)
        {
            return Task.Delay(delay, token);
        }
    }

    /// <summary>
    /// How long the link waits before the next attempt. The wait grows with
    /// every failed attempt and never grows beyond the cap.
    /// </summary>
    private TimeSpan BackoffFor(int failures)
    {
        int exponent = Math.Clamp(failures - 1, 0, 16);
        var wait = TimeSpan.FromTicks(_options.BackoffBase.Ticks * (1L << exponent));
        return wait > _options.BackoffCap ? _options.BackoffCap : wait;
    }

    /// <summary>
    /// How long the link waits before it puts the approval prompt on the tablet
    /// again. The wait doubles with every ignored prompt and never grows beyond
    /// the cap.
    /// </summary>
    private TimeSpan ApprovalWaitFor(int ignoredApprovals)
    {
        if (ignoredApprovals <= 0) return _options.ApprovalRecheck;

        int exponent = Math.Clamp(ignoredApprovals - 1, 0, 16);
        var wait = TimeSpan.FromTicks(_options.ApprovalBackoff.Ticks * (1L << exponent));
        return wait > _options.ApprovalBackoffCap ? _options.ApprovalBackoffCap : wait;
    }

    /// <summary>
    /// Writes the state and tells the app about it. A listener that throws
    /// must not take the link down.
    /// </summary>
    private void SetState(TabletLinkState state, string? detail, string? description = null, bool connected = false)
    {
        Action<TabletLinkState>? handler = null;
        lock (_gate)
        {
            if (_disposed) return;

            bool changed = _state != state || !string.Equals(_detail, detail, StringComparison.Ordinal);
            _state = state;
            _detail = detail;
            if (description is not null) _description = description;
            if (connected) _connectedUtc = DateTime.UtcNow;
            if (changed) handler = Changed;
        }

        if (handler is null) return;

        try { handler(state); }
        catch (Exception)
        {
            // A broken listener must not take the link down.
        }
    }

    /// <summary>The sentence that tells the app the link is on its way.</summary>
    private static string ConnectingDetail(string host, int port) =>
        "Connecting to " + Address(host, port) + "...";

    /// <summary>The sentence that tells the person what to do on the tablet.</summary>
    private static string ApprovalDetail(string host, int port) =>
        "The tablet at " + Address(host, port) + " is asking to allow this computer - wake it up, tick " +
        "'Always allow from this computer' and tap Allow on it.";

    /// <summary>The sentence that says the prompt was missed and how to ask again.</summary>
    private static string ApprovalIgnoredDetail(string host, int port) =>
        "The tablet at " + Address(host, port) + " ignored the approval. Tether stopped asking; " +
        "press 'Try again' when the tablet is ready.";

    /// <summary>The sentence that names the address and the port to check.</summary>
    private static string UnreachableDetail(string host, int port) =>
        "Could not reach " + Address(host, port) + ". Check the address and the port.";

    /// <summary>Writes the address of the tablet the way a person reads it.</summary>
    private static string Address(string host, int port) =>
        host.Contains(':') ? "[" + host + "]:" + port : host + ":" + port;

    /// <summary>What one attempt to reach the tablet ended with.</summary>
    private enum AttemptResult
    {
        /// <summary>The tablet answered.</summary>
        Ready,

        /// <summary>The tablet waits for the person to allow this computer.</summary>
        WaitingForApproval,

        /// <summary>Nothing answered.</summary>
        Unreachable
    }

    /// <summary>What the probe found out about the tablet.</summary>
    private enum ProbeOutcome
    {
        /// <summary>Nothing answered.</summary>
        Silent,

        /// <summary>The tablet asks the person to allow this computer.</summary>
        AsksForApproval,

        /// <summary>The tablet knows this computer.</summary>
        Trusted
    }
}
