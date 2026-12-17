using System.Security.Cryptography;
using System.Text;

namespace Tobiso.Web.Shared.Security;

/// <summary>
/// "Remember this device" token for the TOTP second factor: <c>username|expiryUnix|signature</c>,
/// HMAC-signed with a key derived from the JWT secret and the TOTP secret, so rotating either one
/// revokes every remembered device. Issued only after a successful TOTP check.
/// </summary>
public static class TrustedDevice
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    public static string Create(string username, string jwtSecret, string totpSecret, DateTimeOffset? now = null)
    {
        var expiry = (now ?? DateTimeOffset.UtcNow).Add(Lifetime).ToUnixTimeSeconds();
        var payload = $"{username}|{expiry}";
        return $"{payload}|{Sign(payload, jwtSecret, totpSecret)}";
    }

    public static bool Verify(string? token, string username, string jwtSecret, string totpSecret, DateTimeOffset? now = null)
    {
        if (string.IsNullOrEmpty(token)) return false;

        var parts = token.Split('|');
        if (parts.Length != 3) return false;
        if (!string.Equals(parts[0], username, StringComparison.Ordinal)) return false;
        if (!long.TryParse(parts[1], out var expiry) ||
            expiry < (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds()) return false;

        var expected = Encoding.UTF8.GetBytes(Sign($"{parts[0]}|{parts[1]}", jwtSecret, totpSecret));
        var actual = Encoding.UTF8.GetBytes(parts[2]);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string Sign(string payload, string jwtSecret, string totpSecret)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes($"trusted-device:{jwtSecret}:{totpSecret}"));
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload)));
    }
}
