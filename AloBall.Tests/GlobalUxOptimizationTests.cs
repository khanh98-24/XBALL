using System.Security.Claims;
using AloBall.Web.Controllers;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AloBall.Tests;

public class GlobalUxOptimizationTests
{
    private static ApplicationDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"GlobalUxTest_{Guid.NewGuid()}")
            .Options;
        return new ApplicationDbContext(options);
    }

    private static UserManager<ApplicationUser> CreateUserManager(ApplicationDbContext db)
    {
        var store = new UserStore<ApplicationUser>(db);
        return new UserManager<ApplicationUser>(
            store,
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            Array.Empty<IUserValidator<ApplicationUser>>(),
            Array.Empty<IPasswordValidator<ApplicationUser>>(),
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            null!,
            NullLogger<UserManager<ApplicationUser>>.Instance);
    }

    private static void AttachUser(Controller controller, ApplicationUser user)
    {
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id),
                new Claim(ClaimTypes.Name, user.UserName ?? user.Email ?? string.Empty)
            }, "TestAuth"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider());
    }

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    [Fact]
    public async Task Teams_JoinByInviteCode_ClaimsPlayerAndAddsMembership()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);
        var auth = new TeamAuthorizationService(db);

        var newcomer = new ApplicationUser { Id = "u-newcomer", UserName = "new@xball.vn", Email = "new@xball.vn", FullName = "" };
        await userManager.CreateAsync(newcomer);

        var team = new Team { Name = "FC Spond Test", Slug = "fc-spond-test", ActivityArea = "Cầu Giấy" };
        db.Teams.Add(team);
        var unclaimedPlayer = new Player
        {
            TeamId = team.Id,
            FullName = "Nguyễn Văn Minh",
            KitNumber = 10,
            InviteToken = "abc123def456",
            IsActive = true
        };
        db.Players.Add(unclaimedPlayer);
        await db.SaveChangesAsync();

        var controller = new TeamsController(db, userManager, auth);
        AttachUser(controller, newcomer);

        var result = await controller.JoinByInviteCode("https://xball.vn/Teams/Player?token=ABC123DEF456");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(TeamsController.Dashboard), redirect.ActionName);

        var claimed = await db.Players.FirstAsync(p => p.Id == unclaimedPlayer.Id);
        Assert.Equal(newcomer.Id, claimed.LinkedUserId);
        Assert.True(claimed.IsClaimed);
        Assert.True(await db.TeamMembers.AnyAsync(tm => tm.TeamId == team.Id && tm.UserId == newcomer.Id));
    }

    [Fact]
    public async Task LoanMarket_SosQuickFilter_ReliabilityAndWaitlist_WorkEndToEnd()
    {
        using var db = CreateDb();
        var auth = new TeamAuthorizationService(db);
        var service = new LoanMarketService(db, auth);

        var captain = new ApplicationUser { Id = "u-cap", UserName = "cap@xball.vn", FullName = "Đội trưởng A" };
        var ringer = new ApplicationUser { Id = "u-ringer", UserName = "ringer@xball.vn", FullName = "Thủ môn B" };
        var backup = new ApplicationUser { Id = "u-backup", UserName = "backup@xball.vn", FullName = "Dự bị C" };
        db.Users.AddRange(captain, ringer, backup);

        var team = new Team { Name = "FC SOS", Slug = "fc-sos", ActivityArea = "Cầu Giấy", AverageRating = 4.9 };
        db.Teams.Add(team);
        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = captain.Id, Role = TeamRole.Owner });
        db.Players.Add(new Player { TeamId = team.Id, LinkedUserId = ringer.Id, FullName = "Thủ môn B", Position = "GK", IsActive = true });

        var now = CompetitionRules.LocalNow;
        var urgentTime = now.AddHours(2);

        // Historical completed loan for reliability calculation
        db.PlayerLoanListings.Add(new PlayerLoanListing
        {
            ListingType = LoanListingType.PlayerAvailable,
            UserId = ringer.Id,
            Region = "Cầu Giấy",
            PlayDate = now.Date.AddDays(-3),
            TimeSlot = "19:00 - 20:30",
            PositionsNeeded = "GK",
            Status = LoanListingStatus.Completed,
            CompletedAt = DateTime.UtcNow.AddDays(-2)
        });

        // Open SOS listing today (< 6h)
        var sosListing = new PlayerLoanListing
        {
            ListingType = LoanListingType.TeamRecruiting,
            UserId = captain.Id,
            TeamId = team.Id,
            Region = "Cầu Giấy",
            PlayDate = urgentTime.Date,
            TimeSlot = $"{urgentTime:HH:mm} - {urgentTime.AddMinutes(90):HH:mm}",
            PositionsNeeded = "GK",
            FeeType = LoanFeeType.SplitPitch,
            Status = LoanListingStatus.Open
        };

        // Already Matched listing for waitlist test
        var matchedListing = new PlayerLoanListing
        {
            ListingType = LoanListingType.TeamRecruiting,
            UserId = captain.Id,
            TeamId = team.Id,
            Region = "Thanh Xuân",
            PlayDate = now.Date.AddDays(3),
            TimeSlot = "19:30 - 21:00",
            PositionsNeeded = "MID",
            Status = LoanListingStatus.Matched,
            MatchedAt = DateTime.UtcNow
        };

        // Open player listing by ringer
        var playerAvail = new PlayerLoanListing
        {
            ListingType = LoanListingType.PlayerAvailable,
            UserId = ringer.Id,
            Region = "Cầu Giấy",
            PlayDate = now.Date.AddDays(1),
            TimeSlot = "19:00 - 20:30",
            PositionsNeeded = "GK",
            Status = LoanListingStatus.Open
        };

        db.PlayerLoanListings.AddRange(sosListing, matchedListing, playerAvail);
        await db.SaveChangesAsync();

        // 1. Test JoinWaitlist on Matched listing
        var waitlistRes = await service.JoinWaitlistAsync(matchedListing.Id, "MID", backup.Id);
        Assert.True(waitlistRes.Success);
        Assert.NotNull(waitlistRes.Application);

        // 2. Test QuickFilter = urgent returns SOS listing with IsUrgentSos = true
        var vmUrgent = await service.BuildMarketplaceAsync("teams", null, null, null, "all", backup.Id, "https://xball.vn/LoanMarket", "urgent");
        var urgentCard = Assert.Single(vmUrgent.TeamRecruitingListings);
        Assert.Equal(sosListing.Id, urgentCard.Id);
        Assert.True(urgentCard.IsUrgentSos);
        Assert.False(string.IsNullOrWhiteSpace(urgentCard.SosCountdownLabel));

        // 3. Test Reliability computed on player scout profile (Open listing is prioritized first)
        var vmPlayers = await service.BuildMarketplaceAsync("players", null, null, null, "all", captain.Id, "https://xball.vn/LoanMarket", "gk");
        var availCard = vmPlayers.PlayerAvailableListings.First();
        Assert.Equal(playerAvail.Id, availCard.Id);
        Assert.NotNull(availCard.PlayerScout);
        Assert.Equal(1, availCard.PlayerScout!.CompletedLoansCount);
        Assert.Equal(0, availCard.PlayerScout.CancelledLoansCount);
        Assert.Equal(100, availCard.PlayerScout.ReliabilityPct);
    }

    [Fact]
    public async Task Matchmaking_HideHardTackleFilter_AndCompatibilityScore_WorkCorrectly()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);
        var auth = new TeamAuthorizationService(db);
        var mmService = new MatchmakingService(db, auth);

        var user = new ApplicationUser { Id = "u-casual", UserName = "casual@xball.vn", FullName = "Cap Dưỡng Sinh" };
        await userManager.CreateAsync(user);

        var myCasualTeam = new Team { Name = "FC Dưỡng Sinh", Slug = "fc-duong-sinh", ActivityArea = "Cầu Giấy", AverageRating = 4.9 };
        var friendlyHost = new Team { Name = "FC Ban Bật", Slug = "fc-ban-bat", ActivityArea = "Cầu Giấy", AverageRating = 4.8 };
        var roughHost = new Team { Name = "FC Đá Rát", Slug = "fc-da-rat", ActivityArea = "Hoàng Mai", AverageRating = 4.2 };
        db.Teams.AddRange(myCasualTeam, friendlyHost, roughHost);
        db.TeamMembers.Add(new TeamMember { TeamId = myCasualTeam.Id, UserId = user.Id, Role = TeamRole.Owner });

        // Reviews establishing vibes
        db.TeamMatchReviews.AddRange(
            new TeamMatchReview { MatchId = Guid.NewGuid(), ReviewerTeamId = friendlyHost.Id, TargetTeamId = myCasualTeam.Id, RatingStars = 5, Comment = "Đá rất văn minh", PlayStyleVibeTags = PlayStyleCatalog.VibeDaoDuongSinh, IsValid = true },
            new TeamMatchReview { MatchId = Guid.NewGuid(), ReviewerTeamId = myCasualTeam.Id, TargetTeamId = friendlyHost.Id, RatingStars = 5, Comment = "Hợp gu dưỡng sinh", PlayStyleVibeTags = PlayStyleCatalog.VibeDaoDuongSinh, IsValid = true },
            new TeamMatchReview { MatchId = Guid.NewGuid(), ReviewerTeamId = myCasualTeam.Id, TargetTeamId = roughHost.Id, RatingStars = 4, Comment = "Vào bóng hơi rát", PlayStyleVibeTags = PlayStyleCatalog.VibeDaRat, IsValid = true }
        );

        var friendlyPost = new MatchmakingPost
        {
            TeamId = friendlyHost.Id,
            MatchDate = CompetitionRules.LocalNow.Date.AddDays(2),
            StartTime = new TimeSpan(19, 0, 0),
            EndTime = new TimeSpan(20, 30, 0),
            Area = "Cầu Giấy",
            PitchType = "7 người",
            DesiredLevel = "Trung bình - Khá",
            CostSharing = "50-50",
            Status = MatchmakingStatus.Open,
            PostType = MatchmakingPostType.Public
        };
        var roughPost = new MatchmakingPost
        {
            TeamId = roughHost.Id,
            MatchDate = CompetitionRules.LocalNow.Date.AddDays(2),
            StartTime = new TimeSpan(20, 0, 0),
            EndTime = new TimeSpan(21, 30, 0),
            Area = "Hoàng Mai",
            PitchType = "7 người",
            DesiredLevel = "Phủi",
            CostSharing = "Thua trả",
            Status = MatchmakingStatus.Open,
            PostType = MatchmakingPostType.Public
        };
        db.MatchmakingPosts.AddRange(friendlyPost, roughPost);
        await db.SaveChangesAsync();

        var controller = new MatchmakingController(db, userManager, auth, mmService);
        AttachUser(controller, user);

        // 1. Without hideHardTackle: both appear, friendlyPost has much higher compatibility than roughPost
        var allResult = Assert.IsType<ViewResult>(await controller.Index());
        var allPosts = Assert.IsAssignableFrom<IEnumerable<MatchmakingPost>>(allResult.Model).ToList();
        Assert.Equal(2, allPosts.Count);

        var compatMap = Assert.IsType<Dictionary<Guid, int>>(controller.ViewBag.MatchCompatibility);
        Assert.True(compatMap[friendlyPost.Id] >= 90, $"Expected friendly >= 90, got {compatMap[friendlyPost.Id]}");
        Assert.True(compatMap[friendlyPost.Id] > compatMap[roughPost.Id] + 20);

        // 2. With hideHardTackle=true: roughHost (>= 35% đá rát) is excluded
        var filteredResult = Assert.IsType<ViewResult>(await controller.Index(hideHardTackle: true));
        var filteredPosts = Assert.IsAssignableFrom<IEnumerable<MatchmakingPost>>(filteredResult.Model).ToList();
        var onlyPost = Assert.Single(filteredPosts);
        Assert.Equal(friendlyPost.Id, onlyPost.Id);
    }

    [Fact]
    public async Task Contact_DefaultsToStadium_HidesRefereeContactInfo_AndSupportsComboBooking()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);
        var auth = new TeamAuthorizationService(db);
        var refService = new RefereeCoordinationService(db, auth);
        var pitchService = new PitchBookingService(db, auth);

        var captain = new ApplicationUser { Id = "u-book", UserName = "book@xball.vn", FullName = "Đội trưởng Đặt Sân" };
        await userManager.CreateAsync(captain);

        var team = new Team { Name = "FC Playtomic", Slug = "fc-playtomic", ActivityArea = "Cầu Giấy" };
        db.Teams.Add(team);
        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = captain.Id, Role = TeamRole.Owner });

        var venue = new PitchVenue
        {
            Name = "Sân Thành Phát",
            City = "Hà Nội",
            District = "Cầu Giấy",
            FullAddress = "Số 2 Hoàng Minh Giám, Cầu Giấy",
            SupportedFormats = "7 người",
            SurfaceType = "Cỏ nhân tạo",
            IndicativePricePerHour = 600000m,
            TotalPitches = 4,
            IsActive = true
        };
        var referee = new Referee
        {
            Name = "Trọng tài VFF Hùng",
            ContactInfo = "0999-SECRET-888",
            ExperienceSummary = "5 năm bắt giải phủi Hà Nội",
            SupportedFormats = "7 người, 11 người",
            DefaultPriceVND = 350000m,
            IsActive = true,
            IsAvailable = true
        };
        db.PitchVenues.Add(venue);
        db.Referees.Add(referee);
        await db.SaveChangesAsync();

        var controller = new ContactController(db, userManager, auth, refService, pitchService);
        AttachUser(controller, captain);

        // 1. Default tab is stadium, and PublicReferees DTO contains zero ContactInfo
        var indexRes = Assert.IsType<ViewResult>(await controller.Index());
        Assert.Equal("stadium", controller.ViewBag.CurrentTab);
        var publicRefs = Assert.IsType<List<PublicRefereeCardDto>>(controller.ViewBag.PublicReferees);
        var refCard = Assert.Single(publicRefs);
        Assert.Equal("Trọng tài VFF Hùng", refCard.Name);
        Assert.Null(typeof(PublicRefereeCardDto).GetProperty("ContactInfo"));

        // 2. Quick Time-Slot GET prefill works
        var targetDate = CompetitionRules.LocalNow.Date.AddDays(2);
        var getBooking = Assert.IsType<ViewResult>(await controller.CreatePitchBookingRequest(venue.Id, null, "19:00", "20:30", targetDate, "7 người"));
        var getVm = Assert.IsType<CreatePitchBookingRequestViewModel>(getBooking.Model);
        Assert.Equal(venue.Id, getVm.PitchVenueId);
        Assert.Equal(new TimeSpan(19, 0, 0), getVm.StartTime);
        Assert.Equal(new TimeSpan(20, 30, 0), getVm.EndTime);

        // 3. POST Combo: creates PitchBookingRequest + RefereeRequest + AttendanceSession in 1 shot
        getVm.IncludeReferee = true;
        getVm.AutoCreateAttendanceSession = true;
        getVm.Notes = "Cần sân đẹp có đèn";

        var postRes = await controller.CreatePitchBookingRequest(getVm);
        Assert.IsType<RedirectToActionResult>(postRes);

        Assert.Equal(1, await db.PitchBookingRequests.CountAsync());
        Assert.Equal(1, await db.RefereeRequests.CountAsync());
        Assert.Equal(1, await db.AttendanceSessions.CountAsync());
    }

    [Fact]
    public async Task PitchRadar_GeodesicHaversine_AndNearbyVenuesApi_FilterAccuratelyBy5_15_30Km()
    {
        // 1. Verify coordinate extraction from Google Maps URLs
        Assert.True(PitchGeoResolver.TryExtractCoordsFromUrl("https://www.google.com/maps/@21.02045,105.76390,17z", out double lat1, out double lng1));
        Assert.Equal(21.02045, lat1, 5);
        Assert.Equal(105.76390, lng1, 5);

        // 2. Verify scientific Haversine accuracy (Cầu Giấy center -> Thành Phát ~2.1km, -> Đông Anh ~14km)
        double userLat = 21.0245, userLng = 105.8018;
        double distThanhPhat = PitchGeoResolver.ComputeHaversineKm(userLat, userLng, 21.00592, 105.79895);
        Assert.InRange(distThanhPhat, 1.8, 2.5);

        using var db = CreateDb();
        var userManager = CreateUserManager(db);
        var auth = new TeamAuthorizationService(db);
        var refService = new RefereeCoordinationService(db, auth);
        var pitchService = new PitchBookingService(db, auth);

        var user = new ApplicationUser { Id = "u-gps", UserName = "gps@xball.vn", FullName = "GPS User" };
        await userManager.CreateAsync(user);

        // 3 venues at ~2.1km (<=5), ~10.3km (<=15), ~14.0km (<=15), ~22km (<=30), ~1140km (outside 30)
        db.PitchVenues.AddRange(
            new PitchVenue { Name = "Sân bóng Thành Phát", City = "Hà Nội", District = "Cầu Giấy", FullAddress = "Hoàng Minh Giám", ContactPhone = "0901", SupportedFormats = "7 người", SurfaceType = "Cỏ nhân tạo", IsActive = true },
            new PitchVenue { Name = "Sân bóng Long Biên - Cổ Linh", City = "Hà Nội", District = "Long Biên", FullAddress = "Cổ Linh", ContactPhone = "0902", SupportedFormats = "7 người", SurfaceType = "Cỏ nhân tạo", MapLink = "https://www.google.com/maps/@21.02780,105.90120,17z", IsActive = true },
            new PitchVenue { Name = "Sân Sóc Sơn Ngoại Thành", City = "Hà Nội", District = "Sóc Sơn", FullAddress = "Sóc Sơn", ContactPhone = "0903", SupportedFormats = "7 người", SurfaceType = "Cỏ nhân tạo", MapLink = "https://www.google.com/maps/@21.22000,105.84000,17z", IsActive = true },
            new PitchVenue { Name = "Sân bóng Phú Mỹ Hưng - Quận 7", City = "TP.HCM", District = "Quận 7", FullAddress = "Tân Phú", ContactPhone = "0904", SupportedFormats = "7 người", SurfaceType = "Cỏ nhân tạo", IsActive = true }
        );
        await db.SaveChangesAsync();

        var controller = new ContactController(db, userManager, auth, refService, pitchService);
        AttachUser(controller, user);

        // 0 - 5 km: only Thành Phát (~2.1 km)
        var res5 = Assert.IsType<JsonResult>(await controller.NearbyVenuesApi(userLat, userLng, 5));
        using var doc5 = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(res5.Value));
        Assert.Equal(1, doc5.RootElement.GetProperty("total").GetInt32());

        // 0 - 15 km: Thành Phát + Long Biên (~10.3 km)
        var res15 = Assert.IsType<JsonResult>(await controller.NearbyVenuesApi(userLat, userLng, 15));
        using var doc15 = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(res15.Value));
        Assert.Equal(2, doc15.RootElement.GetProperty("total").GetInt32());

        // 0 - 30 km: Thành Phát + Long Biên + Sóc Sơn (~22.1 km), excluding TP.HCM (~1140 km)
        var res30 = Assert.IsType<JsonResult>(await controller.NearbyVenuesApi(userLat, userLng, 30));
        using var doc30 = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(res30.Value));
        Assert.Equal(3, doc30.RootElement.GetProperty("total").GetInt32());
    }
}
