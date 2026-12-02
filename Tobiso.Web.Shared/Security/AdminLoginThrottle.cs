using System.Collections.Concurrent;
using System.Net;

namespace Tobiso.Web.Shared.Security;

/// <summary>
/// Lockout for the shared admin credential. Basic auth is accepted on every admin endpoint
/// (not only the rate-limited AuthController), so without this the admin password could be guessed
/// without limit - and every guess costs a full PBKDF2 run, which also makes it a cheap CPU DoS.
/// Once locked out, attempts are rejected before the password is hashed.
/// <para>
/// Two layers: per client (an IPv4 address, or a whole IPv6 /64, because one IPv6 host usually
/// controls the entire /64 and could otherwise rotate addresses past the per-IP limit), and a
/// global cap across all clients against distributed guessing. The global cap can lock the owner
/// out for up to <see cref="GlobalWindow"/> during an attack - deliberate: a single shared admin
/// credential is worth more than an hour of admin availability.
/// </para>
/// In-memory and per-process, which is enough for a single IIS instance.
/// </summary>
public static class AdminLoginThrottle
{
    public const int MaxFailures = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public const int GlobalMaxFailures = 200;
    public static readonly TimeSpan GlobalWindow = TimeSpan.FromHours(1);

    private static readonly ConcurrentDictionary<string, (int Count, DateTime WindowStart)> _failures = new();

    private static readonly object _globalLock = new();
    private static int _globalCount;
    private static DateTime _globalWindowStart = DateTime.MinValue;

    public static bool IsLockedOut(string? ip)
    {
        if (IsGloballyLockedOut()) return true;

        var key = Key(ip);
        if (!_failures.TryGetValue(key, out var entry)) return false;
        if (DateTime.UtcNow - entry.WindowStart > Window)
        {
            _failures.TryRemove(key, out _);
            return false;
        }
        return entry.Count >= MaxFailures;
    }

    public static void RecordFailure(string? ip)
    {
        var now = DateTime.UtcNow;
        _failures.AddOrUpdate(Key(ip),
            _ => (1, now),
            (_, e) => now - e.WindowStart > Window ? (1, now) : (e.Count + 1, e.WindowStart));

        lock (_globalLock)
        {
            if (now - _globalWindowStart > GlobalWindow)
            {
                _globalWindowStart = now;
                _globalCount = 0;
            }
            _globalCount++;
        }

        // Keep memory bounded if many distinct clients fail.
        if (_failures.Count > 10_000)
        {
            foreach (var kv in _failures)
                if (now - kv.Value.WindowStart > Window)
                    _failures.TryRemove(kv.Key, out _);
        }
    }

    /// <summary>Clears this client's failures. The global counter is left alone, so one known-good
    /// login can't reset the cap for an ongoing distributed attack.</summary>
    public static void RecordSuccess(string? ip) => _failures.TryRemove(Key(ip), out _);

    public static bool IsGloballyLockedOut()
    {
        lock (_globalLock)
            return DateTime.UtcNow - _globalWindowStart <= GlobalWindow && _globalCount >= GlobalMaxFailures;
    }

    /// <summary>For tests only.</summary>
    public static void Reset()
    {
        _failures.Clear();
        lock (_globalLock)
        {
            _globalCount = 0;
            _globalWindowStart = DateTime.MinValue;
        }
    }

    /// <summary>IPv4 as-is (IPv4-mapped IPv6 unwrapped), IPv6 collapsed to its /64 prefix.</summary>
    public static string Key(string? ip)
    {
        if (string.IsNullOrEmpty(ip) || !IPAddress.TryParse(ip, out var addr)) return "unknown";
        if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
        if (addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return addr.ToString();

        var bytes = addr.GetAddressBytes();
        for (var i = 8; i < 16; i++) bytes[i] = 0;
        return new IPAddress(bytes) + "/64";
    }
}
