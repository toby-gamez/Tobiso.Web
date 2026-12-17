using Tobiso.Web.Shared.Security;

namespace Tobiso.Web.Tests;

public class TrustedDeviceTests
{
    private const string Jwt = "jwt-secret-at-least-32-characters-long";
    private const string Totp = "GEZDGNBVGY3TQOJQ";

    [Fact]
    public void Verify_AcceptsFreshToken()
    {
        var token = TrustedDevice.Create("admin", Jwt, Totp);
        Assert.True(TrustedDevice.Verify(token, "admin", Jwt, Totp));
    }

    [Fact]
    public void Verify_RejectsOtherUser_Expired_Tampered_AndRotatedSecrets()
    {
        var now = DateTimeOffset.UtcNow;
        var token = TrustedDevice.Create("admin", Jwt, Totp, now);

        Assert.False(TrustedDevice.Verify(token, "other", Jwt, Totp, now));
        Assert.False(TrustedDevice.Verify(token, "admin", Jwt, Totp, now.AddDays(31)));
        Assert.False(TrustedDevice.Verify(token, "admin", Jwt, "OTHERSECRET", now));
        Assert.False(TrustedDevice.Verify(token, "admin", "different-jwt-secret-32-chars-long!!", Totp, now));
        Assert.False(TrustedDevice.Verify(token[..^1] + "0", "admin", Jwt, Totp, now));
        Assert.False(TrustedDevice.Verify(null, "admin", Jwt, Totp, now));
        Assert.False(TrustedDevice.Verify("garbage", "admin", Jwt, Totp, now));
    }
}
