namespace Tether.Media.Tests;

using System;
using System.Net;
using System.Net.Sockets;
using Tether.Core.Network;

/// <summary>
/// The one rule of Tether: the program reaches this machine and the local
/// network, and nothing else. These checks lock that rule down so a later
/// change cannot quietly open a path to the internet.
/// </summary>
public static class LocalOnlyTests
{
    public static IEnumerable<(string Name, Action Body)> Cases =>
    [
        ("the only name taken without a resolver is localhost", () =>
        {
            Check(LocalOnly.TryGetLocalAddress("localhost", out IPAddress found),
                "localhost must be accepted");
            Check(IPAddress.IsLoopback(found), "localhost must map to this machine");

            Check(LocalOnly.TryGetLocalAddress("LOCALHOST", out IPAddress upper),
                "the name must be case insensitive");
            Check(IPAddress.IsLoopback(upper), "the upper case name must map to this machine");
        }),

        ("a public address is refused", () =>
        {
            foreach (string text in new[] { "8.8.8.8", "1.1.1.1", "93.184.216.34", "203.0.113.9" })
            {
                Check(!LocalOnly.TryGetLocalAddress(text, out _), text + " must be refused");
            }
        }),

        ("an internet name is refused without a resolver", () =>
        {
            foreach (string text in new[] { "example.com", "www.google.com", "api.nuget.org", "a.b.c.d." })
            {
                Check(!LocalOnly.TryGetLocalAddress(text, out _), text + " must be refused");
            }
        }),

        ("an empty or broken host is refused", () =>
        {
            Check(!LocalOnly.TryGetLocalAddress(null, out _), "a missing host must be refused");
            Check(!LocalOnly.TryGetLocalAddress("", out _), "an empty host must be refused");
            Check(!LocalOnly.TryGetLocalAddress("   ", out _), "a blank host must be refused");
            Check(!LocalOnly.TryGetLocalAddress("300.1.2.3", out _), "an impossible address must be refused");
        }),

        ("the loopback address is this machine", () =>
        {
            Check(LocalOnly.TryGetLocalAddress("127.0.0.1", out IPAddress found), "127.0.0.1 must be accepted");
            Check(found.Equals(IPAddress.Loopback), "127.0.0.1 must stay loopback");
            Check(LocalOnly.IsLocal(IPAddress.IPv6Loopback), "the IPv6 loopback must be this machine");
        }),

        ("an address on a local adapter is accepted", () =>
        {
            IPAddress? lan = null;
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(unicast.Address)) continue;
                    lan = unicast.Address;
                    break;
                }
                if (lan is not null) break;
            }

            if (lan is null)
            {
                Console.WriteLine("      (this machine lists no lan address; the check is skipped)");
                return;
            }

            Check(LocalOnly.TryGetLocalAddress(lan.ToString(), out IPAddress found),
                "the lan address " + lan + " must be accepted");
            Check(found.Equals(lan), "the lan address must be taken exactly as given");
        }),

        ("a routed private address is not this network", () =>
        {
            // 10.99.99.99 is private in the broad sense but sits outside the
            // subnet of this machine, so it must not be answered or reached.
            Check(!LocalOnly.IsLocal(IPAddress.Parse("10.99.99.99")),
                "an unrelated private subnet must not be treated as local");
        }),

        ("a socket refuses an internet address before it connects", () =>
        {
            using var client = new TcpClient();
            try
            {
                client.SafeConnectAsync("8.8.8.8", 53).GetAwaiter().GetResult();
                throw new InvalidOperationException("a public address must never be connected");
            }
            catch (SocketException)
            {
                // The refusal is the expected answer.
            }
        }),

        ("a socket refuses an internet name before it resolves", () =>
        {
            using var client = new TcpClient();
            try
            {
                client.SafeConnectAsync("example.com", 80).GetAwaiter().GetResult();
                throw new InvalidOperationException("an internet name must never be connected");
            }
            catch (SocketException)
            {
                // The refusal is the expected answer.
            }
        }),

        ("the refusal names the host and the rule", () =>
        {
            Check(LocalOnly.Refusal("8.8.8.8").Contains("8.8.8.8", StringComparison.Ordinal),
                "the refusal must name the host that was refused");
            Check(LocalOnly.Refusal("8.8.8.8").Contains("local network", StringComparison.OrdinalIgnoreCase),
                "the refusal must state the local network rule");
        }),

        ("an IPv4-mapped IPv6 local address is accepted and matched", () =>
        {
            IPAddress mappedLoopback = IPAddress.Loopback.MapToIPv6();
            Check(LocalOnly.IsLocal(mappedLoopback),
                "::ffff:127.0.0.1 must be accepted as local");
            Check(LocalOnly.LocalAddressFor(IPAddress.Parse("8.8.8.8")) is null,
                "LocalAddressFor must reject a public IP");
            Check(!LocalOnly.IsLocal(IPAddress.Parse("8.8.8.8").MapToIPv6()),
                "::ffff:8.8.8.8 must still be refused");

            string? lan = LocalOnly.LanAddress();
            if (!string.IsNullOrEmpty(lan))
            {
                IPAddress mappedLan = IPAddress.Parse(lan).MapToIPv6();
                Check(LocalOnly.IsLocal(mappedLan), "IPv4-mapped LAN IP must be accepted as local");
                Check(string.Equals(LocalOnly.LocalAddressFor(mappedLan), lan, StringComparison.Ordinal),
                    "LocalAddressFor must resolve IPv4-mapped LAN IP to the same adapter");
            }
        }),

        ("media store defaults keep no hardcoded IP and persist mic route", () =>
        {
            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tether-store-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new Tether.Core.Media.MediaStore(tempDir);
                var defaults = store.Load();
                Check(string.IsNullOrEmpty(defaults.WifiTabletAddress),
                    "default WifiTabletAddress must be empty, was '" + defaults.WifiTabletAddress + "'");
                Check(defaults.MicRoute == "off",
                    "default MicRoute must be off, was '" + defaults.MicRoute + "'");

                defaults.MicRoute = "cable";
                store.Save(defaults);
                var reloaded = store.Load();
                Check(reloaded.MicRoute == "cable",
                    "saved MicRoute must reload as cable, was '" + reloaded.MicRoute + "'");
            }
            finally
            {
                if (System.IO.Directory.Exists(tempDir)) System.IO.Directory.Delete(tempDir, recursive: true);
            }
        }),
    ];

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
