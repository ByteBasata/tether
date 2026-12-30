using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Tether.Core.Media;

/// <summary>
/// Describes what a Windows Firewall operation did. The result is always
/// returned - the firewall work never throws at the caller.
/// </summary>
/// <param name="Success">True when the firewall ended up in the requested state.</param>
/// <param name="Message">A short, human readable explanation of what happened.</param>
/// <param name="RuleNames">The names of the firewall rules the operation manages.</param>
public sealed record MediaFirewallResult(bool Success, string Message, IReadOnlyList<string> RuleNames);

/// <summary>
/// Keeps the Windows Firewall rules of the media stack in shape: the one HTTP
/// port that serves the screen, the sound and the tablet app, the ADB port of
/// the device link, the discovery port, and the outbound rule that keeps the
/// app off the internet.
/// </summary>
/// <remarks>
/// <para>
/// The inbound rules name the port and the program's current Private and
/// Domain profiles, never Public: a PC sitting on a café or airport Wi-Fi
/// does not open Tether to strangers on the same subnet. The outbound block
/// still covers every profile so the program never reaches the internet.
/// </para>
/// <para>
/// Everything here is best effort. When the process is not elevated the caller
/// gets a result that explains what the user has to do instead of an exception.
/// </para>
/// </remarks>
public static class MediaFirewall
{
    /// <summary>The TCP port of the one media server: screen, sound and app download.</summary>
    public const int DefaultScreenPort = 8099;

    /// <summary>The default TCP port of the ADB device link.</summary>
    public const int DefaultDevicePort = 5555;

    private const int NetFwActionBlock = 0;
    private const int NetFwActionAllow = 1;
    private const int NetFwIpProtocolAny = 256;
    private const int NetFwIpProtocolTcp = 6;
    private const int NetFwIpProtocolUdp = 17;
    private const int NetFwDirectionInbound = 1;
    private const int NetFwDirectionOutbound = 2;
    private const int NetFwProfileDomain = 1;
    private const int NetFwProfilePrivate = 2;
    private const int NetFwProfilePublic = 4;
    private const int NetFwProfilePrivateDomain = NetFwProfileDomain | NetFwProfilePrivate;
    private const int NetFwProfileAll = NetFwProfileDomain | NetFwProfilePrivate | NetFwProfilePublic;
    private const uint ErrorFileNotFound = 0x80070002;

    private static readonly Guid NetFwPolicy2Clsid = new("e2b3c97f-6ae1-41ac-817a-f6f92166d7dd");
    private static readonly Guid NetFwRuleClsid = new("2c5bc43e-3369-4c33-ab0c-be9469677af4");
    private static readonly Guid NetFwRule2InterfaceId = new("98325047-c671-4174-8d81-defcd3f03186");

    private static readonly Lazy<bool> Elevation = new(DetectElevation, LazyThreadSafetyMode.ExecutionAndPublication);

    private const string NotElevatedMessage =
        "The Windows Firewall rules could not be updated because Tether is not running as administrator. " +
        "Tether asks Windows for administrator rights when it starts, so allowing that prompt is enough: " +
        "it opens the stream and the device link, and keeps Tether on the local network only.";

    /// <summary>
    /// Shown when Windows has at least one connected network marked Public.
    /// The rules deliberately stay on Private/Domain networks; the person has
    /// to mark a trusted home network as Private for the tablet to reach Tether.
    /// </summary>
    public const string PublicProfileWarning =
        "Windows marks a connected network as Public. Tether's firewall rules open Private and Domain " +
        "networks only, so a tablet on that Public network cannot reach this PC. If you trust the " +
        "network, switch it to Private in Windows Settings.";

    /// <summary>True when the current process may change Windows Firewall rules.</summary>
    public static bool IsElevated => Elevation.Value;

    /// <summary>
    /// Reports whether Windows currently has a Public network profile active.
    /// Only a read of the firewall policy is made; the call never throws.
    /// </summary>
    public static bool IsPublicProfileActive()
    {
        if (!OperatingSystem.IsWindows()) return false;
        object? policy = null;
        try
        {
            policy = CreatePolicy();
            return Get(policy, "CurrentProfileTypes") is int profiles && (profiles & NetFwProfilePublic) != 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(policy);
        }
    }

