using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Tether.App.Media.Control;
using Tether.App.Media.Screen;

namespace Tether.Media.Tests;

/// <summary>
/// Security hardening checks: response security headers, DNS-rebinding Host
/// rejection, cross-site Origin rejection, PIN lockout parity across /auth and
/// the X-Tether-Pin header, query-string PIN removal, and strict auth cookies.
/// </summary>
public static class SecurityHardeningTests
{
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("HTTP responses carry security headers and reject foreign Host and Origin", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port);
            server.Listen();
            Check(server.IsListening, "server failed to listen: " + server.LastError);

            using var client = Client();
            string baseUrl = "http://localhost:" + PortText(port);

            using (var ping = client.GetAsync(baseUrl + "/ping").GetAwaiter().GetResult())
            {
                Check((int)ping.StatusCode == 200, "/ping must stay public");
                Check(Header(ping, "X-Content-Type-Options") == "nosniff", "missing X-Content-Type-Options: nosniff");
                Check(Header(ping, "X-Frame-Options") == "DENY", "missing X-Frame-Options: DENY");
                Check(Header(ping, "Referrer-Policy") == "no-referrer", "missing Referrer-Policy");
                Check(Header(ping, "Permissions-Policy").Length > 0, "missing Permissions-Policy");
                Check(Header(ping, "Cross-Origin-Opener-Policy") == "same-origin", "missing COOP");
                Check(Header(ping, "Cross-Origin-Resource-Policy") == "same-origin", "missing CORP");

                string csp = Header(ping, "Content-Security-Policy");
                Check(csp.Contains("default-src 'self'", StringComparison.Ordinal), "CSP must default to self");
                Check(csp.Contains("frame-ancestors 'none'", StringComparison.Ordinal), "CSP must forbid framing");
            }

