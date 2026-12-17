using Tobiso.Web.Shared.Security;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tobiso.Api.Authentication;
using Tobiso.Web.Domain.Entities;

namespace Tobiso.Web.App.Authentication;

public class JwtTokenService
{
    private readonly IConfiguration _config;
    private readonly ILogger<JwtTokenService> _logger;
    private readonly IHostEnvironment _environment;

    public JwtTokenService(IConfiguration config, ILogger<JwtTokenService> logger, IHostEnvironment environment)
    {
        _config = config;
        _logger = logger;
        _environment = environment;
    }

    public static readonly TimeSpan StudentTokenLifetime = TimeSpan.FromDays(30);

    public string GenerateStudentToken(AppUser user)
    {
        var secret  = _config["Auth:Jwt:Secret"]!;
        var issuer  = _config["Auth:Jwt:Issuer"]   ?? "tobiso";
        var audience = _config["Auth:Jwt:Audience"] ?? "tobiso";
        var expiry  = DateTime.UtcNow.Add(StudentTokenLifetime);

        var extra = new Dictionary<string, string>
        {
            ["email"]   = user.Email,
            ["role"]    = "student",
            ["credits"] = user.Credits.ToString(),
            // Revocation: the token is only honoured while this still matches the user's stamp.
            [SessionCookies.SecurityStampClaim] = user.SecurityStamp
        };
        if (!string.IsNullOrEmpty(user.AvatarUrl))
            extra["avatar"] = user.AvatarUrl;

        return CreateToken(secret, user.Id.ToString(), user.DisplayName, issuer, audience, expiry, extraClaims: extra);
    }

    public LoginResult? GenerateToken(string username, string password, string? clientIp = null, string? totp = null,
        string? deviceToken = null, bool rememberDevice = false)
    {
        if (AdminLoginThrottle.IsLockedOut(clientIp))
        {
            _logger.LogWarning("JWT login rejected - {Ip} is locked out after repeated failures", clientIp);
            return null;
        }

        var userId = _config["Auth:Basic:UserId"] ?? "1";

        // Same check as BasicAuthHandler; plaintext Auth:Basic:Password only in Development.
        var valid = AdminCredentials.Verify(username, password,
            _config["Auth:Basic:Username"],
            _config["Auth:Basic:PasswordHash"],
            _config["Auth:Basic:Password"],
            allowPlaintext: _environment.IsDevelopment());

        // Optional second factor. Enforced only when a TOTP secret is configured, so existing
        // deployments are unaffected until they opt in via Auth:Basic:TotpSecret. A wrong or
        // missing code counts as a failed attempt for lockout purposes.
        // A valid trusted-device token (issued after an earlier successful TOTP) stands in for the code.
        string? newDeviceToken = null;
        if (valid)
        {
            var totpSecret = _config["Auth:Basic:TotpSecret"];
            var jwtSecret = _config["Auth:Jwt:Secret"];
            if (!string.IsNullOrWhiteSpace(totpSecret))
            {
                var trusted = !string.IsNullOrWhiteSpace(jwtSecret) &&
                              TrustedDevice.Verify(deviceToken, username, jwtSecret, totpSecret);
                if (!trusted)
                {
                    if (!TotpValidator.Verify(totpSecret, totp))
                    {
                        valid = false;
                        _logger.LogWarning("JWT login failed - invalid or missing TOTP code from {Ip}", clientIp);
                    }
                    else if (rememberDevice && !string.IsNullOrWhiteSpace(jwtSecret))
                    {
                        newDeviceToken = TrustedDevice.Create(username, jwtSecret, totpSecret);
                    }
                }
            }
        }

        if (!valid)
        {
            AdminLoginThrottle.RecordFailure(clientIp);
            _logger.LogWarning("JWT login failed - invalid credentials from {Ip}", clientIp);
            return null;
        }
        AdminLoginThrottle.RecordSuccess(clientIp);

        var secret = _config["Auth:Jwt:Secret"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            _logger.LogError("Auth:Jwt:Secret is not configured - JWT login unavailable");
            throw new InvalidOperationException("JWT secret is not configured.");
        }

        var issuer   = _config["Auth:Jwt:Issuer"]   ?? "tobiso";
        var audience = _config["Auth:Jwt:Audience"] ?? "tobiso";
        var expiry   = DateTime.UtcNow.AddHours(
            int.TryParse(_config["Auth:Jwt:ExpiryHours"], out var h) ? h : 24);

        var jwt = CreateToken(secret, userId, username ?? string.Empty, issuer, audience, expiry,
            extraClaims: new Dictionary<string, string> { ["role"] = AuthPolicies.AdminRole });
        return new LoginResult(jwt, newDeviceToken);
    }

    private string CreateToken(string secret, string userId, string username,
        string issuer, string audience, DateTime expiry,
        Dictionary<string, string>? extraClaims = null)
    {
        var header = JsonSerializer.Serialize(new { alg = "HS256", typ = "JWT" });

        var payloadDict = new Dictionary<string, object>
        {
            ["sub"]            = userId,
            ["unique_name"]    = username,
            ["name"]           = username,
            ["nameidentifier"] = userId,
            ["jti"]            = Guid.NewGuid().ToString(),
            ["exp"]            = new DateTimeOffset(expiry).ToUnixTimeSeconds(),
            ["iss"]            = issuer,
            ["aud"]            = audience
        };
        if (extraClaims != null)
            foreach (var kv in extraClaims)
                payloadDict[kv.Key] = kv.Value;

        var payload = JsonSerializer.Serialize(payloadDict);

        var headerBase64   = Base64UrlEncode(Encoding.UTF8.GetBytes(header));
        var payloadBase64  = Base64UrlEncode(Encoding.UTF8.GetBytes(payload));
        var signingInput   = $"{headerBase64}.{payloadBase64}";
        var keyBytes       = Encoding.UTF8.GetBytes(secret);
        var signature      = HMACSHA256.HashData(keyBytes, Encoding.UTF8.GetBytes(signingInput));
        var signatureBase64 = Base64UrlEncode(signature);

        var token = $"{headerBase64}.{payloadBase64}.{signatureBase64}";
        _logger.LogInformation("JWT token issued for user {Username}, expires {Expiry:u}", username, expiry);
        return token;
    }

    private static string Base64UrlEncode(byte[] data)
    {
        return Convert.ToBase64String(data)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}

public record LoginRequest(string Username, string Password, string? Totp = null,
    string? DeviceToken = null, bool RememberDevice = false);

public record LoginResult(string Token, string? DeviceToken);