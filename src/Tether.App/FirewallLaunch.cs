using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Tether.Core.Media;

namespace Tether.App;

/// <summary>
/// Lets the app write its own firewall rules. A Tether that did not start as
/// administrator cannot touch the firewall, so this type starts the same
/// program once with the administrator token, waits for that short helper to
/// leave, and checks the result. Windows shows one prompt; the rules stay.
/// </summary>
internal static class FirewallLaunch
{
    private const int HelperTimeoutMilliseconds = 120_000;
    private const int PollMilliseconds = 500;
    private const int PollAttempts = 80;

    /// <summary>
    /// Makes sure the firewall allows the stream, the device link and
    /// discovery, and keeps this program off the internet. The call never
    /// throws and never leaves a rule half written.
    /// </summary>
    /// <param name="streamPort">The TCP port of the media server.</param>
    /// <param name="devicePort">The TCP port of the ADB device link.</param>
    /// <param name="token">Cancels the work.</param>
    /// <returns>What happened, ready to log.</returns>
    public static async Task<MediaFirewallResult> EnsureAsync(
        int streamPort,
        int devicePort,
        CancellationToken token)
    {
        var result = await MediaFirewall.EnsureAsync(streamPort, devicePort, token).ConfigureAwait(false);
        if (result.Success || token.IsCancellationRequested || !OperatingSystem.IsWindows() || MediaFirewall.IsElevated)
            return result;

        if (await MediaFirewall.AreRulesCurrentAsync(streamPort, devicePort, token).ConfigureAwait(false))
            return Success(result);

        var started = await Task.Run(() => StartHelper(devicePort), token).ConfigureAwait(false);
        if (!started) return result;

        for (var attempt = 0; attempt < PollAttempts; attempt++)
        {
            try
            {
                await Task.Delay(PollMilliseconds, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return result;
            }

            if (await MediaFirewall.AreRulesCurrentAsync(streamPort, devicePort, token).ConfigureAwait(false))
                return Success(result);
        }

        return new MediaFirewallResult(
            false,
            "Tether asked Windows for administrator rights, but the firewall rules are still missing. " +
            "Approve the Windows prompt the next time Tether starts.",
            result.RuleNames);
    }

    private static MediaFirewallResult Success(MediaFirewallResult result) =>
        new(true,
            "Windows Firewall allows the Tether stream, its device link and discovery, and keeps Tether off the internet.",
            result.RuleNames);

    private static bool StartHelper(int devicePort)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable)) return false;

        try
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = "--firewall " + devicePort,
            };
            using var helper = Process.Start(start);
            if (helper is null) return false;
            helper.WaitForExit(HelperTimeoutMilliseconds);
            return helper.HasExited && helper.ExitCode == 0;
        }
        catch
        {
            // The person declined the prompt, or Windows refused to start the helper.
            return false;
        }
    }
}
