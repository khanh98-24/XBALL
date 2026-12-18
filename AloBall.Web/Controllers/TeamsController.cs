using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

[ServiceFilter(typeof(DomainMutationFilter))]
public partial class TeamsController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ITeamAuthorizationService _auth;
    private readonly IWebHostEnvironment? _env;
    private readonly ITeamMessagingService _messaging;

    public TeamsController(ApplicationDbContext db, UserManager<ApplicationUser> userManager, ITeamAuthorizationService auth)
        : this(db, userManager, auth, null, null)
    {
    }

    public TeamsController(ApplicationDbContext db, UserManager<ApplicationUser> userManager, ITeamAuthorizationService auth, IWebHostEnvironment? env)
        : this(db, userManager, auth, env, null)
    {
    }

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public TeamsController(ApplicationDbContext db, UserManager<ApplicationUser> userManager, ITeamAuthorizationService auth, IWebHostEnvironment? env, ITeamMessagingService? messaging)
    {
        _db = db;
        _userManager = userManager;
        _auth = auth;
        _env = env;
        _messaging = messaging ?? new TeamMessagingService(db, auth);
    }


    // 1. Hồ sơ công khai của đội bóng (ai cũng xem được)
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> PublicProfile(string slug)
    {
        var team = await _db.Teams
            .Include(t => t.Players.Where(p => p.IsActive && p.IsPublicProfile))
            .Include(t => t.Achievements)
            .FirstOrDefaultAsync(t => t.Slug == slug && t.IsPublic && !t.IsDraft);

        if (team == null) return NotFound("Không tìm thấy thông tin đội bóng.");

        // Lấy các trận sắp diễn ra của đội
        var upcomingMatches = await _db.Matches
            .Include(m => m.TeamA)
            .Include(m => m.TeamB)
            .Where(m => (m.TeamAId == team.Id || m.TeamBId == team.Id) && m.IsPublic && m.TeamA.IsPublic && !m.TeamA.IsDraft && (m.TeamB == null || (m.TeamB.IsPublic && !m.TeamB.IsDraft)) && m.Status == MatchStatus.Scheduled && m.MatchDateTime >= DateTime.Today)
            .OrderBy(m => m.MatchDateTime)
            .Take(5)
            .ToListAsync();

        // Lấy lịch sử các trận đấu công khai đã hoàn tất
        var completedMatches = await _db.Matches
            .Include(m => m.TeamA)
            .Include(m => m.TeamB)
            .Where(m => (m.TeamAId == team.Id || m.TeamBId == team.Id) && m.IsPublic && m.TeamA.IsPublic && !m.TeamA.IsDraft && (m.TeamB == null || (m.TeamB.IsPublic && !m.TeamB.IsDraft)) && m.Status == MatchStatus.Completed)
            .OrderByDescending(m => m.MatchDateTime)
            .Take(10)
            .ToListAsync();

        // Kiểm tra xem User hiện tại có quyền quản lý đội này không (Owner / Manager) hoặc là Thành viên
        var user = User != null ? await _userManager.GetUserAsync(User) : null;
        bool isManager = false;
        bool isMember = false;
        string? currentUserId = null;
        List<Team> userManagedTeams = new();
        if (user != null)
        {
            currentUserId = user.Id;
            isManager = await _auth.HasManagerAccessAsync(team.Id, user.Id);
            isMember = await _auth.HasMemberAccessAsync(team.Id, user.Id);

            var managedTeamIds = await _db.TeamMembers
                .Where(m => m.UserId == user.Id && (m.Role == TeamRole.Manager || m.Role == TeamRole.Owner))
                .Select(m => m.TeamId)
                .ToListAsync();

            userManagedTeams = await _db.Teams
                .Where(t => managedTeamIds.Contains(t.Id) && t.Id != team.Id && !t.IsRestrictedFromMatchmaking)
                .ToListAsync();
        }

        // Lấy danh sách các trận đấu chính thức đã hoàn tất và được xác nhận đối soát
        var officialMatches = await _db.Matches
            .Include(m => m.TeamA)
            .Include(m => m.TeamB)
            .Where(m => (m.TeamAId == team.Id || m.TeamBId == team.Id)
                && m.Status == MatchStatus.Completed
                && m.ConfirmedByTeamA
                && (m.ConfirmedByTeamB || !m.TeamBId.HasValue)
                && m.ScoreA.HasValue && m.ScoreB.HasValue)
            .OrderByDescending(m => m.MatchDateTime)
            .ToListAsync();

        int wins = 0, draws = 0, losses = 0, gf = 0, ga = 0;
        foreach (var m in officialMatches)
        {
            int myScore = m.TeamAId == team.Id ? (m.ScoreA ?? 0) : (m.ScoreB ?? 0);
            int oppScore = m.TeamAId == team.Id ? (m.ScoreB ?? 0) : (m.ScoreA ?? 0);
            gf += myScore;
            ga += oppScore;
            if (myScore > oppScore) wins++;
            else if (myScore == oppScore) draws++;
            else losses++;
        }
        int totalOfficialMatches = wins + draws + losses;
        double winPercentage = totalOfficialMatches > 0 ? Math.Round((double)wins / totalOfficialMatches * 100, 1) : 0;

        // Tỉ lệ phản hồi và nhận lời mời giao lưu (trong vòng 12 tháng gần nhất)
        var twelveMonthsAgo = DateTime.UtcNow.AddMonths(-12);
        var now = DateTime.UtcNow;

        var directChallenges = await _db.MatchmakingPosts
            .Include(p => p.Proposals)
            .Where(p => p.PostType == MatchmakingPostType.DirectChallenge 
                && p.TargetTeamId == team.Id 
                && p.CreatedAt >= twelveMonthsAgo)
            .ToListAsync();

        var publicPosts = await _db.MatchmakingPosts
            .Include(p => p.Proposals)
            .Where(p => p.PostType == MatchmakingPostType.Public 
                && p.TeamId == team.Id 
                && p.CreatedAt >= twelveMonthsAgo)
            .ToListAsync();

        int eligibleInvites = 0;
        int respondedInvites = 0;
        int acceptedInvites = 0;

        void EvaluateInvite(MatchmakingPost post, MatchmakingProposal proposal)
        {
            if (proposal.Status == ProposalStatus.Cancelled) return; // Loại bỏ lời mời bị rút/hủy trước khi phản hồi

            var matchTime = post.MatchDate.Date.Add(post.StartTime);
            bool isExpired = matchTime <= now;

            if (proposal.Status == ProposalStatus.Accepted)
            {
                eligibleInvites++;
                respondedInvites++;
                acceptedInvites++;
            }
            else if (proposal.Status == ProposalStatus.Rejected)
            {
                eligibleInvites++;
                respondedInvites++;
            }
            else if (proposal.Status == ProposalStatus.Pending && isExpired)
            {
                eligibleInvites++; // Hết hạn mà chưa phản hồi
            }
        }

        foreach (var p in directChallenges)
        {
            foreach (var prop in p.Proposals)
            {
                EvaluateInvite(p, prop);
            }
        }

        foreach (var p in publicPosts)
        {
            foreach (var prop in p.Proposals.Where(pr => pr.ChallengingTeamId != team.Id))
            {
                EvaluateInvite(p, prop);
            }
        }

        double responseRate = eligibleInvites > 0 ? Math.Round((double)respondedInvites / eligibleInvites * 100, 1) : 100.0;
        double acceptanceRate = respondedInvites > 0 ? Math.Round((double)acceptedInvites / respondedInvites * 100, 1) : 0.0;

        var reputationStats = new TeamReputationStats
        {
            TotalOfficialMatches = totalOfficialMatches,
            Wins = wins,
            Draws = draws,
            Losses = losses,
            WinPercentage = winPercentage,
            GoalsScored = gf,
            GoalsConceded = ga,
            TotalEligibleInvitations = eligibleInvites,
            RespondedInvitations = respondedInvites,
            AcceptedInvitations = acceptedInvites,
            ResponseRatePercentage = responseRate,
            AcceptanceRatePercentage = acceptanceRate
        };

        // Lịch sử đánh giá sau trận (chỉ lấy review hợp lệ)
        var verifiedReviews = await _db.TeamMatchReviews
            .Include(r => r.ReviewerTeam)
            .Include(r => r.Match)
            .Where(r => r.TargetTeamId == team.Id && r.IsValid)
            .OrderByDescending(r => r.CreatedAt)
            .Take(20)
            .ToListAsync();

        var vibeTeamIds = new List<Guid> { team.Id };
        vibeTeamIds.AddRange(userManagedTeams.Select(t => t.Id));
        var vibeMap = await MatchmakingService.LoadTeamVibesMapAsync(_db, vibeTeamIds);
        var teamVibe = vibeMap.GetValueOrDefault(team.Id);
        bool showVibeWarning = userManagedTeams.Any(mt =>
            PlayStyleCatalog.ShouldShowHardTackleWarning(vibeMap.GetValueOrDefault(mt.Id), teamVibe));

        ViewBag.TeamVibe = teamVibe;
        ViewBag.ShowVibeWarning = showVibeWarning;
        ViewBag.ReputationStats = reputationStats;
        ViewBag.OfficialMatches = officialMatches.Take(10).ToList();
        ViewBag.VerifiedReviews = verifiedReviews;

        ViewBag.UpcomingMatches = upcomingMatches;
        ViewBag.CompletedMatches = completedMatches;
        ViewBag.TournamentMatches = await _db.Matches.Include(m => m.TeamA).Include(m => m.TeamB)
            .Where(m => (m.TeamAId == team.Id || m.TeamBId == team.Id) && m.IsPublic && m.TeamA.IsPublic && !m.TeamA.IsDraft && (m.TeamB == null || (m.TeamB.IsPublic && !m.TeamB.IsDraft)) && m.Category == MatchCategory.Tournament)
            .OrderByDescending(m => m.MatchDateTime).ToListAsync();
        ViewBag.IsManager = isManager;
        ViewBag.IsMember = isMember;
        ViewBag.CurrentUserId = currentUserId;
        ViewBag.UserManagedTeams = userManagedTeams;
        return View(team);
    }

    // 2. Danh sách đội mà User đang tham gia (Nội bộ)
    [HttpGet]
    [Authorize]
    public async Task<IActionResult> Index()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var memberships = await _db.TeamMembers
            .Include(m => m.Team)
            .Where(m => m.UserId == user.Id)
            .ToListAsync();

        var teamIds = memberships.Select(m => m.TeamId).Distinct().ToList();
        var playerCounts = new Dictionary<Guid, int>();
        var nextSessions = new Dictionary<Guid, AttendanceSession>();
        var pendingChallengeCounts = new Dictionary<Guid, int>();
        var personalSchedule = new List<PersonalScheduleItemDto>();
        var teamNameById = memberships
            .Where(m => m.Team != null)
            .GroupBy(m => m.TeamId)
            .ToDictionary(g => g.Key, g => g.First().Team.Name);
        var today = CompetitionRules.LocalNow.Date;

        if (teamIds.Count > 0)
        {
            playerCounts = await _db.Players
                .AsNoTracking()
                .Where(p => teamIds.Contains(p.TeamId) && p.IsActive)
                .GroupBy(p => p.TeamId)
                .Select(g => new { TeamId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.TeamId, x => x.Count);

            var upcomingList = await _db.AttendanceSessions
                .AsNoTracking()
                .Where(s => teamIds.Contains(s.TeamId) && s.SessionDateTime >= today && s.Status != SessionStatus.Cancelled)
                .OrderBy(s => s.SessionDateTime)
                .ToListAsync();

            foreach (var s in upcomingList)
            {
                if (!nextSessions.ContainsKey(s.TeamId))
                    nextSessions[s.TeamId] = s;

                personalSchedule.Add(new PersonalScheduleItemDto
                {
                    StartAt = s.SessionDateTime,
                    SourceType = "Điểm danh CLB",
                    BadgeTone = "success",
                    TeamName = teamNameById.GetValueOrDefault(s.TeamId, "CLB"),
                    Title = string.IsNullOrWhiteSpace(s.Title) ? "Buổi đá CLB" : s.Title,
                    Location = string.IsNullOrWhiteSpace(s.PitchName) ? "Chưa rõ sân" : s.PitchName,
                    TargetUrl = Url?.Action("Detail", "Attendance", new { id = s.Id }) ?? $"/Attendance/Detail/{s.Id}"
                });
            }

            var upcomingMatches = await _db.Matches
                .AsNoTracking()
                .Include(m => m.TeamA)
                .Include(m => m.TeamB)
                .Where(m => (teamIds.Contains(m.TeamAId) || (m.TeamBId.HasValue && teamIds.Contains(m.TeamBId.Value)))
                            && m.Status == MatchStatus.Scheduled
                            && m.MatchDateTime >= today)
                .OrderBy(m => m.MatchDateTime)
                .Take(10)
                .ToListAsync();

            foreach (var m in upcomingMatches)
            {
                var myTeamName = teamIds.Contains(m.TeamAId)
                    ? m.TeamA.Name
                    : (m.TeamB?.Name ?? "CLB");
                var oppName = teamIds.Contains(m.TeamAId)
                    ? (m.TeamB?.Name ?? m.TeamBExternalName ?? "Đá nội bộ")
                    : m.TeamA.Name;

                // Tránh trùng lặp nếu đã có buổi điểm danh cùng đội trong cùng khung 30 phút
                bool alreadyListed = personalSchedule.Any(item =>
                    string.Equals(item.TeamName, myTeamName, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs((item.StartAt - m.MatchDateTime).TotalMinutes) <= 30);
                if (alreadyListed) continue;

                personalSchedule.Add(new PersonalScheduleItemDto
                {
                    StartAt = m.MatchDateTime,
                    SourceType = "Trận đấu CLB",
                    BadgeTone = "primary",
                    TeamName = myTeamName,
                    Title = $"vs {oppName}",
                    Location = string.IsNullOrWhiteSpace(m.PitchName) ? "Chưa rõ sân" : m.PitchName,
                    TargetUrl = Url?.Action("Detail", "Matches", new { id = m.Id }) ?? $"/Matches/Detail/{m.Id}"
                });
            }

            pendingChallengeCounts = await _db.MatchmakingPosts
                .AsNoTracking()
                .Where(p => p.PostType == MatchmakingPostType.DirectChallenge
                            && p.TargetTeamId.HasValue
                            && teamIds.Contains(p.TargetTeamId.Value)
                            && p.Status == MatchmakingStatus.Open)
                .GroupBy(p => p.TargetTeamId!.Value)
                .Select(g => new { TeamId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.TeamId, x => x.Count);
        }

        // Gộp thêm các kèo đá ké đã chốt (LoanMarket) của chính user
        var acceptedLoans = await _db.PlayerLoanApplications
            .AsNoTracking()
            .Include(a => a.Listing).ThenInclude(l => l.Team)
            .Where(a => a.ApplicantUserId == user.Id
                        && a.Status == LoanApplicationStatus.Accepted
                        && a.Listing.PlayDate >= today)
            .ToListAsync();

        foreach (var app in acceptedLoans)
        {
            var l = app.Listing;
            personalSchedule.Add(new PersonalScheduleItemDto
            {
                StartAt = PersonalScheduleItemDto.CombineDateAndTimeSlot(l.PlayDate, l.TimeSlot),
                SourceType = "Kèo đá ké",
                BadgeTone = "warning",
                TeamName = l.Team?.Name ?? "Kèo đá ké",
                Title = $"Đá tăng cường ({app.Position})",
                Location = string.IsNullOrWhiteSpace(l.PitchName) ? l.Region : $"{l.PitchName} · {l.Region}",
                TargetUrl = Url?.Action("Index", "LoanMarket") ?? "/LoanMarket"
            });
        }

        personalSchedule = personalSchedule
            .OrderBy(i => i.StartAt)
            .Take(8)
            .ToList();
        int conflictCount = PersonalScheduleItemDto.DetectConflicts(personalSchedule);

        var webRoot = _env?.WebRootPath ?? HttpContext?.RequestServices?.GetService<IWebHostEnvironment>()?.WebRootPath;
        var safeLogoMap = memberships
            .Where(m => m.Team != null)
            .GroupBy(m => m.TeamId)
            .ToDictionary(g => g.Key, g => AloballStarsService.ResolveSafeLogoUrl(g.First().Team.LogoUrl, webRoot));

        var accountRole = await _auth.GetAccountRoleAsync(user.Id);
        ViewBag.CanCreateTeam = accountRole is AloBall.Web.Security.AdminRoles.Admin or AloBall.Web.Security.AdminRoles.TeamLeader;
        ViewBag.TeamSafeLogos = safeLogoMap;
        ViewBag.TeamPlayerCounts = playerCounts;
        ViewBag.TeamNextSessions = nextSessions;
        ViewBag.TeamPendingChallenges = pendingChallengeCounts;
        ViewBag.PersonalSchedule = personalSchedule;
        ViewBag.ConflictCount = conflictCount;

        return View(memberships);
    }

    // 2.0b. Xuất file lịch cá nhân hợp nhất (.ics) sang Google / Apple Calendar
    [HttpGet]
    [Authorize]
    public async Task<IActionResult> ExportPersonalCalendarIcs()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var memberships = await _db.TeamMembers
            .AsNoTracking()
            .Include(m => m.Team)
            .Where(m => m.UserId == user.Id)
            .ToListAsync();

        var teamIds = memberships.Select(m => m.TeamId).Distinct().ToList();
        var teamNameById = memberships
            .Where(m => m.Team != null)
            .GroupBy(m => m.TeamId)
            .ToDictionary(g => g.Key, g => g.First().Team.Name);
        var today = CompetitionRules.LocalNow.Date;
        var items = new List<PersonalScheduleItemDto>();

        if (teamIds.Count > 0)
        {
            var sessions = await _db.AttendanceSessions
                .AsNoTracking()
                .Where(s => teamIds.Contains(s.TeamId) && s.SessionDateTime >= today && s.Status != SessionStatus.Cancelled)
                .OrderBy(s => s.SessionDateTime)
                .Take(12)
                .ToListAsync();

            foreach (var s in sessions)
            {
                items.Add(new PersonalScheduleItemDto
                {
                    StartAt = s.SessionDateTime,
                    SourceType = "Điểm danh CLB",
                    TeamName = teamNameById.GetValueOrDefault(s.TeamId, "CLB"),
                    Title = string.IsNullOrWhiteSpace(s.Title) ? "Buổi đá CLB" : s.Title,
                    Location = string.IsNullOrWhiteSpace(s.PitchName) ? "Chưa rõ sân" : s.PitchName
                });
            }

            var matches = await _db.Matches
                .AsNoTracking()
                .Include(m => m.TeamA)
                .Include(m => m.TeamB)
                .Where(m => (teamIds.Contains(m.TeamAId) || (m.TeamBId.HasValue && teamIds.Contains(m.TeamBId.Value)))
                            && m.Status == MatchStatus.Scheduled
                            && m.MatchDateTime >= today)
                .OrderBy(m => m.MatchDateTime)
                .Take(12)
                .ToListAsync();

            foreach (var m in matches)
            {
                var myTeam = teamIds.Contains(m.TeamAId) ? m.TeamA.Name : (m.TeamB?.Name ?? "CLB");
                var opp = teamIds.Contains(m.TeamAId) ? (m.TeamB?.Name ?? m.TeamBExternalName ?? "Đá nội bộ") : m.TeamA.Name;
                if (items.Any(i => string.Equals(i.TeamName, myTeam, StringComparison.OrdinalIgnoreCase) && Math.Abs((i.StartAt - m.MatchDateTime).TotalMinutes) <= 30))
                    continue;

                items.Add(new PersonalScheduleItemDto
                {
                    StartAt = m.MatchDateTime,
                    SourceType = "Trận đấu CLB",
                    TeamName = myTeam,
                    Title = $"vs {opp}",
                    Location = string.IsNullOrWhiteSpace(m.PitchName) ? "Chưa rõ sân" : m.PitchName
                });
            }
        }

        var acceptedLoans = await _db.PlayerLoanApplications
            .AsNoTracking()
            .Include(a => a.Listing).ThenInclude(l => l.Team)
            .Where(a => a.ApplicantUserId == user.Id && a.Status == LoanApplicationStatus.Accepted && a.Listing.PlayDate >= today)
            .ToListAsync();

        foreach (var app in acceptedLoans)
        {
            var l = app.Listing;
            items.Add(new PersonalScheduleItemDto
            {
                StartAt = PersonalScheduleItemDto.CombineDateAndTimeSlot(l.PlayDate, l.TimeSlot),
                SourceType = "Kèo đá ké",
                TeamName = l.Team?.Name ?? "Kèo đá ké",
                Title = $"Đá tăng cường ({app.Position})",
                Location = string.IsNullOrWhiteSpace(l.PitchName) ? l.Region : $"{l.PitchName} · {l.Region}"
            });
        }

        var ordered = items.OrderBy(i => i.StartAt).Take(20).ToList();
        PersonalScheduleItemDto.DetectConflicts(ordered);
        var icsBytes = System.Text.Encoding.UTF8.GetBytes(PersonalScheduleItemDto.BuildIcsCalendar(ordered));
        return File(icsBytes, "text/calendar; charset=utf-8", "aloball-lich-da-bong.ics");
    }

    // 2.1. Gia nhập đội nhanh bằng mã mời cầu thủ hoặc đường dẫn CLB (Spond / TeamSnap style)
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> JoinByInviteCode(string? inviteCode)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var raw = inviteCode?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            TempData["Error"] = "Vui lòng nhập mã mời cầu thủ (hoặc dán link mời CLB từ Đội trưởng).";
            return RedirectToAction(nameof(Index));
        }

        // Hỗ trợ dán nguyên URL có ?token=... hoặc /doi/<slug>
        string extractedToken = raw;
        if (Uri.TryCreate(raw, UriKind.Absolute, out var parsedUri))
        {
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(parsedUri.Query);
            if (query.TryGetValue("token", out var tokenVal) && !string.IsNullOrWhiteSpace(tokenVal))
            {
                extractedToken = tokenVal.ToString().Trim();
            }
            else if (parsedUri.AbsolutePath.Contains("/doi/", StringComparison.OrdinalIgnoreCase))
            {
                var slugPart = parsedUri.AbsolutePath.Split("/doi/", StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim('/');
                if (!string.IsNullOrWhiteSpace(slugPart))
                {
                    return RedirectToAction(nameof(PublicProfile), new { slug = slugPart });
                }
            }
        }

        var tokenLower = extractedToken.ToLowerInvariant();

        // 1. Ưu tiên kiểm tra Mã mời chung của ĐỘI (Team.JoinInviteCode) -> chuyển sang màn hình xác nhận / nhập thông tin thông minh
        var teamByInvite = await _db.Teams
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.JoinInviteCode != null && t.JoinInviteCode.ToLower() == tokenLower);
        if (teamByInvite != null)
        {
            return RedirectToAction(nameof(Join), new { code = teamByInvite.JoinInviteCode });
        }

        // 2. Tương thích ngược: mã nhận hồ sơ cầu thủ có sẵn (Player.InviteToken)
        var player = await _db.Players
            .Include(p => p.Team)
            .FirstOrDefaultAsync(p => p.InviteToken != null && p.InviteToken.ToLower() == tokenLower);

        if (player == null)
        {
            // Kiểm tra thử xem người dùng có nhập slug đội bóng không
            var matchedTeam = await _db.Teams
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Slug.ToLower() == tokenLower && t.IsPublic && !t.IsDraft);
            if (matchedTeam != null)
            {
                return RedirectToAction(nameof(PublicProfile), new { slug = matchedTeam.Slug });
            }

            TempData["Error"] = "Không tìm thấy mã mời hợp lệ. Hãy kiểm tra lại mã do Đội trưởng gửi hoặc liên hệ lãnh đội.";
            return RedirectToAction(nameof(Index));
        }

        if (!string.IsNullOrEmpty(player.LinkedUserId))
        {
            if (player.LinkedUserId == user.Id)
            {
                TempData["Success"] = $"Bạn đã là thành viên của {player.Team.Name}.";
                return RedirectToAction(nameof(Dashboard), new { id = player.TeamId });
            }

            TempData["Error"] = "Mã mời này đã được sử dụng bởi một tài khoản khác.";
            return RedirectToAction(nameof(Index));
        }

        var alreadyLinked = await _db.Players
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.TeamId == player.TeamId && p.LinkedUserId == user.Id && p.Id != player.Id);
        if (alreadyLinked != null)
        {
            TempData["Error"] = $"Tài khoản của bạn đã liên kết với #{alreadyLinked.KitNumber ?? 0} {alreadyLinked.FullName} trong {player.Team.Name}.";
            return RedirectToAction(nameof(Dashboard), new { id = player.TeamId });
        }

        player.LinkedUserId = user.Id;
        player.IsClaimed = true;

        var unclaimedShares = await _db.MatchExpenseShares
            .Where(s => s.PlayerId == player.Id && s.LinkedUserId == null)
            .ToListAsync();
        foreach (var sh in unclaimedShares)
        {
            sh.LinkedUserId = user.Id;
        }

        if (string.IsNullOrWhiteSpace(user.FullName) || user.FullName == user.UserName)
        {
            user.FullName = player.FullName;
            await _userManager.UpdateAsync(user);
        }

        var membership = await _db.TeamMembers
            .FirstOrDefaultAsync(tm => tm.TeamId == player.TeamId && tm.UserId == user.Id);
        if (membership == null)
        {
            _db.TeamMembers.Add(new TeamMember
            {
                TeamId = player.TeamId,
                UserId = user.Id,
                Role = TeamRole.Member,
                JoinedAt = DateTime.UtcNow
            });
        }

        await _db.SaveChangesAsync();
        TempData["Success"] = $"Chào mừng {player.FullName} gia nhập {player.Team.Name}! Hồ sơ cầu thủ và lịch sử đội đã được liên kết.";
        return RedirectToAction(nameof(Dashboard), new { id = player.TeamId });
    }

    private static string GenerateTeamInviteCode(string? slugOrName)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var prefixChars = (slugOrName ?? "AB")
            .ToUpperInvariant()
            .Where(char.IsLetterOrDigit)
            .Take(3)
            .ToArray();
        string prefix = prefixChars.Length >= 2 ? new string(prefixChars) : "AB";
        var suffix = new char[6];
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(6);
        for (int i = 0; i < 6; i++)
            suffix[i] = alphabet[bytes[i] % alphabet.Length];
        return $"{prefix}-{new string(suffix)}";
    }

    private async Task<string> EnsureUniqueTeamInviteCodeAsync(string? slugOrName)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            var candidate = GenerateTeamInviteCode(slugOrName);
            bool exists = await _db.Teams.AnyAsync(t => t.JoinInviteCode != null && t.JoinInviteCode.ToLower() == candidate.ToLower());
            if (!exists) return candidate;
        }
        return $"AB-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
    }

    // 2c. Lãnh đội đổi mã mời mới cho CLB
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RegenerateTeamInviteCode(Guid teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.HasManagerAccessAsync(teamId, user.Id)) return Forbid();

        var team = await _db.Teams.FindAsync(teamId);
        if (team == null) return NotFound(new { success = false, message = "Không tìm thấy đội bóng." });

        team.JoinInviteCode = await EnsureUniqueTeamInviteCodeAsync(team.Slug ?? team.Name);
        team.IsInviteCodeEnabled = true;
        await _db.SaveChangesAsync();

        string inviteUrl = Url.Action(nameof(Join), "Teams", new { code = team.JoinInviteCode }, Request.Scheme) ?? $"/Teams/Join?code={team.JoinInviteCode}";
        return Json(new
        {
            success = true,
            code = team.JoinInviteCode,
            inviteUrl,
            enabled = team.IsInviteCodeEnabled,
            message = $"Đã tạo mã mời mới: {team.JoinInviteCode}. Mã cũ đã hết hiệu lực."
        });
    }

    // 2d. Lãnh đội bật/tắt nhận thành viên qua mã mời
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleTeamInviteCode(Guid teamId, bool enabled)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.HasManagerAccessAsync(teamId, user.Id)) return Forbid();

        var team = await _db.Teams.FindAsync(teamId);
        if (team == null) return NotFound(new { success = false, message = "Không tìm thấy đội bóng." });

        if (string.IsNullOrWhiteSpace(team.JoinInviteCode))
            team.JoinInviteCode = await EnsureUniqueTeamInviteCodeAsync(team.Slug ?? team.Name);

        team.IsInviteCodeEnabled = enabled;
        await _db.SaveChangesAsync();

        return Json(new
        {
            success = true,
            enabled = team.IsInviteCodeEnabled,
            code = team.JoinInviteCode,
            message = enabled ? "Đã mở nhận thành viên qua mã mời." : "Đã tạm khóa mã mời vào đội."
        });
    }

    // 2e. Trang xác nhận gia nhập đội qua Mã mời chung (Phân nhánh thông minh 2 trường hợp)
    [HttpGet]
    [Authorize]
    public async Task<IActionResult> Join(string? code)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var raw = (code ?? string.Empty).Trim();
        if (raw.Contains("code=", StringComparison.OrdinalIgnoreCase))
        {
            var idx = raw.IndexOf("code=", StringComparison.OrdinalIgnoreCase);
            raw = raw[(idx + 5)..].Split('&')[0].Trim();
        }
        if (string.IsNullOrWhiteSpace(raw))
        {
            TempData["Error"] = "Vui lòng nhập mã mời của đội bóng.";
            return RedirectToAction(nameof(Index));
        }

        var codeLower = raw.ToLowerInvariant();
        var team = await _db.Teams
            .Include(t => t.Players)
            .FirstOrDefaultAsync(t => t.JoinInviteCode != null && t.JoinInviteCode.ToLower() == codeLower);

        if (team == null)
        {
            TempData["Error"] = "Mã mời không hợp lệ hoặc đã thay đổi. Vui lòng xin lại mã mới từ Lãnh đội.";
            return RedirectToAction(nameof(Index));
        }

        if (!team.IsInviteCodeEnabled)
        {
            TempData["Error"] = $"{team.Name} hiện đang tạm khóa nhận thành viên qua mã mời.";
            return RedirectToAction(nameof(Index));
        }

        // Nếu đã là thành viên của đội này -> vào thẳng không gian đội
        bool alreadyMember = await _db.TeamMembers.AnyAsync(tm => tm.TeamId == team.Id && tm.UserId == user.Id);
        if (alreadyMember)
        {
            TempData["Success"] = $"Bạn đã là thành viên của {team.Name}.";
            return RedirectToAction(nameof(Dashboard), new { id = team.Id });
        }

        var vm = await BuildJoinInviteViewModelAsync(team, user);
        return View("JoinByInvite", vm);
    }

    // 2f. Chấp nhận gia nhập đội bằng Mã mời chung (1 chạm nếu đã đủ thông tin / hoặc lưu form nếu tài khoản mới)
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcceptTeamInvite(TeamJoinInviteInput input)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var codeLower = (input.InviteCode ?? string.Empty).Trim().ToLowerInvariant();
        var team = await _db.Teams
            .Include(t => t.Players)
            .FirstOrDefaultAsync(t => t.JoinInviteCode != null && t.JoinInviteCode.ToLower() == codeLower);

        if (team == null)
        {
            TempData["Error"] = "Mã mời không hợp lệ hoặc đã thay đổi.";
            return RedirectToAction(nameof(Index));
        }

        if (!team.IsInviteCodeEnabled)
        {
            TempData["Error"] = $"{team.Name} hiện đang tạm khóa nhận thành viên qua mã mời.";
            return RedirectToAction(nameof(Index));
        }

        bool alreadyMember = await _db.TeamMembers.AnyAsync(tm => tm.TeamId == team.Id && tm.UserId == user.Id);
        if (alreadyMember)
        {
            TempData["Success"] = $"Bạn đã là thành viên của {team.Name}.";
            return RedirectToAction(nameof(Dashboard), new { id = team.Id });
        }

        var existingPlayers = await _db.Players
            .AsNoTracking()
            .Where(p => p.LinkedUserId == user.Id)
            .OrderByDescending(p => p.IsActive)
            .ToListAsync();
        var primaryExisting = existingPlayers.FirstOrDefault();

        string resolvedName = !string.IsNullOrWhiteSpace(input.FullName)
            ? input.FullName.Trim()
            : (!string.IsNullOrWhiteSpace(user.FullName) && user.FullName != user.UserName
                ? user.FullName.Trim()
                : (primaryExisting?.FullName ?? string.Empty));

        string resolvedPosition = !string.IsNullOrWhiteSpace(input.PrimaryPosition)
            ? input.PrimaryPosition.Trim()
            : (!string.IsNullOrWhiteSpace(user.PrimaryPosition)
                ? user.PrimaryPosition.Trim()
                : (primaryExisting?.Position ?? string.Empty));

        if (string.IsNullOrWhiteSpace(resolvedName) || string.IsNullOrWhiteSpace(resolvedPosition))
        {
            var vm = await BuildJoinInviteViewModelAsync(team, user, input);
            ModelState.AddModelError("", "Vui lòng nhập đầy đủ Họ tên và Vị trí sở trường để gia nhập đội.");
            return View("JoinByInvite", vm);
        }

        var takenNumbers = team.Players
            .Where(p => p.IsActive && p.KitNumber.HasValue)
            .Select(p => p.KitNumber!.Value)
            .ToHashSet();

        int? resolvedKitNumber = input.KitNumber ?? primaryExisting?.KitNumber;
        if (resolvedKitNumber.HasValue)
        {
            if (resolvedKitNumber.Value is < 1 or > 99)
            {
                var vm = await BuildJoinInviteViewModelAsync(team, user, input);
                ModelState.AddModelError("", "Số áo phải nằm trong khoảng từ 1 đến 99.");
                return View("JoinByInvite", vm);
            }
            if (takenNumbers.Contains(resolvedKitNumber.Value))
            {
                // Nếu số áo cũ bị trùng khi bấm 1 chạm -> tự bỏ trống số áo để vào đội ngay; nếu tự nhập thì nhắc nhẹ
                if (input.KitNumber.HasValue && primaryExisting?.KitNumber != input.KitNumber)
                {
                    var vm = await BuildJoinInviteViewModelAsync(team, user, input);
                    ModelState.AddModelError("", $"Số áo #{resolvedKitNumber.Value} đã có thành viên khác trong {team.Name} sử dụng. Hãy chọn số khác hoặc để trống.");
                    return View("JoinByInvite", vm);
                }
                resolvedKitNumber = null;
            }
        }

        string? resolvedFoot = !string.IsNullOrWhiteSpace(input.PreferredFoot)
            ? input.PreferredFoot.Trim()
            : (user.PreferredFoot ?? primaryExisting?.PreferredFoot);

        string? resolvedShirtName = !string.IsNullOrWhiteSpace(input.ShirtName)
            ? input.ShirtName.Trim()
            : primaryExisting?.ShirtName;

        string? resolvedShirtSize = !string.IsNullOrWhiteSpace(input.ShirtSize)
            ? input.ShirtSize.Trim()
            : primaryExisting?.ShirtSize;

        string? resolvedShortsSize = !string.IsNullOrWhiteSpace(input.ShortsSize)
            ? input.ShortsSize.Trim()
            : primaryExisting?.ShortSize;

        double? resolvedHeight = input.HeightCm ?? primaryExisting?.HeightCm;
        double? resolvedWeight = input.WeightKg ?? primaryExisting?.WeightKg;

        // Cập nhật ngược thông tin cơ bản về tài khoản ApplicationUser để lần sau gia nhập đội khác chỉ cần 1 chạm
        bool userChanged = false;
        if (string.IsNullOrWhiteSpace(user.FullName) || user.FullName == user.UserName)
        {
            user.FullName = resolvedName;
            userChanged = true;
        }
        if (string.IsNullOrWhiteSpace(user.PrimaryPosition))
        {
            user.PrimaryPosition = resolvedPosition;
            userChanged = true;
        }
        if (string.IsNullOrWhiteSpace(user.PreferredFoot) && !string.IsNullOrWhiteSpace(resolvedFoot))
        {
            user.PreferredFoot = resolvedFoot;
            userChanged = true;
        }
        if (!user.HasCompletedOnboarding)
        {
            user.HasCompletedOnboarding = true;
            user.OnboardingCompletedAt = DateTime.UtcNow;
            userChanged = true;
        }
        if (userChanged)
        {
            await _userManager.UpdateAsync(user);
        }

        // Tạo hồ sơ Player trong đội mới & thêm vào TeamMembers
        var existingPlayerInTeam = await _db.Players
            .FirstOrDefaultAsync(p => p.TeamId == team.Id && p.LinkedUserId == user.Id);
        if (existingPlayerInTeam == null)
        {
            _db.Players.Add(new Player
            {
                TeamId = team.Id,
                FullName = resolvedName,
                Position = resolvedPosition,
                KitNumber = resolvedKitNumber,
                ShirtName = resolvedShirtName,
                ShirtSize = resolvedShirtSize,
                ShortSize = resolvedShortsSize,
                PreferredFoot = resolvedFoot,
                HeightCm = resolvedHeight,
                WeightKg = resolvedWeight,
                Experience = user.Experience ?? primaryExisting?.Experience,
                Region = user.Region ?? primaryExisting?.Region ?? team.ActivityArea,
                PlayStyles = user.PlayStyles ?? primaryExisting?.PlayStyles,
                PhotoUrl = primaryExisting?.PhotoUrl ?? user.AvatarUrl,
                LinkedUserId = user.Id,
                IsClaimed = true,
                IsActive = true
            });
        }

        _db.TeamMembers.Add(new TeamMember
        {
            TeamId = team.Id,
            UserId = user.Id,
            Role = TeamRole.Member,
            JoinedAt = DateTime.UtcNow
        });

        await _db.SaveChangesAsync();

        TempData["Success"] = $"Chào mừng {resolvedName} gia nhập {team.Name}!";
        return RedirectToAction(nameof(Dashboard), new { id = team.Id });
    }

    private async Task<TeamJoinInviteViewModel> BuildJoinInviteViewModelAsync(
        Team team,
        ApplicationUser user,
        TeamJoinInviteInput? overrideInput = null)
    {
        var existingPlayers = await _db.Players
            .AsNoTracking()
            .Where(p => p.LinkedUserId == user.Id)
            .OrderByDescending(p => p.IsActive)
            .ToListAsync();
        var primaryExisting = existingPlayers.FirstOrDefault();

        int existingTeamsCount = await _db.TeamMembers
            .AsNoTracking()
            .CountAsync(tm => tm.UserId == user.Id);

        string existingName = !string.IsNullOrWhiteSpace(user.FullName) && user.FullName != user.UserName
            ? user.FullName.Trim()
            : (primaryExisting?.FullName ?? string.Empty);

        string existingPosition = !string.IsNullOrWhiteSpace(user.PrimaryPosition)
            ? user.PrimaryPosition.Trim()
            : (primaryExisting?.Position ?? string.Empty);

        bool hasCompleteProfile = !string.IsNullOrWhiteSpace(existingName)
            && (!string.IsNullOrWhiteSpace(existingPosition) || existingPlayers.Count > 0 || existingTeamsCount > 0);

        var takenKitNumbers = team.Players
            .Where(p => p.IsActive && p.KitNumber.HasValue)
            .Select(p => p.KitNumber!.Value)
            .Distinct()
            .OrderBy(n => n)
            .ToList();

        int? suggestedKit = primaryExisting?.KitNumber;
        if (suggestedKit.HasValue && takenKitNumbers.Contains(suggestedKit.Value))
            suggestedKit = null;

        var input = overrideInput ?? new TeamJoinInviteInput
        {
            InviteCode = team.JoinInviteCode ?? string.Empty,
            FullName = existingName,
            PrimaryPosition = string.IsNullOrWhiteSpace(existingPosition) ? null : existingPosition,
            KitNumber = suggestedKit,
            ShirtName = primaryExisting?.ShirtName,
            ShirtSize = primaryExisting?.ShirtSize,
            ShortsSize = primaryExisting?.ShortSize,
            PreferredFoot = user.PreferredFoot ?? primaryExisting?.PreferredFoot,
            HeightCm = primaryExisting?.HeightCm,
            WeightKg = primaryExisting?.WeightKg
        };

        return new TeamJoinInviteViewModel
        {
            TeamId = team.Id,
            TeamName = team.Name,
            TeamLogoUrl = team.LogoUrl,
            ActivityArea = team.ActivityArea,
            HomePitch = team.HomePitch,
            ActivePlayerCount = team.Players.Count(p => p.IsActive),
            InviteCode = team.JoinInviteCode ?? string.Empty,
            HasCompleteProfile = hasCompleteProfile,
            ExistingTeamsCount = existingTeamsCount,
            TakenKitNumbers = takenKitNumbers,
            Input = input
        };
    }

    // 3. Bảng điều khiển nội bộ của 1 đội bóng
    [HttpGet]
    [Authorize]
    public async Task<IActionResult> Dashboard(Guid id, string? tab = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasMemberAccessAsync(id, user.Id))
            return Forbid();

        var team = await _db.Teams
            .Include(t => t.Players)
            .Include(t => t.Achievements)
            .Include(t => t.Members).ThenInclude(m => m.User)
            .FirstOrDefaultAsync(t => t.Id == id);

        if (team == null) return NotFound();

        var role = await _auth.GetUserRoleInTeamAsync(id, user.Id);
        bool isManager = await _auth.HasManagerAccessAsync(id, user.Id);
        ViewBag.UserRole = role;
        ViewBag.IsManager = isManager;
        ViewBag.IsOwner = await _auth.IsOwnerAsync(id, user.Id);
        ViewBag.CurrentUserId = user.Id;
        ViewBag.ActiveTab = string.Equals(tab, "info", StringComparison.OrdinalIgnoreCase)
            ? "info"
            : string.Equals(tab, "me", StringComparison.OrdinalIgnoreCase)
                ? "me"
                : "manage";
        ViewBag.UnreadMessagesCount = await _messaging.GetUnreadCountAsync(id, user.Id);

        // Thống kê nhanh
        ViewBag.TotalPlayers = team.Players.Count(p => p.IsActive);
        var today = CompetitionRules.LocalNow.Date;
        var upcomingSessions = await _db.AttendanceSessions
            .Include(s => s.Records).ThenInclude(r => r.Player)
            .Where(s => s.TeamId == id && s.SessionDateTime >= today && s.Status != SessionStatus.Cancelled)
            .OrderBy(s => s.SessionDateTime)
            .Take(3)
            .ToListAsync();
        ViewBag.UpcomingSessions = upcomingSessions;
        ViewBag.UpcomingSessionsCount = upcomingSessions.Count;

        // Cảnh báo tự động thiếu quân / thiếu thủ môn cho buổi đá gần nhất
        if (upcomingSessions.FirstOrDefault() is { } nextSession)
        {
            var attendingRecs = nextSession.Records
                .Where(r => r.Response == ResponseStatus.Attending || r.Actual == ActualStatus.Present)
                .ToList();
            int targetSquad = (nextSession.PitchType ?? "").Contains("5") ? 10 : (nextSession.PitchType ?? "").Contains("11") ? 22 : 14;
            bool hasGk = attendingRecs.Any(r =>
                (r.Player?.Position?.Contains("Thủ môn", StringComparison.OrdinalIgnoreCase) ?? false) ||
                string.Equals(r.Player?.StandardPrimaryPosition, "GK", StringComparison.OrdinalIgnoreCase));
            int unvotedActiveCount = nextSession.Records.Count(r =>
                (r.Response == ResponseStatus.NotRecorded || r.Response == ResponseStatus.NoResponse) &&
                (r.Player == null || r.Player.AvailabilityStatus == PlayerAvailabilityStatus.Available));
            ViewBag.NextSessionId = nextSession.Id;
            ViewBag.NextSessionAttendingCount = attendingRecs.Count;
            ViewBag.NextSessionTargetSquad = targetSquad;
            ViewBag.NextSessionHasGk = hasGk;
            ViewBag.NextSessionUnvotedCount = unvotedActiveCount;
        }

        // Khảo sát nhanh trong đội (Team Polls - Phase 2)
        var polls = await _db.TeamPolls
            .AsNoTracking()
            .Include(p => p.Options.OrderBy(o => o.DisplayOrder))
            .Include(p => p.Votes)
            .Where(p => p.TeamId == id)
            .OrderBy(p => p.IsClosed)
            .ThenByDescending(p => p.CreatedAt)
            .Take(3)
            .ToListAsync();
        ViewBag.TeamPolls = polls;
        if (polls.FirstOrDefault() is { } latestPollForJson)
        {
            ViewBag.LatestPollJson = System.Text.Json.JsonSerializer.Serialize(await BuildPollPayloadAsync(latestPollForJson, user.Id));
        }

        // Thống kê quỹ & khoản chưa thu (MatchSettlement + SplitBill VietQR)
        var unpaidSettlements = await _db.MatchSettlementMemberAllocations
            .AsNoTracking()
            .Where(a => a.Settlement.TeamId == id && a.PaymentStatus != PaymentStatus.Paid)
            .Select(a => new { a.AdjustedAmount, a.AmountPaid })
            .ToListAsync();

        var unpaidShares = await _db.MatchExpenseShares
            .AsNoTracking()
            .Where(s => s.MatchExpense.TeamId == id && s.PaymentStatus == ExpenseSharePaymentStatus.Unpaid && s.TotalAmount > 0)
            .Select(s => s.TotalAmount)
            .ToListAsync();

        decimal pendingAmount = unpaidSettlements.Sum(x => Math.Max(0m, x.AdjustedAmount - x.AmountPaid)) + unpaidShares.Sum();
        int pendingCount = unpaidSettlements.Count + unpaidShares.Count;
        ViewBag.PendingFinanceCount = pendingCount;
        ViewBag.PendingFinanceAmount = pendingAmount;

        // Lời mời thách đấu gửi đến đội này
        var incomingChallenges = await _db.MatchmakingPosts
            .Include(p => p.Team)
            .Include(p => p.Proposals)
            .Where(p => p.PostType == MatchmakingPostType.DirectChallenge && p.TargetTeamId == id && p.Status == MatchmakingStatus.Open)
            .OrderBy(p => p.MatchDate)
            .ToListAsync();

        // Lời mời thách đấu đội này đã gửi đi
        var outgoingChallenges = await _db.MatchmakingPosts
            .Include(p => p.TargetTeam)
            .Include(p => p.Proposals)
            .Where(p => p.PostType == MatchmakingPostType.DirectChallenge && p.TeamId == id && p.Status == MatchmakingStatus.Open)
            .OrderBy(p => p.MatchDate)
            .ToListAsync();

        ViewBag.IncomingChallenges = incomingChallenges;
        ViewBag.OutgoingChallenges = outgoingChallenges;

        // Dữ liệu cá nhân hóa cho Cầu thủ (hồ sơ của tôi, trạng thái báo quân của tôi, công nợ của tôi)
        var myPlayer = team.Players.FirstOrDefault(p => p.LinkedUserId == user.Id);
        ViewBag.MyPlayer = myPlayer;
        if (upcomingSessions.FirstOrDefault() is { } nextSess && myPlayer != null)
        {
            ViewBag.MyNextAttendanceRecord = nextSess.Records.FirstOrDefault(r => r.PlayerId == myPlayer.Id);
        }

        decimal myPersonalDebt = 0m;
        if (myPlayer != null)
        {
            var myShareDebt = await _db.MatchExpenseShares.AsNoTracking()
                .Where(s => s.MatchExpense.TeamId == id
                            && s.PaymentStatus == ExpenseSharePaymentStatus.Unpaid
                            && s.TotalAmount > 0
                            && (s.LinkedUserId == user.Id || s.PlayerId == myPlayer.Id))
                .Select(s => s.TotalAmount)
                .ToListAsync();
            var myAllocDebt = await _db.MatchSettlementMemberAllocations.AsNoTracking()
                .Where(a => a.Settlement.TeamId == id
                            && a.PaymentStatus != PaymentStatus.Paid
                            && a.PlayerId == myPlayer.Id)
                .Select(a => new { a.AdjustedAmount, a.AmountPaid })
                .ToListAsync();
            var myFineDebt = await _db.AttendanceRecords.AsNoTracking()
                .Where(r => r.Session.TeamId == id
                            && !r.IsPaid && !r.IsExempt && r.FineAmount > 0
                            && r.PlayerId == myPlayer.Id)
                .Select(r => r.FineAmount)
                .ToListAsync();
            myPersonalDebt = myShareDebt.Sum()
                + myAllocDebt.Sum(a => Math.Max(0m, a.AdjustedAmount - a.AmountPaid))
                + myFineDebt.Sum();
        }
        ViewBag.MyPersonalDebt = myPersonalDebt;

        if (isManager)
            return View("Workspace", team);

        if (role == TeamRole.Treasurer)
            return View("~/Views/Teams/Workspaces/TreasurerWorkspace.cshtml", team);

        if (role == TeamRole.Statistician)
            return View("~/Views/Teams/Workspaces/StatisticianWorkspace.cshtml", team);

        return View("~/Views/Teams/Workspaces/PlayerWorkspace.cshtml", team);
    }

    // 4. Quản lý danh sách cầu thủ nội bộ
    [HttpGet]
    [Authorize]
    public async Task<IActionResult> Players(Guid teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasMemberAccessAsync(teamId, user.Id))
            return Forbid();

        var team = await _db.Teams.FindAsync(teamId);
        if (team == null) return NotFound();

        var players = await _db.Players
            .Where(p => p.TeamId == teamId)
            .OrderBy(p => p.KitNumber ?? 999)
            .ToListAsync();

        var isManager = await _auth.HasManagerAccessAsync(teamId, user.Id);
        if (isManager && string.IsNullOrWhiteSpace(team.JoinInviteCode))
        {
            team.JoinInviteCode = await EnsureUniqueTeamInviteCodeAsync(team.Slug ?? team.Name);
            team.IsInviteCodeEnabled = true;
            await _db.SaveChangesAsync();
        }

        var memberRoles = await _db.TeamMembers
            .AsNoTracking()
            .Where(m => m.TeamId == teamId)
            .ToDictionaryAsync(m => m.UserId, m => m.Role);

        ViewBag.Team = team;
        ViewBag.IsManager = isManager;
        ViewBag.CurrentUserId = user.Id;
        ViewBag.MemberRoles = memberRoles;
        ViewBag.TeamInviteUrl = !string.IsNullOrWhiteSpace(team.JoinInviteCode)
            ? (Url.Action(nameof(Join), "Teams", new { code = team.JoinInviteCode }, Request.Scheme) ?? $"/Teams/Join?code={team.JoinInviteCode}")
            : string.Empty;
        return View(players);
    }

    // 5. Thêm cầu thủ mới (chỉ Manager/Owner)
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddPlayer(Guid teamId, string fullName, int? kitNumber, string? position, string? shirtName, string? shirtSize, string? shortSize)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasManagerAccessAsync(teamId, user.Id))
            return Forbid();

        if (string.IsNullOrWhiteSpace(fullName))
        {
            TempData["Error"] = "Họ tên cầu thủ không được để trống.";
            return RedirectToAction(nameof(Players), new { teamId });
        }

        if (kitNumber.HasValue)
        {
            var conflict = await _db.Players
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.TeamId == teamId && p.IsActive && p.KitNumber == kitNumber.Value);
            if (conflict != null)
            {
                TempData["Error"] = $"Số áo #{kitNumber.Value} đã thuộc về cầu thủ {conflict.FullName}. Vui lòng chọn số áo khác.";
                return RedirectToAction(nameof(Players), new { teamId });
            }
        }

        var player = new Player
        {
            TeamId = teamId,
            FullName = fullName.Trim(),
            KitNumber = kitNumber,
            Position = position?.Trim(),
            ShirtName = shirtName?.Trim(),
            ShirtSize = shirtSize?.Trim(),
            ShortSize = shortSize?.Trim(),
            IsActive = true,
            IsClaimed = false,
            InviteToken = Guid.NewGuid().ToString("N")[..12],
            JoinedDate = DateTime.UtcNow
        };

        _db.Players.Add(player);
        await _db.SaveChangesAsync();

        TempData["Success"] = $"Đã thêm cầu thủ {player.FullName} thành công!";
        return RedirectToAction(nameof(Players), new { teamId });
    }

    // 5.1. Thêm nhanh hàng loạt tối đa 20 cầu thủ (30-second Unclaimed Roster)
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BulkAddRoster(Guid teamId, string? rosterText = null, string? rawRosterText = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasManagerAccessAsync(teamId, user.Id))
            return Forbid();

        var team = await _db.Teams.FindAsync(teamId);
        if (team == null) return NotFound();

        var effectiveText = !string.IsNullOrWhiteSpace(rosterText) ? rosterText : rawRosterText;
        if (string.IsNullOrWhiteSpace(effectiveText))
        {
            TempData["Error"] = "Vui lòng nhập hoặc dán ít nhất 1 dòng tên cầu thủ.";
            return RedirectToAction(nameof(Players), new { teamId });
        }

        var rawLines = effectiveText.Split(new[] { '\r', '\n' }, StringSplitOptions.None)
            .Select((text, index) => new { LineNumber = index + 1, Text = text.Trim() })
            .Where(x => !string.IsNullOrWhiteSpace(x.Text))
            .Take(20)
            .ToList();

        if (!rawLines.Any())
        {
            TempData["Error"] = "Không tìm thấy dòng thông tin cầu thủ hợp lệ.";
            return RedirectToAction(nameof(Players), new { teamId });
        }

        var existingKitNumbers = (await _db.Players
            .Where(p => p.TeamId == teamId && p.IsActive && p.KitNumber.HasValue)
            .Select(p => p.KitNumber!.Value)
            .ToListAsync())
            .ToHashSet();

        var addedPlayers = new List<Player>();
        var lineErrors = new List<string>();
        var duplicateKitNotes = new List<string>();

        foreach (var entry in rawLines)
        {
            ParseRosterLine(entry.Text, out string fullName, out int? kitNum, out string? pos, out string? parseError);
            if (!string.IsNullOrWhiteSpace(parseError) || string.IsNullOrWhiteSpace(fullName))
            {
                lineErrors.Add($"Dòng {entry.LineNumber} (\"{entry.Text}\"): {parseError ?? "Thiếu tên cầu thủ hợp lệ (VD: Nguyễn Văn A - 10 - Tiền đạo)."}");
                continue;
            }

            if (kitNum.HasValue && (existingKitNumbers.Contains(kitNum.Value) || addedPlayers.Any(p => p.KitNumber == kitNum.Value)))
            {
                // Trùng số áo theo quy tắc hiện hành: vẫn thêm cầu thủ nhưng bỏ trống số áo và thông báo rõ
                duplicateKitNotes.Add($"Dòng {entry.LineNumber} ({fullName}): trùng số áo #{kitNum.Value}, đã bỏ trống số áo");
                kitNum = null;
            }

            if (kitNum.HasValue)
            {
                existingKitNumbers.Add(kitNum.Value);
            }

            string stdPos = AloBall.Web.Services.TeamDivision.PositionCompatibilityMatrix.NormalizePositionString(pos);

            var player = new Player
            {
                TeamId = teamId,
                FullName = fullName.Length > 100 ? fullName[..100] : fullName,
                KitNumber = kitNum,
                Position = pos,
                StandardPrimaryPosition = stdPos,
                IsActive = true,
                IsClaimed = false,
                InviteToken = Guid.NewGuid().ToString("N")[..12],
                JoinedDate = DateTime.UtcNow
            };

            _db.Players.Add(player);
            addedPlayers.Add(player);
        }

        if (addedPlayers.Any())
        {
            await _db.SaveChangesAsync();

            // Tự động bổ sung vào các buổi điểm danh sắp tới hoặc đang dự thảo
            var activeSessions = await _db.AttendanceSessions
                .Include(s => s.Records)
                .Where(s => s.TeamId == teamId && s.SessionDateTime >= CompetitionRules.LocalNow.Date.AddDays(-1) && s.Status != SessionStatus.Cancelled)
                .ToListAsync();

            foreach (var s in activeSessions)
            {
                foreach (var p in addedPlayers)
                {
                    if (!s.Records.Any(r => r.PlayerId == p.Id))
                    {
                        _db.AttendanceRecords.Add(new AttendanceRecord
                        {
                            SessionId = s.Id,
                            PlayerId = p.Id,
                            Response = ResponseStatus.NotRecorded,
                            Actual = ActualStatus.NotChecked
                        });
                    }
                }
            }

            await _db.SaveChangesAsync();

            var notes = new List<string>();
            if (duplicateKitNotes.Any()) notes.Add(string.Join("; ", duplicateKitNotes));
            if (lineErrors.Any()) notes.Add($"Bỏ qua {lineErrors.Count} dòng sai định dạng: {string.Join("; ", lineErrors)}");

            TempData["Success"] = $"Đã thêm nhanh {addedPlayers.Count}/{rawLines.Count} cầu thủ vào đội hình thành công!";
            if (notes.Any())
            {
                TempData["Warning"] = string.Join(" | ", notes);
            }
        }
        else
        {
            TempData["Error"] = lineErrors.Any()
                ? $"Không có dòng nào hợp lệ ({rawLines.Count} dòng đã đọc): {string.Join(" | ", lineErrors)}"
                : "Không thể thêm cầu thủ nào từ dữ liệu đã dán. Vui lòng kiểm tra lại định dạng.";
        }

        return RedirectToAction(nameof(Players), new { teamId });
    }

    private static void ParseRosterLine(string rawLine, out string fullName, out int? kitNumber, out string? position, out string? error)
    {
        fullName = rawLine.Trim();
        kitNumber = null;
        position = null;
        error = null;

        if (string.IsNullOrWhiteSpace(fullName))
        {
            error = "Dòng trống.";
            return;
        }

        // 1. Nhận diện vị trí trên toàn bộ dòng gốc
        var lower = fullName.ToLower();
        if (lower.Contains("thủ môn") || System.Text.RegularExpressions.Regex.IsMatch(lower, @"\b(gk)\b"))
        {
            position = "Thủ môn";
        }
        else if (lower.Contains("tiền đạo") || System.Text.RegularExpressions.Regex.IsMatch(lower, @"\b(st|fw|cf|lw|rw)\b"))
        {
            position = "Tiền đạo";
        }
        else if (lower.Contains("tiền vệ") || System.Text.RegularExpressions.Regex.IsMatch(lower, @"\b(mf|cm|cdm|cam|lm|rm)\b"))
        {
            position = "Tiền vệ";
        }
        else if (lower.Contains("hậu vệ") || System.Text.RegularExpressions.Regex.IsMatch(lower, @"\b(df|cb|lb|rb)\b"))
        {
            position = "Hậu vệ";
        }

        // 2. Tách theo dấu gạch ngang '-' hoặc dấu hai chấm ':' để lấy tên và không làm mất số áo ở phần sau
        string workStr = fullName;
        var extraParts = new List<string>();
        if (workStr.Contains('-'))
        {
            var parts = workStr.Split('-').Select(p => p.Trim()).Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (parts.Count >= 1)
            {
                workStr = parts[0];
                extraParts.AddRange(parts.Skip(1));
            }
        }
        else if (workStr.Contains(':'))
        {
            var parts = workStr.Split(':').Select(p => p.Trim()).Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (parts.Count >= 1)
            {
                workStr = parts[0];
                extraParts.AddRange(parts.Skip(1));
            }
        }

        // Loại bỏ phần trong ngoặc đơn nếu là vị trí
        workStr = System.Text.RegularExpressions.Regex.Replace(workStr, @"\((gk|df|mf|fw|st|cf|lw|rw|cm|cdm|cam|lm|rm|cb|lb|rb|thủ môn|hậu vệ|tiền vệ|tiền đạo)\)", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

        // 3. Tìm số áo: ưu tiên phần tách riêng (VD: "Nguyễn Văn A - 10 - Tiền đạo"), sau đó tìm trong workStr (VD: "10. Trần Tuấn" hoặc "#7 Hoàng Nam")
        foreach (var part in extraParts)
        {
            var partNumMatch = System.Text.RegularExpressions.Regex.Match(part, @"^#?(\d{1,2})$");
            if (partNumMatch.Success && int.TryParse(partNumMatch.Groups[1].Value, out int pNum) && pNum >= 1 && pNum <= 99)
            {
                kitNumber = pNum;
                break;
            }
            if (string.IsNullOrEmpty(position) && !System.Text.RegularExpressions.Regex.IsMatch(part, @"^\d+$"))
            {
                position = part;
            }
        }

        if (!kitNumber.HasValue)
        {
            var numMatch = System.Text.RegularExpressions.Regex.Match(workStr, @"(?:#|\b)(\d{1,2})\b");
            if (numMatch.Success && int.TryParse(numMatch.Groups[1].Value, out int numVal) && numVal >= 1 && numVal <= 99)
            {
                kitNumber = numVal;
                workStr = workStr.Remove(numMatch.Index, numMatch.Length).Trim();
            }
        }

        // Dọn dẹp tên
        workStr = workStr.Trim('-', '#', '(', ')', ',', '.', ':', ' ');
        fullName = workStr;

        // Xác thực tên phải chứa ít nhất 2 chữ cái (tránh dòng chỉ có số hoặc ký tự đặc biệt)
        int letterCount = fullName.Count(char.IsLetter);
        if (string.IsNullOrWhiteSpace(fullName) || letterCount < 2)
        {
            fullName = string.Empty;
            error = "Sai định dạng — cần có tên cầu thủ (tối thiểu 2 chữ cái, VD: Nguyễn Văn A - 10 - Tiền đạo).";
        }
    }

    // 6. Tạo đội bóng mới (Chỉ tài khoản Lãnh đội hoặc Admin hệ thống)
    [HttpGet]
    [Authorize]
    public async Task<IActionResult> Create()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.IsTeamLeaderOrAdminAsync(user.Id))
        {
            TempData["Error"] = "Chỉ tài khoản Lãnh đội hoặc Admin mới có quyền tạo CLB mới. Bạn có thể tham gia CLB qua link mời hoặc nhờ Lãnh đội nâng cấp quyền.";
            return RedirectToAction(nameof(Index));
        }
        return View();
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string name, string? activityArea, string? homePitch, string? description, DateTime? establishedDate = null, string? logoUrl = null, IFormFile? logoFile = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.IsTeamLeaderOrAdminAsync(user.Id))
        {
            TempData["Error"] = "Chỉ tài khoản Lãnh đội hoặc Admin mới có quyền tạo CLB mới.";
            return RedirectToAction(nameof(Index));
        }

        // Xử lý upload ảnh logo nếu người dùng tải ảnh lên
        if (logoFile != null && logoFile.Length > 0)
        {
            var (isValid, errorMsg) = ValidateImageFile(logoFile, 5 * 1024 * 1024);
            if (!isValid)
            {
                ModelState.AddModelError("", errorMsg ?? "File ảnh logo không hợp lệ.");
                return View();
            }

            var ext = Path.GetExtension(logoFile.FileName).ToLowerInvariant();
            var safeFileName = $"team_logo_{Guid.NewGuid():N}{ext}";

            var webRoot = GetWebRootPath();
            var uploadDir = Path.Combine(webRoot, "uploads", "teams");
            Directory.CreateDirectory(uploadDir);

            var fullPath = Path.Combine(uploadDir, safeFileName);
            using (var stream = new FileStream(fullPath, FileMode.Create))
            {
                await logoFile.CopyToAsync(stream);
            }

            logoUrl = $"/uploads/teams/{safeFileName}";
        }

        if (string.IsNullOrWhiteSpace(name) || name.Length > 150 || !CompetitionRules.SafeImageUrl(logoUrl) || establishedDate > CompetitionRules.LocalNow.Date)
        {
            ModelState.AddModelError("", "Kiểm tra tên đội, ngày thành lập và ảnh logo.");
            return View();
        }

        // Tạo slug an toàn
        string rawSlug = name.Trim().ToLower()
            .Replace(" ", "-")
            .Replace("đ", "d");
        string cleanSlug = System.Text.RegularExpressions.Regex.Replace(rawSlug, @"[^a-z0-9\-]", "");
        if (string.IsNullOrEmpty(cleanSlug)) cleanSlug = "team-" + Guid.NewGuid().ToString().Substring(0, 6);

        // Đảm bảo unique slug
        string finalSlug = cleanSlug;
        int counter = 1;
        while (await _db.Teams.AnyAsync(t => t.Slug == finalSlug))
        {
            finalSlug = $"{cleanSlug}-{counter++}";
        }

        var team = new Team
        {
            Name = name.Trim(),
            Slug = finalSlug,
            ActivityArea = activityArea?.Trim(),
            HomePitch = homePitch?.Trim(),
            Description = description?.Trim(),
            EstablishedDate = establishedDate,
            LogoUrl = logoUrl?.Trim(),
            IsPublic = true,
            AverageRating = 5.0,
            ValidReviewCount = 0
        };

        _db.Teams.Add(team);
        await _db.SaveChangesAsync();

        // Gán người tạo làm Owner và BTC
        _db.TeamMembers.Add(new TeamMember
        {
            TeamId = team.Id,
            UserId = user.Id,
            Role = TeamRole.Owner,
            IsBtc = true
        });

        // Tạo luôn một hồ sơ cầu thủ đại diện cho Owner
        var ownerPlayer = new Player
        {
            TeamId = team.Id,
            FullName = user.FullName ?? user.UserName ?? "Chủ tịch",
            LinkedUserId = user.Id,
            Position = "Đội trưởng",
            IsActive = true
        };
        _db.Players.Add(ownerPlayer);

        // Khởi tạo quy chế mặc định
        _db.TeamRegulations.Add(new TeamRegulation
        {
            TeamId = team.Id,
            Version = 1,
            Title = $"Quy chế chuyên cần {team.Name}",
            FineNoResponse = 30000m,
            FineAttendingButAbsent = 50000m,
            MinMatchesPerMonth = 2,
            FineUnderMinAttendance = 200000m,
            IsExcusedExemptFromFine = true
        });

        await _db.SaveChangesAsync();

        TempData["Success"] = $"Chúc mừng! Đội bóng {team.Name} đã được tạo thành công.";
        return RedirectToAction(nameof(Dashboard), new { id = team.Id });
    }
}

