using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Tether.Core.Media.Http;

namespace Tether.App.Media.Control;

/// <summary>
/// Optional 4-6 digit LAN pairing PIN guard (disabled by default for zero-friction home Wi-Fi,
/// one-click enabled on shared/public networks). Generated PINs are 6 digits. Uses constant-time
/// comparison, rotating session tokens, and per-IP escalating brute-force lockouts.
/// </summary>
public sealed class PinGuard
{
    public const string AuthCookieName = "tether_auth";
    public const string PinHeaderName = "X-Tether-Pin";
    public const int MinPinLength = 4;
    public const int MaxPinLength = 6;
    public const int GeneratedPinLength = 6;

    private const int MaxFailuresPerWindow = 5;
    private static readonly TimeSpan FailureWindow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BaseLockout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxLockout = TimeSpan.FromMinutes(15);

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, FailureBucket> _failures = new(StringComparer.OrdinalIgnoreCase);

    private bool _enabled;
    private string _pin = string.Empty;
    private string _sessionToken = GenerateToken();

    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
    }

    public string Pin
    {
        get { lock (_gate) return _pin; }
    }

    /// <summary>Configures PIN protection. Auto-generates a 6-digit PIN when enabled with no valid PIN.</summary>
    public string Configure(bool enabled, string? pin = null)
    {
        lock (_gate)
        {
            _enabled = enabled;
            string clean = SanitizePin(pin);
            if (clean.Length >= MinPinLength)
            {
                if (!string.Equals(_pin, clean, StringComparison.Ordinal))
                {
                    _pin = clean;
                    _sessionToken = GenerateToken();
                }
            }
            else if (enabled && _pin.Length < MinPinLength)
            {
                _pin = GeneratePin();
                _sessionToken = GenerateToken();
            }

            if (!enabled)
            {
                _failures.Clear();
            }

            return _pin;
        }
    }

    /// <summary>Generates a fresh random 6-digit PIN and invalidates all previous session cookies.</summary>
    public string RegeneratePin()
    {
        lock (_gate)
        {
            _pin = GeneratePin();
            _sessionToken = GenerateToken();
            _failures.Clear();
            return _pin;
        }
    }

    /// <summary>Returns true if PIN lock is disabled or the request carries a valid PIN/session cookie.</summary>
    public bool IsAuthorized(MediaHttpRequest request) => IsAuthorized(request, out _);

    /// <summary>
    /// Returns true if PIN lock is disabled or the request carries a valid PIN
    /// or session cookie. Wrong PIN headers share the same per-IP brute-force
    /// window as <c>/auth</c>, so a header cannot bypass the lockout. The PIN
    /// is never accepted from the query string (it would leak into history).
    /// </summary>
    public bool IsAuthorized(MediaHttpRequest request, out bool rateLimited)
    {
        rateLimited = false;
        string expectedPin;
        string expectedToken;
        lock (_gate)
        {
            if (!_enabled || _pin.Length < MinPinLength) return true;
            expectedPin = _pin;
            expectedToken = _sessionToken;
        }

        string? headerPin = request.Header(PinHeaderName);
        if (!string.IsNullOrEmpty(headerPin))
        {
            return TryCheckPin(request.RemoteAddress, headerPin.Trim(), expectedPin, out rateLimited);
        }

        string? cookieHeader = request.Header("Cookie");
        if (!string.IsNullOrEmpty(cookieHeader))
        {
            string? token = ExtractCookie(cookieHeader, AuthCookieName);
            if (ConstantTimeEquals(token, expectedToken)) return true;
        }

        return false;
    }

    /// <summary>Verifies a submitted PIN with per-IP brute-force protection and issues a session token.</summary>
    public bool TryAuthenticate(string remoteIp, string? submittedPin, out bool rateLimited, out string sessionToken)
    {
        rateLimited = false;
        sessionToken = string.Empty;
        string expectedPin;
        lock (_gate)
        {
            if (!_enabled || _pin.Length < MinPinLength)
            {
                sessionToken = _sessionToken;
                return true;
            }
            expectedPin = _pin;
        }

        if (!TryCheckPin(remoteIp, submittedPin?.Trim() ?? string.Empty, expectedPin, out rateLimited))
        {
            return false;
        }

        lock (_gate)
        {
            sessionToken = _sessionToken;
        }
        return true;
    }

    /// <summary>Seconds remaining in the current per-IP lockout, or 0 when the IP may try again.</summary>
    public int RetryAfterSeconds(string? remoteIp)
    {
        string ip = string.IsNullOrWhiteSpace(remoteIp) ? "unknown" : remoteIp.Trim();
        if (!_failures.TryGetValue(ip, out FailureBucket? bucket)) return 0;

        lock (bucket)
        {
            TimeSpan remaining = bucket.LockedUntil - DateTimeOffset.UtcNow;
            return remaining > TimeSpan.Zero ? Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds)) : 0;
        }
    }

    private bool TryCheckPin(string? remoteIp, string? submittedPin, string expectedPin, out bool rateLimited)
    {
        rateLimited = false;
        string ip = string.IsNullOrWhiteSpace(remoteIp) ? "unknown" : remoteIp.Trim();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        FailureBucket bucket = _failures.GetOrAdd(ip, _ => new FailureBucket());
        lock (bucket)
        {
            if (now < bucket.LockedUntil)
            {
                rateLimited = true;
                return false;
            }

            if (now - bucket.WindowStart >= FailureWindow)
            {
                bucket.WindowStart = now;
                bucket.Count = 0;
            }

            if (bucket.Count >= MaxFailuresPerWindow)
            {
                LockBucket(bucket, now);
                rateLimited = true;
                return false;
            }
        }

        if (ConstantTimeEquals(submittedPin, expectedPin))
        {
            _failures.TryRemove(ip, out _);
            return true;
        }

        lock (bucket)
        {
            if (now < bucket.LockedUntil)
            {
                rateLimited = true;
                return false;
            }

            if (now - bucket.WindowStart >= FailureWindow)
            {
                bucket.WindowStart = now;
                bucket.Count = 0;
            }

            bucket.Count++;
            if (bucket.Count >= MaxFailuresPerWindow)
            {
                LockBucket(bucket, now);
                rateLimited = true;
            }
        }

        return false;
    }

    /// <summary>Locks one IP with exponential backoff: 30s, 60s, 2m ... capped at 15 minutes.</summary>
    private static void LockBucket(FailureBucket bucket, DateTimeOffset now)
    {
        bucket.Count = 0;
        bucket.WindowStart = now;
        bucket.Lockouts = Math.Min(bucket.Lockouts + 1, 10);
        double factor = Math.Pow(2, bucket.Lockouts - 1);
        TimeSpan duration = TimeSpan.FromTicks(Math.Min(
            MaxLockout.Ticks,
            (long)(BaseLockout.Ticks * factor)));
        bucket.LockedUntil = now + duration;
    }

    public static string SanitizePin(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var sb = new StringBuilder(MaxPinLength);
        foreach (char c in raw)
        {
            if (c is >= '0' and <= '9')
            {
                sb.Append(c);
                if (sb.Length == MaxPinLength) break;
            }
        }
        return sb.Length >= MinPinLength ? sb.ToString() : string.Empty;
    }

    private static string GeneratePin() =>
        RandomNumberGenerator.GetInt32(100000, 1000000).ToString(CultureInfo.InvariantCulture);

    private static string GenerateToken()
    {
        byte[] bytes = new byte[24];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static bool ConstantTimeEquals(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        byte[] ba = Encoding.UTF8.GetBytes(a);
        byte[] bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    private static string? ExtractCookie(string cookieHeader, string name)
    {
        string[] parts = cookieHeader.Split(';');
        foreach (string part in parts)
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string k = part[..eq].Trim();
            if (k.Equals(name, StringComparison.Ordinal))
            {
                return part[(eq + 1)..].Trim();
            }
        }
        return null;
    }

    private sealed class FailureBucket
    {
        public DateTimeOffset WindowStart = DateTimeOffset.UtcNow;
        public int Count;
        public int Lockouts;
        public DateTimeOffset LockedUntil = DateTimeOffset.MinValue;
    }
}
