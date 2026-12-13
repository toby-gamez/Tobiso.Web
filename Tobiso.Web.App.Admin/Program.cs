using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using Refit;
using Serilog;
using System.Net;
using System.Text;
using System.Threading.RateLimiting;
using Tobiso.Api.Authentication;
using Tobiso.Api.Infrastructure.Data;
using Tobiso.Web.Api.Services;
using Tobiso.Web.App.Admin.Components;
using Tobiso.Web.App.Authentication;
using Tobiso.Web.App.Handlers;
using Tobiso.Web.Shared.Interfaces;

var builder = WebApplication.CreateBuilder(args);

Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .CreateLogger();

builder.Host.UseSerilog();

var services = builder.Services;

// Add services
services.Configure<BasicAuthOptions>(builder.Configuration.GetSection("Auth:Basic"));
services.AddScoped(sp =>
{
    var httpClientHandler = new HttpClientHandler();
    
    // In development, bypass SSL certificate validation
    if (builder.Environment.IsDevelopment())
    {
        httpClientHandler.ServerCertificateCustomValidationCallback = (message, cert, chain, errors) => true;
    }
    
    return new HttpClient(httpClientHandler)
    {
        BaseAddress = new Uri(builder.Configuration["Api:BaseAddress"] ?? "https://localhost:7270"),
    };
});
services.AddHttpContextAccessor();

services.AddDbContext<TobisoDbContext>(options =>
{
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"));
});

// Per-call DbContexts for services shared with the main app (see Tobiso.Web.App/Program.cs).
services.AddSingleton<IDbContextFactory<TobisoDbContext>, TobisoDbContextFactory>();

var jwtSecret = builder.Configuration["Auth:Jwt:Secret"] ?? "";
if (Encoding.UTF8.GetByteCount(jwtSecret) < 32)
    throw new InvalidOperationException(
        $"Auth:Jwt:Secret must be at least 32 characters (got {jwtSecret.Length}). " +
        "Set the AUTH__JWT__SECRET environment variable to a longer value.");

services
    .AddAuthentication("SmartAuth")
    .AddPolicyScheme("SmartAuth", "JWT or Basic", options =>
    {
        // Basic only when asked for; everything else (Bearer header or the session cookie) is JWT.
        options.ForwardDefaultSelector = ctx =>
        {
            var auth = ctx.Request.Headers.Authorization.FirstOrDefault();
            return auth?.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase) == true
                ? BasicAuthConstants.Scheme
                : "Bearer";
        };
    })
    .AddScheme<ManualJwtAuthOptions, ManualJwtAuthHandler>("Bearer", options =>
    {
        options.Secret           = jwtSecret;
        options.ValidIssuer      = builder.Configuration["Auth:Jwt:Issuer"]   ?? "tobiso";
        options.ValidAudience    = builder.Configuration["Auth:Jwt:Audience"] ?? "tobiso";
        options.ValidateIssuer   = true;
        options.ValidateAudience = true;
        options.ValidateLifetime = true;
        options.CookieName       = SessionCookies.Admin;
        // CredentialStore forwards it as Bearer on server-side calls to the main app's API.
        options.IncludeRawTokenClaim = true;
    })
    .AddScheme<AuthenticationSchemeOptions, BasicAuthHandler>(BasicAuthConstants.Scheme, null);

services.AddTobisoAuthorization();

// No-op today (IIS in-process hosting, no proxy in front - see Tobiso.Web.App/Program.cs for
// the full explanation); kept so this app is already correct if a CDN/WAF is ever added.
services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var proxy in builder.Configuration.GetSection("Proxy:KnownProxies").Get<string[]>() ?? [])
    {
        if (IPAddress.TryParse(proxy, out var ip))
            options.KnownProxies.Add(ip);
    }
    foreach (var network in builder.Configuration.GetSection("Proxy:KnownNetworks").Get<string[]>() ?? [])
    {
        var parts = network.Split('/');
        if (parts.Length == 2 && IPAddress.TryParse(parts[0], out var netIp) && int.TryParse(parts[1], out var prefix))
            options.KnownIPNetworks.Add(new System.Net.IPNetwork(netIp, prefix));
    }
});

services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Partitioned per client IP: a single shared window let anyone lock every user out of
    // login with 5 requests a minute. 20/min leaves room for a school class behind one NAT IP.
    options.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(1),
            PermitLimit = 20,
            QueueLimit = 0
        }));
});

// Add Blazor authentication
services.AddCascadingAuthenticationState();
services.AddScoped<AuthenticationStateProvider, AdminRevalidatingAuthStateProvider>();

services.AddRazorComponents().AddInteractiveServerComponents();
// Antiforgery cookie must only travel over HTTPS (see Tobiso.Web.App/Program.cs for the reason).
services.AddAntiforgery(options => options.Cookie.SecurePolicy = Microsoft.AspNetCore.Http.CookieSecurePolicy.Always);
// HSTS: a year instead of the framework's 30-day default (see Tobiso.Web.App/Program.cs).
services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
    // Preload intentionally off: it is hard to undo and needs every subdomain on HTTPS permanently.
    options.Preload = false;
});
services.AddScoped<ICategoryService, CategoryService>();
services
    .AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(
            new System.Text.Json.Serialization.JsonStringEnumConverter()
        );
    });
