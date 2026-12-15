namespace AloBall.Web.Security;

public enum SecurityEventType
{
    LoginSucceeded,
    LoginFailed,
    AccountLockedOut,
    RegistrationCompleted,
    PasswordChanged,
    UnauthorizedAccess,
    IdorBlocked,
    CsrfBlocked,
    RateLimitExceeded,
    SsrfBlocked,
    MaliciousUploadBlocked,
    AdminPrivilegeAction,
    PolicyConsentRecorded
}

public interface ISecurityAuditLogger
{
    void LogEvent(
        SecurityEventType eventType,
        HttpContext? httpContext,
        string? actorUserId,
        string detail,
        string? targetResource = null);
}

/// <summary>
/// Structured SIEM-ready security audit logger with CRLF log-injection protection.
/// </summary>
public sealed class SecurityAuditLogger : ISecurityAuditLogger
{
    private readonly ILogger<SecurityAuditLogger> _logger;

    public SecurityAuditLogger(ILogger<SecurityAuditLogger> logger)
    {
        _logger = logger;
    }

    public void LogEvent(
        SecurityEventType eventType,
        HttpContext? httpContext,
        string? actorUserId,
        string detail,
        string? targetResource = null)
    {
        var ip = InputSecurityHelper.GetClientIp(httpContext);
        var path = InputSecurityHelper.SanitizeLogValue(httpContext?.Request?.Path.Value ?? "n/a", 200);
        var method = InputSecurityHelper.SanitizeLogValue(httpContext?.Request?.Method ?? "n/a", 16);
        var traceId = InputSecurityHelper.SanitizeLogValue(httpContext?.TraceIdentifier ?? "n/a", 64);
        var actor = InputSecurityHelper.SanitizeLogValue(actorUserId ?? "anonymous", 128);
        var safeDetail = InputSecurityHelper.SanitizeLogValue(detail, 512);
        var safeTarget = InputSecurityHelper.SanitizeLogValue(targetResource ?? "-", 200);

        var level = eventType switch
        {
            SecurityEventType.AccountLockedOut
                or SecurityEventType.IdorBlocked
                or SecurityEventType.SsrfBlocked
                or SecurityEventType.MaliciousUploadBlocked
                or SecurityEventType.CsrfBlocked
                or SecurityEventType.RateLimitExceeded => LogLevel.Warning,
            SecurityEventType.LoginFailed or SecurityEventType.UnauthorizedAccess => LogLevel.Warning,
            _ => LogLevel.Information
        };

        _logger.Log(
            level,
            "[SECURITY_AUDIT] Event={EventType} Actor={Actor} Ip={ClientIp} Method={Method} Path={Path} Target={Target} TraceId={TraceId} Detail={Detail}",
            eventType,
            actor,
            ip,
            method,
            path,
            safeTarget,
            traceId,
            safeDetail);
    }
}
