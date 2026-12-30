using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Tether.Core.Media;

namespace Tether.Media.Tests;

/// <summary>
/// Checks the discovery that lets the tablet find this PC without a typed
/// address: the question, the answer and the address the answer carries.
/// </summary>
public static class DiscoveryTests
{
    /// <summary>The checks the media test runner executes.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("the discovery question and answer have a stable shape", () =>
        {
            Check(MediaDiscovery.Question == "TETHER?", "the question the tablet broadcasts is TETHER?");
            Check(MediaDiscovery.AnswerPrefix == "TETHER!", "the answer starts with its own prefix");
            Check(MediaDiscovery.Port == 8097, "discovery runs on UDP 8097");
        }),

        ("the answer names the address, the port and the machine", () =>
        {
            using var discovery = new MediaDiscovery(8099);
            string answer = discovery.Answer("192.168.1.2");
            string[] lines = answer.Split('\n');

            Check(lines.Length == 4, "the answer has four lines, got " + lines.Length);
            Check(lines[0] == MediaDiscovery.AnswerPrefix, "the first line is the answer prefix");
            Check(lines[1] == "host=192.168.1.2", "the host line carries the address, got " + lines[1]);
            Check(lines[2] == "port=8099", "the port line carries the one port, got " + lines[2]);
            Check(lines[3].StartsWith("name=", StringComparison.Ordinal), "the name line carries the machine");
        }),

        ("discovery answers parse back into host, port and name", () =>
        {
            using var discovery = new MediaDiscovery(8099);
            string raw = discovery.Answer("192.168.1.2");
            DiscoveryAnswer? parsed = MediaDiscovery.ParseAnswer(raw);
            Check(parsed is not null, "a valid answer must parse");
            Check(parsed!.Host == "192.168.1.2", "host mismatch: " + parsed.Host);
            Check(parsed.Port == 8099, "port mismatch: " + parsed.Port);
            Check(parsed.Name == Environment.MachineName, "name mismatch: " + parsed.Name);
            Check(MediaDiscovery.ParseAnswer("hello") is null, "garbage must not parse");
            Check(MediaDiscovery.ParseAnswer("TETHER!\nhost=not-an-ip\nport=8099\nname=x") is null, "bad host must not parse");
            Check(MediaDiscovery.ParseAnswer("TETHER!\nhost=192.168.1.2\nport=99999\nname=x") is null, "bad port must not parse");
        }),

        ("a port outside the legal range is refused", () =>
        {
            bool thrown = false;
            try { _ = new MediaDiscovery(0); }
            catch (ArgumentOutOfRangeException) { thrown = true; }
            Check(thrown, "a port of zero has to be refused");
        }),

        ("the same subnet of the asker is the one that answers", () =>
        {
            // The check reads the real interfaces: on a machine with a network
            // the LAN address shares the subnet of its own gateway neighbour,
            // and a broadcast sender is on that same subnet.
            string? local = FirstLanAddress();
            if (local is null)
            {
                Console.WriteLine("      (this machine has no lan address, the subnet check was skipped)");
                return;
            }

            string? found = MediaDiscovery.LocalAddressFor(IPAddress.Parse(local));
            Check(found == local, "the address of the asker's subnet is the one that answers, got " + (found ?? "<none>"));

            string? nowhere = MediaDiscovery.LocalAddressFor(IPAddress.Parse("203.0.113.7"));
            Check(nowhere is null, "an address outside every subnet has no answer, got " + (nowhere ?? "<none>"));
        }),

        ("listening twice and stopping twice is harmless", () =>
        {
            var discovery = new MediaDiscovery(8099);
            discovery.Start();
            discovery.Start();
            bool running = discovery.IsRunning;
            discovery.Stop();
            discovery.Stop();
            discovery.Dispose();
            discovery.Dispose();

            Check(!discovery.IsRunning, "the responder is stopped after Stop");
            Console.WriteLine(running
                ? "      (discovery listened on UDP 8097)"
                : "      (discovery could not listen here: " + discovery.LastError + ")");
        }),

        ("a real question is answered on the local address", () =>
        {
            string? local = FirstLanAddress();
            if (local is null)
            {
                Console.WriteLine("      (this machine has no lan address, the real exchange was skipped)");
                return;
            }

            // A private test port: a running Tether on this machine shares the
            // production UDP port and would answer this question instead.
            const int testPort = 18097;
            using var discovery = new MediaDiscovery(8099, testPort);
            string? seenTablet = null;
            using var seenSignal = new ManualResetEventSlim(false);
            discovery.TabletSeen += address => { seenTablet = address; seenSignal.Set(); };
            discovery.Start();
            if (!discovery.IsRunning)
            {
                Console.WriteLine("      (the discovery port is taken, the real exchange was skipped)");
                return;
            }

            using var asker = new UdpClient(new IPEndPoint(IPAddress.Parse(local), 0));
            asker.Client.ReceiveTimeout = 3000;

            byte[] question = Encoding.UTF8.GetBytes(MediaDiscovery.Question);
            asker.Send(question, question.Length, new IPEndPoint(IPAddress.Parse(local), testPort));

            var from = new IPEndPoint(IPAddress.Any, 0);
            byte[] buffer = asker.Receive(ref from);
            string text = Encoding.UTF8.GetString(buffer).Trim();

            Check(text.StartsWith(MediaDiscovery.AnswerPrefix, StringComparison.Ordinal),
                "the answer has to start with the answer prefix: " + text);
            Check(text.Contains("host=" + local, StringComparison.Ordinal),
                "the answer has to carry the address the question came in on: " + text);
            Check(text.Contains("port=8099", StringComparison.Ordinal),
                "the answer has to carry the one port: " + text);
            Check(seenSignal.Wait(2000), "the PC has to notice the tablet that asked for it");
            Check(seenTablet == local, "the seen tablet address has to be the asker, got " + (seenTablet ?? "<none>"));
            Console.WriteLine("      (the answer: " + text.Replace("\n", " | ") + ")");
        }),
    };

    /// <summary>The first usable IPv4 address of this machine, or null.</summary>
    private static string? FirstLanAddress()
    {
        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (UnicastIPAddressInformation unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                string text = unicast.Address.ToString();
                if (text.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                return text;
            }
        }

        return null;
    }

    /// <summary>Fails the check with a readable message.</summary>
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
