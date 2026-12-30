using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Tether.Core.Media;

namespace Tether.Media.Tests;

/// <summary>
/// Checks the firewall helper that opens the three inbound ports of the media
/// stack: the one stream that carries the screen, the sound and the tablet
/// app, the ADB device link, and the discovery answer. It also checks the
/// outbound rule that keeps the program off the internet.
/// </summary>
/// <remarks>
/// <para>
/// The helper may never throw at the caller. The media page calls it while the
/// person is clicking a button, so a firewall that refuses has to come back as
/// a message and not as an exception - especially when Tether does not run as
/// administrator, which is the normal case.
/// </para>
/// <para>
/// The checks never leave a rule behind. A cancelled call is answered before
/// the firewall is touched at all, the call that would really write rules is
/// skipped when the test process does not run as administrator, and the rules
/// an elevated run writes are removed again right away.
/// </para>
/// </remarks>
public static class MediaFirewallTests
{
    /// <summary>A TCP port no rule of the media stack uses.</summary>
    private const int StreamPort = 45124;

    /// <summary>A TCP port no rule of the media stack uses.</summary>
    private const int DevicePort = 45125;

    /// <summary>The checks the media test runner executes.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("the elevation check answers plainly and never throws", () =>
        {
            bool elevated = MediaFirewall.IsElevated;
            Check(elevated == MediaFirewall.IsElevated,
                "the elevation answer has to stay the same while the process lives");
        }),

        ("the firewall asks for administrator rights when Tether does not run elevated", () =>
        {
            // An elevated process would really write rules; the check is for the
            // ordinary case, where the firewall may not be changed at all.
            if (MediaFirewall.IsElevated) return;

            MediaFirewallResult result = Require(
                MediaFirewall
                    .EnsureAsync(StreamPort, DevicePort)
                    .GetAwaiter()
                    .GetResult(),
                "the call has to hand out a result");

            Check(!result.Success,
                "a process that is not administrator cannot change the firewall rules");
            Check(!string.IsNullOrWhiteSpace(result.Message),
                "the result has to explain what the person has to do");
            Check(result.Message.Contains("firewall", StringComparison.OrdinalIgnoreCase),
                "the message has to talk about the firewall, but not about a fixed wording");
        }),

        ("the firewall update never throws, not even when it is cancelled", () =>
        {
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();

            MediaFirewallResult result = Require(
                MediaFirewall
                    .EnsureAsync(StreamPort, DevicePort, cancel.Token)
                    .GetAwaiter()
                    .GetResult(),
                "the call has to hand out a result");
            Check(!string.IsNullOrWhiteSpace(result.Message), "the result has to carry a message");
        }),

        ("the rule names are distinct, stable and carry their port", () =>
        {
            string stream = MediaFirewall.ScreenRuleName(StreamPort);
            string device = MediaFirewall.DeviceRuleName(DevicePort);
            string discovery = MediaFirewall.DiscoveryRuleName();

            Check(!string.IsNullOrWhiteSpace(stream), "the stream rule needs a name");
            Check(!string.IsNullOrWhiteSpace(device), "the device rule needs a name");
            Check(!string.IsNullOrWhiteSpace(discovery), "the discovery rule needs a name");

            Check(stream.Contains(StreamPort.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
                "the stream rule name has to carry the stream port");
            Check(device.Contains(DevicePort.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
                "the device rule name has to carry the device port");
            Check(discovery.Contains(MediaDiscovery.Port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
                "the discovery rule name has to carry the discovery port");

            Check(stream != device && stream != discovery && device != discovery,
                "the three rules need three different names");

            Check(MediaFirewall.ScreenRuleName(StreamPort) == stream,
                "the stream rule name has to be the same every time");
            Check(MediaFirewall.DeviceRuleName(DevicePort) == device,
                "the device rule name has to be the same every time");
            Check(MediaFirewall.DiscoveryRuleName() == discovery,
                "the discovery rule name has to be the same every time");

            Check(MediaFirewall.DefaultScreenPort == 8099 && MediaFirewall.DefaultDevicePort == 5555,
                "the default ports are the documented ones");
            Check(MediaFirewall.ScreenRuleName() == MediaFirewall.ScreenRuleName(MediaFirewall.DefaultScreenPort),
                "the stream rule name without a port has to be the default one");
            Check(MediaFirewall.DeviceRuleName() == MediaFirewall.DeviceRuleName(MediaFirewall.DefaultDevicePort),
                "the device rule name without a port has to be the default one");
        }),

        ("the firewall cleanup never throws", () =>
        {
            // A cancelled cleanup is answered before the firewall is touched.
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();

            MediaFirewallResult cancelled = Require(
                MediaFirewall
                    .RemoveAsync(StreamPort, DevicePort, cancel.Token)
                    .GetAwaiter()
                    .GetResult(),
                "the cleanup has to hand out a result");
            Check(!string.IsNullOrWhiteSpace(cancelled.Message), "the result has to carry a message");

            // An elevated process would really talk to the firewall of the
            // machine; the ordinary case only has to answer with a message.
            if (MediaFirewall.IsElevated) return;

            MediaFirewallResult result = Require(
                MediaFirewall
                    .RemoveAsync(StreamPort, DevicePort)
                    .GetAwaiter()
                    .GetResult(),
                "the cleanup has to hand out a result");
            Check(!string.IsNullOrWhiteSpace(result.Message), "the result has to carry a message");
        }),

        ("the firewall manages exactly the four rules of the stack", () =>
        {
            try
            {
                MediaFirewallResult result = Require(
                    MediaFirewall
                        .EnsureAsync(StreamPort, DevicePort)
                        .GetAwaiter()
                        .GetResult(),
                    "the call has to hand out a result");

                int expected = string.IsNullOrWhiteSpace(Environment.ProcessPath) ? 3 : 4;
                Check(result.RuleNames.Count == expected,
                    "the helper names " + expected + " rules, but named " + result.RuleNames.Count);
                Check(result.RuleNames.Contains(MediaFirewall.ScreenRuleName(StreamPort)),
                    "the stream rule has to be part of the work, but the rules are "
                    + string.Join(", ", result.RuleNames));
                Check(result.RuleNames.Contains(MediaFirewall.DeviceRuleName(DevicePort)),
                    "the device rule has to be part of the work, but the rules are "
                    + string.Join(", ", result.RuleNames));
                Check(result.RuleNames.Contains(MediaFirewall.DiscoveryRuleName()),
                    "the discovery rule has to be part of the work, but the rules are "
                    + string.Join(", ", result.RuleNames));
                if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
                {
                    Check(result.RuleNames.Contains(MediaFirewall.InternetBlockRuleName()),
                        "the internet block has to be part of the work, but the rules are "
                        + string.Join(", ", result.RuleNames));
                }

                if (!MediaFirewall.IsElevated)
                {
                    // The process may not write rules at all, so the firewall
                    // of the machine stays untouched.
                    Check(!result.Success,
                        "a process that is not administrator cannot change the firewall rules");
                    Console.WriteLine("      (the process does not run elevated, the firewall was not touched)");
                }
            }
            finally
            {
                // Whatever the check did, its rules must not stay on the
                // machine. Without administrator rights the cleanup changes
                // nothing, so it is safe to call it either way.
                MediaFirewall
                    .RemoveAsync(StreamPort, DevicePort)
                    .GetAwaiter()
                    .GetResult();
            }
        }),

        ("the internet block rule is per program and carries its file name", () =>
        {
            string own = MediaFirewall.InternetBlockRuleName();
            string app = MediaFirewall.InternetBlockRuleName(@"C:\somewhere\Tether.exe");
            string tests = MediaFirewall.InternetBlockRuleName(@"C:\somewhere\Tether.Media.Tests.exe");

            Check(!string.IsNullOrWhiteSpace(own), "the block rule needs a name");
            Check(app.Contains("Tether.exe", StringComparison.OrdinalIgnoreCase),
                "the block rule has to name the program file");
            Check(tests.Contains("Tether.Media.Tests.exe", StringComparison.OrdinalIgnoreCase),
                "two programs must not share one block rule");
            Check(app != tests, "the block rule name has to follow the program file");
            Check(MediaFirewall.InternetBlockRuleName(@"C:\somewhere\Tether.exe") == app,
                "the block rule name has to be the same every time");
            Check(MediaFirewall.InternetBlockRuleName() == own,
                "the block rule name of the current program has to be stable");
        }),

        ("the firewall state check answers and never throws", () =>
        {
            bool before = MediaFirewall
                .AreRulesCurrentAsync(StreamPort, DevicePort)
                .GetAwaiter()
                .GetResult();
            Check(!before,
                "the unused test ports cannot already carry the full set of rules");

            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            _ = MediaFirewall
                .AreRulesCurrentAsync(StreamPort, DevicePort, cancel.Token)
                .GetAwaiter()
                .GetResult();
        }),

        ("the outbound internet block never falls back to LocalSubnet", () =>
        {
            string empty = MediaFirewall.ComplementRanges(new List<(uint Start, uint End)>());
            Check(!empty.Contains("LocalSubnet", StringComparison.OrdinalIgnoreCase),
                "an empty adapter list must never block LocalSubnet");
            Check(empty == MediaFirewall.PublicOnlyFallbackRanges,
                "an empty adapter list must fall back to public-only ranges");

            string full = MediaFirewall.ComplementRanges(new List<(uint Start, uint End)> { (0u, uint.MaxValue) });
            Check(!full.Contains("LocalSubnet", StringComparison.OrdinalIgnoreCase),
                "a full-range complement must never return LocalSubnet");
            Check(full == MediaFirewall.PublicOnlyFallbackRanges,
                "a full-range complement must fall back to public-only ranges");

            uint lanStart = (192u << 24) | (168u << 16) | (1u << 8);
            uint lanEnd = lanStart | 0xFFu;
            string ranges = MediaFirewall.ComplementRanges(new List<(uint Start, uint End)> { (lanStart, lanEnd) });
            Check(ranges.Contains("0.0.0.0-192.168.0.255", StringComparison.Ordinal),
                "ranges before the LAN subnet must be blocked: " + ranges);
            Check(ranges.Contains("192.168.2.0-255.255.255.255", StringComparison.Ordinal),
                "ranges after the LAN subnet must be blocked: " + ranges);
            Check(!ranges.Contains("192.168.1.", StringComparison.Ordinal),
                "the local subnet itself must stay open: " + ranges);

            string live = MediaFirewall.InternetOnlyRanges();
            Check(!live.Contains("LocalSubnet", StringComparison.OrdinalIgnoreCase),
                "live outbound block ranges must never be LocalSubnet: " + live);
            Check(live == MediaFirewall.PublicOnlyFallbackRanges,
                "live outbound block ranges must stay static so adapter changes never invalidate the rule");
        }),

        ("the public network warning check answers and never throws", () =>
        {
            bool first = MediaFirewall.IsPublicProfileActive();
            bool second = MediaFirewall.IsPublicProfileActive();
            Check(first == second, "the public profile answer has to stay stable between reads");
            Check(!string.IsNullOrWhiteSpace(MediaFirewall.PublicProfileWarning),
                "the public profile warning needs a clear message");
            Check(MediaFirewall.PublicProfileWarning.Contains("Public", StringComparison.OrdinalIgnoreCase),
                "the warning has to name the Public profile");
            Check(MediaFirewall.PublicProfileWarning.Contains("Private", StringComparison.OrdinalIgnoreCase),
                "the warning has to tell the person how to fix it");
        })
    };

    /// <summary>
    /// Fails with the given message when the condition is not met.
    /// </summary>
    /// <param name="condition">The condition that has to hold.</param>
    /// <param name="message">The failure message.</param>
    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    /// <summary>
    /// Hands out the result or fails with the given message.
    /// </summary>
    /// <param name="result">The result the firewall handed out.</param>
    /// <param name="message">The failure message.</param>
    /// <returns>The same result, known to be there.</returns>
    private static MediaFirewallResult Require(MediaFirewallResult? result, string message)
    {
        if (result is null) throw new InvalidOperationException(message);
        return result;
    }
}
