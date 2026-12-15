using System.Net;
using System.Security.Claims;
using AloBall.Web.Services;

namespace AloBall.Web.Security;

/// <summary>
/// Runtime Maintenance Mode gate controlled directly from Admin Command Studio (/Admin/Settings).
/// When MaintenanceMode is enabled, regular visitors receive HTTP 503 with a branded maintenance page
/// while authenticated Admins, Login/Logout, /Admin/*, /api/health, and static assets remain accessible.
/// </summary>
public sealed class MaintenanceModeMiddleware
{
    private readonly RequestDelegate _next;

    public MaintenanceModeMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(
        HttpContext context,
        ISystemSettingsService settingsService,
        ITeamAuthorizationService auth)
    {
        var path = context.Request.Path.Value ?? string.Empty;

        // Always allow health probe, static assets, auth endpoints, and Admin portal itself
        if (IsBypassPath(path))
        {
            await _next(context);
            return;
        }

        var settings = await settingsService.GetEffectiveSettingsAsync(context.RequestAborted);
        if (!settings.MaintenanceMode)
        {
            await _next(context);
            return;
        }

        // Allow authenticated Admin roles to bypass maintenance mode for verification
        var userId = context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.IsNullOrEmpty(userId) && await auth.HasAdminPortalAccessAsync(userId))
        {
            await _next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers["Retry-After"] = "300";
        context.Response.ContentType = "text/html; charset=utf-8";

        var safeMsg = WebUtility.HtmlEncode(settings.MaintenanceMessage);
        var safeEntity = WebUtility.HtmlEncode(settings.EntityName);
        var safeEmail = WebUtility.HtmlEncode(settings.SupportEmail);

        await context.Response.WriteAsync($$"""
<!DOCTYPE html>
<html lang="vi">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>Xball — Đang bảo trì hệ thống</title>
  <style>
    body{margin:0;min-height:100vh;display:grid;place-items:center;background:#05080B;color:#EEF3F0;font-family:system-ui,-apple-system,sans-serif;padding:24px}
    .card{max-width:520px;width:100%;background:#0E151A;border:1px solid rgba(255,255,255,.1);border-radius:20px;padding:36px 32px;text-align:center;box-shadow:0 24px 60px rgba(0,0,0,.6)}
    .badge{display:inline-block;padding:6px 14px;border-radius:999px;background:rgba(16,185,129,.15);color:#6EE7B7;font-size:12px;font-weight:700;letter-spacing:.08em;text-transform:uppercase;margin-bottom:16px}
    h1{margin:0 0 12px;font-size:26px;font-weight:800}
    p{margin:0 0 20px;color:#C3CEC9;line-height:1.6;font-size:15px}
    .meta{font-size:13px;color:#93A39C;border-top:1px solid rgba(255,255,255,.08);padding-top:16px}
    a{color:#C6FF3D;text-decoration:none;font-weight:600}
  </style>
</head>
<body>
  <div class="card">
    <div class="badge">XBALL · BẢO TRÌ HỆ THỐNG</div>
    <h1>Chúng tôi đang nâng cấp sân chơi</h1>
    <p>{{safeMsg}}</p>
    <div class="meta">
      <div>{{safeEntity}} · Hỗ trợ: {{safeEmail}}</div>
      <div style="margin-top:8px"><a href="/Account/Login">Đăng nhập Quản trị viên →</a></div>
    </div>
  </div>
</body>
</html>
""");
    }

    private static bool IsBypassPath(string path)
    {
        return path.StartsWith("/Admin", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/Account/Login", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/Account/Logout", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/Account/AccessDenied", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/health", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/lib/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/media/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/favicon", StringComparison.OrdinalIgnoreCase);
    }
}