services.AddEndpointsApiExplorer();

            services.AddScoped<IPostService, PostService>();
            services.AddScoped<IPostVersionService, PostVersionService>();
            services.AddScoped<IGradeService, GradeService>();
services.AddScoped<IQuestionService, QuestionService>();
services.AddScoped<IExplanationService, ExplanationService>();
services.AddScoped<IEventService, EventService>();
services.AddScoped<IClassService, ClassService>();
services.AddScoped<IStudyMaterialService, StudyMaterialService>();
services.AddScoped<IDutyService, DutyService>();
services.AddHttpClient<ITimetableService, TimetableService>(c => c.Timeout = TimeSpan.FromSeconds(15));
services.AddScoped<IRelatedPostService, RelatedPostService>();
services.AddScoped<IPushNotificationService, PushNotificationService>();
services.AddScoped<IFeedbackService, FeedbackService>();
services.AddScoped<IAdminUserService, AdminUserService>();
services.AddScoped<IInteractiveExerciseService, InteractiveExerciseService>();

// Kronika (interactive history timeline)
services.AddMemoryCache();
services.AddScoped<IChronicleItemService, ChronicleItemService>();
services.AddScoped<IChronicleCategoryService, ChronicleCategoryService>();
services.AddScoped<IChronicleLinkService, ChronicleLinkService>();
services.AddScoped<IChroniclePeriodizationService, ChroniclePeriodizationService>();
services.AddScoped<IChronicleRegionService, ChronicleRegionService>();
services.AddScoped<IChroniclePolityService, ChroniclePolityService>();
services.AddScoped<IChronicleAxisService, ChronicleAxisService>();
services.AddScoped<IChronicleImportService, ChronicleImportService>();

services.AddScoped<CredentialStore>();
services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, CredentialCircuitHandler>();
services.AddTransient<AuthenticationHeaderHandler>();
services.AddTransient<HttpLoggingHandler>();

services
    .AddRefitClient<ITobisoWebApi>()
    .ConfigureHttpClient(c =>
    {
        var baseAddress = builder.Configuration["Api:BaseAddress"];
        if (string.IsNullOrEmpty(baseAddress))
        {
            throw new InvalidOperationException("API base address is not configured.");
        }
        c.BaseAddress = new Uri(baseAddress);
        c.Timeout = TimeSpan.FromMinutes(5); // 5 minut pro upload
    })
    .ConfigurePrimaryHttpMessageHandler(() =>
    {
        var handler = new HttpClientHandler();
        
        // In development, bypass SSL certificate validation
        if (builder.Environment.IsDevelopment())
        {
            handler.ServerCertificateCustomValidationCallback = (message, cert, chain, errors) => true;
        }
        
        return handler;
    })
    .AddHttpMessageHandler<AuthenticationHeaderHandler>()
    .AddHttpMessageHandler<HttpLoggingHandler>();

services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "Tobiso API", Version = "v1" });

    options.AddSecurityDefinition(
        "basic",
        new OpenApiSecurityScheme
        {
            Name = "Authorization",
            Type = SecuritySchemeType.Http,
            Scheme = "basic",
            In = ParameterLocation.Header,
            Description = "Enter your username and password for Basic Authentication",
        }
    );

    options.AddSecurityRequirement(
        new OpenApiSecurityRequirement
        {
            {
                new OpenApiSecurityScheme
                {
                    Reference = new OpenApiReference
                    {
                        Type = ReferenceType.SecurityScheme,
                        Id = "basic",
                    },
                },
                Array.Empty<string>()
            },
        }
    );
});

var app = builder.Build();

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
else
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// HTTPS redirection is handled by the reverse proxy in production
if (!app.Environment.IsProduction())
{
    app.UseHttpsRedirection();
}

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; " +
        "script-src 'self' https://cdn.jsdelivr.net 'unsafe-inline'; " +
        "style-src 'self' https://cdn.jsdelivr.net https://cdnjs.cloudflare.com https://fonts.googleapis.com 'unsafe-inline'; " +
        "font-src 'self' https://cdn.jsdelivr.net https://cdnjs.cloudflare.com https://fonts.gstatic.com; " +
        "img-src 'self' https: data:; " +
        "media-src 'self' https:; " +
        "connect-src 'self'; " +
        "frame-ancestors 'none'";
    await next();
});

app.UseStaticFiles();
app.UseRouting();

// Redirect 401 to login page (pages only - API callers, including the login fetch, need the real status).
// Must wrap UseAuthentication/UseAuthorization: the authorization middleware short-circuits with the
// 401 itself, so a middleware registered after it never sees the response.
app.Use(async (context, next) =>
{
    await next();
    if (context.Response.StatusCode == StatusCodes.Status401Unauthorized
        && !context.Response.HasStarted
        && !context.Request.Path.StartsWithSegments("/login")
        && !context.Request.Path.StartsWithSegments("/api")
        && !context.Request.Path.StartsWithSegments("/_"))
    {
        context.Response.Redirect("/login");
    }
});

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();

app.MapControllers();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
