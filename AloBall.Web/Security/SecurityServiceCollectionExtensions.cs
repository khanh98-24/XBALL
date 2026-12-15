using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace AloBall.Web.Security;

public static class SecurityPolicyNames
{
    public const string AuthStrict = "AuthStrict";
    public const string SensitiveWrite = "SensitiveWrite";
    public const string ImageProxy = "ImageProxy";
}

/// <summary>
/// Registers and activates the Xball Core Security Module:
/// - Hardened Identity password, lockout, and SecurityStamp policies
/// - Production-strict Cookies & Antiforgery
/// - Tiered Rate Limiting (anti-brute-force, anti-spam, anti-DoS)
/// - SSRF-hardened Image Proxy client
/// - Defense-in-depth HTTP Security Headers & CSP
/// - Structured Security Audit Logging
/// - Hardened Reverse Proxy ForwardedHeaders & Kestrel request bounds
/// </summary>
public static class SecurityServiceCollectionExtensions
{
    public static IServiceCollection AddAloBallSecurity(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        services.Configure<SecurityOptions>(configuration.GetSection(SecurityOptions.SectionName));
        services.Configure<LegalEntityOptions>(opts =>
        {
            configuration.GetSection(LegalEntityOptions.SectionName).Bind(opts);
            opts.ApplyEnvironmentOverrides();
        });
        services.Configure<EmailDeliveryOptions>(configuration.GetSection(EmailDeliveryOptions.SectionName));
        services.Configure<PhoneOtpOptions>(configuration.GetSection(PhoneOtpOptions.SectionName));

        var securityOptions = configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>() ?? new SecurityOptions();

        // Task #3: Tighten AllowedHosts on Production so wildcard '*' cannot allow Host Header Injection
        if (environment.IsProduction())
        {
            var configuredHosts = Environment.GetEnvironmentVariable("ALLOWED_HOSTS")
                ?? configuration["AllowedHosts"];
            if (string.IsNullOrWhiteSpace(configuredHosts) || configuredHosts.Trim() == "*")
            {
                configuredHosts = securityOptions.ProductionAllowedHosts;
            }
            var hostList = configuredHosts
                .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(h => h != "*")
                .ToList();

            // Automatically trust Vercel's own per-deployment system hostnames if running on Vercel
            foreach (var vercelEnvKey in new[] { "VERCEL_URL", "VERCEL_BRANCH_URL", "VERCEL_PROJECT_PRODUCTION_URL" })
            {
                var vh = Environment.GetEnvironmentVariable(vercelEnvKey)?.Trim();
                if (!string.IsNullOrWhiteSpace(vh) && !vh.Contains('*') && !vh.Contains('/'))
                {
                    hostList.Add(vh);
                }
            }

            hostList = hostList.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            if (hostList.Count > 0)
            {
                services.Configure<HostFilteringOptions>(options =>
                {
                    options.AllowedHosts = hostList;
                    options.AllowEmptyHosts = false;
                });
            }
        }

        // 1. Audit Logger, Compliance Services, No-Code Settings & Hardened Image Proxy HttpClient
        services.AddMemoryCache();
        services.AddSingleton<ISecurityAuditLogger, SecurityAuditLogger>();
        services.AddHttpClient(SafeImageProxyService.NamedClientName)
            .ConfigurePrimaryHttpMessageHandler(SafeImageProxyService.CreateHardenedHandler);
        services.AddScoped<ISafeImageProxyService, SafeImageProxyService>();
        services.AddScoped<ISecurityEmailSender, SecurityEmailSender>();
        services.AddScoped<ISystemSettingsService, SystemSettingsService>();
        services.AddScoped<IAdminAuditService, AdminAuditService>();
        services.AddScoped<IPhoneOtpService, PhoneOtpService>();
        services.AddScoped<IEmailLoginOtpService, EmailLoginOtpService>();
        services.AddScoped<IPolicyConsentService, PolicyConsentService>();
        services.AddScoped<IContentModerationService, ContentModerationService>();

        // 2. Harden Identity Lockout, Unique Email, and SecurityStamp revalidation
        services.Configure<IdentityOptions>(options =>
        {
            options.User.RequireUniqueEmail = true;

            // Lockout protection against credential stuffing & password brute force
            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);

            // Balanced password strength: minimum 8 chars + at least 1 digit + 1 letter
            // (Compatible with existing seeded dev/test passwords like Owner@123456 while blocking trivial '111111')
            options.Password.RequiredLength = 8;
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequiredUniqueChars = 4;
        });

        services.Configure<SecurityStampValidatorOptions>(options =>
        {
            // Revalidate session security stamp every 10 minutes so password resets / lockouts invalidate active cookies promptly
            options.ValidationInterval = TimeSpan.FromMinutes(10);
        });

        // 3. Production-strict Cookies & Antiforgery
        var cookieSecurePolicy = environment.IsProduction()
            ? CookieSecurePolicy.Always
            : CookieSecurePolicy.SameAsRequest;

        services.ConfigureApplicationCookie(options =>
        {
            options.LoginPath = "/Account/Login";
            options.AccessDeniedPath = "/Account/AccessDenied";
            options.Cookie.Name = ".AloBall.Identity";
            options.Cookie.HttpOnly = true;
            options.Cookie.IsEssential = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = cookieSecurePolicy;
            options.ExpireTimeSpan = TimeSpan.FromDays(14);
            options.SlidingExpiration = true;
        });

