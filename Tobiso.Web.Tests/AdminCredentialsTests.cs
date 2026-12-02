using System.Text;
using Tobiso.Web.Shared.Security;

namespace Tobiso.Web.Tests;

// The throttle is static/process-wide: keep these tests out of parallel collections.
[Collection(nameof(AdminCredentialsTests))]
public class AdminCredentialsTests
{
    private static readonly string Hash = PasswordHasher.Hash("s3cret:with-colon");

    [Fact]
    public void Hash_VerifiesCorrectPassword_RejectsWrongOnes()
    {
        Assert.True(AdminCredentials.Verify("admin", "s3cret:with-colon", "admin", Hash, null, allowPlaintext: false));
        Assert.False(AdminCredentials.Verify("admin", "wrong", "admin", Hash, null, allowPlaintext: false));
        Assert.False(AdminCredentials.Verify("other", "s3cret:with-colon", "admin", Hash, null, allowPlaintext: false));
    }

    [Fact]
    public void Plaintext_OnlyWhenAllowed_AndNeverOverridesHash()
    {
        Assert.False(AdminCredentials.Verify("admin", "plain", "admin", null, "plain", allowPlaintext: false));
        Assert.True(AdminCredentials.Verify("admin", "plain", "admin", null, "plain", allowPlaintext: true));
        // With a hash configured, the plaintext value is ignored even in Development.
        Assert.False(AdminCredentials.Verify("admin", "plain", "admin", Hash, "plain", allowPlaintext: true));
    }

    [Fact]
    public void UnconfiguredCredential_NeverMatches()
    {
        Assert.False(AdminCredentials.Verify("", "", null, null, null, allowPlaintext: true));
        Assert.False(AdminCredentials.Verify("", "", "", null, "", allowPlaintext: true));
        Assert.False(AdminCredentials.Verify("admin", "", "admin", null, "", allowPlaintext: true));
    }

    [Fact]
    public void TryParseBasic_SplitsOnFirstColonOnly()
    {
        var header = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:pa:ss"));
        Assert.True(AdminCredentials.TryParseBasic(header, out var user, out var pass));
        Assert.Equal("admin", user);
        Assert.Equal("pa:ss", pass);

        Assert.False(AdminCredentials.TryParseBasic("Bearer abc", out _, out _));
        Assert.False(AdminCredentials.TryParseBasic("Basic !!!notbase64", out _, out _));
        Assert.False(AdminCredentials.TryParseBasic("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("nocolon")), out _, out _));
    }

    [Fact]
    public void Throttle_LocksOutClientAfterMaxFailures()
    {
        AdminLoginThrottle.Reset();
        for (var i = 0; i < AdminLoginThrottle.MaxFailures; i++)
        {
            Assert.False(AdminLoginThrottle.IsLockedOut("203.0.113.5"));
            AdminLoginThrottle.RecordFailure("203.0.113.5");
        }
        Assert.True(AdminLoginThrottle.IsLockedOut("203.0.113.5"));
        Assert.False(AdminLoginThrottle.IsLockedOut("203.0.113.6"));
        AdminLoginThrottle.Reset();
    }

    [Fact]
    public void Throttle_GroupsIpv6ByPrefix64()
    {
        AdminLoginThrottle.Reset();
        // An attacker rotating addresses inside their own /64 is still one client.
        for (var i = 0; i < AdminLoginThrottle.MaxFailures; i++)
            AdminLoginThrottle.RecordFailure($"2001:db8:1:2::{i + 1:x}");
        Assert.True(AdminLoginThrottle.IsLockedOut("2001:db8:1:2:ffff::1"));
        Assert.False(AdminLoginThrottle.IsLockedOut("2001:db8:1:3::1"));

        Assert.Equal("192.0.2.1", AdminLoginThrottle.Key("::ffff:192.0.2.1"));
        AdminLoginThrottle.Reset();
    }

    [Fact]
    public void Throttle_GlobalCapStopsDistributedGuessing()
    {
        AdminLoginThrottle.Reset();
        for (var i = 0; i < AdminLoginThrottle.GlobalMaxFailures; i++)
            AdminLoginThrottle.RecordFailure($"198.51.{i / 250}.{i % 250 + 1}");
        Assert.True(AdminLoginThrottle.IsLockedOut("192.0.2.200"));

        // A success from one client doesn't lift the global cap.
        AdminLoginThrottle.RecordSuccess("198.51.0.1");
        Assert.True(AdminLoginThrottle.IsGloballyLockedOut());
        AdminLoginThrottle.Reset();
    }
}
