using System.Security.Cryptography;

namespace Tobiso.Web.Shared.Security;

/// <summary>
/// RFC 6238 TOTP verification (the scheme Google Authenticator / Authy / 1Password use):
/// HMAC-SHA1 over a 30-second time step, 6 digits. Used as an optional second factor on the
/// admin dashboard login; enrol by putting the Base32 secret in <c>Auth:Basic:TotpSecret</c>.
/// </summary>
public static class TotpValidator
{
    public const int Digits = 6;
    public const int PeriodSeconds = 30;

    /// <summary>
    /// True when <paramref name="code"/> is valid for <paramref name="base32Secret"/> right now.
    /// A ±1 step window (±30 s) absorbs clock skew. Constant-time compare per candidate step.
    /// </summary>
    public static bool Verify(string? base32Secret, string? code, DateTimeOffset? now = null, int window = 1)
    {
        if (string.IsNullOrWhiteSpace(base32Secret) || string.IsNullOrWhiteSpace(code))
            return false;

        code = code.Trim().Replace(" ", "");
        if (code.Length != Digits || !code.All(char.IsDigit))
            return false;

        byte[] key;
        try { key = Base32Decode(base32Secret); }
        catch { return false; }
        if (key.Length == 0) return false;

        var unixTime = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var step = unixTime / PeriodSeconds;

        for (var offset = -window; offset <= window; offset++)
        {
            var candidate = Compute(key, step + offset);
            // Constant-time compare so a near-miss can't be distinguished by timing.
            if (CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(candidate),
                    System.Text.Encoding.ASCII.GetBytes(code)))
                return true;
        }
        return false;
    }

    /// <summary>The current code, for tests and (optionally) enrolment tooling.</summary>
    public static string Compute(byte[] key, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);

        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(key, counter, hash);

        var off = hash[^1] & 0x0F;
        var binary = ((hash[off] & 0x7F) << 24)
                   | ((hash[off + 1] & 0xFF) << 16)
                   | ((hash[off + 2] & 0xFF) << 8)
                   | (hash[off + 3] & 0xFF);
        var otp = binary % (int)Math.Pow(10, Digits);
        return otp.ToString().PadLeft(Digits, '0');
    }

    // RFC 4648 Base32 (A-Z,2-7), case-insensitive, optional '=' padding and whitespace.
    public static byte[] Base32Decode(string input)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var clean = new string(input.Where(c => !char.IsWhiteSpace(c) && c != '=').ToArray())
            .ToUpperInvariant();
        if (clean.Length == 0) return [];

        var bits = 0;
        var value = 0;
        var output = new List<byte>(clean.Length * 5 / 8);
        foreach (var c in clean)
        {
            var idx = alphabet.IndexOf(c);
            if (idx < 0) throw new FormatException("Invalid Base32 character.");
            value = (value << 5) | idx;
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)((value >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }
        return output.ToArray();
    }
}
