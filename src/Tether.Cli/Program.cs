using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Tether.Core.Media;
using Tether.Core.Network;

namespace Tether.Cli;

/// <summary>
/// Headless command line companion for Tether: finds PCs on the local network
/// and reports this machine's link details without starting the WPF workspace.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            PrintUsage();
            return 0;
        }

        string command = args[0].Trim().ToLowerInvariant();
        switch (command)
        {
            case "version":
            case "--version":
            case "-v":
                Console.WriteLine("Tether " + VersionText());
                return 0;
            case "info":
                return PrintInfo();
            case "discover":
                return Discover(args.Length > 1 ? args[1] : null);
            default:
                Console.Error.WriteLine("tether: unknown command '" + args[0] + "'");
                PrintUsage();
                return 2;
        }
    }

    private static bool IsHelp(string arg) =>
        arg is "-h" or "--help" or "help" or "/?";

    private static void PrintUsage()
    {
        Console.WriteLine("Tether " + VersionText() + " - local network screen and sound companion");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  tether discover [timeoutMs]   Find Tether PCs on the local network (default 2000 ms)");
        Console.WriteLine("  tether info                   Show this PC's version, LAN address and link ports");
        Console.WriteLine("  tether version                Print the version");
        Console.WriteLine("  tether help                   Show this help");
    }

    private static string VersionText()
    {
        Assembly assembly = typeof(Program).Assembly;
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            int plus = informational.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    private static int PrintInfo()
    {
        Console.WriteLine("Tether " + VersionText());
        Console.WriteLine("machine: " + Environment.MachineName);
        Console.WriteLine("lan: " + (LocalOnly.LanAddress() ?? "(no LAN address)"));
        Console.WriteLine("cable: " + (LocalOnly.CableAddress() ?? "(none)"));
        Console.WriteLine("screen port (TCP): " + MediaFirewall.DefaultScreenPort.ToString(CultureInfo.InvariantCulture));
        Console.WriteLine("device port (TCP): " + MediaFirewall.DefaultDevicePort.ToString(CultureInfo.InvariantCulture));
        Console.WriteLine("discovery port (UDP): " + MediaDiscovery.Port.ToString(CultureInfo.InvariantCulture));
        return 0;
    }

    private static int Discover(string? timeoutArg)
    {
        int timeoutMs = 2000;
        if (timeoutArg is not null &&
            (!int.TryParse(timeoutArg, NumberStyles.None, CultureInfo.InvariantCulture, out timeoutMs) ||
             timeoutMs is < 100 or > 30000))
        {
            Console.Error.WriteLine("tether: timeout must be an integer between 100 and 30000 ms");
            return 2;
        }

        var found = new Dictionary<string, DiscoveryAnswer>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var socket = new UdpClient(AddressFamily.InterNetwork);
            socket.EnableBroadcast = true;
            socket.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

            byte[] question = Encoding.UTF8.GetBytes(MediaDiscovery.Question);
            var targets = new[]
            {
                new IPEndPoint(IPAddress.Broadcast, MediaDiscovery.Port),
                new IPEndPoint(IPAddress.Loopback, MediaDiscovery.Port),
            };
            foreach (IPEndPoint target in targets)
            {
                try { socket.Send(question, question.Length, target); }
                catch (SocketException) { /* this interface may not allow broadcast */ }
            }

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                int remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (remaining <= 0) break;
                socket.Client.ReceiveTimeout = remaining;
                try
                {
                    IPEndPoint from = new(IPAddress.Any, 0);
                    byte[] data = socket.Receive(ref from);
                    DiscoveryAnswer? answer = MediaDiscovery.ParseAnswer(Encoding.UTF8.GetString(data));
                    if (answer is null) continue;
                    if (!LocalOnly.IsLocal(from.Address)) continue;
                    found[answer.Host + ":" + answer.Port.ToString(CultureInfo.InvariantCulture)] = answer;
                }
                catch (SocketException)
                {
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("tether: discovery failed: " + ex.Message);
            return 1;
        }

        if (found.Count == 0)
        {
            Console.WriteLine("No Tether PC answered on UDP " + MediaDiscovery.Port.ToString(CultureInfo.InvariantCulture) + ".");
            Console.WriteLine("Make sure Tether Desktop is running on the same Wi-Fi and Windows Firewall allows the Private network.");
            return 1;
        }

        foreach (DiscoveryAnswer answer in found.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(
                answer.Name + "\t" + answer.Host + ":" + answer.Port.ToString(CultureInfo.InvariantCulture) +
                "\thttp://" + answer.Host + ":" + answer.Port.ToString(CultureInfo.InvariantCulture) + "/");
        }

        return 0;
    }
}
