using System.ComponentModel.DataAnnotations;

namespace AloBall.Web.Data.Entities;

public enum ContentReportStatus
{
    Pending = 0,
    ActionTaken = 1,
    Dismissed = 2
}

/// <summary>
/// Auditable legal proof of explicit user consent to Terms of Service, Privacy Policy & Disclaimer
/// (Vietnam Law on Personal Data Protection 91/2025/QH15 & Decree 13/2023/ND-CP).
/// </summary>
public class UserPolicyConsent
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required, MaxLength(450)]
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser? User { get; set; }

    [Required, MaxLength(40)]
    public string PolicyVersion { get; set; } = "2026-12-01";

    [Required, MaxLength(120)]
    public string ConsentScope { get; set; } = "Terms,Privacy,Disclaimer";

    public DateTime AcceptedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// SHA-256 hash of client IP address (satisfies auditability while honoring data minimization).
    /// </summary>
    [Required, MaxLength(64)]
    public string ClientIpHash { get; set; } = string.Empty;

    [MaxLength(256)]
    public string? UserAgent { get; set; }
}

/// <summary>
/// Hashed one-time verification challenge for Vietnam mobile phone verification (Decree 147/2024/ND-CP).
/// </summary>
public class PhoneOtpChallenge
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required, MaxLength(450)]
    public string UserId { get; set; } = string.Empty;
    public ApplicationUser? User { get; set; }

    [Required, MaxLength(20)]
    public string NormalizedPhone { get; set; } = string.Empty;

    [Required, MaxLength(128)]
    public string OtpCodeHash { get; set; } = string.Empty;

    [Required, MaxLength(64)]
    public string OtpSalt { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public int AttemptCount { get; set; } = 0;
    public bool IsConsumed { get; set; } = false;
    public DateTime? VerifiedAtUtc { get; set; }
}

/// <summary>
/// Hashed one-time 6-digit passwordless login / quick-registration OTP challenge sent via transactional email.
/// Works seamlessly across serverless instances (backed by PostgreSQL/SQLite) with salted SHA-256 verification.
/// </summary>
public class EmailOtpChallenge
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required, MaxLength(256)]
    public string NormalizedEmail { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? RequestedFullName { get; set; }

    [Required, MaxLength(128)]
    public string OtpCodeHash { get; set; } = string.Empty;

    [Required, MaxLength(64)]
    public string OtpSalt { get; set; } = string.Empty;

    [MaxLength(64)]
    public string? ClientIpHash { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public int AttemptCount { get; set; } = 0;
    public bool IsConsumed { get; set; } = false;
    public DateTime? VerifiedAtUtc { get; set; }
}

/// <summary>
/// User-submitted violation reports (Notice & Takedown 24h queue under Decree 147/2024/ND-CP).
/// </summary>
public class ContentViolationReport
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required, MaxLength(450)]
    public string ReporterUserId { get; set; } = string.Empty;
    public ApplicationUser? ReporterUser { get; set; }

    [Required, MaxLength(50)]
    public string TargetType { get; set; } = string.Empty; // MatchmakingPost | LoanListing | TeamReview | TeamProfile

    public Guid TargetId { get; set; }

    [Required, MaxLength(60)]
    public string ReasonCategory { get; set; } = "Other"; // Gambling | Defamation | Scam | Copyright | Harassment | Other

    [MaxLength(1000)]
    public string? Details { get; set; }

    public ContentReportStatus Status { get; set; } = ContentReportStatus.Pending;

    [MaxLength(450)]
    public string? ReviewedByUserId { get; set; }

    [MaxLength(500)]
    public string? AdminResolutionNote { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ReviewedAtUtc { get; set; }
}
