using System.Diagnostics;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

public class HomeViewModel
{
    public List<Team> PublicTeams { get; set; } = new();
    public List<MatchmakingPost> RecentPosts { get; set; } = new();
    public List<MatchGame> UpcomingMatches { get; set; } = new();
    public List<MatchGame> RecentCompletedMatches { get; set; } = new();
    public List<PlayerLoanListing> OpenLoanListings { get; set; } = new();
}

public class HomeController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<HomeController> _logger;
    private readonly IHostEnvironment? _env;

    public HomeController(ApplicationDbContext db, ILogger<HomeController> logger, IHostEnvironment? env = null)
    {
        _db = db;
        _logger = logger;
        _env = env;
    }

    [HttpGet("/")]
    public IActionResult Index()
    {
        if (User.Identity?.IsAuthenticated != true && !Request.Cookies.ContainsKey(".AloBall.Identity"))
        {
            Response.Headers["CDN-Cache-Control"] = "public, s-maxage=300, stale-while-revalidate=3600";
        }
        return View();
    }

    [HttpGet("Home/Explore")]
    public IActionResult ExploreLegacyRedirect()
    {
        return Redirect("/kham-pha");
    }

    public static bool IsLikelyTestArtifactName(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var norm = text.Trim().ToLowerInvariant();
        return norm == "abc" || norm == "test" || norm == "123" || norm == "asdf"
            || norm == "manchester united"
            || norm.Contains("test trùng") || norm.Contains("test trung")
            || norm.Contains("đọi bóng test") || norm.Contains("đội bóng test") || norm.Contains("team test");
    }

    [HttpGet("kham-pha")]
    public async Task<IActionResult> Explore()
    {
        // 1. Chỉ lấy các đội bóng đã công khai và đang hoạt động (ẩn tên test rác ở danh bạ cộng đồng)
        var publicTeamsRaw = await _db.Teams
            .AsNoTracking()
            .Include(t => t.Players.Where(p => p.IsActive && p.IsPublicProfile))
            .Where(t => t.IsPublic && !t.IsDraft)
            .OrderByDescending(t => t.CreatedAt)
            .Take(16)
            .ToListAsync();

        var publicTeams = publicTeamsRaw
            .Where(t => !IsLikelyTestArtifactName(t.Name))
            .Take(6)
            .ToList();

        var webRoot = HttpContext?.RequestServices?.GetService<IWebHostEnvironment>()?.WebRootPath
            ?? (_env as IWebHostEnvironment)?.WebRootPath
            ?? (_env?.ContentRootPath is { Length: > 0 } root ? Path.Combine(root, "wwwroot") : null);
        foreach (var t in publicTeams)
        {
            t.LogoUrl = AloBall.Web.Services.AloballStarsService.ResolveSafeLogoUrl(t.LogoUrl, webRoot);
        }

        // 2. Chỉ lấy các tin tìm đối đang Mở và từ đội KHÔNG bị hạn chế (Blacklist)
        var recentPostsRaw = await _db.MatchmakingPosts
            .AsNoTracking()
            .Include(p => p.Team)
            .Where(p => p.PostType == MatchmakingPostType.Public && p.Status == MatchmakingStatus.Open && !p.Team.IsRestrictedFromMatchmaking)
            .OrderBy(p => p.MatchDate)
            .Take(12)
            .ToListAsync();

        var recentPosts = recentPostsRaw
            .Where(p => !IsLikelyTestArtifactName(p.Team?.Name) && !IsLikelyTestArtifactName(p.PitchName))
            .OrderBy(p => p.MatchDate)
            .ThenBy(p => p.StartTime)
            .Take(6)
            .ToList();

        // 3. Trận đấu sắp diễn ra (công khai)
        var upcomingMatchesRaw = await _db.Matches
            .AsNoTracking()
            .Include(m => m.TeamA)
            .Include(m => m.TeamB)
            .Where(m => m.IsPublic && m.TeamA.IsPublic && !m.TeamA.IsDraft && (m.TeamB == null || (m.TeamB.IsPublic && !m.TeamB.IsDraft)) && m.Status == MatchStatus.Scheduled && m.MatchDateTime >= DateTime.Today)
            .OrderBy(m => m.MatchDateTime)
            .Take(10)
            .ToListAsync();

        var upcomingMatches = upcomingMatchesRaw
            .Where(m => !IsLikelyTestArtifactName(m.PitchName) && !IsLikelyTestArtifactName(m.TeamA?.Name))
            .Take(4)
            .ToList();

        // 4. Kết quả gần đây (công khai, hoàn tất)
        var recentCompletedRaw = await _db.Matches
            .AsNoTracking()
            .Include(m => m.TeamA)
            .Include(m => m.TeamB)
            .Where(m => m.IsPublic && m.TeamA.IsPublic && !m.TeamA.IsDraft && (m.TeamB == null || (m.TeamB.IsPublic && !m.TeamB.IsDraft)) && m.Status == MatchStatus.Completed)
            .OrderByDescending(m => m.MatchDateTime)
            .Take(10)
            .ToListAsync();

        var recentCompletedMatches = recentCompletedRaw
            .Where(m => !IsLikelyTestArtifactName(m.PitchName) && !IsLikelyTestArtifactName(m.TeamA?.Name))
            .Take(4)
            .ToList();

        // 5. Kèo đá ké / Đội đang thiếu người (LoanMarket)
        var openLoanListings = await _db.PlayerLoanListings
            .AsNoTracking()
            .Include(l => l.Team)
            .Where(l => l.ListingType == LoanListingType.TeamRecruiting && l.Status == LoanListingStatus.Open)
            .OrderByDescending(l => l.CreatedAt)
            .Take(4)
            .ToListAsync();

        var model = new HomeViewModel
        {
            PublicTeams = publicTeams,
            RecentPosts = recentPosts,
            UpcomingMatches = upcomingMatches,
            RecentCompletedMatches = recentCompletedMatches,
            OpenLoanListings = openLoanListings
        };

        return View("Explore", model);
    }

    [HttpGet("Home/Privacy")]
    [HttpGet("chinh-sach-bao-mat")]
    public IActionResult Privacy()
    {
        return View();
    }

    [HttpGet("Home/Terms")]
    [HttpGet("dieu-khoan-su-dung")]
    public IActionResult Terms()
    {
        return View();
    }

    [HttpGet("Home/Disclaimer")]
    [HttpGet("mien-tru-trach-nhiem")]
    public IActionResult Disclaimer()
    {
        return View();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        var exceptionFeature = HttpContext.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerPathFeature>();
        var ex = exceptionFeature?.Error;
        if (ex != null)
        {
            _logger.LogError(ex, "Lỗi không xử lý tại đường dẫn {Path}: {Message}", exceptionFeature?.Path, ex.Message);
            // SECURITY: Chỉ hiển thị chi tiết ngoại lệ ở môi trường Development để tránh rò rỉ thông tin hệ thống trên Production
            if (_env?.IsDevelopment() == true)
            {
                ViewData["ExceptionMessage"] = ex.Message;
                ViewData["ExceptionType"] = ex.GetType().Name;
            }
        }
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}