    /// <summary>The firewall rule that opens the one media stream port.</summary>
    /// <param name="port">The TCP port the media server listens on.</param>
    /// <returns>The stable rule name, for example "Tether stream (TCP 8099)".</returns>
    public static string ScreenRuleName(int port = DefaultScreenPort) => $"Tether stream (TCP {port})";

    /// <summary>The firewall rule that opens the ADB device link.</summary>
    /// <param name="port">The TCP port the ADB client connects to.</param>
    /// <returns>The stable rule name, for example "Tether device link (TCP 5555)".</returns>
    public static string DeviceRuleName(int port = DefaultDevicePort) => $"Tether device link (TCP {port})";

    /// <summary>The firewall rule that lets the tablet find this PC on the local network.</summary>
    /// <param name="port">The UDP port the discovery question arrives on.</param>
    /// <returns>The stable rule name, for example "Tether discovery (UDP 8097)".</returns>
    public static string DiscoveryRuleName(int port = MediaDiscovery.Port) => $"Tether discovery (UDP {port})";

    /// <summary>
    /// The firewall rule that keeps the running program off the internet while
    /// it keeps serving the local network. One rule per program file, so the
    /// app and the test host never share a rule.
    /// </summary>
    /// <param name="programPath">The program file; the current one by default.</param>
    /// <returns>The stable rule name, for example "Tether local only (no internet) (Tether.exe)".</returns>
    public static string InternetBlockRuleName(string? programPath = null)
    {
        var file = Path.GetFileName(programPath ?? Environment.ProcessPath);
        return string.IsNullOrWhiteSpace(file)
            ? "Tether local only (no internet)"
            : $"Tether local only (no internet) ({file})";
    }