            // DNS rebinding sends a foreign Host header to a loopback/LAN address.
            using (var rebind = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/status"))
            {
                rebind.Headers.Host = "evil.example:" + PortText(port);
                using var resp = client.SendAsync(rebind).GetAwaiter().GetResult();
                Check((int)resp.StatusCode == 403, "foreign Host must return 403, got " + (int)resp.StatusCode);
            }

            // A page on another origin must not be able to drive control routes.
            using (var cross = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/control"))
            {
                cross.Headers.Add("Origin", "http://evil.example");
                cross.Content = new StringContent("{\"quality\":\"sharp\"}", Encoding.UTF8, "application/json");
                using var resp = client.SendAsync(cross).GetAwaiter().GetResult();
                Check((int)resp.StatusCode == 403, "foreign Origin must return 403, got " + (int)resp.StatusCode);
            }

            // Same-origin browser POST still works.
            using (var same = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/control"))
            {
                same.Headers.Add("Origin", baseUrl.TrimEnd('/'));
                same.Content = new StringContent("{\"quality\":\"low\"}", Encoding.UTF8, "application/json");
                using var resp = client.SendAsync(same).GetAwaiter().GetResult();
                Check((int)resp.StatusCode == 200, "same-origin POST must work, got " + (int)resp.StatusCode);
            }
        }),

        ("PIN brute force through the header is rate-limited, query PINs are rejected, cookie is Strict", () =>
        {
            using var capture = new ScreenCapture(320, 180, 4, 40);
            int port = FreePort();
            using var server = new ScreenStreamServer(capture, port);
            server.Security.Configure(enabled: true, pin: "4829");
            server.Listen();
            Check(server.IsListening, "server failed to listen: " + server.LastError);

            using var client = Client();
            string baseUrl = "http://localhost:" + PortText(port);

            // A valid header still works before any failures.
            using (var ok = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/status"))
            {
                ok.Headers.Add(PinGuard.PinHeaderName, "4829");
                using var resp = client.SendAsync(ok).GetAwaiter().GetResult();
                Check((int)resp.StatusCode == 200, "valid PIN header must authorize /status");
            }

            // The PIN is never accepted from the query string.
            using (var query = client.GetAsync(baseUrl + "/status?pin=4829").GetAwaiter().GetResult())
            {
                Check((int)query.StatusCode == 401, "query-string PIN must be rejected, got " + (int)query.StatusCode);
            }

            // POST /auth cookie must be HttpOnly + SameSite=Strict.
            using (var auth = PostJson(client, baseUrl + "/auth", "{\"pin\":\"4829\"}"))
            {
                Check((int)auth.StatusCode == 200, "POST /auth with valid PIN returned " + (int)auth.StatusCode);
                string cookie = auth.Headers.TryGetValues("Set-Cookie", out var cookies)
                    ? string.Join(" ", cookies)
                    : string.Empty;
                Check(cookie.Contains("HttpOnly", StringComparison.OrdinalIgnoreCase), "auth cookie must be HttpOnly");
                Check(cookie.Contains("SameSite=Strict", StringComparison.OrdinalIgnoreCase), "auth cookie must be SameSite=Strict");
            }

            // Brute force through the header counts toward the same 5-attempt lockout.
            int lastCode = 0;
            for (int attempt = 1; attempt <= 5; attempt++)
            {
                using var bad = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/status");
                bad.Headers.Add(PinGuard.PinHeaderName, "0000");
                using var resp = client.SendAsync(bad).GetAwaiter().GetResult();
                lastCode = (int)resp.StatusCode;
                if (attempt < 5)
                {
                    Check(lastCode == 401, "attempt " + attempt + " expected 401, got " + lastCode);
                }
            }
            Check(lastCode == 429, "5th wrong header PIN must return 429, got " + lastCode);

            // While locked out, even the correct PIN is refused and Retry-After is set.
            using (var locked = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/status"))
            {
                locked.Headers.Add(PinGuard.PinHeaderName, "4829");
                using var resp = client.SendAsync(locked).GetAwaiter().GetResult();
                Check((int)resp.StatusCode == 429,
                    "locked-out IP must stay at 429 even with correct PIN, got " + (int)resp.StatusCode);
                Check(resp.Headers.TryGetValues("Retry-After", out var retry) && int.Parse(string.Join("", retry), CultureInfo.InvariantCulture) > 0,
                    "429 must include a positive Retry-After header");
            }

            // Generated PINs are 6 digits and a 6-digit PIN authenticates end to end.
            using var sixCapture = new ScreenCapture(320, 180, 4, 40);
            int sixPort = FreePort();
            using var sixServer = new ScreenStreamServer(sixCapture, sixPort);
            string generated = sixServer.Security.Configure(enabled: true);
            Check(generated.Length == 6 && int.TryParse(generated, out _), "auto-generated PIN must be 6 digits, got " + generated);
            sixServer.Listen();
            Check(sixServer.IsListening, "server failed to listen: " + sixServer.LastError);
            using var sixClient = Client();
            string sixBase = "http://localhost:" + PortText(sixPort);
            using (var sixAuth = PostJson(sixClient, sixBase + "/auth", "{\"pin\":\"" + generated + "\"}"))
            {
                Check((int)sixAuth.StatusCode == 200, "6-digit PIN must authenticate, got " + (int)sixAuth.StatusCode);
            }
            Check(PinGuard.SanitizePin("4829").Length == 4, "4-digit PINs stay valid for backward compatibility");
            Check(PinGuard.SanitizePin("123").Length == 0, "3-digit PIN must be rejected");
            Check(PinGuard.SanitizePin("482913").Length == 6, "6-digit PIN must be accepted");
        })
    };

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : string.Empty;

    private static HttpResponseMessage PostJson(HttpClient client, string url, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return client.PostAsync(url, content).GetAwaiter().GetResult();
    }

    private static HttpClient Client() =>
        new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static string PortText(int port) => port.ToString(CultureInfo.InvariantCulture);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
