using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Security;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace AloBall.Web.Controllers;

[ServiceFilter(typeof(DomainMutationFilter))]
public class LoanMarketController : Controller
{
    private readonly ILoanMarketService _loanMarket;
    private readonly UserManager<ApplicationUser> _userManager;

    public LoanMarketController(
        ILoanMarketService loanMarket,
        UserManager<ApplicationUser> userManager)
    {
        _loanMarket = loanMarket;
        _userManager = userManager;
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Index(
        string? tab = null,
        string? region = null,
        DateTime? playDate = null,
        string? position = null,
        string? feeFilter = null,
        string? quickFilter = null,
        bool openRecruit = false,
        Guid? teamId = null,
        Guid? matchId = null,
        string? pitch = null,
        string? timeSlot = null,
        Guid? listingId = null)
    {
        var user = (User?.Identity?.IsAuthenticated == true) ? await _userManager.GetUserAsync(User) : null;
        var scheme = Request?.Scheme ?? "https";
        var host = Request?.Host.Value;
        var baseUrl = string.IsNullOrEmpty(host) ? "/LoanMarket" : $"{scheme}://{host}/LoanMarket";

        // Hỗ trợ cả ?openRecruit=true và ?openRecruit=1 (AB-06)
        if (!openRecruit && string.Equals(Request?.Query["openRecruit"].ToString(), "1", StringComparison.OrdinalIgnoreCase))
        {
            openRecruit = true;
        }

        // Nếu buổi SOS đã qua ngày, không tự điền ngữ cảnh trận cũ (AB-06)
        bool isExpiredSos = openRecruit && playDate.HasValue && playDate.Value.Date < CompetitionRules.LocalNow.Date;
        if (isExpiredSos)
        {
            openRecruit = false;
            TempData["Warning"] = "Buổi sinh hoạt/trận đấu này đã qua ngày nên không thể mở gọi ngoại binh SOS.";
        }

        // Khi mở từ nút SOS (openRecruit=true) hoặc deep-link kèo (listingId), không lọc hẹp làm ẩn kèo
        string? filterRegion = openRecruit ? null : region;
        DateTime? filterPlayDate = openRecruit ? null : playDate;

        var vm = await _loanMarket.BuildMarketplaceAsync(
            tab,
            filterRegion,
            filterPlayDate,
            position,
            feeFilter,
            user?.Id,
            baseUrl,
            quickFilter);

        vm.OpenRecruitModal = openRecruit;
        vm.PrefillTeamId = openRecruit ? teamId : null;
        vm.PrefillMatchId = openRecruit ? matchId : null;
        vm.PrefillRegion = openRecruit ? region : null;
        vm.PrefillPitchName = openRecruit ? pitch : null;
        vm.PrefillPlayDate = openRecruit ? playDate : null;
        vm.PrefillTimeSlot = openRecruit ? timeSlot : null;

        // AB-05: Xác định kèo đích khi mở từ link Zalo hoặc quay lại sau đăng nhập
        if (listingId.HasValue)
        {
            vm.FocusedListingId = listingId.Value;
            var inTeams = vm.TeamRecruitingListings.FirstOrDefault(x => x.Id == listingId.Value);
            var inPlayers = vm.PlayerAvailableListings.FirstOrDefault(x => x.Id == listingId.Value);
            if (inTeams != null)
            {
                vm.ActiveTab = "teams";
                if (inTeams.Status != LoanListingStatus.Open || inTeams.PlayDate.Date < CompetitionRules.LocalNow.Date)
                {
                    vm.FocusedListingNotice = $"Kèo của {inTeams.TeamName} đã đóng, đã chốt hoặc đã hết hạn.";
                }
            }
            else if (inPlayers != null)
            {
                vm.ActiveTab = "players";
                if (inPlayers.Status != LoanListingStatus.Open || inPlayers.PlayDate.Date < CompetitionRules.LocalNow.Date)
                {
                    vm.FocusedListingNotice = "Lịch cầu thủ này đã đóng, đã chốt hoặc đã hết hạn.";
                }
            }
            else
            {
                vm.FocusedListingNotice = "Kèo đá ké bạn đang mở đã hết hạn, đã bị hủy hoặc không còn khả dụng.";
            }
        }

        return View(vm);
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> JoinWaitlist(Guid listingId, string? position = null, string? returnTab = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var (success, message, _) = await _loanMarket.JoinWaitlistAsync(listingId, position, user.Id);
        if (success)
            TempData["Success"] = message;
        else
            TempData["Error"] = message;

        return RedirectToAction(nameof(Index), new { tab = returnTab ?? "teams" });
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateListing(CreateLoanListingInput input)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        // Task #9 (NĐ 147/2024/NĐ-CP): Kiểm tra xác thực SĐT Việt Nam nếu bật chế độ bắt buộc
        var phoneOtp = HttpContext?.RequestServices?.GetService<IPhoneOtpService>();
        if (phoneOtp != null)
        {
            var eligibility = await phoneOtp.CheckPublicPostingEligibilityAsync(user.Id);
            if (!eligibility.Allowed)
            {
                TempData["Error"] = eligibility.Reason;
                return RedirectToAction(nameof(Index));
            }
        }

        // Task #11: Lọc nội dung cá độ / cờ bạc / đe dọa bạo lực
        var moderation = HttpContext?.RequestServices?.GetService<IContentModerationService>();
        if (moderation != null)
        {
            var modCheck = moderation.EvaluateText(input.Region, input.PitchName, input.Notes);
            if (!modCheck.IsAllowed)
            {
                HttpContext?.RequestServices?.GetService<ISecurityAuditLogger>()?.LogEvent(
                    SecurityEventType.UnauthorizedAccess, HttpContext, user.Id,
                    $"Blocked LoanListing by moderation rule={modCheck.MatchedRule} category={modCheck.Category}");
                TempData["Error"] = modCheck.UserMessage;
                return RedirectToAction(nameof(Index));
            }
        }

        var (success, message, _) = await _loanMarket.CreateListingAsync(input, user.Id);
        if (success)
            TempData["Success"] = message;
        else
            TempData["Error"] = message;

        string targetTab = input.ListingType == LoanListingType.PlayerAvailable ? "players" : "teams";
        return RedirectToAction(nameof(Index), new { tab = targetTab });
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Apply(ApplyLoanInput input, string? returnTab = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var (success, message, _) = await _loanMarket.ApplyToListingAsync(input, user.Id);
        if (success)
            TempData["Success"] = message;
        else
            TempData["Error"] = message;

        return RedirectToAction(nameof(Index), new { tab = returnTab ?? "teams" });
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcceptApplication(Guid listingId, Guid applicationId, string? returnTab = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var (success, message, _) = await _loanMarket.AcceptApplicationAsync(listingId, applicationId, user.Id);
        if (success)
            TempData["Success"] = message;
        else
            TempData["Error"] = message;

        return RedirectToAction(nameof(Index), new { tab = returnTab ?? "teams" });
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DirectRecruit(
        Guid listingId,
        Guid recruitingTeamId,
        Guid? matchId,
        string? position)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var (success, message, _) = await _loanMarket.DirectRecruitAvailablePlayerAsync(
            listingId,
            recruitingTeamId,
            matchId,
            position,
            user.Id);

        if (success)
            TempData["Success"] = message;
        else
            TempData["Error"] = message;

        return RedirectToAction(nameof(Index), new { tab = "players" });
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Complete(Guid listingId, string? returnTab = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var (success, message) = await _loanMarket.CompleteLoanListingAsync(listingId, user.Id);
        if (success)
            TempData["Success"] = message;
        else
            TempData["Error"] = message;

        return RedirectToAction(nameof(Index), new { tab = returnTab ?? "teams" });
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(Guid listingId, string? returnTab = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var (success, message) = await _loanMarket.CancelListingAsync(listingId, user.Id);
        if (success)
            TempData["Success"] = message;
        else
            TempData["Error"] = message;

        return RedirectToAction(nameof(Index), new { tab = returnTab ?? "teams" });
    }
}