    /// <summary>
    /// Reports whether every rule of the media stack is already in place, as
    /// far as a standard user may read the firewall. The call never throws.
    /// </summary>
    /// <param name="streamPort">The TCP port of the media server.</param>
    /// <param name="devicePort">The TCP port of the ADB device link.</param>
    /// <param name="token">Cancels the work.</param>
    /// <returns>True only when all rules exist and carry the expected values.</returns>
    public static async Task<bool> AreRulesCurrentAsync(
        int streamPort = DefaultScreenPort,
        int devicePort = DefaultDevicePort,
        CancellationToken token = default)
    {
        if (!IsValidPort(streamPort) || !IsValidPort(devicePort) || !OperatingSystem.IsWindows())
            return false;
        if (token.IsCancellationRequested) return false;

        try
        {
            return await Task.Run(() => RulesCurrentCore(BuildSpecs(streamPort, devicePort), token), token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static bool RulesCurrentCore(RuleSpec[] specs, CancellationToken token)
    {
        object? policy = null;
        object? rules = null;
        try
        {
            policy = CreatePolicy();
            rules = GetRuleCollection(policy);
            foreach (var spec in specs)
            {
                token.ThrowIfCancellationRequested();
                object? rule = null;
                try
                {
                    rule = FindRule(rules, spec.Name);
                    if (rule is null) return false;
                    if (Get(rule, "Direction") is not int direction || direction != spec.Direction) return false;
                    if (Get(rule, "Action") is not int action || action != spec.Action) return false;
                    if (Get(rule, "Profiles") is not int profiles || profiles != ProfilesFor(spec)) return false;
                    if (Get(rule, "Protocol") is not int protocol || protocol != spec.Protocol) return false;
                    if (spec.Port is int expectedPort)
                    {
                        string actualPort = (Get(rule, "LocalPorts") as string ?? string.Empty).Trim();
                        if (!string.Equals(actualPort, expectedPort.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                            return false;
                    }

                    // The rule name already carries the program file name, so a
                    // copy launched from another folder still matches the rule
                    // that protects that program instead of raising UAC again.
                    if (spec.Program is not null && !SameProgram(rule, spec.Program)) return false;

                    if (!string.Equals(
                            Normalize(Get(rule, "RemoteAddresses") as string),
                            Normalize(spec.RemoteAddresses),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                finally
                {
                    Release(rule);
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(rules);
            Release(policy);
        }
    }

    /// <summary>
    /// Makes sure all the rules the media stack needs exist: the three inbound
    /// ports and the outbound internet block.
    /// Running the call twice is harmless: an existing rule is updated.
    /// </summary>
    /// <param name="streamPort">The TCP port of the media server.</param>
    /// <param name="devicePort">The TCP port of the ADB device link.</param>
    /// <param name="token">Cancels the work.</param>
    /// <returns>What happened; the call never throws.</returns>
    public static Task<MediaFirewallResult> EnsureAsync(
        int streamPort = DefaultScreenPort,
        int devicePort = DefaultDevicePort,
        CancellationToken token = default) =>
        ChangeAsync(streamPort, devicePort, add: true, token);

    /// <summary>Removes the four rules <see cref="EnsureAsync"/> manages. Missing rules are skipped.</summary>
    /// <param name="streamPort">The TCP port of the media server.</param>
    /// <param name="devicePort">The TCP port of the ADB device link.</param>
    /// <param name="token">Cancels the work.</param>
    /// <returns>What happened; the call never throws.</returns>
    public static Task<MediaFirewallResult> RemoveAsync(
        int streamPort = DefaultScreenPort,
        int devicePort = DefaultDevicePort,
        CancellationToken token = default) =>
        ChangeAsync(streamPort, devicePort, add: false, token);

    private static async Task<MediaFirewallResult> ChangeAsync(
        int streamPort,
        int devicePort,
        bool add,
        CancellationToken token)
    {
        string action = add ? "update" : "cleanup";
        if (!IsValidPort(streamPort) || !IsValidPort(devicePort))
            return new MediaFirewallResult(false, "The firewall needs ports between 1 and 65535.", Array.Empty<string>());

        var specs = BuildSpecs(streamPort, devicePort);
        var names = specs.Select(spec => spec.Name).ToArray();

        if (token.IsCancellationRequested)
            return new MediaFirewallResult(false, $"The firewall {action} was cancelled before it started.", names);

        if (!OperatingSystem.IsWindows())
            return new MediaFirewallResult(false, "The Windows Firewall only exists on Windows; no rules were changed.", names);

        if (!IsElevated)
            return new MediaFirewallResult(false, NotElevatedMessage, names);

        try
        {
            return await Task.Run(() => add ? EnsureCore(specs, token) : RemoveCore(specs, token), token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new MediaFirewallResult(false, $"The firewall {action} was cancelled.", names);
        }
        catch (Exception ex)
        {
            return new MediaFirewallResult(false, FailureMessage(ex), names);
        }
    }

    private static MediaFirewallResult EnsureCore(RuleSpec[] specs, CancellationToken token)
    {
        var names = specs.Select(spec => spec.Name).ToArray();
        var problems = new List<string>();
        object? policy = null;
        object? rules = null;
        try
        {
            policy = CreatePolicy();
            rules = GetRuleCollection(policy);
            foreach (var spec in specs)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    ApplyRule(rules, spec, ProfilesFor(spec));
                }
                catch (Exception ex)
                {
                    problems.Add($"{spec.Name} ({DescribeException(ex)})");
                }
            }
        }
        catch (Exception ex)
        {
            problems.Add(DescribeException(ex));
        }
        finally
        {
            Release(rules);
            Release(policy);
        }

        if (problems.Count == 0)
        {
            return new MediaFirewallResult(
                true,
                "Windows Firewall allows the Tether stream and the device link, and keeps Tether off the internet.",
                names);
        }

        return new MediaFirewallResult(
            false,
            "The Windows Firewall rules could not be changed (" + string.Join("; ", problems) + "). " +
            "Windows may still ask you to allow Tether through the firewall the first time it listens.",
            names);
    }

    private static MediaFirewallResult RemoveCore(RuleSpec[] specs, CancellationToken token)
    {
        var names = specs.Select(spec => spec.Name).ToArray();
        var problems = new List<string>();
        object? policy = null;
        object? rules = null;
        try
        {
            policy = CreatePolicy();
            rules = GetRuleCollection(policy);
            foreach (var spec in specs)
            {
                token.ThrowIfCancellationRequested();
                try { RemoveRule(rules, spec.Name); }
                catch (Exception ex) { problems.Add($"{spec.Name} ({DescribeException(ex)})"); }
            }
        }
        catch (Exception ex)
        {
            problems.Add(DescribeException(ex));
        }
        finally
        {
            Release(rules);
            Release(policy);
        }

        return problems.Count == 0
            ? new MediaFirewallResult(true, "The Tether firewall rules are gone.", names)
            : new MediaFirewallResult(false, "The Windows Firewall rules could not be removed (" +
                                              string.Join("; ", problems) + ").", names);
    }

    private static bool IsValidPort(int port) => port is >= 1 and <= 65535;

    /// <summary>Inbound holes stay on Private/Domain networks; the outbound block covers every profile.</summary>
    private static int ProfilesFor(RuleSpec spec) =>
        spec.Direction == NetFwDirectionInbound ? NetFwProfilePrivateDomain : NetFwProfileAll;

    private static string Normalize(string? addresses) =>
        addresses is null ? string.Empty : addresses.Replace(" ", string.Empty, StringComparison.Ordinal);

    private static bool SameProgram(object rule, string expectedProgram)
    {
        string? actual = Get(rule, "ApplicationName") as string;
        if (string.IsNullOrWhiteSpace(actual)) return false;
        return string.Equals(
            Path.GetFileName(actual.Trim()),
            Path.GetFileName(expectedProgram.Trim()),
            StringComparison.OrdinalIgnoreCase);
    }

    private static RuleSpec[] BuildSpecs(int streamPort, int devicePort)
    {
        var specs = new List<RuleSpec>
        {
            new(
                ScreenRuleName(streamPort),
                "Tether: the one stream that carries the screen, the sound and the tablet app.",
                NetFwDirectionInbound,
                NetFwActionAllow,
                "LocalSubnet",
                NetFwIpProtocolTcp,
                streamPort,
                null),
            new(
                DeviceRuleName(devicePort),
                "Tether: the ADB link to the tablet.",
                NetFwDirectionInbound,
                NetFwActionAllow,
                "LocalSubnet",
                NetFwIpProtocolTcp,
                devicePort,
                null),
            new(
                DiscoveryRuleName(MediaDiscovery.Port),
                "Tether: lets the tablet find this PC on the local network.",
                NetFwDirectionInbound,
                NetFwActionAllow,
                "LocalSubnet",
                NetFwIpProtocolUdp,
                MediaDiscovery.Port,
                null),
        };

        // The program itself is kept off the internet. The rule names the
        // program, not a port, and the remote scope is the static public
        // ranges: the tablet and every local (RFC1918, loopback, link-local)
        // address stay reachable, the public internet does not.
        var program = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(program))
        {
            specs.Add(new RuleSpec(
                InternetBlockRuleName(program),
                "Tether: keeps this program off the internet; the tablet link stays on the local network.",
                NetFwDirectionOutbound,
                NetFwActionBlock,
                InternetOnlyRanges(),
                NetFwIpProtocolAny,
                null,
                program));
        }

        return specs.ToArray();
    }

    /// <summary>
    /// Public IPv4 ranges outside RFC1918, loopback and link-local. The outbound
    /// block rule always uses these static ranges, so it never blocks the local
    /// network and never becomes stale when an adapter or address changes.
    /// </summary>
    internal const string PublicOnlyFallbackRanges =
        "0.0.0.0-9.255.255.255," +
        "11.0.0.0-126.255.255.255," +
        "128.0.0.0-169.253.255.255," +
        "169.255.0.0-172.15.255.255," +
        "172.32.0.0-192.167.255.255," +
        "192.169.0.0-255.255.255.255";

    /// <summary>
    /// The IPv4 ranges the outbound block covers: every public address, while
    /// RFC1918, loopback and link-local networks stay reachable. The ranges are
    /// deliberately static so a changed adapter or DHCP lease never makes the
    /// existing firewall rule look stale and never brings back the UAC prompt.
    /// </summary>
    internal static string InternetOnlyRanges() => PublicOnlyFallbackRanges;

    internal static string ComplementRanges(List<(uint Start, uint End)> local)
    {
        if (local.Count == 0) return PublicOnlyFallbackRanges;

        local.Sort((left, right) => left.Start.CompareTo(right.Start));
        var merged = new List<(uint Start, uint End)>();
        foreach (var range in local)
        {
            if (merged.Count == 0 || (merged[^1].End < uint.MaxValue && range.Start > merged[^1].End + 1))
            {
                merged.Add(range);
                continue;
            }

            var last = merged[^1];
            if (range.End > last.End) merged[^1] = (last.Start, range.End);
        }

        var parts = new List<string>();
        uint cursor = 0;
        foreach (var range in merged)
        {
            if (range.Start > cursor) parts.Add(Describe(cursor, range.Start - 1));
            if (range.End == uint.MaxValue)
            {
                cursor = uint.MaxValue;
                break;
            }

            cursor = range.End + 1;
        }

        if (cursor != uint.MaxValue) parts.Add(Describe(cursor, uint.MaxValue));
        return parts.Count == 0 ? PublicOnlyFallbackRanges : string.Join(",", parts);
    }

    private static string Describe(uint start, uint end)
    {
        string first = Format(start);
        return start == end ? first : first + "-" + Format(end);
    }

    private static string Format(uint address) =>
        $"{address >> 24}.{(address >> 16) & 0xFF}.{(address >> 8) & 0xFF}.{address & 0xFF}";

    private static bool DetectElevation()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static string FailureMessage(Exception error) =>
        "The Windows Firewall rules could not be changed (" + DescribeException(error) + "). " +
        "Windows may still ask you to allow Tether through the firewall the first time it listens.";

    private static string DescribeException(Exception error)
    {
        var current = error;
        while (current.InnerException is not null) current = current.InnerException;

        return unchecked((uint)current.HResult) switch
        {
            0x80070005 => "Windows denied access to the firewall",
            0x800706D9 => "the Windows Defender Firewall service is not running",
            0x80070422 => "the Windows Defender Firewall service is disabled",
            0x80040154 => "the Windows Firewall API is not available on this machine",
            ErrorFileNotFound => "the firewall rule does not exist",
            _ => current.Message,
        };
    }

    private static object CreatePolicy()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The Windows Firewall is only available on Windows.");
        var type = Type.GetTypeFromCLSID(NetFwPolicy2Clsid) ?? throw new InvalidOperationException("The Windows Firewall API is not registered on this machine.");
        return Activator.CreateInstance(type) ?? throw new InvalidOperationException("Windows did not hand out a firewall policy object.");
    }

    private static object GetRuleCollection(object policy)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The Windows Firewall is only available on Windows.");
        return Get(policy, "Rules") ?? throw new InvalidOperationException("Windows did not hand out a firewall rule collection.");
    }

    private static void ApplyRule(object rules, RuleSpec spec, int profiles)
    {
        var existing = FindRule(rules, spec.Name);
        if (existing is not null)
        {
            try
            {
                Configure(existing, spec, profiles);
                Add(rules, existing);
                return;
            }
            catch
            {
                try { RemoveRule(rules, spec.Name); } catch { /* the fallback below reports the real error */ }
            }
            finally
            {
                Release(existing);
            }
        }

        var rule = CreateRule();
        try
        {
            Configure(rule, spec, profiles);
            Add(rules, rule);
        }
        finally
        {
            Release(rule);
        }
    }

    private static object CreateRule()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The Windows Firewall is only available on Windows.");
        var type = Type.GetTypeFromCLSID(NetFwRuleClsid) ?? throw new InvalidOperationException("The Windows Firewall API is not registered on this machine.");
        return Activator.CreateInstance(type) ?? throw new InvalidOperationException("Windows did not hand out a firewall rule object.");
    }

    private static void Configure(object rule, RuleSpec spec, int profiles)
    {
        Set(rule, "Name", spec.Name);
        Set(rule, "Description", spec.Description);
        Set(rule, "Protocol", spec.Protocol);
        if (spec.Port is int port) Set(rule, "LocalPorts", port.ToString(CultureInfo.InvariantCulture));
        if (spec.Program is not null) Set(rule, "ApplicationName", spec.Program);
        Set(rule, "Profiles", profiles);
        Set(rule, "Action", spec.Action);
        Set(rule, "Enabled", true);
        Set(rule, "EdgeTraversal", false);
        Set(rule, "Grouping", "Tether");
        TrySetDirection(rule, spec.Direction);

        // The inbound holes are scoped to the local subnet and the outbound
        // block is scoped to the internet, so a packet from outside the house
        // is refused by Windows itself and the tablet link never leaves it.
        TrySetRemoteAddresses(rule, spec.RemoteAddresses);
    }

    /// <summary>Limits a rule to its remote addresses, when the API takes it.</summary>
    private static void TrySetRemoteAddresses(object rule, string addresses)
    {
        try { Set(rule, "RemoteAddresses", addresses); }
        catch (Exception)
        {
            // An older firewall object may not expose the property; the
            // listener still refuses every address outside the subnet.
        }
    }

    private static void TrySetDirection(object rule, int direction)
    {
        try
        {
            Set(rule, "Direction", direction);
            return;
        }
        catch
        {
            // Fall back to the explicit INetFwRule2 interface.
        }

        try
        {
            // The Windows Firewall COM API only exists on Windows; every entry point is guarded.
            #pragma warning disable CA1416
            var unknown = Marshal.GetIUnknownForObject(rule);
            try
            {
                var interfaceId = NetFwRule2InterfaceId;
                if (Marshal.QueryInterface(unknown, in interfaceId, out var pointer) != 0 || pointer == IntPtr.Zero) return;
                try
                {
                    var rule2 = Marshal.GetObjectForIUnknown(pointer);
                    Set(rule2, "Direction", direction);
                }
                finally
                {
                    Marshal.Release(pointer);
                }
            }
            finally
            {
                Marshal.Release(unknown);
            }
            #pragma warning restore CA1416
        }
        catch
        {
            // Windows 7 has no INetFwRule2; the store default is inbound anyway.
        }
    }

    private static object? FindRule(object rules, string name)
    {
        try
        {
            var item = InvokeItem(rules, name);
            if (item is null) return null;
            return Get(item, "Name") as string == name ? item : null;
        }
        catch
        {
            return null;
        }
    }

    private static object? InvokeItem(object collection, object argument)
    {
        try
        {
            return collection.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, collection, new[] { argument }, null);
        }
        catch (TargetInvocationException ex) when (IsFileNotFound(ex))
        {
            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null && IsMemberNotFound(ex.InnerException))
        {
            try
            {
                return collection.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, collection, new[] { argument }, null);
            }
            catch
            {
                return null;
            }
        }
    }

    private static bool IsFileNotFound(TargetInvocationException error) =>
        error.InnerException is not null && unchecked((uint)error.InnerException.HResult) == ErrorFileNotFound;

    private static bool IsMemberNotFound(Exception error) => unchecked((uint)error.HResult) == 0x80020003;

    private static void Add(object rules, object rule) =>
        rules.GetType().InvokeMember("Add", BindingFlags.InvokeMethod, null, rules, new[] { rule }, null);

    private static void RemoveRule(object rules, string name) =>
        rules.GetType().InvokeMember("Remove", BindingFlags.InvokeMethod, null, rules, new[] { name }, null);

    private static object? Get(object target, string name) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null, null);

    private static void Set(object target, string name, object value) =>
        target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, new[] { value }, null);

    private static void Release(object? comObject)
    {
        if (comObject is null || !OperatingSystem.IsWindows()) return;
        try
        {
            if (Marshal.IsComObject(comObject)) Marshal.ReleaseComObject(comObject);
        }
        catch
        {
            // The runtime frees the wrapper when it is collected.
        }
    }

    private sealed record RuleSpec(
        string Name,
        string Description,
        int Direction,
        int Action,
        string RemoteAddresses,
        int Protocol,
        int? Port,
        string? Program);
}
