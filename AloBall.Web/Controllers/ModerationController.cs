using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

/// <summary>
/// Notice & Takedown (24h) content moderation controller complying with Decree 147/2024/ND-CP (Task #11).
/// </summary>
[Authorize]
public class ModerationController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ITeamAuthorizationService _auth;
    private readonly IContentModerationService _moderation;
    private readonly ISecurityAuditLogger? _audit;

    public ModerationController(
        ApplicationDbContext db,
        UserManager<ApplicationUser> userManager,
        ITeamAuthorizationService auth,
        IContentModerationService moderation,
        ISecurityAuditLogger? audit = null)
    {
        _db = db;
        _userManager = userManager;
        _auth = auth;
        _moderation = moderation;
        _audit = audit;
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> ReportContent(
        string targetType,
        Guid targetId,
        string reasonCategory,
        string? details,
        string? returnUrl = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var (success, message, report) = await _moderation.SubmitReportAsync(
            user.Id,
            targetType,
            targetId,
            reasonCategory,
            details);

        if (success && report != null)
        {
            _audit?.LogEvent(
                SecurityEventType.PolicyConsentRecorded,
                HttpContext,
                user.Id,
                $"Violation report submitted: category={report.ReasonCategory}",
                $"{report.TargetType}:{report.TargetId}");
        }

        TempData[success ? "Success" : "Error"] = message;
        if (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);

        return RedirectToAction("Explore", "Home");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> ResolveReport(
        Guid reportId,
        ContentReportStatus status,
        string? adminNote)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null || !await _auth.CanModerateContentAsync(user.Id))
            return Forbid();

        var (success, message) = await _moderation.ResolveReportAsync(reportId, user.Id, status, adminNote);
        if (success)
        {
            _audit?.LogEvent(
                SecurityEventType.AdminPrivilegeAction,
                HttpContext,
                user.Id,
                $"ResolveContentReport status={status}",
                $"Report:{reportId}");
        }

        TempData[success ? "Success" : "Error"] = message;
        return RedirectToAction("Index", "Admin");
    }
}
