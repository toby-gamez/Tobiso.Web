using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Tobiso.Web.Shared.Security;

namespace Tobiso.Web.Files.Authentication;

/// <summary>
/// Basic auth for uploads. Same rules as the API's admin credential: PBKDF2 hash
/// (<c>Auth:Basic:PasswordHash</c>), constant-time comparison and a lockout against online guessing.
/// The plaintext <c>Auth:Basic:Password</c> is accepted only in Development.
/// </summary>
public class BasicAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly IConfiguration _config;
    private readonly IHostEnvironment _environment;

    public BasicAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IConfiguration config,
        IHostEnvironment environment)
        : base(options, logger, encoder)
    {
        _config = config;
        _environment = environment;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var authHeader = Request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(authHeader))
            return Task.FromResult(AuthenticateResult.Fail("Missing Authorization Header"));

        if (!AdminCredentials.TryParseBasic(authHeader, out var username, out var password))
            return Task.FromResult(AuthenticateResult.Fail("Invalid Authorization Header"));

        var clientIp = Context.Connection.RemoteIpAddress?.ToString();
        if (AdminLoginThrottle.IsLockedOut(clientIp))
        {
            Logger.LogWarning("[BasicAuth] Rejected {Ip}: locked out after repeated failures", clientIp);
            return Task.FromResult(AuthenticateResult.Fail("Too many failed attempts"));
        }

        var valid = AdminCredentials.Verify(username, password,
            _config["Auth:Basic:Username"],
            _config["Auth:Basic:PasswordHash"],
            _config["Auth:Basic:Password"],
            allowPlaintext: _environment.IsDevelopment());

        if (!valid)
        {
            AdminLoginThrottle.RecordFailure(clientIp);
            Logger.LogWarning("[BasicAuth] Invalid credentials from {Ip}", clientIp);
            return Task.FromResult(AuthenticateResult.Fail("Invalid Username or Password"));
        }
        AdminLoginThrottle.RecordSuccess(clientIp);

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, _config["Auth:Basic:UserId"] ?? Guid.Empty.ToString()),
            new Claim(ClaimTypes.Name, username),
        };

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }
}
