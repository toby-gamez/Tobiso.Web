using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Tobiso.Web.Shared.Security;

namespace Tobiso.Api.Authentication;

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
            Logger.LogWarning("[BasicAuth] Rejected {Ip}: admin login is locked out", clientIp);
            return Task.FromResult(AuthenticateResult.Fail("Too many failed attempts"));
        }

        // The plaintext Auth:Basic:Password is a Development convenience only; anywhere else the
        // PBKDF2 Auth:Basic:PasswordHash is required.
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

        var userId = _config["Auth:Basic:UserId"] ?? Guid.Empty.ToString();
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim(ClaimTypes.Name, username),
            new Claim("role", AuthPolicies.AdminRole),
        };

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }
}
