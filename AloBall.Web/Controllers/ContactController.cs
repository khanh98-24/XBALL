using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

[Authorize]
public class ContactController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ITeamAuthorizationService _auth;
    private readonly IRefereeCoordinationService _refereeService;
    private readonly IPitchBookingService _pitchService;

    public ContactController(
        ApplicationDbContext db,
        UserManager<ApplicationUser> userManager,
        ITeamAuthorizationService auth,
        IRefereeCoordinationService refereeService,
        IPitchBookingService pitchService)
    {
        _db = db;
        _userManager = userManager;
        _auth = auth;
        _refereeService = refereeService;
        _pitchService = pitchService;
    }

    // ==========================================
    // 1. TỔNG QUAN ĐẶT SÂN & ĐIỀU PHỐI TRỌNG TÀI
    // ==========================================

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Index(
        string? tab = "stadium",
        string? search = null,
        string? city = null,
        string? district = null,
        string? format = null,
        string? surface = null,
        decimal? maxPrice = null,
        string? refTier = null)
    {
        var user = User?.Identity?.IsAuthenticated == true ? await _userManager.GetUserAsync(User) : null;

        var isPlatformAdmin = user != null && await _auth.IsPlatformAdminAsync(user.Id);
        ViewBag.IsPlatformAdmin = isPlatformAdmin;
        ViewBag.CurrentTab = string.Equals(tab, "referee", StringComparison.OrdinalIgnoreCase) ? "referee" : "stadium";

        // Fetch user's managed teams (empty for anonymous visitors browsing public directory)
        var managedTeams = new List<Team>();
        var userRequests = new List<RefereeRequest>();
        var pitchBookingRequests = new List<PitchBookingRequest>();
        if (user != null)
        {
            var managedTeamIds = await _db.TeamMembers
                .AsNoTracking()
                .Where(m => m.UserId == user.Id && (m.Role == TeamRole.Manager || m.Role == TeamRole.Owner))
                .Select(m => m.TeamId)
                .ToListAsync();

            managedTeams = await _db.Teams
                .AsNoTracking()
                .Where(t => managedTeamIds.Contains(t.Id))
                .ToListAsync();

            userRequests = await _refereeService.GetUserManageableRequestsAsync(user.Id);
            pitchBookingRequests = await _pitchService.GetUserManageableRequestsAsync(user.Id);
        }

        ViewBag.ManagedTeams = managedTeams;

        // Privacy-Safe Public Referee Directory (NEVER selects ContactInfo)
        var publicReferees = (await _db.Referees
            .AsNoTracking()
            .Where(r => r.IsActive)
            .Select(r => new PublicRefereeCardDto
            {
                Id = r.Id,
                Name = r.Name,
                ExperienceSummary = r.ExperienceSummary,
                SupportedFormats = string.IsNullOrWhiteSpace(r.SupportedFormats) ? "5 người, 7 người" : r.SupportedFormats,
                ServiceNotes = r.ServiceNotes,
                DefaultPriceVND = r.DefaultPriceVND,
                IsAvailable = r.IsAvailable
            })
            .ToListAsync())
            .OrderByDescending(r => r.IsAvailable)
            .ThenBy(r => r.DefaultPriceVND ?? decimal.MaxValue)
            .ThenBy(r => r.Name)
            .ToList();
        var cleanRefTier = string.IsNullOrWhiteSpace(refTier) ? "all" : refTier.Trim().ToLowerInvariant();
        if (cleanRefTier == "youth")
        {
            publicReferees = publicReferees
                .Where(r => (r.DefaultPriceVND.HasValue && r.DefaultPriceVND.Value <= 200_000m)
                    || (r.ExperienceSummary + " " + r.ServiceNotes).Contains("học đường", StringComparison.OrdinalIgnoreCase)
                    || (r.ExperienceSummary + " " + r.ServiceNotes).Contains("sinh viên", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        else if (cleanRefTier == "hanoi")
        {
            publicReferees = publicReferees
                .Where(r => (r.ExperienceSummary + " " + r.ServiceNotes).Contains("hà nội", StringComparison.OrdinalIgnoreCase)
                    || (r.ExperienceSummary + " " + r.ServiceNotes).Contains("cầu giấy", StringComparison.OrdinalIgnoreCase)
                    || (r.ExperienceSummary + " " + r.ServiceNotes).Contains("miền bắc", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        else if (cleanRefTier == "hcm")
        {
            publicReferees = publicReferees
                .Where(r => (r.ExperienceSummary + " " + r.ServiceNotes).Contains("hcm", StringComparison.OrdinalIgnoreCase)
                    || (r.ExperienceSummary + " " + r.ServiceNotes).Contains("sài gòn", StringComparison.OrdinalIgnoreCase)
                    || (r.ExperienceSummary + " " + r.ServiceNotes).Contains("thủ đức", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        ViewBag.SelectedRefTier = cleanRefTier;
        ViewBag.PublicReferees = publicReferees;

        // Pitch Discovery & Pitch Bookings
        var activeVenues = await _pitchService.GetActiveVenuesAsync(search, city, district, format, surface, maxPrice);
        ViewBag.Venues = activeVenues;
        ViewBag.VenueMapItems = activeVenues.Select(v => PitchGeoResolver.ToMapMarker(v)).ToList();
        ViewBag.AvailableCities = await _pitchService.GetAvailableCitiesAsync();
        ViewBag.AvailableDistricts = await _pitchService.GetAvailableDistrictsAsync(city);
        ViewBag.PitchBookingRequests = pitchBookingRequests;

        ViewBag.SelectedSearch = search;
        ViewBag.SelectedCity = city;
        ViewBag.SelectedDistrict = district;
        ViewBag.SelectedFormat = format;
        ViewBag.SelectedSurface = surface;
        ViewBag.SelectedMaxPrice = maxPrice;

        return View(userRequests);
    }

    // ==========================================
    // 2. REFEREE COORDINATION (ĐIỀU PHỐI TRỌNG TÀI)
    // ==========================================

    [HttpGet]
    public async Task<IActionResult> CreateRefereeRequest(Guid? teamId = null, Guid? matchId = null, Guid? refereeId = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var managedTeamIds = await _db.TeamMembers
            .Where(m => m.UserId == user.Id && (m.Role == TeamRole.Manager || m.Role == TeamRole.Owner))
            .Select(m => m.TeamId)
            .ToListAsync();

        var managedTeams = await _db.Teams
            .Where(t => managedTeamIds.Contains(t.Id))
            .ToListAsync();

        if (!managedTeams.Any() && !await _auth.IsPlatformAdminAsync(user.Id))
        {
            TempData["Error"] = "Bạn cần là Đội trưởng hoặc Ban cán sự của ít nhất 1 đội bóng để tạo yêu cầu trọng tài.";
            return RedirectToAction(nameof(Index), new { tab = "referee" });
        }

        ViewBag.ManagedTeams = managedTeams;

        var model = new CreateRefereeRequestViewModel();

        if (teamId.HasValue && managedTeams.Any(t => t.Id == teamId.Value))
        {
            model.TeamId = teamId.Value;
        }
        else if (managedTeams.Any())
        {
            model.TeamId = managedTeams.First().Id;
        }

        // Prefill selected referee from Public Referee Directory (privacy-safe: Name & indicative price only)
        if (refereeId.HasValue)
        {
            var chosenRef = await _db.Referees
                .AsNoTracking()
                .Where(r => r.Id == refereeId.Value && r.IsActive)
                .Select(r => new { r.Name, r.ExperienceSummary, r.DefaultPriceVND })
                .FirstOrDefaultAsync();

            if (chosenRef != null)
            {
                ViewBag.SelectedRefereeName = chosenRef.Name;
                model.PreferredExperience = $"Ưu tiên điều phối đích danh trọng tài: {chosenRef.Name}";
                if (chosenRef.DefaultPriceVND.HasValue)
                    model.BudgetVND = chosenRef.DefaultPriceVND.Value;
            }
        }

        if (matchId.HasValue)
        {
            var match = await _db.Matches
                .Include(m => m.TeamA)
                .Include(m => m.TeamB)
                .FirstOrDefaultAsync(m => m.Id == matchId.Value);

            if (match != null)
            {
                model.MatchId = match.Id;
                model.ServiceDate = match.MatchDateTime.Date;
                model.StartTime = match.MatchDateTime.TimeOfDay;
                model.EndTime = model.StartTime.Add(TimeSpan.FromMinutes(90));
                model.VenueName = match.PitchName ?? string.Empty;
                model.VenueAddress = match.PitchName ?? string.Empty;
                model.MatchFormat = !string.IsNullOrWhiteSpace(match.PitchType) ? match.PitchType : "7 người";

                if (managedTeams.Any(t => t.Id == match.TeamAId))
                {
                    model.TeamId = match.TeamAId;
                }
                else if (match.TeamBId.HasValue && managedTeams.Any(t => t.Id == match.TeamBId.Value))
                {
                    model.TeamId = match.TeamBId.Value;
                }
            }
        }

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateRefereeRequest(CreateRefereeRequestViewModel model)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var managedTeamIds = await _db.TeamMembers
            .Where(m => m.UserId == user.Id && (m.Role == TeamRole.Manager || m.Role == TeamRole.Owner))
            .Select(m => m.TeamId)
            .ToListAsync();

        var managedTeams = await _db.Teams
            .Where(t => managedTeamIds.Contains(t.Id))
            .ToListAsync();

        ViewBag.ManagedTeams = managedTeams;

        if (model.ServiceDate.Date < CompetitionRules.LocalNow.Date)
            ModelState.AddModelError(nameof(model.ServiceDate), "Ngày thi đấu không được ở trong quá khứ.");
        if (model.EndTime <= model.StartTime)
            ModelState.AddModelError(nameof(model.EndTime), "Giờ kết thúc phải muộn hơn giờ bắt đầu.");
        if (model.RefereeCount <= 0)
            ModelState.AddModelError(nameof(model.RefereeCount), "Số lượng trọng tài phải từ 1 người trở lên.");
        if (model.BudgetVND.HasValue && model.BudgetVND.Value < 0)
            ModelState.AddModelError(nameof(model.BudgetVND), "Ngân sách không được âm.");

        if (!ModelState.IsValid)
            return View(model);

        try
        {
            var req = new RefereeRequest
            {
                TeamId = model.TeamId,
                MatchId = model.MatchId,
                ServiceDate = model.ServiceDate.Date,
                StartTime = model.StartTime,
                EndTime = model.EndTime,
                VenueName = model.VenueName.Trim(),
                VenueAddress = model.VenueAddress.Trim(),
                MatchFormat = model.MatchFormat.Trim(),
                RefereeCount = model.RefereeCount,
                PreferredExperience = model.PreferredExperience?.Trim(),
                BudgetVND = model.BudgetVND,
                Notes = model.Notes?.Trim()
            };

            var created = await _refereeService.CreateRequestAsync(req, user.Id);
            TempData["Success"] = "Đã gửi yêu cầu trọng tài thành công! Quản trị viên sẽ sớm kiểm tra và gửi phương án báo giá.";
            return RedirectToAction(nameof(RefereeRequestDetails), new { id = created.Id });
        }
        catch (Exception ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return View(model);
        }
    }

    [HttpGet]
    public async Task<IActionResult> RefereeRequestDetails(Guid id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var isPlatformAdmin = await _auth.IsPlatformAdminAsync(user.Id);
        ViewBag.IsPlatformAdmin = isPlatformAdmin;

        try
        {
            var req = await _refereeService.GetRequestDetailsAsync(id, user.Id, isPlatformAdmin);
            if (req == null) return NotFound();

            var canManage = isPlatformAdmin || await _auth.HasManagerAccessAsync(req.TeamId, user.Id);
            ViewBag.CanManage = canManage;

            return View(req);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelRefereeRequest(Guid id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        try
        {
            var result = await _refereeService.CancelRequestAsync(id, user.Id);
            if (result) TempData["Success"] = "Đã hủy yêu cầu trọng tài thành công.";
            else TempData["Error"] = "Không tìm thấy yêu cầu.";
        }
        catch (Exception ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(RefereeRequestDetails), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcceptProposal(Guid proposalId, Guid requestId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        try
        {
            var result = await _refereeService.AcceptProposalAsync(proposalId, user.Id);
            if (result) TempData["Success"] = "Đã chấp nhận báo giá thành công! Dịch vụ đã được xác nhận. Thông tin liên hệ của trọng tài đã được mở khóa bên dưới.";
            else TempData["Error"] = "Không thể chốt báo giá này.";
        }
        catch (Exception ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(RefereeRequestDetails), new { id = requestId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeclineProposal(Guid proposalId, Guid requestId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        try
        {
            var result = await _refereeService.DeclineProposalAsync(proposalId, user.Id);
            if (result) TempData["Success"] = "Đã từ chối phương án báo giá. Quản trị viên sẽ được thông báo để gửi lại phương án mới.";
            else TempData["Error"] = "Không thể từ chối báo giá này.";
        }
        catch (Exception ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(RefereeRequestDetails), new { id = requestId });
    }

    // ==========================================
    // 3. PITCH DISCOVERY & BOOKING (ĐẶT SÂN BÓNG)
    // ==========================================

    [HttpGet]
    public async Task<IActionResult> NearbyVenuesApi(
        double lat,
        double lng,
        double radiusKm = 15,
        string? format = null,
        string? surface = null,
        decimal? maxPrice = null)
    {
        if (lat is < -90 or > 90 || lng is < -180 or > 180)
            return BadRequest(new { message = "Tọa độ GPS không hợp lệ." });

        double clampedRadius = radiusKm <= 0 ? 5000 : Math.Clamp(radiusKm, 1, 5000);
        var venues = await _pitchService.GetActiveVenuesAsync(null, null, null, format, surface, maxPrice);

        var items = venues
            .Select(v => PitchGeoResolver.ToMapMarker(v, lat, lng))
            .Where(m => !m.DistanceKm.HasValue || m.DistanceKm.Value <= clampedRadius)
            .OrderBy(m => m.DistanceKm ?? double.MaxValue)
            .ToList();

        return Json(new
        {
            originLat = lat,
            originLng = lng,
            radiusKm = clampedRadius,
            total = items.Count,
            venues = items
        });
    }

    [HttpGet]
    public async Task<IActionResult> PitchVenueDetails(Guid id)
    {
        var venue = await _pitchService.GetVenueDetailsAsync(id);
        if (venue == null) return NotFound();

        var user = await _userManager.GetUserAsync(User);
        if (user != null)
        {
            var managedTeamIds = await _db.TeamMembers
                .Where(m => m.UserId == user.Id && (m.Role == TeamRole.Manager || m.Role == TeamRole.Owner))
                .Select(m => m.TeamId)
                .ToListAsync();

            ViewBag.CanBook = managedTeamIds.Any() || await _auth.IsPlatformAdminAsync(user.Id);
        }
        else
        {
            ViewBag.CanBook = false;
        }

        return View(venue);
    }

    [HttpGet]
    public async Task<IActionResult> CreatePitchBookingRequest(
        Guid? venueId = null,
        Guid? matchId = null,
        string? start = null,
        string? end = null,
        DateTime? date = null,
        string? format = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var managedTeamIds = await _db.TeamMembers
            .Where(m => m.UserId == user.Id && (m.Role == TeamRole.Manager || m.Role == TeamRole.Owner))
            .Select(m => m.TeamId)
            .ToListAsync();

        var managedTeams = await _db.Teams
            .Where(t => managedTeamIds.Contains(t.Id))
            .ToListAsync();

        if (!managedTeams.Any() && !await _auth.IsPlatformAdminAsync(user.Id))
        {
            TempData["Error"] = "Bạn cần là Đội trưởng hoặc Ban cán sự của ít nhất 1 đội bóng để đặt sân.";
            return RedirectToAction(nameof(Index), new { tab = "stadium" });
        }

        ViewBag.ManagedTeams = managedTeams;
        ViewBag.ActiveVenues = await _pitchService.GetActiveVenuesAsync();

        var model = new CreatePitchBookingRequestViewModel();

        if (managedTeams.Any())
        {
            model.TeamId = managedTeams.First().Id;
        }

        if (venueId.HasValue)
        {
            model.PitchVenueId = venueId.Value;
        }
        else
        {
            var firstVenue = (ViewBag.ActiveVenues as List<PitchVenue>)?.FirstOrDefault();
            if (firstVenue != null) model.PitchVenueId = firstVenue.Id;
        }

        // Playtomic-style Quick Time-Slot prefill
        if (date.HasValue && date.Value.Date >= CompetitionRules.LocalNow.Date)
        {
            model.ServiceDate = date.Value.Date;
        }
        if (!string.IsNullOrWhiteSpace(start) && TimeSpan.TryParse(start, out var parsedStart))
        {
            model.StartTime = parsedStart;
            model.EndTime = parsedStart.Add(TimeSpan.FromMinutes(90));
        }
        if (!string.IsNullOrWhiteSpace(end) && TimeSpan.TryParse(end, out var parsedEnd) && parsedEnd > model.StartTime)
        {
            model.EndTime = parsedEnd;
        }
        if (!string.IsNullOrWhiteSpace(format))
        {
            model.PitchFormat = format.Trim();
        }

        // Prefill from Match if requested
        if (matchId.HasValue)
        {
            var match = await _db.Matches
                .Include(m => m.TeamA)
                .Include(m => m.TeamB)
                .FirstOrDefaultAsync(m => m.Id == matchId.Value);

            if (match != null)
            {
                model.MatchId = match.Id;
                model.ServiceDate = match.MatchDateTime.Date;
                model.StartTime = match.MatchDateTime.TimeOfDay;
                model.EndTime = model.StartTime.Add(TimeSpan.FromMinutes(90));
                model.PitchFormat = !string.IsNullOrWhiteSpace(match.PitchType) ? match.PitchType : "7 người";

                if (managedTeams.Any(t => t.Id == match.TeamAId))
                {
                    model.TeamId = match.TeamAId;
                }
                else if (match.TeamBId.HasValue && managedTeams.Any(t => t.Id == match.TeamBId.Value))
                {
                    model.TeamId = match.TeamBId.Value;
                }

                // Try to find matching venue by name
                if (!venueId.HasValue && !string.IsNullOrWhiteSpace(match.PitchName))
                {
                    var matchedVenue = await _db.PitchVenues
                        .FirstOrDefaultAsync(v => v.IsActive && v.Name.ToLower().Contains(match.PitchName.ToLower()));
                    if (matchedVenue != null)
                    {
                        model.PitchVenueId = matchedVenue.Id;
                    }
                }
            }
        }

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePitchBookingRequest(CreatePitchBookingRequestViewModel model)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var managedTeamIds = await _db.TeamMembers
            .Where(m => m.UserId == user.Id && (m.Role == TeamRole.Manager || m.Role == TeamRole.Owner))
            .Select(m => m.TeamId)
            .ToListAsync();

        var managedTeams = await _db.Teams
            .Where(t => managedTeamIds.Contains(t.Id))
            .ToListAsync();

        ViewBag.ManagedTeams = managedTeams;
        ViewBag.ActiveVenues = await _pitchService.GetActiveVenuesAsync();

        if (model.ServiceDate.Date < CompetitionRules.LocalNow.Date)
            ModelState.AddModelError(nameof(model.ServiceDate), "Ngày đặt sân không được ở trong quá khứ.");
        if (model.EndTime <= model.StartTime)
            ModelState.AddModelError(nameof(model.EndTime), "Giờ kết thúc phải muộn hơn giờ bắt đầu.");
        if (model.PitchCount <= 0)
            ModelState.AddModelError(nameof(model.PitchCount), "Số lượng sân phải từ 1 sân trở lên.");
        if (model.BudgetVND.HasValue && model.BudgetVND.Value < 0)
            ModelState.AddModelError(nameof(model.BudgetVND), "Ngân sách không được âm.");

        if (!ModelState.IsValid)
            return View(model);

        try
        {
            var req = new PitchBookingRequest
            {
                TeamId = model.TeamId,
                PitchVenueId = model.PitchVenueId,
                MatchId = model.MatchId,
                ServiceDate = model.ServiceDate.Date,
                StartTime = model.StartTime,
                EndTime = model.EndTime,
                PitchFormat = model.PitchFormat.Trim(),
                PitchCount = model.PitchCount,
                BudgetVND = model.BudgetVND,
                Notes = model.Notes?.Trim()
            };

            var created = await _pitchService.CreateBookingRequestAsync(req, user.Id);
            var extras = new List<string>();

            var venue = (model.IncludeReferee || model.AutoCreateAttendanceSession)
                ? await _db.PitchVenues.AsNoTracking().FirstOrDefaultAsync(v => v.Id == model.PitchVenueId)
                : null;

            // Combo 1 chạm: Thuê kèm trọng tài cho trận này
            if (model.IncludeReferee)
            {
                try
                {
                    var refReq = new RefereeRequest
                    {
                        TeamId = model.TeamId,
                        MatchId = model.MatchId,
                        ServiceDate = model.ServiceDate.Date,
                        StartTime = model.StartTime,
                        EndTime = model.EndTime,
                        VenueName = venue?.Name ?? "Sân đặt qua Xball",
                        VenueAddress = venue?.FullAddress ?? venue?.District ?? "Theo địa chỉ cụm sân đã chọn",
                        MatchFormat = model.PitchFormat.Trim(),
                        RefereeCount = 1,
                        Notes = string.IsNullOrWhiteSpace(model.Notes)
                            ? $"[Combo Đặt sân + Trọng tài #{created.Id.ToString()[..8]}]"
                            : $"[Combo Đặt sân + Trọng tài #{created.Id.ToString()[..8]}] {model.Notes.Trim()}"
                    };
                    await _refereeService.CreateRequestAsync(refReq, user.Id);
                    extras.Add("đã gửi kèm yêu cầu trọng tài");
                }
                catch
                {
                    // Không làm hỏng yêu cầu đặt sân chính nếu yêu cầu kèm gặp lỗi phụ
                }
            }

            // Combo 1 chạm: Tự tạo buổi điểm danh trong Đội của tôi
            if (model.AutoCreateAttendanceSession)
            {
                var sessionDt = model.ServiceDate.Date.Add(model.StartTime);
                string venueLabel = venue?.Name ?? "Sân bóng";
                string sessionTitle = $"Ra sân tại {venueLabel} ({model.ServiceDate:dd/MM})";
                if (sessionTitle.Length > 100) sessionTitle = sessionTitle[..100];

                var session = new AttendanceSession
                {
                    TeamId = model.TeamId,
                    Title = sessionTitle,
                    SessionDateTime = sessionDt,
                    ResponseDeadline = sessionDt.AddHours(-2),
                    StatisticalPeriod = model.ServiceDate.ToString("yyyy-MM"),
                    Status = SessionStatus.Draft,
                    PitchName = venueLabel.Length > 150 ? venueLabel[..150] : venueLabel,
                    PitchType = model.PitchFormat.Trim(),
                    MatchId = model.MatchId,
                    Notes = $"Tự động tạo từ Combo Đặt sân #{created.Id.ToString()[..8]}."
                };

                _db.AttendanceSessions.Add(session);
                await _db.SaveChangesAsync();
                extras.Add("đã tạo sẵn lịch điểm danh CLB");
            }

            var extraSuffix = extras.Count > 0 ? $" (Combo: {string.Join(" & ", extras)}!)" : string.Empty;
            TempData["Success"] = $"Đã gửi yêu cầu đặt sân thành công!{extraSuffix} Xball sẽ liên hệ chủ sân để xác nhận tình trạng sân và gửi báo giá cho đội.";
            return RedirectToAction(nameof(PitchBookingRequestDetails), new { id = created.Id });
        }
        catch (Exception ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return View(model);
        }
    }

    [HttpGet]
    public async Task<IActionResult> PitchBookingRequestDetails(Guid id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var isPlatformAdmin = await _auth.IsPlatformAdminAsync(user.Id);
        ViewBag.IsPlatformAdmin = isPlatformAdmin;

        try
        {
            var req = await _pitchService.GetRequestDetailsAsync(id, user.Id, isPlatformAdmin);
            if (req == null) return NotFound();

            var canManage = isPlatformAdmin || await _auth.HasManagerAccessAsync(req.TeamId, user.Id);
            ViewBag.CanManage = canManage;

            return View(req);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelPitchBookingRequest(Guid id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        try
        {
            var result = await _pitchService.CancelBookingRequestAsync(id, user.Id);
            if (result) TempData["Success"] = "Đã hủy yêu cầu đặt sân thành công.";
            else TempData["Error"] = "Không tìm thấy yêu cầu đặt sân.";
        }
        catch (Exception ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(PitchBookingRequestDetails), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AcceptPitchBookingOffer(Guid offerId, Guid requestId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        try
        {
            var result = await _pitchService.AcceptBookingOfferAsync(offerId, user.Id);
            if (result) TempData["Success"] = "Đã chấp nhận báo giá đặt sân thành công! Lịch đặt sân đã được xác nhận (Confirmed).";
            else TempData["Error"] = "Không thể chốt báo giá đặt sân này.";
        }
        catch (Exception ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(PitchBookingRequestDetails), new { id = requestId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeclinePitchBookingOffer(Guid offerId, Guid requestId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        try
        {
            var result = await _pitchService.DeclineBookingOfferAsync(offerId, user.Id);
            if (result) TempData["Success"] = "Đã từ chối phương án đặt sân. Quản trị viên sẽ được thông báo để kiểm tra lại.";
            else TempData["Error"] = "Không thể từ chối báo giá này.";
        }
        catch (Exception ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(PitchBookingRequestDetails), new { id = requestId });
    }
}
