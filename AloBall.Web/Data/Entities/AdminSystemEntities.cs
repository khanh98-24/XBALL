using System.ComponentModel.DataAnnotations;

namespace AloBall.Web.Data.Entities;

/// <summary>
/// Dynamic No-Code system settings persisted in PostgreSQL/SQLite.
/// Overrides default appsettings/env values at runtime with IMemoryCache invalidation.
/// </summary>
public class SystemSetting
{
    [Key]
    [MaxLength(100)]
    public string Key { get; set; } = string.Empty;

    [MaxLength(4000)]
    public string Value { get; set; } = string.Empty;

    [MaxLength(50)]
    public string Group { get; set; } = "General";

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    [MaxLength(450)]
    public string? UpdatedByUserId { get; set; }
}

/// <summary>
/// Admin-managed banned keywords dynamically loaded by ContentModerationService
/// so operators can block new gambling/scam keywords without redeploying code.
/// </summary>
public class DynamicBannedKeyword
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    [MaxLength(120)]
    public string Keyword { get; set; } = string.Empty;

    [Required]
    [MaxLength(120)]
    public string NormalizedKeyword { get; set; } = string.Empty;

    [Required]
    [MaxLength(50)]
    public string Category { get; set; } = "Gambling";

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    [MaxLength(450)]
    public string? CreatedByUserId { get; set; }
}

/// <summary>
/// Append-only immutable audit trail recording every privileged administrative action
/// (RBAC changes, user locks, coin grants, moderation actions, No-Code setting mutations).
/// </summary>
public class AdminAuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    [MaxLength(450)]
    public string ActorUserId { get; set; } = string.Empty;

    [Required]
    [MaxLength(256)]
    public string ActorEmail { get; set; } = string.Empty;

    [Required]
    [MaxLength(50)]
    public string ActorRole { get; set; } = string.Empty;

    [Required]
    [MaxLength(80)]
    public string Action { get; set; } = string.Empty;

    [Required]
    [MaxLength(60)]
    public string TargetType { get; set; } = string.Empty;

    [MaxLength(120)]
    public string? TargetId { get; set; }

    [MaxLength(256)]
    public string? TargetDisplay { get; set; }

    [MaxLength(1000)]
    public string? Reason { get; set; }

    [MaxLength(128)]
    public string? ClientIpHash { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
