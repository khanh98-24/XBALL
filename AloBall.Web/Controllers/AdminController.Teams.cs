using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

public partial class AdminController
{
    [HttpGet]
    public async Task<IActionResult> Teams(string? search = null, string planFilter = "ALL", string statusFilter = "ALL")
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanManageTeams(role))
            return Forbid();

        var teams = await _db.Teams
            .AsNoTracking()
            .Include(t => t.Members).ThenInclude(m => m.User)
            .Include(t => t.Players)
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync();

        var cleanSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var rows = new List<AdminTeamRowDto>();

        foreach (var t in teams)
        {
            if (string.Equals(planFilter, "Paid", StringComparison.OrdinalIgnoreCase) && !t.IsPaidPlanActive) continue;
            if (string.Equals(planFilter, "Free", StringComparison.OrdinalIgnoreCase) && t.IsPaidPlanActive) continue;
            if (string.Equals(statusFilter, "Blacklisted", StringComparison.OrdinalIgnoreCase) && !t.IsRestrictedFromMatchmaking) continue;

            if (cleanSearch != null)
            {
                bool hit = t.Name.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase)
                    || t.Slug.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase)
                    || (t.ActivityArea?.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase) == true);
                if (!hit) continue;
            }

            var owner = t.Members.FirstOrDefault(m => m.Role == TeamRole.Owner)?.User;
            rows.Add(new AdminTeamRowDto
            {
                Id = t.Id,
                Name = t.Name,
                Slug = t.Slug,
                ActivityArea = t.ActivityArea,
                OwnerDisplay = owner != null ? $"{owner.FullName} ({owner.Email})" : "Chưa có Owner",
                MemberCount = t.Members.Count,
                PlayerCount = t.Players.Count(p => p.IsActive),
                AverageRating = t.AverageRating,
                ValidReviewCount = t.ValidReviewCount,
                PlanTier = t.PlanTier,
                PlanExpiresAt = t.PlanExpiresAt,
                IsRestricted = t.IsRestrictedFromMatchmaking,
                IsPublic = t.IsPublic,
                RestrictionReason = t.MatchmakingRestrictionReason,
                CandidateOwners = t.Members
                    .Where(m => m.User != null)
                    .Select(m => (m.UserId, $"{m.User.FullName} ({m.User.Email}) [{m.Role}]"))
                    .ToList()
            });
        }

        return View(new AdminTeamsViewModel
        {
            Search = cleanSearch,
            PlanFilter = planFilter,
            StatusFilter = statusFilter,
            TotalTeams = teams.Count,
            PaidTeams = teams.Count(t => t.IsPaidPlanActive),
            BlacklistedTeams = teams.Count(t => t.IsRestrictedFromMatchmaking),
            Teams = rows
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> UpdateTeamPlan(Guid teamId, PlanTier planTier, int durationDays = 30, string? reason = null)
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanManageTeams(role))
            return Forbid();

        var team = await _db.Teams.FirstOrDefaultAsync(t => t.Id == teamId);
        if (team == null)
        {
            TempData["Error"] = "Không tìm thấy CLB.";
            return RedirectToAction(nameof(Teams));
        }

        var oldPlan = team.PlanTier;
        team.PlanTier = planTier;
        if (planTier == PlanTier.Free)
        {
            team.PlanExpiresAt = null;
        }
        else
        {
            int safeDays = Math.Clamp(durationDays, 7, 3650);
            var baseTime = (team.PlanExpiresAt.HasValue && team.PlanExpiresAt.Value > DateTime.UtcNow)
                ? team.PlanExpiresAt.Value
                : DateTime.UtcNow;
            team.PlanExpiresAt = baseTime.AddDays(safeDays);
        }

        await _db.SaveChangesAsync();

        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, role!, "TEAM.PLAN_UPDATE", "Team", team.Id.ToString(), team.Name,
                $"{oldPlan} -> {planTier} (Expires: {team.PlanExpiresAt:yyyy-MM-dd}) | {reason ?? "Kích hoạt thủ công"}",
                HttpContext);
        }

        TempData["Success"] = $"Đã cập nhật gói dịch vụ CLB {team.Name} sang {planTier}.";
        return RedirectToAction(nameof(Teams));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> TransferTeamOwner(Guid teamId, string newOwnerUserId, string? reason = null)
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanManageTeams(role))
            return Forbid();

        var team = await _db.Teams.Include(t => t.Members).FirstOrDefaultAsync(t => t.Id == teamId);
        if (team == null)
        {
            TempData["Error"] = "Không tìm thấy CLB.";
            return RedirectToAction(nameof(Teams));
        }

        var targetMember = team.Members.FirstOrDefault(m => m.UserId == newOwnerUserId);
        if (targetMember == null)
        {
            TempData["Error"] = "Thành viên được chọn không thuộc CLB này.";
            return RedirectToAction(nameof(Teams));
        }

        foreach (var existingOwner in team.Members.Where(m => m.Role == TeamRole.Owner && m.UserId != newOwnerUserId))
        {
            existingOwner.Role = TeamRole.Manager;
        }
        targetMember.Role = TeamRole.Owner;
        await _db.SaveChangesAsync();

        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, role!, "TEAM.TRANSFER_OWNER", "Team", team.Id.ToString(), team.Name,
                $"Chuyển quyền Owner sang UserId={newOwnerUserId} | {reason ?? "Hỗ trợ chuyển giao chủ đội"}",
                HttpContext);
        }

        TempData["Success"] = $"Đã chuyển quyền Chủ đội (Owner) cho CLB {team.Name}.";
        return RedirectToAction(nameof(Teams));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> SetTeamVisibility(Guid teamId, bool isPublic)
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanManageTeams(role))
            return Forbid();

        var team = await _db.Teams.FirstOrDefaultAsync(t => t.Id == teamId);
        if (team == null)
        {
            TempData["Error"] = "Không tìm thấy CLB.";
            return RedirectToAction(nameof(Teams));
        }

        team.IsPublic = isPublic;
        await _db.SaveChangesAsync();

        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, role!, isPublic ? "TEAM.SHOW_PUBLIC" : "TEAM.HIDE_PUBLIC",
                "Team", team.Id.ToString(), team.Name,
                isPublic ? "Hiện lại CLB trên Khám phá & BXH" : "Ẩn CLB test/nội bộ khỏi trang công khai",
                HttpContext);
        }

        TempData["Success"] = isPublic
            ? $"Đã hiển thị lại CLB {team.Name} trên trang Khám phá & BXH."
            : $"Đã ẩn CLB {team.Name} khỏi trang Khám phá & BXH công khai.";
        return RedirectToAction(nameof(Teams));
    }
}
