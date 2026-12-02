using System.Security.Cryptography;
using System.Text;

namespace Tobiso.Web.Shared.Security;

/// <summary>
/// Checks a username/password against the configured admin credential (<c>Auth:Basic:*</c>).
/// Shared by every place that accepts it - Basic auth on the API, the JWT login and the Files
/// service - so they can't drift apart.
/// </summary>
public static class AdminCredentials
{
    /// <param name="expectedPasswordHash">PBKDF2 hash from <see cref="PasswordHasher.Hash"/>.</param>
    /// <param name="expectedPlaintextPassword">Legacy plaintext password; honoured only when
    /// <paramref name="allowPlaintext"/> is true (Development) and no hash is configured.</param>
    public static bool Verify(
        string? username, string? password,
        string? expectedUsername, string? expectedPasswordHash, string? expectedPlaintextPassword,
        bool allowPlaintext)
    {
        // An unconfigured username must never match an empty one.
        if (string.IsNullOrEmpty(expectedUsername)) return false;

        var usernameMatch = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(username ?? string.Empty),
            Encoding.UTF8.GetBytes(expectedUsername));

        bool passwordMatch;
        if (!string.IsNullOrEmpty(expectedPasswordHash))
        {
            passwordMatch = PasswordHasher.Verify(password ?? string.Empty, expectedPasswordHash);
        }
        else if (allowPlaintext && !string.IsNullOrEmpty(expectedPlaintextPassword))
        {
            passwordMatch = CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(password ?? string.Empty),
                Encoding.UTF8.GetBytes(expectedPlaintextPassword));
        }
        else
        {
            passwordMatch = false;
        }

        return usernameMatch && passwordMatch;
    }

    /// <summary>Splits a Basic auth payload on the first colon only, so passwords may contain ':'.</summary>
    public static bool TryParseBasic(string headerValue, out string username, out string password)
    {
        username = password = string.Empty;
        if (!headerValue.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(headerValue["Basic ".Length..].Trim()));
            var sep = decoded.IndexOf(':');
            if (sep < 0) return false;
            username = decoded[..sep];
            password = decoded[(sep + 1)..];
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
