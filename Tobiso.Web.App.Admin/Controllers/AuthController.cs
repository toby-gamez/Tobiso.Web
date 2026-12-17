using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using System.Text.Json;
using Tobiso.Api.Authentication;
using Tobiso.Web.Shared.Security;

namespace Tobiso.Web.App.Admin.Controllers;

[Route("api/[controller]")]
[ApiController]
[EnableRateLimiting("auth")]
public class AuthController(
    IConfiguration configuration,
    IWebHostEnvironment environment,
    IOptionsMonitor<ManualJwtAuthOptions> jwtOptions,
    ILogger<AuthController> logger) : ControllerBase
{
    private const string TrustedDeviceCookie = "tobiso_admin_device";

    [HttpGet("verify")]
    [Authorize(AuthenticationSchemes = BasicAuthConstants.Scheme)]
    public IActionResult VerifyCredentials()
    {
        // If we reach here, authentication was successful
        return Ok(new { authenticated = true, user = User.Identity?.Name });
    }

    // Signs the admin in: the main app issues the JWT, which is kept in an HttpOnly cookie on this
    // host so page script (and any XSS) can never read it.
    [HttpPost("session")]
    [AllowAnonymous]
    public async Task<IActionResult> CreateSession([FromBody] AdminLoginRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
            return BadRequest(new { message = "Username and password are required." });

        (string Token, string? DeviceToken)? login;
        try
        {
            Request.Cookies.TryGetValue(TrustedDeviceCookie, out var deviceToken);
            login = await RequestJwtTokenAsync(request.Username, request.Password, request.Totp,
                deviceToken, request.RememberDevice);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Admin login failed - token request error");
            return StatusCode(503, new { message = "Login is temporarily unavailable." });
        }

        if (login is not { } result)
            return Unauthorized(new { message = "Invalid username or password." });
        var token = result.Token;

        var principal = ManualJwtAuthHandler.ValidateToken(token, jwtOptions.Get("Bearer"));
        if (!AuthPolicies.IsAdmin(principal) || SessionCookies.GetExpiry(principal) is not { } expiry)
            return Unauthorized(new { message = "Invalid username or password." });

        SessionCookies.Append(Response, SessionCookies.Admin, token, expiry);
        if (result.DeviceToken != null)
            SessionCookies.Append(Response, TrustedDeviceCookie, result.DeviceToken,
                DateTimeOffset.UtcNow.Add(TrustedDevice.Lifetime));
        return Ok(new { });
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    public IActionResult Logout()
    {
        SessionCookies.Delete(Response, SessionCookies.Admin);
        return NoContent();
    }

    // Calls POST /api/auth/login on the main app. Returns null on invalid credentials.
    private async Task<(string Token, string? DeviceToken)?> RequestJwtTokenAsync(
        string username, string password, string? totp, string? deviceToken, bool rememberDevice)
    {
        var baseAddress = configuration["Api:BaseAddress"];
        if (string.IsNullOrEmpty(baseAddress))
            throw new InvalidOperationException("API base address is not configured.");

        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        // The admin password travels on this call - certificate checks stay on outside development.
        if (environment.IsDevelopment())
            handler.ServerCertificateCustomValidationCallback = (_, _, _, _) => true;

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri(baseAddress) };
        var payload = JsonSerializer.Serialize(new { username, password, totp, deviceToken, rememberDevice });
        var response = await httpClient.PostAsync("/api/auth/login",
            new StringContent(payload, System.Text.Encoding.UTF8, "application/json"));

        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.BadRequest)
            return null;
        response.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (!doc.RootElement.TryGetProperty("token", out var tokenProp) || tokenProp.GetString() is not { } jwt)
            return null;
        var device = doc.RootElement.TryGetProperty("deviceToken", out var d) && d.ValueKind == JsonValueKind.String
            ? d.GetString() : null;
        return (jwt, device);
    }
}

public record AdminLoginRequest(string Username, string Password, string? Totp = null, bool RememberDevice = false);
