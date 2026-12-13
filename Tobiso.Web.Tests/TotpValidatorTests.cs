using System.Text;
using Tobiso.Web.Shared.Security;

namespace Tobiso.Web.Tests;

public class TotpValidatorTests
{
    // RFC 6238 Appendix B shared secret ("12345678901234567890"), Base32-encoded.
    private const string Rfc6238SecretBase32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    [Theory]
    // (unix seconds, expected 6-digit code) from RFC 6238 Appendix B, SHA-1 rows, truncated to 6.
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    public void Compute_MatchesRfc6238TestVectors(long unixSeconds, string expected)
    {
        var key = TotpValidator.Base32Decode(Rfc6238SecretBase32);
        var step = unixSeconds / TotpValidator.PeriodSeconds;
        Assert.Equal(expected, TotpValidator.Compute(key, step));
    }

    [Fact]
    public void Verify_AcceptsCurrentCode()
    {
        var now = DateTimeOffset.UtcNow;
        var key = TotpValidator.Base32Decode(Rfc6238SecretBase32);
        var code = TotpValidator.Compute(key, now.ToUnixTimeSeconds() / TotpValidator.PeriodSeconds);
        Assert.True(TotpValidator.Verify(Rfc6238SecretBase32, code, now));
    }

    [Fact]
    public void Verify_AcceptsAdjacentStep_WithinSkewWindow()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1111111111L);
        // Code valid for the previous step should still pass with the default ±1 window.
        Assert.True(TotpValidator.Verify(Rfc6238SecretBase32, "081804", now));
    }

    [Fact]
    public void Verify_RejectsCodeOutsideWindow()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1111111111L);
        // A code two steps away (60s) is outside the default ±1 window.
        var key = TotpValidator.Base32Decode(Rfc6238SecretBase32);
        var farCode = TotpValidator.Compute(key, now.ToUnixTimeSeconds() / TotpValidator.PeriodSeconds + 2);
        Assert.False(TotpValidator.Verify(Rfc6238SecretBase32, farCode, now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]    // too short
    [InlineData("1234567")]  // too long
    [InlineData("abcdef")]   // non-numeric
    public void Verify_RejectsMalformedCodes(string? code)
    {
        Assert.False(TotpValidator.Verify(Rfc6238SecretBase32, code));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base32 $$$")]
    public void Verify_RejectsBadSecret(string? secret)
    {
        Assert.False(TotpValidator.Verify(secret, "287082", DateTimeOffset.FromUnixTimeSeconds(59L)));
    }

    [Fact]
    public void Verify_IgnoresSpacesInUserEnteredCode()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(59L);
        Assert.True(TotpValidator.Verify(Rfc6238SecretBase32, "287 082", now));
    }

    [Fact]
    public void Base32Decode_RoundTripsKnownValue()
    {
        // "12345678901234567890" ASCII == the RFC secret.
        var decoded = TotpValidator.Base32Decode(Rfc6238SecretBase32);
        Assert.Equal("12345678901234567890", Encoding.ASCII.GetString(decoded));
    }

    [Fact]
    public void Base32Decode_IsCaseAndPaddingInsensitive()
    {
        var upper = TotpValidator.Base32Decode("JBSWY3DP");
        var lowerPadded = TotpValidator.Base32Decode("jbswy3dp======");
        Assert.Equal(upper, lowerPadded);
        Assert.Equal("Hello", Encoding.ASCII.GetString(upper));
    }
}
