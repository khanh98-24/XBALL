using AloBall.Web.Data;
using AloBall.Web.Data.Entities;

namespace AloBall.Web.Security;

public interface IAdminAuditService
{
    Task RecordAsync(
        ApplicationUser actor,
        string actorRole,
        string action,
        string targetType,
        string? targetId,
        string? targetDisplay,
        string? reason,
        HttpContext? httpContext,
        CancellationToken ct = default);
}

/// <summary>
/// Persists immutable audit trail records to AdminAuditLogs table (PostgreSQL/SQLite)
/// and mirrors structured security telemetry to ISecurityAuditLogger.
/// </summary>
public sealed class AdminAuditService : IAdminAuditService
{
    private readonly ApplicationDbContext _db;
    private readonly ISecurityAuditLogger? _securityAudit;

    public AdminAuditService(ApplicationDbContext db, ISecurityAuditLogger? securityAudit = null)
    {
        _db = db;
        _securityAudit = securityAudit;
    }

    public async Task RecordAsync(
        ApplicationUser actor,
        string actorRole,
        string action,
        string targetType,
        string? targetId,
        string? targetDisplay,
        string? reason,
        HttpContext? httpContext,
        CancellationToken ct = default)
    {
        var ip = InputSecurityHelper.GetClientIp(httpContext);
        var entry = new AdminAuditLog
        {
            ActorUserId = actor.Id,
            ActorEmail = actor.Email ?? actor.UserName ?? actor.Id,
            ActorRole = AdminRoles.NormalizeDisplayRole(actorRole),
            Action = Truncate(action, 80) ?? "ADMIN.ACTION",
            TargetType = Truncate(targetType, 60) ?? "System",
            TargetId = Truncate(targetId, 120),
            TargetDisplay = Truncate(targetDisplay, 256),
            Reason = Truncate(reason, 1000),
            ClientIpHash = PolicyConsentService.HashClientIp(ip),
            CreatedAtUtc = DateTime.UtcNow
        };

        _db.AdminAuditLogs.Add(entry);
        await _db.SaveChangesAsync(ct);

        _securityAudit?.LogEvent(
            SecurityEventType.AdminPrivilegeAction,
            httpContext,
            actor.Id,
            $"{entry.Action} ({entry.ActorRole}): {entry.Reason}",
            $"{entry.TargetType}:{entry.TargetId}");
    }

    private static string? Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var clean = value.Trim();
        return clean.Length <= maxLen ? clean : clean[..maxLen];
    }
}
