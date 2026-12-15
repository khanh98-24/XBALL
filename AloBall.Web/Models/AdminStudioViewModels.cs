using AloBall.Web.Data.Entities;
using AloBall.Web.Security;

namespace AloBall.Web.Models;

public sealed class AdminActionInboxItemDto
{
    public string Kind { get; set; } = string.Empty; // Violation | Appeal | Pitch | Referee
    public string BadgeText { get; set; } = string.Empty;
    public string BadgeTone { get; set; } = "warning"; // danger | warning | info
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string TargetUrl { get; set; } = "/Admin/Dashboard";
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class AdminDashboardViewModel
{
    public string HighestRole { get; set; } = AdminRoles.PlatformAdmin;
    public int TotalUsers { get; set; }
    public int NewUsersLast7Days { get; set; }
    public int VerifiedPhoneUsers { get; set; }
    public int LockedUsers { get; set; }

    public int TotalTeams { get; set; }
    public int PaidPlanTeams { get; set; }
    public int BlacklistedTeams { get; set; }

    public int PendingViolationReports { get; set; }
    public int PendingAppeals { get; set; }
    public int PendingPitchRequests { get; set; }
    public int PendingRefereeRequests { get; set; }
    public long TotalAbCoinCirculation { get; set; }

    public EffectiveSystemSettings EffectiveSettings { get; set; } = new();
    public List<AdminActionInboxItemDto> UrgentInbox { get; set; } = new();
    public List<AdminAuditLog> RecentAudits { get; set; } = new();
}

public sealed class AdminUserRowDto
{
    public string Id { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
    public bool EmailConfirmed { get; set; }
    public bool PhoneNumberConfirmed { get; set; }
    public bool IsLocked { get; set; }
    public string HighestRole { get; set; } = "User";
    public int TeamCount { get; set; }
    public int AbCoinBalance { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class AdminUsersViewModel
{
    public string HighestRole { get; set; } = AdminRoles.PlatformAdmin;
    public bool CanAssignRoles => AdminRoles.CanAssignAdminRoles(HighestRole);
    public string? Search { get; set; }
    public string RoleFilter { get; set; } = "ALL";
    public string StatusFilter { get; set; } = "ALL";
    public int TotalCount { get; set; }
    public int AdminUsersCount { get; set; }
    public int LockedUsersCount { get; set; }
    public List<AdminUserRowDto> Users { get; set; } = new();
}

public sealed class AdminTeamRowDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string? ActivityArea { get; set; }
    public string OwnerDisplay { get; set; } = "—";
    public int MemberCount { get; set; }
    public int PlayerCount { get; set; }
    public double AverageRating { get; set; }
    public int ValidReviewCount { get; set; }
    public PlanTier PlanTier { get; set; }
    public DateTime? PlanExpiresAt { get; set; }
    public bool IsRestricted { get; set; }
    public bool IsPublic { get; set; } = true;
    public string? RestrictionReason { get; set; }
    public List<(string UserId, string DisplayName)> CandidateOwners { get; set; } = new();
}

public sealed class AdminTeamsViewModel
{
    public string? Search { get; set; }
    public string PlanFilter { get; set; } = "ALL";
    public string StatusFilter { get; set; } = "ALL";
    public int TotalTeams { get; set; }
    public int PaidTeams { get; set; }
    public int BlacklistedTeams { get; set; }
    public List<AdminTeamRowDto> Teams { get; set; } = new();
}

public sealed class AdminModerationReportRowDto
{
    public Guid Id { get; set; }
    public string TargetType { get; set; } = string.Empty;
    public Guid TargetId { get; set; }
    public string TargetPreview { get; set; } = string.Empty;
    public string? TargetAuthorUserId { get; set; }
    public string? TargetAuthorEmail { get; set; }
    public string ReporterEmail { get; set; } = string.Empty;
    public string ReasonCategory { get; set; } = string.Empty;
    public string? Details { get; set; }
    public ContentReportStatus Status { get; set; }
    public string? AdminResolutionNote { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }
    public double SlaHoursRemaining => Math.Round(24.0 - (DateTime.UtcNow - CreatedAtUtc).TotalHours, 1);
}

public sealed class AdminModerationViewModel
{
    public string StatusFilter { get; set; } = "Pending";
    public int PendingCount { get; set; }
    public int ResolvedCount { get; set; }
    public List<AdminModerationReportRowDto> Reports { get; set; } = new();
    public List<DynamicBannedKeyword> BannedKeywords { get; set; } = new();
}

public sealed class AdminSettingsViewModel
{
    public string ActiveTab { get; set; } = "ops";
    public bool CanEdit { get; set; }
    public EffectiveSystemSettings Settings { get; set; } = new();
    public string EmailProviderConfigured { get; set; } = "LogFallback";
    public string PhoneOtpProviderConfigured { get; set; } = "LogFallback";
    public bool HasDataProtectionCert { get; set; }
    public string ConfiguredAllowedHosts { get; set; } = string.Empty;
}

public sealed class AdminAuditLogsViewModel
{
    public string ActiveTab { get; set; } = "admin"; // admin | consents
    public string? ActionFilter { get; set; }
    public string? ActorFilter { get; set; }
    public List<AdminAuditLog> Logs { get; set; } = new();
    public List<AdminConsentAuditRowDto> Consents { get; set; } = new();
}

public sealed class AdminConsentAuditRowDto
{
    public Guid Id { get; set; }
    public string UserEmail { get; set; } = string.Empty;
    public string PolicyVersion { get; set; } = string.Empty;
    public string ConsentScope { get; set; } = string.Empty;
    public DateTime AcceptedAtUtc { get; set; }
    public string? ClientIpHash { get; set; }
}
