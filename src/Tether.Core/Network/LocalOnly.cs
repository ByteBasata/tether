namespace Tether.Core.Network;

using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

/// <summary>
/// The one rule of Tether: a socket reaches this machine or a machine on the
/// same local network, and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// No method here asks a name server, a directory service or an operating
/// system resolver for anything. A name is either the literal
/// <c>localhost</c> or it is refused, so the program never sends a DNS query
/// and can never learn the address of an internet host.
/// </para>
/// <para>
/// The check is made on the address the socket is about to reach, not on the
/// text a person typed, so a link, a saved value or a scanned code cannot
/// widen it. Loopback is allowed because the machine talks to itself: the
/// adb server, the test suite and the local health checks all use it.
/// </para>
/// </remarks>
public static class LocalOnly
{
    /// <summary>
    /// Turns a host text into an address on this machine or on the same
    /// local network. A name that needs a resolver, a public address and a
    /// routed private address are all refused.
    /// </summary>
    public static bool TryGetLocalAddress(string? host, out IPAddress address)
    {
        address = IPAddress.None;
        string value = host is null ? string.Empty : host.Trim();
        if (value.Length == 0) return false;

        // The only name that is taken without a resolver, and it maps to the
        // machine itself. No query leaves this computer for it.
        if (value.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            address = IPAddress.Loopback;
            return true;
        }

        if (!IPAddress.TryParse(value, out IPAddress? parsed) || parsed is null) return false;
        if (!IsLocal(parsed)) return false;

        address = parsed;
        return true;
    }

    /// <summary>
    /// True when the address is this machine or sits on a subnet one of its
    /// adapters is attached to.
    /// </summary>
    public static bool IsLocal(IPAddress address)
    {
        if (address is null) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        return LocalAddressFor(address) is not null;
    }

    /// <summary>
    /// The IPv4 address of this machine that shares the subnet of
    /// <paramref name="remote"/>, or <c>null</c> when no active adapter sits on
    /// that subnet.
    /// </summary>
    public static string? LocalAddressFor(IPAddress remote)
    {
        if (remote is null) return null;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (remote.AddressFamily != AddressFamily.InterNetwork) return null;

        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                foreach (UnicastIPAddressInformation unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    IPAddress? mask;
                    try { mask = unicast.IPv4Mask; }
                    catch (Exception) { continue; }
                    if (mask is null) continue;
                    if (InSameSubnet(remote, unicast.Address, mask)) return unicast.Address.ToString();
                }
            }
        }
        catch (Exception)
        {
            // A machine that will not list its adapters answers loopback only.
            // It never falls back to a wider range.
        }

        return null;
    }

    /// <summary>True when two IPv4 addresses share the masked network prefix.</summary>
    public static bool InSameSubnet(IPAddress first, IPAddress second, IPAddress mask)
    {
        byte[] a = first.GetAddressBytes();
        byte[] b = second.GetAddressBytes();
        byte[] m = mask.GetAddressBytes();
        if (a.Length != 4 || b.Length != 4 || m.Length != 4) return false;

        for (var i = 0; i < 4; i++)
        {
            if ((a[i] & m[i]) != (b[i] & m[i])) return false;
        }

        return true;
    }

    /// <summary>
    /// The message every caller uses when a socket is refused, so the reason
    /// is the same in a log, a dialog and a test.
    /// </summary>
    public static string Refusal(string? host)
    {
        return "Tether reaches this machine and the local network only; '"
            + (host ?? string.Empty)
            + "' is outside it.";
    }

    /// <summary>
    /// The address the tablet can reach: a wired 192.168.x address wins, the
    /// address of the adb cable and the link-local range are left alone.
    /// </summary>
    /// <returns>The address, or <c>null</c> when the machine has none.</returns>
    public static string? LanAddress()
    {
        string? other = null;
        string? hotspot = null;
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                foreach (UnicastIPAddressInformation unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string text = unicast.Address.ToString();
                    if (text.StartsWith("127.", StringComparison.Ordinal)) continue;
                    if (text.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                    if (text.StartsWith("192.168.42.", StringComparison.Ordinal)) continue;

                    // 192.168.137.x is the network Windows shares over a hotspot.
                    // The tablet is on the Wi-Fi the person connected, so that
                    // address is the last choice: shown only when nothing else is.
                    if (text.StartsWith("192.168.137.", StringComparison.Ordinal))
                    {
                        hotspot ??= text;
                        continue;
                    }

                    if (text.StartsWith("192.168.", StringComparison.Ordinal)) return text;
                    other ??= text;
                }
            }
        }
        catch (Exception)
        {
            // A machine that will not list its adapters keeps the loopback link.
        }

        return other ?? hotspot;
    }

    /// <summary>
    /// The address of the adb cable, when the tablet is linked over USB.
    /// </summary>
    public static string? CableAddress()
    {
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                foreach (UnicastIPAddressInformation unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string text = unicast.Address.ToString();
                    if (text.StartsWith("192.168.42.", StringComparison.Ordinal)) return text;
                }
            }
        }
        catch (Exception)
        {
            // No cable, no cable address.
        }

        return null;
    }
}
