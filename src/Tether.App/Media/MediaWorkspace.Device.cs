namespace Tether.App.Media;

using System.Globalization;
using System.IO;
using System.Windows.Threading;
using Tether.Core.Media;
using Tether.Core.Media.Adb;
using Tether.Core.Network;

/// <summary>
/// The tablet device link side of the workspace: installing the companion app,
/// opening the screen or sound on the tablet, and driving <see cref="AdbService.Link"/>.
/// </summary>
public sealed partial class MediaWorkspace
{
    /// <summary>How long the machine's network list is reused before it is read again.</summary>
    private static readonly TimeSpan AddressCacheAge = TimeSpan.FromSeconds(10);

    private bool _linkSubscribed;

    /// <summary>
    /// Learns the tablet address from the connection it makes for the stream,
    /// so the device link needs no typed address and wakes up automatically.
    /// </summary>
    private void OnTabletAddressSeen(string address)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_disposed || string.IsNullOrWhiteSpace(address)) return;

            string previous = _options.DeviceHost;
            if (string.Equals(previous, address, StringComparison.Ordinal)) return;

            _options.DeviceHost = address;
            _options.DevicePort = _options.DevicePort is >= 1 and <= 65535 ? _options.DevicePort : 5555;
            try
            {
                _store.Save(_options);
            }
            catch (Exception ex)
            {
                App.Log("Could not save the tablet address: " + ex.Message);
            }
            _adb.Host = address;
            _adb.Port = _options.DevicePort;

            string typed = _deviceHostBox.Text.Trim();
            if (typed.Length == 0 || string.Equals(typed, previous, StringComparison.Ordinal))
            {
                _deviceHostBox.Text = address;
            }

            _deviceStatus.Text = "The tablet was found on the network at " + address + ".";
            StartOrRestartLink();
        });
    }

    /// <summary>
    /// Puts the Tether app on the tablet over the device link, so the tablet
    /// asks to allow this computer only once.
    /// </summary>
    private async Task InstallTabletAppAsync()
    {
        string apk = TabletAppPath();
        if (apk.Length == 0)
        {
            Feedback("The tablet app is not built yet - run tools\\build-tablet-app.ps1.");
            return;
        }

        if (_adb.Link.State == TabletLinkState.WaitingForApproval)
        {
            Feedback("Tap Allow on the tablet first, then try again.");
            return;
        }

        Feedback("Installing the app on the tablet...");
        bool installed = await _adb.InstallAsync(apk, WorkToken).ConfigureAwait(true);
        Feedback(installed
            ? "The app is on the tablet."
            : "The tablet did not take the app: " + (_adb.LastError ?? "unknown reason"));
    }

    /// <summary>The path of the tablet app: next to the program or in the repository artifacts.</summary>
    private static string TabletAppPath()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "tether-tablet.apk");
        if (File.Exists(beside)) return beside;

        string root = FindRepositoryRoot();
        if (root.Length > 0)
        {
            string inArtifacts = Path.Combine(root, "artifacts", "tether-tablet.apk");
            if (File.Exists(inArtifacts)) return inArtifacts;
        }

        return "";
    }

    /// <summary>Walks up from the program until the repository is found.</summary>
    private static string FindRepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Tether.slnx"))) return folder.FullName;
            folder = folder.Parent;
        }

        return "";
    }

    private Task OpenScreenOnTabletAsync() => OpenOnTabletAsync(StreamUrl(), "the screen");

    private Task OpenSoundOnTabletAsync()
    {
        string url = StreamUrl();
        return OpenOnTabletAsync(url.Length == 0 ? "" : url + "audio", "the sound");
    }

    /// <summary>Sends a link to the tablet and opens it in the Tether app there.</summary>
    private async Task OpenOnTabletAsync(string url, string name)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            Feedback("The link is not ready yet.");
            return;
        }

        if (string.IsNullOrWhiteSpace(_adb.Host))
        {
            Feedback("No tablet address yet. Open the Tether link on the tablet once, or type its address under Tablet address.");
            return;
        }

        if (_adb.Link.State == TabletLinkState.WaitingForApproval)
        {
            Feedback("Tap Allow on the tablet first, then try again.");
            return;
        }

        Feedback("Opening " + name + " on the tablet...");
        AdbResult result = await _adb.OpenUrlInTetherAppAsync(url, WorkToken).ConfigureAwait(true);
        Feedback(result.Ok
            ? name + " opened on the tablet."
            : "The tablet did not open " + name + ": " + (result.Output ?? _adb.LastError ?? "unknown reason"));
    }

    /// <summary>Saves the typed address and reconnects the single live link without opening a competing socket.</summary>
    private async Task RefreshDevicesAsync()
    {
        if (!TrySaveDeviceInputs(out string host, out int port)) return;

        _deviceStatus.Text = "Looking for the tablet...";
        TabletLinkState state = await ConnectAndWaitLinkAsync(host, port).ConfigureAwait(true);

        if (state == TabletLinkState.Ready)
        {
            string detail = string.IsNullOrWhiteSpace(_adb.Link.DeviceDescription)
                ? host + ":" + port.ToString(CultureInfo.InvariantCulture)
                : _adb.Link.DeviceDescription;
            _deviceStatus.Text = "Attached: " + detail;
            Feedback("Tablet found.");
        }
        else if (state == TabletLinkState.WaitingForApproval)
        {
            _deviceStatus.Text = "Tap Allow on the tablet and tick 'Always allow from this computer'.";
            Feedback("Tap Allow on the tablet.");
        }
        else if (state == TabletLinkState.ApprovalIgnored)
        {
            _deviceStatus.Text = "The tablet ignored the approval. Press 'Try again' when it is ready.";
            Feedback("The tablet ignored the approval.");
        }
        else
        {
            _deviceStatus.Text = "No tablet answered at " + host + ":" + port.ToString(CultureInfo.InvariantCulture)
                + ". Check the address and wireless debugging.";
            Feedback("The tablet did not answer.");
        }
    }

    /// <summary>Starts the live link on <see cref="AdbService.Link"/> for the saved or learned address.</summary>
    private void StartLink()
    {
        if (!_linkSubscribed)
        {
            _adb.Link.Changed += OnLinkChanged;
            _linkSubscribed = true;
        }

        ReadAddresses(force: true);
        string host = LinkHost();
        if (host.Length == 0) return;

        _ = _adb.Link.StartAsync(host, _options.DevicePort, WorkToken);
    }

    private void StartOrRestartLink()
    {
        if (!_linkSubscribed)
        {
            _adb.Link.Changed += OnLinkChanged;
            _linkSubscribed = true;
        }

        string host = LinkHost();
        if (host.Length == 0) return;

        _ = _adb.Link.StartAsync(host, _options.DevicePort, WorkToken);
    }

    /// <summary>Stops listening to link updates and tears down the background loop.</summary>
    private void StopLink()
    {
        if (_linkSubscribed)
        {
            _adb.Link.Changed -= OnLinkChanged;
            _linkSubscribed = false;
        }

        _ = StopLinkAsync(_adb.Link);
    }

    private static async Task StopLinkAsync(TabletLink link)
    {
        try { await link.StopAsync().ConfigureAwait(false); }
        catch (Exception) { /* the link is going away anyway */ }
    }

    private void OnLinkChanged(TabletLinkState state)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            UpdateStatus(force: true);
            if (state == TabletLinkState.WaitingForApproval)
            {
                CompletionNotification?.Invoke("The tablet is asking to allow this computer. Tick 'Always allow from this computer' and tap Allow, or it asks again.");
            }
            else if (state == TabletLinkState.ApprovalIgnored)
            {
                CompletionNotification?.Invoke("The tablet ignored the approval. Tether stopped asking; press 'Try again' when the tablet is ready.");
            }
        });
    }

    /// <summary>
    /// Starts the device link again after the tablet ignored the approval.
    /// Reads any edited host/port in the fields so the retry targets the latest address.
    /// </summary>
    private async Task RetryLinkAsync()
    {
        string typedHost = _deviceHostBox.Text.Trim();
        if (typedHost.Length > 0)
        {
            if (!TrySaveDeviceInputs(out string host, out int port)) return;
            _deviceStatus.Text = "Looking for the tablet...";
            await _adb.Link.StartAsync(host, port, WorkToken).ConfigureAwait(true);
            Feedback("Looking for the tablet again.");
            return;
        }

        string fallback = LinkHost();
        if (fallback.Length == 0)
        {
            Feedback("Type the tablet address first, or open the stream link on the tablet.");
            return;
        }

        _deviceStatus.Text = "Looking for the tablet...";
        await RestartLinkAsync().ConfigureAwait(true);
        Feedback("Looking for the tablet again.");
    }

    /// <summary>Points the live link at the address that is saved right now.</summary>
    private async Task RestartLinkAsync()
    {
        string host = LinkHost();
        if (host.Length == 0) return;

        if (!_linkSubscribed)
        {
            _adb.Link.Changed += OnLinkChanged;
            _linkSubscribed = true;
        }

        await _adb.Link.StartAsync(host, _options.DevicePort, WorkToken).ConfigureAwait(true);
    }

    private bool TrySaveDeviceInputs(out string host, out int port)
    {
        host = _deviceHostBox.Text.Trim();
        string portText = _devicePortBox.Text.Trim();

        if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
        {
            Feedback("The device port must be a number between 1 and 65535.");
            return false;
        }

        if (host.Length == 0)
        {
            Feedback("Type the tablet address from Settings > Wireless debugging.");
            return false;
        }

        _options.DeviceHost = host;
        _options.DevicePort = port;
        _store.Save(_options);
        _adb.Host = host;
        _adb.Port = port;
        return true;
    }

    private async Task<TabletLinkState> ConnectAndWaitLinkAsync(string host, int port)
    {
        if (!_linkSubscribed)
        {
            _adb.Link.Changed += OnLinkChanged;
            _linkSubscribed = true;
        }

        var settled = new TaskCompletionSource<TabletLinkState>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(TabletLinkState state)
        {
            if (state is TabletLinkState.Ready
                or TabletLinkState.WaitingForApproval
                or TabletLinkState.ApprovalIgnored
                or TabletLinkState.Unreachable)
            {
                settled.TrySetResult(state);
            }
        }

        _adb.Link.Changed += OnChanged;
        try
        {
            await _adb.Link.StartAsync(host, port, WorkToken).ConfigureAwait(true);
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(WorkToken);
            budget.CancelAfter(AdbBudget);

            Task completed = await Task.WhenAny(settled.Task, Task.Delay(Timeout.Infinite, budget.Token)).ConfigureAwait(true);
            return completed == settled.Task ? await settled.Task.ConfigureAwait(true) : _adb.Link.State;
        }
        finally
        {
            _adb.Link.Changed -= OnChanged;
        }
    }

    /// <summary>The address the live link talks to.</summary>
    private string LinkHost()
    {
        ReadAddresses();
        if (_options.DeviceHost.Length > 0) return _options.DeviceHost;
        if (_options.WifiTabletAddress.Length > 0) return _options.WifiTabletAddress;
        return _cableAddress ?? "";
    }

    private void ReadAddresses(bool force = false)
    {
        if (!force && DateTime.UtcNow - _addressesReadAtUtc < AddressCacheAge) return;
        _cableAddress = LocalOnly.CableAddress();
        _addressesReadAtUtc = DateTime.UtcNow;
    }
}
