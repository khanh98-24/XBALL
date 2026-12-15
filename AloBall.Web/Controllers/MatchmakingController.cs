using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

public class MatchmakingController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ITeamAuthorizationService _auth;
    private readonly IMatchmakingService _matchmaking;

    public MatchmakingController(
        ApplicationDbContext db,
        UserManager<ApplicationUser> userManager,
        ITeamAuthorizationService auth,
        IMatchmakingService matchmaking)
    {
        _db = db;
        _userManager = userManager;
        _auth = auth;
        _matchmaking = matchmaking;
    }

    // 1. Sàn bắt đối công khai (ai cũng xem được)
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Index(
        string? area = null,
        DateTime? date = null,
        string? pitchType = null,
        string? level = null,
        string? arrangement = null,
        bool hideHardTackle = false,
        string? quick = null,
        Guid? rivalTeamId = null,
        string? rivalTeamName = null)
    {
        var cleanQuick = string.IsNullOrWhiteSpace(quick) ? null : quick.Trim().ToLowerInvariant();
        if (cleanQuick == "tonight" && !date.HasValue)
            date = CompetitionRules.LocalNow.Date;
        if (cleanQuick == "home" && string.IsNullOrWhiteSpace(arrangement))
            arrangement = "home";
        if (cleanQuick == "casual" || cleanQuick == "office")
            hideHardTackle = true;

        if (rivalTeamId.HasValue)
        {
            var rivalTeam = await _db.Teams.AsNoTracking().FirstOrDefaultAsync(t => t.Id == rivalTeamId.Value);
            ViewBag.RivalTeamId = rivalTeamId.Value;
            ViewBag.RivalTeamName = rivalTeam?.Name ?? rivalTeamName;
            ViewBag.RivalTeamSlug = rivalTeam?.Slug;
        }
        else if (!string.IsNullOrWhiteSpace(rivalTeamName))
        {
            ViewBag.RivalTeamName = rivalTeamName.Trim();
        }

        var query = _db.MatchmakingPosts
            .AsNoTracking()
            .Include(p => p.Team)
            .Where(p => p.PostType == MatchmakingPostType.Public && p.Status == MatchmakingStatus.Open && !p.Team.IsRestrictedFromMatchmaking);

        if (!string.IsNullOrWhiteSpace(area))
        {
            var areaTrim = area.Trim();
            query = query.Where(p => p.Area.Contains(areaTrim) || (p.PitchName != null && p.PitchName.Contains(areaTrim)));
        }

        if (date.HasValue)
        {
            var filterDate = date.Value.Date;
            query = query.Where(p => p.MatchDate.Date == filterDate);
        }

        if (!string.IsNullOrWhiteSpace(pitchType))
        {
            var pitchTypeTrim = pitchType.Trim();
            query = query.Where(p => p.PitchType.Contains(pitchTypeTrim));
        }

        if (!string.IsNullOrWhiteSpace(level))
        {
            var levelTrim = level.Trim();
            query = query.Where(p => p.DesiredLevel.Contains(levelTrim));
        }

        if (!string.IsNullOrWhiteSpace(arrangement))
        {
            var arrNorm = arrangement.Trim().ToLowerInvariant();
            if (arrNorm == "home") query = query.Where(p => p.PitchArrangement == PitchArrangement.HomePitch);
            else if (arrNorm == "away") query = query.Where(p => p.PitchArrangement == PitchArrangement.AwayPitch);
            else if (arrNorm == "flexible") query = query.Where(p => p.PitchArrangement == PitchArrangement.Flexible);
        }

        if (cleanQuick == "split50")
        {
            query = query.Where(p => p.CostSharing.Contains("50"));
        }

        var rawPosts = await query
            .OrderBy(p => p.MatchDate)
            .ToListAsync();

        if (cleanQuick == "weekend")
        {
            rawPosts = rawPosts
                .Where(p => p.MatchDate.DayOfWeek == DayOfWeek.Saturday || p.MatchDate.DayOfWeek == DayOfWeek.Sunday)
                .ToList();
        }
        else if (cleanQuick == "afternoon")
        {
            rawPosts = rawPosts
                .Where(p => p.StartTime >= new TimeSpan(15, 30, 0) && p.StartTime <= new TimeSpan(18, 45, 0))
                .ToList();
        }
        else if (cleanQuick == "school")
        {
            rawPosts = rawPosts
                .Where(p =>
                {
                    var blob = $"{p.DesiredLevel} {p.Notes} {p.Team?.Name} {p.Team?.Description} {p.PitchName}".ToLowerInvariant();
                    return blob.Contains("học đường") || blob.Contains("thpt") || blob.Contains("học sinh")
                        || blob.Contains("sinh viên") || blob.Contains("u18") || blob.Contains("đại học")
                        || (p.StartTime >= new TimeSpan(15, 30, 0) && p.StartTime <= new TimeSpan(18, 30, 0));
                })
                .ToList();
        }
        else if (cleanQuick == "women")
        {
            rawPosts = rawPosts
                .Where(p =>
                {
                    var blob = $"{p.DesiredLevel} {p.Notes} {p.Team?.Name} {p.Team?.Description}".ToLowerInvariant();
                    return blob.Contains("bóng đá nữ") || blob.Contains("đội nữ") || blob.Contains("nữ") || blob.Contains("hỗn hợp");
                })
                .ToList();
        }
        else if (cleanQuick == "evening")
        {
            rawPosts = rawPosts
                .Where(p => p.StartTime >= new TimeSpan(18, 30, 0) && p.StartTime <= new TimeSpan(22, 30, 0))
                .ToList();
        }
        else if (cleanQuick == "office")
        {
            var officeMatches = rawPosts
                .Where(p =>
                {
                    var blob = $"{p.DesiredLevel} {p.Notes} {p.Team?.Name} {p.Team?.Description}".ToLowerInvariant();
                    return blob.Contains("văn phòng") || blob.Contains("công ty") || blob.Contains("dưỡng sinh")
                        || blob.Contains("fair-play") || blob.Contains("giao lưu")
                        || p.StartTime >= new TimeSpan(18, 0, 0);
                })
                .ToList();
            if (officeMatches.Any())
            {
                rawPosts = officeMatches;
            }
        }

        var user = User != null ? await _userManager.GetUserAsync(User) : null;
        List<Team> managedTeams = new();
        if (user != null)
        {
            var teamIds = await _db.TeamMembers
                .AsNoTracking()
                .Where(m => m.UserId == user.Id && (m.Role == TeamRole.Manager || m.Role == TeamRole.Owner))
                .Select(m => m.TeamId)
                .ToListAsync();

            managedTeams = await _db.Teams
                .AsNoTracking()
                .Where(t => teamIds.Contains(t.Id) && !t.IsRestrictedFromMatchmaking)
                .ToListAsync();
        }

        var vibeTeamIds = rawPosts.Select(p => p.TeamId).Concat(managedTeams.Select(t => t.Id));
        var teamVibes = await MatchmakingService.LoadTeamVibesMapAsync(_db, vibeTeamIds);

        if (hideHardTackle)
        {
            rawPosts = rawPosts
                .Where(p => !teamVibes.TryGetValue(p.TeamId, out var hv) || hv.HardTacklePercentage < 35.0)
                .ToList();
        }

        var compatibilityMap = new Dictionary<Guid, int>();
        foreach (var p in rawPosts)
        {
            compatibilityMap[p.Id] = ComputeCompatibilityScore(p, managedTeams, teamVibes);
        }

        var localToday = CompetitionRules.LocalNow.Date;
        var posts = rawPosts
            .OrderBy(p => p.MatchDate.Date < localToday ? 1 : 0)
            .ThenBy(p => p.MatchDate)
            .ThenBy(p => p.StartTime)
            .ToList();

        bool hasCasualManagedTeam = managedTeams.Any(t =>
            teamVibes.TryGetValue(t.Id, out var mv) &&
            (mv.IsCasualTeam || mv.TopVibes.Contains(AloBall.Web.Models.PlayStyleCatalog.VibeDaoDuongSinh)));

        ViewBag.TeamVibes = teamVibes;
        ViewBag.MatchCompatibility = compatibilityMap;
        ViewBag.HasCasualManagedTeam = hasCasualManagedTeam;
        ViewBag.ManagedTeams = managedTeams;
        ViewBag.SelectedArea = area;
        ViewBag.SelectedDate = date?.ToString("yyyy-MM-dd");
        ViewBag.SelectedPitchType = pitchType;
        ViewBag.SelectedLevel = level;
        ViewBag.SelectedArrangement = arrangement;
        ViewBag.HideHardTackle = hideHardTackle;
        ViewBag.SelectedQuick = cleanQuick;
        return View(posts);
    }

    public static int ComputeCompatibilityScore(
        MatchmakingPost post,
        IReadOnlyList<Team> managedTeams,
        IReadOnlyDictionary<Guid, AloBall.Web.Models.TeamVibeAnalysis> teamVibes)
    {
        int score = 76;
        teamVibes.TryGetValue(post.TeamId, out var hostVibe);

        var otherManaged = managedTeams.Where(t => t.Id != post.TeamId).ToList();
        if (otherManaged.Count > 0)
        {
            int bestDelta = int.MinValue;
            foreach (var myTeam in otherManaged)
            {
                int delta = 0;

                // Khớp khu vực thi đấu
                if (!string.IsNullOrWhiteSpace(myTeam.ActivityArea) && !string.IsNullOrWhiteSpace(post.Area) &&
                    (post.Area.Contains(myTeam.ActivityArea, StringComparison.OrdinalIgnoreCase) ||
                     myTeam.ActivityArea.Contains(post.Area, StringComparison.OrdinalIgnoreCase)))
                {
                    delta += 8;
                }

                // Tương đồng điểm sao uy tín
                double ratingDiff = Math.Abs(myTeam.AverageRating - (post.Team?.AverageRating ?? 4.8));
                if (ratingDiff <= 0.4) delta += 7;
                else if (ratingDiff <= 0.9) delta += 4;
                else delta -= 3;

                // Khớp gu đá (Vibe)
                teamVibes.TryGetValue(myTeam.Id, out var myVibe);
                if (myVibe != null && hostVibe != null)
                {
                    bool myCasual = myVibe.IsCasualTeam || myVibe.TopVibes.Contains(AloBall.Web.Models.PlayStyleCatalog.VibeDaoDuongSinh);
                    if (myCasual && hostVibe.HardTacklePercentage >= 35.0)
                    {
                        delta -= 24;
                    }
                    else if (myVibe.TopVibes.Intersect(hostVibe.TopVibes).Any())
                    {
                        delta += 7;
                    }
                }
                else if (hostVibe != null && hostVibe.HardTacklePercentage < 20.0)
                {
                    delta += 4;
                }

                if (delta > bestDelta) bestDelta = delta;
            }
            score += bestDelta;
        }
        else
        {
            // Khách chưa đăng nhập hoặc chưa có đội khác: chấm theo độ uy tín & văn minh của đội đăng kèo
            double hostRating = post.Team?.AverageRating ?? 4.8;
            if (hostRating >= 4.7) score += 9;
            else if (hostRating >= 4.3) score += 5;

            if (hostVibe != null)
            {
                if (hostVibe.HardTacklePercentage >= 35.0) score -= 14;
                else if (hostVibe.IsCasualTeam) score += 6;
            }
        }

        if (!string.IsNullOrWhiteSpace(post.CostSharing) && post.CostSharing.Contains("50", StringComparison.OrdinalIgnoreCase))
            score += 2;

        return Math.Clamp(score, 52, 99);
    }

    // 2. Chi tiết bài đăng tìm đối & danh sách đề nghị
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Details(Guid id)
    {
        var post = await _db.MatchmakingPosts
            .Include(p => p.Team)
            .Include(p => p.TargetTeam)
            .Include(p => p.Proposals).ThenInclude(pr => pr.ChallengingTeam)
            .FirstOrDefaultAsync(p => p.Id == id);

        if (post == null) return NotFound();

        var user = await _userManager.GetUserAsync(User);
        bool isHostManager = false;
        bool isTargetManager = false;
        List<Team> managedTeams = new();

        if (post.PostType == MatchmakingPostType.DirectChallenge &&
            (user == null || !(await _auth.HasMemberAccessAsync(post.TeamId, user.Id) ||
              (post.TargetTeamId.HasValue && await _auth.HasMemberAccessAsync(post.TargetTeamId.Value, user.Id))))) return NotFound();

        if (user != null)
        {
            isHostManager = await _auth.HasManagerAccessAsync(post.TeamId, user.Id);
            if (post.TargetTeamId.HasValue)
            {
                isTargetManager = await _auth.HasManagerAccessAsync(post.TargetTeamId.Value, user.Id);
            }

            // Các đội người dùng đang làm Manager để có thể gửi đề nghị giao lưu
            var teamIds = await _db.TeamMembers
                .Where(m => m.UserId == user.Id && (m.Role == TeamRole.Manager || m.Role == TeamRole.Owner))
                .Select(m => m.TeamId)
                .ToListAsync();

            managedTeams = await _db.Teams
                .Where(t => teamIds.Contains(t.Id) && t.Id != post.TeamId && !t.IsRestrictedFromMatchmaking)
                .ToListAsync();
        }

        var detailTeamIds = new List<Guid> { post.TeamId };
        if (post.TargetTeamId.HasValue) detailTeamIds.Add(post.TargetTeamId.Value);
        detailTeamIds.AddRange(post.Proposals.Select(p => p.ChallengingTeamId));
        detailTeamIds.AddRange(managedTeams.Select(t => t.Id));

        var teamVibes = await MatchmakingService.LoadTeamVibesMapAsync(_db, detailTeamIds);
        var hostVibe = teamVibes.GetValueOrDefault(post.TeamId);
        bool isDirect = post.PostType == MatchmakingPostType.DirectChallenge;

        var acceptorVibe = (isDirect && post.TargetTeamId.HasValue)
            ? teamVibes.GetValueOrDefault(post.TargetTeamId.Value)
            : hostVibe;

        bool showVibeWarning = isDirect && isTargetManager
            ? AloBall.Web.Models.PlayStyleCatalog.ShouldShowHardTackleWarning(acceptorVibe, hostVibe)
            : (!isHostManager && managedTeams.Any(mt =>
                AloBall.Web.Models.PlayStyleCatalog.ShouldShowHardTackleWarning(teamVibes.GetValueOrDefault(mt.Id), hostVibe)));

        ViewBag.TeamVibes = teamVibes;
        ViewBag.HostVibe = hostVibe;
        ViewBag.AcceptorTeamVibe = acceptorVibe;
        ViewBag.ShowVibeWarning = showVibeWarning;
        ViewBag.IsHostManager = isHostManager;
        ViewBag.IsTargetManager = isTargetManager;
        ViewBag.ManagedTeams = managedTeams;

        return View(post);
    }

    // 3. Đăng tin tìm đối mới (Chỉ Manager/Owner của đội không bị hạn chế)
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePost(Guid teamId, DateTime matchDate, TimeSpan startTime, TimeSpan endTime, string area, string? pitchName, string pitchType, string desiredLevel, string costSharing, string? notes, PitchArrangement pitchArrangement = PitchArrangement.Flexible)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasManagerAccessAsync(teamId, user.Id))
            return Forbid();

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
            var modCheck = moderation.EvaluateText(area, pitchName, desiredLevel, costSharing, notes);
            if (!modCheck.IsAllowed)
            {
                HttpContext?.RequestServices?.GetService<ISecurityAuditLogger>()?.LogEvent(
                    SecurityEventType.UnauthorizedAccess, HttpContext, user.Id,
                    $"Blocked MatchmakingPost by moderation rule={modCheck.MatchedRule} category={modCheck.Category}");
                TempData["Error"] = modCheck.UserMessage;
                return RedirectToAction(nameof(Index));
            }
        }

        var team = await _db.Teams.FindAsync(teamId);
        if (team == null) return NotFound();

        if (pitchArrangement == PitchArrangement.HomePitch && string.IsNullOrWhiteSpace(pitchName)) pitchName = team.HomePitch;
        if (!Enum.IsDefined(pitchArrangement) || matchDate.Date.Add(startTime) <= CompetitionRules.LocalNow || startTime < TimeSpan.Zero || endTime > TimeSpan.FromDays(1) || endTime <= startTime || string.IsNullOrWhiteSpace(area) ||
            (pitchArrangement == PitchArrangement.HomePitch && string.IsNullOrWhiteSpace(pitchName)))
        {
            TempData["Error"] = "Kiểm tra ngày giờ, khu vực và tên sân nhà. Giờ kết thúc phải sau giờ bắt đầu.";
            return RedirectToAction(nameof(Index));
        }

        if (team.IsRestrictedFromMatchmaking)
        {
            TempData["Error"] = $"Đội của bạn đang bị hạn chế bắt đối: {team.MatchmakingRestrictionReason}";
            return RedirectToAction(nameof(Index));
        }

        var post = new MatchmakingPost
        {
            TeamId = teamId,
            PitchArrangement = pitchArrangement,
            MatchDate = matchDate,
            StartTime = startTime,
            EndTime = endTime,
            Area = area.Trim(),
            PitchName = pitchName?.Trim(),
            PitchType = pitchType,
            DesiredLevel = desiredLevel,
            CostSharing = costSharing,
            Notes = notes,
            Status = MatchmakingStatus.Open
        };

        _db.MatchmakingPosts.Add(post);
        await _db.SaveChangesAsync();

        TempData["Success"] = "Đã đăng tin tìm đối thành công lên Sàn giao lưu!";
        return RedirectToAction(nameof(Details), new { id = post.Id });
    }

    private bool WantsJsonResponse() =>
        string.Equals(Request?.Headers["X-Requested-With"].ToString(), "XMLHttpRequest", StringComparison.OrdinalIgnoreCase)
        || (Request?.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase) == true
            && Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase) == false);

    private IActionResult ValidationFailure(string message, string? action = null, object? routeValues = null, string? redirectUrl = null)
    {
        if (WantsJsonResponse())
            return BadRequest(new { message });

        TempData["Error"] = message;
        if (!string.IsNullOrEmpty(redirectUrl) && (Url == null || Url.IsLocalUrl(redirectUrl)))
            return Redirect(redirectUrl);
        return action != null ? RedirectToAction(action, routeValues) : RedirectToAction(nameof(Index));
    }

    // Fallback an toàn nếu người dùng F5 lại đường dẫn /Matchmaking/SendProposal
    [HttpGet]
    [AllowAnonymous]
    public IActionResult SendProposal(Guid? postId = null) =>
        postId.HasValue && postId.Value != Guid.Empty
            ? RedirectToAction(nameof(Details), new { id = postId.Value })
            : RedirectToAction(nameof(Index));

    // 4. Gửi đề nghị giao lưu (Thách đấu)
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendProposal(Guid postId, Guid challengingTeamId, string? message)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasManagerAccessAsync(challengingTeamId, user.Id))
            return Forbid();

        var team = await _db.Teams.FindAsync(challengingTeamId);
        if (team == null || team.IsRestrictedFromMatchmaking)
            return ValidationFailure("Đội của bạn đang bị hạn chế bắt đối hoặc không hợp lệ.", nameof(Details), new { id = postId });

        var post = await _db.MatchmakingPosts.FindAsync(postId);
        if (post == null || post.Status != MatchmakingStatus.Open)
            return ValidationFailure("Tin tìm đối này không còn mở.", nameof(Index));

        if (post.PostType != MatchmakingPostType.Public)
            return ValidationFailure("Kèo này là lời mời riêng tư, không thể gửi thách đấu công khai.", nameof(Details), new { id = postId });

        if (post.TeamId == challengingTeamId)
            return ValidationFailure("Không thể gửi đề nghị giao lưu tới chính đội đang đăng kèo.", nameof(Details), new { id = postId });

        if (await _db.MatchmakingProposals.AnyAsync(p => p.PostId == postId && p.ChallengingTeamId == challengingTeamId && p.Status == ProposalStatus.Pending))
            return ValidationFailure("Đội của bạn đã gửi đề nghị giao lưu cho kèo này và đang chờ phản hồi.", nameof(Details), new { id = postId });

        var proposal = new MatchmakingProposal
        {
            PostId = postId,
            ChallengingTeamId = challengingTeamId,
            ProposedByUserId = user.Id,
            Message = message?.Trim(),
            Status = ProposalStatus.Pending
        };

        _db.MatchmakingProposals.Add(proposal);
        await _db.SaveChangesAsync();

        TempData["Success"] = "Đã gửi đề nghị giao lưu tới đội bạn thành công!";
        return RedirectToAction(nameof(Details), new { id = postId });
    }

    // 5. Chốt đối thủ qua Transaction bảo mật
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcceptProposal(Guid postId, Guid proposalId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var result = await _matchmaking.AcceptProposalAndLockMatchAsync(postId, proposalId, user.Id);

        if (result.Success)
        {
            TempData["Success"] = result.Message;
            return RedirectToAction("Detail", "Matches", new { id = result.MatchId });
        }
        else
        {
            TempData["Error"] = result.Message;
            return RedirectToAction(nameof(Details), new { id = postId });
        }
    }

    // 6. Mời giao hữu trực tiếp với 1 đội bóng từ trang Hồ sơ CLB
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateDirectChallenge(
        Guid targetTeamId,
        string targetSlug,
        Guid challengingTeamId,
        DateTime matchDate,
        TimeSpan startTime,
        TimeSpan endTime,
        string area,
        string? pitchName,
        string pitchType,
        string costSharing,
        string? message,
        PitchArrangement pitchArrangement = PitchArrangement.Flexible)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasManagerAccessAsync(challengingTeamId, user.Id))
            return Forbid();

        var safeTargetSlug = InputSecurityHelper.IsSafeSlug(targetSlug) ? targetSlug.Trim().ToLowerInvariant() : null;

        var challenger = await _db.Teams.FindAsync(challengingTeamId);
        if (challenger == null || challenger.IsRestrictedFromMatchmaking)
        {
            TempData["Error"] = "Đội của bạn đang bị hạn chế bắt đối hoặc không hợp lệ.";
            return safeTargetSlug != null ? Redirect($"/doi/{safeTargetSlug}") : RedirectToAction(nameof(Index));
        }

        var targetTeam = await _db.Teams.FindAsync(targetTeamId);
        if (targetTeam == null) return NotFound("Không tìm thấy đội bóng mục tiêu.");

        var canonicalTargetUrl = InputSecurityHelper.IsSafeSlug(targetTeam.Slug) ? $"/doi/{targetTeam.Slug}" : "/Matchmaking";

        if (targetTeam.IsRestrictedFromMatchmaking)
        {
            TempData["Error"] = $"Đội {targetTeam.Name} hiện đang tạm ngưng bắt đối giao lưu.";
            return Redirect(canonicalTargetUrl);
        }

        if (challengingTeamId == targetTeamId)
        {
            TempData["Error"] = "Không thể gửi lời mời giao hữu cho chính đội của mình.";
            return Redirect(canonicalTargetUrl);
        }

        if (pitchArrangement == PitchArrangement.HomePitch && string.IsNullOrWhiteSpace(pitchName)) pitchName = challenger.HomePitch;
        if (!Enum.IsDefined(pitchArrangement) || matchDate.Date.Add(startTime) <= CompetitionRules.LocalNow || startTime < TimeSpan.Zero || endTime > TimeSpan.FromDays(1) || endTime <= startTime || string.IsNullOrWhiteSpace(area) ||
            (pitchArrangement == PitchArrangement.HomePitch && string.IsNullOrWhiteSpace(pitchName)))
            return ValidationFailure("Kiểm tra lại ngày giờ thi đấu (phải sau hiện tại, giờ kết thúc sau giờ bắt đầu), khu vực và tên sân.", redirectUrl: canonicalTargetUrl);

        // Tạo bài đăng thách đấu trực tiếp (KHÔNG đưa lên sàn tìm đối công khai)
        var post = new MatchmakingPost
        {
            PostType = MatchmakingPostType.DirectChallenge,
            PitchArrangement = pitchArrangement,
            TeamId = challengingTeamId,
            TargetTeamId = targetTeamId,
            MatchDate = matchDate,
            StartTime = startTime,
            EndTime = endTime,
            Area = area.Trim(),
            PitchName = pitchName?.Trim(),
            PitchType = pitchType,
            DesiredLevel = "Giao hữu trực tiếp",
            CostSharing = costSharing,
            Notes = $"Lời mời giao hữu trực tiếp gửi đến {targetTeam.Name}: {message}".Trim(),
            Status = MatchmakingStatus.Open
        };

        _db.MatchmakingPosts.Add(post);

        // Tạo sẵn đề nghị thách đấu
        var proposal = new MatchmakingProposal
        {
            PostId = post.Id,
            ChallengingTeamId = targetTeamId, // Đội được mời (khi họ bấm chấp nhận sẽ thành trận đấu giữa 2 bên)
            ProposedByUserId = user.Id,
            Message = message?.Trim() ?? $"Lời mời giao lưu từ {challenger.Name}",
            Status = ProposalStatus.Pending
        };
        _db.MatchmakingProposals.Add(proposal);

        await _db.SaveChangesAsync();

        TempData["Success"] = $"Đã gửi lời mời giao hữu đích danh thành công tới đội {targetTeam.Name}!";
        return RedirectToAction(nameof(Details), new { id = post.Id });
    }
}
