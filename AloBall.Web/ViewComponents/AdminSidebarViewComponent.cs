using System.Security.Claims;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.ViewComponents;

public sealed class AdminSidebarViewModel
{
    public string ActiveAction { get; set; } = "Dashboard";
    public string HighestRole { get; set; } = "User";
    public int PendingReportsCount { get; set; }
    public int PendingAppealsCount { get; set; }
    public int PendingPitchRequestsCount { get; set; }
    public int PendingRefereeRequestsCount { get; set; }
    public bool MaintenanceMode { get; set; }
    public bool RequireVerifiedPhone { get; set; }
    public string PolicyVersion { get; set; } = "2026-12-01";

    public int TotalActionInboxCount =>
        (AdminRoles.CanModerateContent(HighestRole) ? PendingReportsCount + PendingAppealsCount : 0) +
        (AdminRoles.CanManageOperations(HighestRole) ? PendingPitchRequestsCount + PendingRefereeRequestsCount : 0);

    public int TotalOpsCount => PendingPitchRequestsCount + PendingRefereeRequestsCount;
}

public sealed class AdminSidebarViewComponent : ViewComponent
{
    private readonly ApplicationDbContext _db;
    private readonly ITeamAuthorizationService _auth;
    private readonly ISystemSettingsService _settings;

    public AdminSidebarViewComponent(
        ApplicationDbContext db,
        ITeamAuthorizationService auth,
        ISystemSettingsService settings)
    {
        _db = db;
        _auth = auth;
        _settings = settings;
    }

    public async Task<IViewComponentResult> InvokeAsync()
    {
        var userId = HttpContext.User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var highestRole = await _auth.GetHighestAdminRoleAsync(userId) ?? "User";
        var effective = await _settings.GetEffectiveSettingsAsync();

        var vm = new AdminSidebarViewModel
        {
            ActiveAction = ViewContext.RouteData.Values["action"]?.ToString() ?? "Dashboard",
            HighestRole = highestRole,
            MaintenanceMode = effective.MaintenanceMode,
            RequireVerifiedPhone = effective.RequireVerifiedPhoneForPublicPosts,
            PolicyVersion = effective.CurrentPolicyVersion
        };

        try
        {
            if (AdminRoles.CanModerateContent(highestRole))
            {
                vm.PendingReportsCount = await _db.ContentViolationReports.CountAsync(r => r.Status == ContentReportStatus.Pending);
                vm.PendingAppealsCount = await _db.ReviewDisputeAppeals.CountAsync(a => !a.IsResolved);
            }

            if (AdminRoles.CanManageOperations(highestRole))
            {
                vm.PendingPitchRequestsCount = await _db.PitchBookingRequests.CountAsync(r =>
                    r.Status == PitchBookingStatus.Pending || r.Status == PitchBookingStatus.UnderReview);
                vm.PendingRefereeRequestsCount = await _db.RefereeRequests.CountAsync(r =>
                    r.Status == RefereeRequestStatus.Pending || r.Status == RefereeRequestStatus.UnderReview);
            }
        }
        catch
        {
            // Keep sidebar resilient if a table is still initializing
        }

        return View(vm);
    }
}
