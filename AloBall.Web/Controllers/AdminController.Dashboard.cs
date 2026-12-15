using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

public partial class AdminController
{
    private ISystemSettingsService? SettingsSvc => HttpContext?.RequestServices?.GetService<ISystemSettingsService>();
    private IAdminAuditService? AdminAuditSvc => HttpContext?.RequestServices?.GetService<IAdminAuditService>();
    private IContentModerationService? ModerationSvc => HttpContext?.RequestServices?.GetService<IContentModerationService>();

    private async Task<(ApplicationUser? User, string? Role)> ResolveAdminActorAsync()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return (null, null);
        var role = await _auth.GetHighestAdminRoleAsync(user.Id);
        return (user, role);
    }

    [HttpGet]
    public async Task<IActionResult> Dashboard()
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanAccessPortal(role))
            return Forbid();

        var effective = SettingsSvc != null
            ? await SettingsSvc.GetEffectiveSettingsAsync()
            : new EffectiveSystemSettings();

        var weekAgo = DateTime.UtcNow.AddDays(-7);
        var nowOffset = DateTimeOffset.UtcNow;
        var lockedUsersCount = (await _db.Users.AsNoTracking()
            .Where(u => u.LockoutEnd != null)
            .Select(u => u.LockoutEnd)
            .ToListAsync())
            .Count(d => d.HasValue && d.Value > nowOffset);

        var vm = new AdminDashboardViewModel
        {
            HighestRole = role!,
            EffectiveSettings = effective,
            TotalUsers = await _db.Users.CountAsync(),
            NewUsersLast7Days = await _db.Users.CountAsync(u => u.CreatedAt >= weekAgo),
            VerifiedPhoneUsers = await _db.Users.CountAsync(u => u.PhoneNumberConfirmed),
            LockedUsers = lockedUsersCount,
            TotalTeams = await _db.Teams.CountAsync(),
            PaidPlanTeams = await _db.Teams.CountAsync(t => t.PlanTier != PlanTier.Free && (t.PlanExpiresAt == null || t.PlanExpiresAt > DateTime.UtcNow)),
            BlacklistedTeams = await _db.Teams.CountAsync(t => t.IsRestrictedFromMatchmaking),
            PendingViolationReports = await _db.ContentViolationReports.CountAsync(r => r.Status == ContentReportStatus.Pending),
            PendingAppeals = await _db.ReviewDisputeAppeals.CountAsync(a => !a.IsResolved),
            PendingPitchRequests = await _db.PitchBookingRequests.CountAsync(r => r.Status == PitchBookingStatus.Pending || r.Status == PitchBookingStatus.UnderReview),
            PendingRefereeRequests = await _db.RefereeRequests.CountAsync(r => r.Status == RefereeRequestStatus.Pending || r.Status == RefereeRequestStatus.UnderReview),
            TotalAbCoinCirculation = await _db.PlayerAbJournalEntries.SumAsync(e => (long?)e.Points) ?? 0
        };

        // Build unified Urgent Action Inbox tailored to caller's RBAC role
        if (AdminRoles.CanModerateContent(role))
        {
            var pendingReports = await _db.ContentViolationReports
                .AsNoTracking()
                .Where(r => r.Status == ContentReportStatus.Pending)
                .OrderBy(r => r.CreatedAtUtc)
                .Take(5)
                .ToListAsync();

            foreach (var r in pendingReports)
            {
                var left = Math.Max(0, Math.Round(24.0 - (DateTime.UtcNow - r.CreatedAtUtc).TotalHours, 1));
                vm.UrgentInbox.Add(new AdminActionInboxItemDto
                {
                    Kind = "Violation",
                    BadgeText = left <= 6 ? $"Còn {left:0.#}h (GẤP)" : $"Còn {left:0.#}h",
                    BadgeTone = "danger",
                    Title = $"[{r.ReasonCategory}] Báo cáo {r.TargetType}",
                    Subtitle = string.IsNullOrWhiteSpace(r.Details) ? $"Target ID: {r.TargetId}" : r.Details!,
                    TargetUrl = Url?.Action(nameof(Moderation)) ?? "/Admin/Moderation",
                    CreatedAtUtc = r.CreatedAtUtc
                });
            }

            var pendingAppeals = await _db.ReviewDisputeAppeals
                .AsNoTracking()
                .Include(a => a.Team)
                .Where(a => !a.IsResolved)
                .OrderByDescending(a => a.CreatedAt)
                .Take(3)
                .ToListAsync();

            foreach (var a in pendingAppeals)
            {
                vm.UrgentInbox.Add(new AdminActionInboxItemDto
                {
                    Kind = "Appeal",
                    BadgeText = "Khiếu nại 1★",
                    BadgeTone = "warning",
                    Title = $"CLB {a.Team?.Name ?? "N/A"} gửi giải trình gỡ Blacklist",
                    Subtitle = a.AppealReason,
                    TargetUrl = Url?.Action(nameof(Index)) ?? "/Admin/Index",
                    CreatedAtUtc = a.CreatedAt
                });
            }
        }

        if (AdminRoles.CanManageOperations(role))
        {
            var pendingPitches = await _db.PitchBookingRequests
                .AsNoTracking()
                .Include(r => r.Team)
                .Include(r => r.PitchVenue)
                .Where(r => r.Status == PitchBookingStatus.Pending || r.Status == PitchBookingStatus.UnderReview)
                .OrderBy(r => r.CreatedAt)
                .Take(4)
                .ToListAsync();

            foreach (var p in pendingPitches)
            {
                vm.UrgentInbox.Add(new AdminActionInboxItemDto
                {
                    Kind = "Pitch",
                    BadgeText = "Đặt sân",
                    BadgeTone = "info",
                    Title = $"CLB {p.Team?.Name ?? "Khách"} đặt {p.PitchVenue?.Name ?? "sân bóng"}",
                    Subtitle = $"{p.ServiceDate:dd/MM/yyyy} · {p.StartTime:hh\\:mm} · {p.PitchFormat}",
                    TargetUrl = Url?.Action(nameof(PitchBookingRequestDetails), new { id = p.Id }) ?? $"/Admin/PitchBookingRequestDetails/{p.Id}",
                    CreatedAtUtc = p.CreatedAt
                });
            }

            var pendingRefs = await _db.RefereeRequests
                .AsNoTracking()
                .Include(r => r.Team)
                .Where(r => r.Status == RefereeRequestStatus.Pending || r.Status == RefereeRequestStatus.UnderReview)
                .OrderBy(r => r.CreatedAt)
                .Take(4)
                .ToListAsync();

            foreach (var rf in pendingRefs)
            {
                vm.UrgentInbox.Add(new AdminActionInboxItemDto
                {
                    Kind = "Referee",
                    BadgeText = "Trọng tài",
                    BadgeTone = "warning",
                    Title = $"CLB {rf.Team?.Name ?? "Khách"} yêu cầu trọng tài",
                    Subtitle = $"{rf.ServiceDate:dd/MM/yyyy} {rf.StartTime:hh\\:mm} · {rf.VenueName}",
                    TargetUrl = Url?.Action(nameof(RefereeRequestDetails), new { id = rf.Id }) ?? $"/Admin/RefereeRequestDetails/{rf.Id}",
                    CreatedAtUtc = rf.CreatedAt
                });
            }
        }

        if (AdminRoles.CanViewAuditLogs(role))
        {
            vm.RecentAudits = await _db.AdminAuditLogs
                .AsNoTracking()
                .OrderByDescending(l => l.CreatedAtUtc)
                .Take(6)
                .ToListAsync();
        }

        return View(vm);
    }

    /// <summary>
    /// Live JSON search API powering the Global Ctrl+K Command Palette across navigation, Users, and Teams.
    /// Strictly filtered by the authenticated admin's RBAC permissions.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> QuickSearch(string? q = null)
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanAccessPortal(role))
            return Forbid();

        var query = (q ?? string.Empty).Trim();
        var items = new List<object>();

        void AddNav(string title, string subtitle, string url, bool allowed)
        {
            if (!allowed) return;
            if (string.IsNullOrEmpty(query) ||
                title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                subtitle.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                items.Add(new { group = "Điều hướng", title, subtitle, url });
            }
        }

        AddNav("Command Center", "Tổng quan KPI & Hộp việc gấp", "/Admin/Dashboard", true);
        AddNav("Người dùng & Phân quyền RBAC", "Cấp role, khóa nick, xác thực hộ", "/Admin/Users", AdminRoles.CanManageUsers(role));
        AddNav("CLB & Gói Plus/Pro", "Nâng cấp gói, chuyển Owner, Blacklist", "/Admin/Teams", AdminRoles.CanManageTeams(role));
        AddNav("Kiểm duyệt 24h & Từ khóa cấm", "Nghị định 147/2024 · Báo cáo vi phạm", "/Admin/Moderation", AdminRoles.CanModerateContent(role));
        AddNav("Khiếu nại 1 sao & Blacklist", "Giải trình đánh giá đối thủ", "/Admin/Index", AdminRoles.CanModerateContent(role));
        AddNav("Đơn đặt sân & Danh bạ sân", "Điều phối báo giá cụm sân", "/Admin/PitchBookingRequests", AdminRoles.CanManageOperations(role));
        AddNav("Đơn thuê trọng tài & Danh bạ", "Điều phối trọng tài phủi", "/Admin/RefereeRequests", AdminRoles.CanManageOperations(role));
        AddNav("Kho XB Coin", "Phân phối thưởng XB Coin cho Đội trưởng", "/Admin/CoinDistribution", AdminRoles.CanManageCoins(role));
        AddNav("Cài đặt Động & Pháp lý (No-Code)", "Bảo trì, Banner, MST, DPO, Feature Flags", "/Admin/Settings", AdminRoles.CanViewSettings(role));
        AddNav("Nhật ký Kiểm toán (Audit Logs)", "Lịch sử quản trị & Bằng chứng Policy", "/Admin/AuditLogs", AdminRoles.CanViewAuditLogs(role));

        if (!string.IsNullOrEmpty(query))
        {
            if (AdminRoles.CanManageUsers(role))
            {
                var matchedUsers = await _db.Users
                    .AsNoTracking()
                    .Where(u =>
                        (u.Email != null && u.Email.ToLower().Contains(query.ToLower())) ||
                        (u.FullName != null && u.FullName.ToLower().Contains(query.ToLower())) ||
                        (u.PhoneNumber != null && u.PhoneNumber.Contains(query)))
                    .OrderByDescending(u => u.CreatedAt)
                    .Take(5)
                    .Select(u => new { u.Id, u.FullName, u.Email })
                    .ToListAsync();

                foreach (var u in matchedUsers)
                {
                    items.Add(new
                    {
                        group = "Người dùng",
                        title = string.IsNullOrWhiteSpace(u.FullName) ? (u.Email ?? u.Id) : u.FullName,
                        subtitle = u.Email ?? string.Empty,
                        url = $"/Admin/Users?search={Uri.EscapeDataString(u.Email ?? u.FullName ?? string.Empty)}&inspectUserId={Uri.EscapeDataString(u.Id)}"
                    });
                }
            }

            if (AdminRoles.CanManageTeams(role))
            {
                var matchedTeams = await _db.Teams
                    .AsNoTracking()
                    .Where(t => t.Name.ToLower().Contains(query.ToLower()) ||
                                (t.ActivityArea != null && t.ActivityArea.ToLower().Contains(query.ToLower())))
                    .Take(5)
                    .Select(t => new { t.Name, t.ActivityArea, t.PlanTier })
                    .ToListAsync();

                foreach (var t in matchedTeams)
                {
                    items.Add(new
                    {
                        group = "CLB",
                        title = t.Name,
                        subtitle = $"{t.ActivityArea ?? "VN"} · Gói {t.PlanTier}",
                        url = $"/Admin/Teams?search={Uri.EscapeDataString(t.Name)}"
                    });
                }
            }
        }

        return Json(new { items = items.Take(16) });
    }
}
