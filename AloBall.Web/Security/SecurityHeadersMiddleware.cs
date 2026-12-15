using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace AloBall.Web.Security;

/// <summary>
/// Applies OWASP defense-in-depth HTTP security headers across all responses,
/// including per-request CSP nonces (eliminating 'unsafe-inline' from script-src)
/// and strict sandboxing on user-uploaded static files under /uploads/.
/// </summary>
public sealed class SecurityHeadersMiddleware
{
    public const string CspNonceContextKey = "Xball.CspNonce";

    private readonly RequestDelegate _next;
    private readonly IWebHostEnvironment _env;
    private readonly SecurityOptions _options;

    public SecurityHeadersMiddleware(
        RequestDelegate next,
        IWebHostEnvironment env,
        IOptions<SecurityOptions> options)
    {
        _next = next;
        _env = env;
        _options = options.Value;
    }

    public static string GetOrCreateCspNonce(HttpContext context)
    {
        if (context.Items.TryGetValue(CspNonceContextKey, out var existing) &&
            existing is string nonce &&
            !string.IsNullOrEmpty(nonce))
        {
            return nonce;
        }

        var generated = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(16));
        context.Items[CspNonceContextKey] = generated;
        return generated;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!_options.EnableSecurityHeaders)
        {
            await _next(context);
            return;
        }

        // Generate a fresh cryptographic nonce per request before view execution
        var cspNonce = GetOrCreateCspNonce(context);

        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            var path = context.Request.Path.Value ?? string.Empty;

            headers.Remove("Server");
            headers.Remove("X-Powered-By");

            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["X-Permitted-Cross-Domain-Policies"] = "none";
            headers["Permissions-Policy"] =
                "accelerometer=(), autoplay=(self), camera=(self), geolocation=(self), gyroscope=(), magnetometer=(), microphone=(), payment=(), usb=()";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";

            bool isPublicEmbedAsset =
                path.StartsWith("/api/share-card/img-proxy", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/api/avatar/", StringComparison.OrdinalIgnoreCase);

            if (!isPublicEmbedAsset && !headers.ContainsKey("Cross-Origin-Resource-Policy"))
            {
                headers["Cross-Origin-Resource-Policy"] = "same-site";
            }

            // Strictly sandbox any user-uploaded file served from /uploads/ so scripts can NEVER execute in app origin
            if (path.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase))
            {
                headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
            }
            else if (!headers.ContainsKey("Content-Security-Policy"))
            {
                headers["Content-Security-Policy"] = BuildApplicationCsp(_env.IsProduction(), cspNonce);
            }

            // Prevent caching of sensitive authenticated pages by shared proxies/browsers
            if (context.User?.Identity?.IsAuthenticated == true &&
                !IsCacheableStaticPath(path) &&
                !headers.ContainsKey("Cache-Control"))
            {
                headers["Cache-Control"] = "no-store, private";
                headers["Pragma"] = "no-cache";
            }

            return Task.CompletedTask;
        });

        await _next(context);
    }

    private static bool IsCacheableStaticPath(string path)
    {
        return path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/lib/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/media/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/avatar/", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildApplicationCsp(bool isProduction, string? scriptNonce = null)
    {
        var nonceToken = string.IsNullOrWhiteSpace(scriptNonce)
            ? string.Empty
            : $" 'nonce-{scriptNonce}'";

        var directives = new List<string>
        {
            "default-src 'self'",
            "base-uri 'self'",
            "object-src 'none'",
            "frame-ancestors 'none'",
            "form-action 'self'",
            $"script-src 'self'{nonceToken} https://cdn.jsdelivr.net https://cdnjs.cloudflare.com https://unpkg.com",
            $"script-src-elem 'self'{nonceToken} https://cdn.jsdelivr.net https://cdnjs.cloudflare.com https://unpkg.com",
            "script-src-attr 'unsafe-inline'",
            "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com https://cdn.jsdelivr.net https://cdnjs.cloudflare.com https://unpkg.com",
            "font-src 'self' data: https://fonts.gstatic.com https://cdn.jsdelivr.net https://cdnjs.cloudflare.com",
            "img-src 'self' data: blob: https://img.vietqr.io https://images.unsplash.com https://*.tile.openstreetmap.org https://*.openstreetmap.org https://mt0.google.com https://mt1.google.com https://mt2.google.com https://mt3.google.com https://maps.googleapis.com https://*.basemaps.cartocdn.com https:",
            "media-src 'self' blob:",
            "worker-src 'self' blob:",
            "connect-src 'self' ws: wss: https://cdn.jsdelivr.net https://storage.googleapis.com https://nominatim.openstreetmap.org https://photon.komoot.io https://overpass-api.de https://overpass.kumi.systems https://router.project-osrm.org"
        };

        if (isProduction)
        {
            directives.Add("upgrade-insecure-requests");
        }

        return string.Join("; ", directives);
    }
}
