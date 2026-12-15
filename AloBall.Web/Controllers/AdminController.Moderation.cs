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
    public async Task<IActionResult> Moderation(string statusFilter = "Pending")
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanModerateContent(role))
            return Forbid();

        var allReports = await _db.ContentViolationReports
            .AsNoTracking()
            .Include(r => r.ReporterUser)
            .OrderBy(r => r.Status)
            .ThenBy(r => r.CreatedAtUtc)
            .ToListAsync();

        int pendingCount = allReports.Count(r => r.Status == ContentReportStatus.Pending);
        int resolvedCount = allReports.Count - pendingCount;

        var filtered = string.Equals(statusFilter, "ALL", StringComparison.OrdinalIgnoreCase)
            ? allReports
            : (string.Equals(statusFilter, "Resolved", StringComparison.OrdinalIgnoreCase)
                ? allReports.Where(r => r.Status != ContentReportStatus.Pending).ToList()
                : allReports.Where(r => r.Status == ContentReportStatus.Pending).ToList());

        // Hydrate real target previews for MatchmakingPost, LoanListing, TeamReview
        var postIds = filtered.Where(r => r.TargetType == "MatchmakingPost").Select(r => r.TargetId).Distinct().ToList();
        var loanIds = filtered.Where(r => r.TargetType == "LoanListing").Select(r => r.TargetId).Distinct().ToList();
        var reviewIds = filtered.Where(r => r.TargetType == "TeamReview").Select(r => r.TargetId).Distinct().ToList();

        var posts = postIds.Count > 0
            ? await _db.MatchmakingPosts.AsNoTracking().Include(p => p.Team).Where(p => postIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id)
            : new Dictionary<Guid, MatchmakingPost>();

        var loans = loanIds.Count > 0
            ? await _db.PlayerLoanListings.AsNoTracking().Include(l => l.User).Where(l => loanIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id)
            : new Dictionary<Guid, PlayerLoanListing>();

        var reviews = reviewIds.Count > 0
            ? await _db.TeamMatchReviews.AsNoTracking().Include(r => r.ReviewerTeam).Where(r => reviewIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id)
            : new Dictionary<Guid, TeamMatchReview>();

        var rows = new List<AdminModerationReportRowDto>();
        foreach (var r in filtered.Take(150))
        {
            string preview = $"{r.TargetType} #{r.TargetId.ToString()[..8]}";
            string? authorId = null;
            string? authorEmail = null;

            if (r.TargetType == "MatchmakingPost" && posts.TryGetValue(r.TargetId, out var post))
            {
                preview = $"[Cáp kèo · {post.Team?.Name}] {post.Area} ({post.PitchName ?? post.PitchType}) — {post.Notes ?? post.DesiredLevel}";
                authorId = await _db.TeamMembers.AsNoTracking()
                    .Where(m => m.TeamId == post.TeamId && m.Role == TeamRole.Owner)
                    .Select(m => m.UserId)
                    .FirstOrDefaultAsync();
            }
            else if (r.TargetType == "LoanListing" && loans.TryGetValue(r.TargetId, out var loan))
            {
                preview = $"[Mượn quân · {loan.Region}] {loan.PositionsNeeded} — {loan.Notes ?? loan.PitchName ?? loan.TimeSlot}";
                authorId = loan.UserId;
                authorEmail = loan.User?.Email;
            }
            else if (r.TargetType == "TeamReview" && reviews.TryGetValue(r.TargetId, out var rev))
            {
                preview = $"[Đánh giá {rev.RatingStars}★ · {rev.ReviewerTeam?.Name}] {rev.Comment}";
                authorId = await _db.TeamMembers.AsNoTracking()
                    .Where(m => m.TeamId == rev.ReviewerTeamId && m.Role == TeamRole.Owner)
                    .Select(m => m.UserId)
                    .FirstOrDefaultAsync();
            }

            if (authorEmail == null && !string.IsNullOrEmpty(authorId))
            {
                authorEmail = await _db.Users.AsNoTracking()
                    .Where(u => u.Id == authorId)
                    .Select(u => u.Email ?? u.UserName)
                    .FirstOrDefaultAsync();
            }

            rows.Add(new AdminModerationReportRowDto
            {
                Id = r.Id,
                TargetType = r.TargetType,
                TargetId = r.TargetId,
                TargetPreview = preview,
                TargetAuthorUserId = authorId,
                TargetAuthorEmail = authorEmail,
                ReporterEmail = r.ReporterUser?.Email ?? r.ReporterUserId,
                ReasonCategory = r.ReasonCategory,
                Details = r.Details,
                Status = r.Status,
                AdminResolutionNote = r.AdminResolutionNote,
                CreatedAtUtc = r.CreatedAtUtc,
                ReviewedAtUtc = r.ReviewedAtUtc
            });
        }

        var keywords = await _db.DynamicBannedKeywords
            .AsNoTracking()
            .OrderByDescending(k => k.CreatedAtUtc)
            .ToListAsync();

        return View(new AdminModerationViewModel
        {
            StatusFilter = statusFilter,
            PendingCount = pendingCount,
            ResolvedCount = resolvedCount,
            Reports = rows,
            BannedKeywords = keywords
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> ResolveViolationReport(
        Guid reportId,
        ContentReportStatus status,
        bool takedownContent = false,
        bool lockAuthor = false,
        string? adminNote = null)
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanModerateContent(role))
            return Forbid();

        var report = await _db.ContentViolationReports.FirstOrDefaultAsync(r => r.Id == reportId);
        if (report == null)
        {
            TempData["Error"] = "Không tìm thấy báo cáo vi phạm.";
            return RedirectToAction(nameof(Moderation));
        }

        report.Status = status;
        report.ReviewedByUserId = actor.Id;
        report.ReviewedAtUtc = DateTime.UtcNow;
        report.AdminResolutionNote = string.IsNullOrWhiteSpace(adminNote)
            ? (takedownContent ? "Đã gỡ nội dung vi phạm theo NĐ 147/2024" : "Đã xử lý báo cáo")
            : adminNote.Trim()[..Math.Min(adminNote.Trim().Length, 500)];

        string? authorUserId = null;
        if (takedownContent)
        {
            if (report.TargetType == "MatchmakingPost")
            {
                var post = await _db.MatchmakingPosts.FirstOrDefaultAsync(p => p.Id == report.TargetId);
                if (post != null)
                {
                    post.Status = MatchmakingStatus.Cancelled;
                    authorUserId = await _db.TeamMembers.AsNoTracking()
                        .Where(m => m.TeamId == post.TeamId && m.Role == TeamRole.Owner)
                        .Select(m => m.UserId)
                        .FirstOrDefaultAsync();
                }
            }
            else if (report.TargetType == "LoanListing")
            {
                var loan = await _db.PlayerLoanListings.FirstOrDefaultAsync(l => l.Id == report.TargetId);
                if (loan != null)
                {
                    loan.Status = LoanListingStatus.Cancelled;
                    authorUserId = loan.UserId;
                }
            }
            else if (report.TargetType == "TeamReview")
            {
                var rev = await _db.TeamMatchReviews.FirstOrDefaultAsync(r => r.Id == report.TargetId);
                if (rev != null)
                {
                    rev.IsValid = false;
                    authorUserId = await _db.TeamMembers.AsNoTracking()
                        .Where(m => m.TeamId == rev.ReviewerTeamId && m.Role == TeamRole.Owner)
                        .Select(m => m.UserId)
                        .FirstOrDefaultAsync();
                }
            }
        }

        if (lockAuthor && !string.IsNullOrEmpty(authorUserId))
        {
            var author = await _userManager.FindByIdAsync(authorUserId);
            var authorRole = author != null ? await _auth.GetHighestAdminRoleAsync(author.Id) : null;
            if (author != null && authorRole == null)
            {
                author.LockoutEnabled = true;
                author.LockoutEnd = DateTimeOffset.MaxValue;
                await _userManager.UpdateSecurityStampAsync(author);
                await _userManager.UpdateAsync(author);
            }
        }

        await _db.SaveChangesAsync();

        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, role!, "MODERATION.RESOLVE_REPORT", "ContentViolationReport", report.Id.ToString(),
                $"{report.TargetType}:{report.TargetId}",
                $"Status={status}, Takedown={takedownContent}, LockAuthor={lockAuthor} | {report.AdminResolutionNote}",
                HttpContext);
        }

        TempData["Success"] = takedownContent
            ? "Đã gỡ nội dung vi phạm và hoàn tất xử lý báo cáo trong hạn 24 giờ."
            : "Đã cập nhật trạng thái báo cáo vi phạm.";
        return RedirectToAction(nameof(Moderation));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> AddBannedKeyword(string keyword, string category = "Gambling")
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanModerateContent(role))
            return Forbid();

        var raw = (keyword ?? string.Empty).Trim();
        var normalized = ContentModerationService.NormalizeForModeration(raw, mapLeetspeak: false);
        if (normalized.Length < 2 || normalized.Length > 100)
        {
            TempData["Error"] = "Từ khóa cấm phải từ 2 đến 100 ký tự hợp lệ.";
            return RedirectToAction(nameof(Moderation));
        }

        var safeCat = category is "Gambling" or "Harassment" or "Scam" or "Spam" ? category : "Gambling";
        bool exists = await _db.DynamicBannedKeywords.AnyAsync(k => k.NormalizedKeyword == normalized);
        if (exists)
        {
            TempData["Error"] = $"Từ khóa '{raw}' đã tồn tại trong bộ lọc.";
            return RedirectToAction(nameof(Moderation));
        }

        var item = new DynamicBannedKeyword
        {
            Keyword = raw[..Math.Min(raw.Length, 120)],
            NormalizedKeyword = normalized,
            Category = safeCat,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow,
            CreatedByUserId = actor.Id
        };

        _db.DynamicBannedKeywords.Add(item);
        await _db.SaveChangesAsync();
        ModerationSvc?.InvalidateKeywordCache();

        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, role!, "MODERATION.ADD_KEYWORD", "DynamicBannedKeyword", item.Id.ToString(),
                item.Keyword, $"Category={safeCat}, Normalized={normalized}", HttpContext);
        }

        TempData["Success"] = $"Đã thêm từ khóa cấm '{item.Keyword}' — bộ lọc tự động áp dụng ngay!";
        return RedirectToAction(nameof(Moderation));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> DeleteBannedKeyword(Guid id)
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanModerateContent(role))
            return Forbid();

        var item = await _db.DynamicBannedKeywords.FirstOrDefaultAsync(k => k.Id == id);
        if (item == null)
        {
            TempData["Error"] = "Không tìm thấy từ khóa.";
            return RedirectToAction(nameof(Moderation));
        }

        _db.DynamicBannedKeywords.Remove(item);
        await _db.SaveChangesAsync();
        ModerationSvc?.InvalidateKeywordCache();

        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, role!, "MODERATION.REMOVE_KEYWORD", "DynamicBannedKeyword", item.Id.ToString(),
                item.Keyword, "Gỡ từ khóa khỏi bộ lọc tự động", HttpContext);
        }

        TempData["Success"] = $"Đã gỡ từ khóa '{item.Keyword}'.";
        return RedirectToAction(nameof(Moderation));
    }
}