        services.AddAntiforgery(options =>
        {
            options.HeaderName = "RequestVerificationToken";
            options.Cookie.Name = ".AloBall.Antiforgery";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = cookieSecurePolicy;
        });

        // 4. HSTS configuration for Production
        services.AddHsts(options =>
        {
            options.Preload = false;
            options.IncludeSubDomains = true;
            options.MaxAge = TimeSpan.FromDays(365);
        });

        // 5. Request body & multipart form size caps (anti large-payload DoS)
        services.Configure<FormOptions>(options =>
        {
            options.MultipartBodyLengthLimit = 12 * 1024 * 1024; // 12 MB max upload
            options.ValueLengthLimit = 2 * 1024 * 1024;          // 2 MB max single form field (accommodates Base64 MiniFace)
            options.ValueCountLimit = 2048;
        });

        // 6. Hardened ForwardedHeaders (forward IP & Proto ONLY; do NOT blindly trust X-Forwarded-Host -> prevents Host Header Injection)
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 2;
            options.KnownNetworks.Clear();
            options.KnownProxies.Clear();
        });

        // 7. Tiered Rate Limiting (anti-brute-force, anti-scraping, anti-spam, Layer-7 DoS defense)
        bool rateLimitingEnabled = securityOptions.EnableRateLimiting && !environment.IsEnvironment("Testing");

        services.AddRateLimiter(limiterOptions =>
        {
            limiterOptions.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            limiterOptions.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                var audit = context.HttpContext.RequestServices.GetService<ISecurityAuditLogger>();
                var actor = context.HttpContext.User?.FindFirstValue(ClaimTypes.NameIdentifier);
                audit?.LogEvent(
                    SecurityEventType.RateLimitExceeded,
                    context.HttpContext,
                    actor,
                    "Request throttled by Xball rate limiter.");

                var accept = context.HttpContext.Request.Headers.Accept.ToString();
                if (accept.Contains("application/json", StringComparison.OrdinalIgnoreCase) ||
                    context.HttpContext.Request.Path.StartsWithSegments("/api"))
                {
                    context.HttpContext.Response.ContentType = "application/json; charset=utf-8";
                    await context.HttpContext.Response.WriteAsync(
                        "{\"error\":\"Bạn thao tác quá nhanh. Vui lòng thử lại sau ít phút.\",\"code\":\"RATE_LIMITED\"}",
                        cancellationToken);
                }
                else
                {
                    context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
                    await context.HttpContext.Response.WriteAsync(
                        "Quá nhiều yêu cầu trong thời gian ngắn. Vui lòng đợi một lát rồi thử lại.",
                        cancellationToken);
                }
            };

            limiterOptions.AddPolicy(SecurityPolicyNames.AuthStrict, httpContext =>
            {
                if (!rateLimitingEnabled) return RateLimitPartition.GetNoLimiter("testing");
                var key = $"auth:{InputSecurityHelper.GetClientIp(httpContext)}";
                return RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(3, securityOptions.RateLimits.AuthPerMinute),
                    Window = TimeSpan.FromMinutes(1),
                    SegmentsPerWindow = 4,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = 0
                });
            });

            limiterOptions.AddPolicy(SecurityPolicyNames.SensitiveWrite, httpContext =>
            {
                if (!rateLimitingEnabled) return RateLimitPartition.GetNoLimiter("testing");
                var userId = httpContext.User?.FindFirstValue(ClaimTypes.NameIdentifier);
                var key = !string.IsNullOrEmpty(userId)
                    ? $"write:u:{userId}"
                    : $"write:ip:{InputSecurityHelper.GetClientIp(httpContext)}";
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(5, securityOptions.RateLimits.SensitiveWritePerMinute),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
            });

            limiterOptions.AddPolicy(SecurityPolicyNames.ImageProxy, httpContext =>
            {
                if (!rateLimitingEnabled) return RateLimitPartition.GetNoLimiter("testing");
                var key = $"proxy:{InputSecurityHelper.GetClientIp(httpContext)}";
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(10, securityOptions.RateLimits.ImageProxyPerMinute),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
            });

            limiterOptions.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
            {
                if (!rateLimitingEnabled) return RateLimitPartition.GetNoLimiter("testing");

                var path = httpContext.Request.Path.Value ?? string.Empty;
                if (path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/lib/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/media/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/images/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/data/", StringComparison.OrdinalIgnoreCase))
                {
                    return RateLimitPartition.GetNoLimiter("static");
                }

                // Map tile bursts use a dedicated generous partition so smooth zooming/panning never starves normal browsing
                if (path.StartsWith("/api/pitches/tile/", StringComparison.OrdinalIgnoreCase))
                {
                    var tileKey = $"maptile:{InputSecurityHelper.GetClientIp(httpContext)}";
                    return RateLimitPartition.GetFixedWindowLimiter(tileKey, _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 360,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 24
                    });
                }

                var key = $"global:{InputSecurityHelper.GetClientIp(httpContext)}";
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(60, securityOptions.RateLimits.GlobalPerMinute),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
            });
        });

        return services;
    }

    public static WebApplication UseAloBallSecurityHeaders(this WebApplication app)
    {
        app.UseMiddleware<SecurityHeadersMiddleware>();
        return app;
    }

    public static WebApplication UseAloBallRateLimiting(this WebApplication app)
    {
        app.UseRateLimiter();
        return app;
    }

    public static WebApplication UseAloBallMaintenanceMode(this WebApplication app)
    {
        app.UseMiddleware<MaintenanceModeMiddleware>();
        return app;
    }
}
