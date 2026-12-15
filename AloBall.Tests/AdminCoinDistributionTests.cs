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

public class AdminCoinDistributionTests
{
    private static ApplicationDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"AdminCoinTest_{Guid.NewGuid()}")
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

    private static AdminController CreateController(
        ApplicationDbContext db,
        UserManager<ApplicationUser> userManager,
        ApplicationUser actingUser)
    {
        var auth = new TeamAuthorizationService(db);
        var controller = new AdminController(db, userManager, auth, null!, null!, null!);

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, actingUser.Id),
                new Claim(ClaimTypes.Name, actingUser.UserName ?? actingUser.Email ?? string.Empty)
            }, "TestAuth"))
        };

        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider());
        return controller;
    }

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    [Fact]
    public async Task DistributeCoin_ByPlatformAdmin_GrantsCoinToCaptainAndUpdatesBalanceWithoutDistortingMonthlyFireLeaderboard()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);

        var admin = new ApplicationUser
        {
            Id = "admin_" + Guid.NewGuid(),
            UserName = "admin@xball.vn",
            NormalizedUserName = "ADMIN@xball.vn",
            Email = "admin@xball.vn",
            NormalizedEmail = "ADMIN@xball.vn",
            FullName = "Platform Admin"
        };
        var captain = new ApplicationUser
        {
            Id = "cap_" + Guid.NewGuid(),
            UserName = "captain@xball.vn",
            NormalizedUserName = "CAPTAIN@xball.vn",
            Email = "captain@xball.vn",
            NormalizedEmail = "CAPTAIN@xball.vn",
            FullName = "Đội trưởng Hoàng Anh"
        };
        db.Users.AddRange(admin, captain);

        var team = new Team
        {
            Id = Guid.NewGuid(),
            Name = "FC Đại Bàng",
            Slug = "fc-dai-bang-" + Guid.NewGuid().ToString("N")[..6],
            ActivityArea = "Cầu Giấy",
            IsPublic = true
        };
        db.Teams.Add(team);
        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = captain.Id, Role = TeamRole.Owner });
        await db.SaveChangesAsync();

        var controller = CreateController(db, userManager, admin);

        // Captain has no linked Player yet -> DistributeCoin must auto-link a Player and record AdminGrant entry
        var result = await controller.DistributeCoin(team.Id, captain.Id, 250, "Thưởng đội trưởng tích cực");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("CoinDistribution", redirect.ActionName);
        Assert.NotNull(controller.TempData["Success"]);

        var loanService = new LoanMarketService(db, new TeamAuthorizationService(db));
        var availableCoin = await loanService.GetUserAvailableAbCoinAsync(captain.Id);
        Assert.Equal(250, availableCoin);

        var journal = await db.PlayerAbJournalEntries.SingleAsync(e => e.SourceDomain == AbSourceDomain.AdminGrant);
        Assert.Equal(250, journal.Points);
        Assert.Contains("Thưởng đội trưởng tích cực", journal.AdjustmentReason);

        // Monthly Giữ Lửa leaderboard must NOT count AdminGrant coins as on-pitch competition points
        var fireService = new FireKeepingService(db);
        var period = CompetitionRules.LocalNow.ToString("yyyy-MM");
        var leaderboard = await fireService.GetMonthlyLeaderboardAsync(team.Id, period);
        var capEntry = Assert.Single(leaderboard.Entries);
        Assert.Equal(0, capEntry.TotalAb);
    }

    [Fact]
    public async Task CoinDistribution_ByNonAdminUser_ReturnsForbid()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);

        var regularUser = new ApplicationUser
        {
            Id = "user_" + Guid.NewGuid(),
            UserName = "player@xball.vn",
            NormalizedUserName = "PLAYER@xball.vn",
            Email = "player@xball.vn",
            NormalizedEmail = "PLAYER@xball.vn",
            FullName = "Cầu thủ thường"
        };
        db.Users.Add(regularUser);
        await db.SaveChangesAsync();

        var controller = CreateController(db, userManager, regularUser);

        var getResult = await controller.CoinDistribution();
        Assert.IsType<ForbidResult>(getResult);

        var postResult = await controller.DistributeCoin(Guid.NewGuid(), regularUser.Id, 100, "Hack");
        Assert.IsType<ForbidResult>(postResult);

        var bulkResult = await controller.DistributeCoinBulk(100, "Hack bulk");
        Assert.IsType<ForbidResult>(bulkResult);
    }

    [Fact]
    public async Task BuildMarketplace_PopulatesCurrentUserId_SoCaptainCanBorrowAvailablePlayer()
    {
        using var db = CreateDb();
        var captain = new ApplicationUser { Id = "cap_" + Guid.NewGuid(), UserName = "cap@xball.vn", FullName = "Đội trưởng A" };
        var ringer = new ApplicationUser { Id = "ringer_" + Guid.NewGuid(), UserName = "ringer@xball.vn", FullName = "Ngoại binh B" };
        db.Users.AddRange(captain, ringer);

        var team = new Team { Id = Guid.NewGuid(), Name = "FC Cầu Giấy", Slug = "fc-cau-giay-" + Guid.NewGuid().ToString("N")[..6], IsPublic = true };
        db.Teams.Add(team);
        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = captain.Id, Role = TeamRole.Owner });
        db.PlayerLoanListings.Add(new PlayerLoanListing
        {
            ListingType = LoanListingType.PlayerAvailable,
            UserId = ringer.Id,
            Region = "Cầu Giấy",
            PlayDate = DateTime.Today.AddDays(1),
            TimeSlot = "19:00 - 20:30",
            PositionsNeeded = "MID,FWD",
            FeeType = LoanFeeType.SplitPitch,
            EscrowAbCoin = 0,
            Status = LoanListingStatus.Open
        });
        await db.SaveChangesAsync();

        var loanService = new LoanMarketService(db, new TeamAuthorizationService(db));
        var vm = await loanService.BuildMarketplaceAsync("players", null, null, null, "all", captain.Id, "https://xball.vn/LoanMarket");

        Assert.Equal(captain.Id, vm.CurrentUserId);
        Assert.Single(vm.ManagedTeams);
        var listing = Assert.Single(vm.PlayerAvailableListings);
        Assert.NotEqual(vm.CurrentUserId, listing.UserId);

        var recruit = await loanService.DirectRecruitAvailablePlayerAsync(listing.Id, team.Id, null, "FWD", captain.Id);
        Assert.True(recruit.Success);
        Assert.Equal(LoanListingStatus.Matched, recruit.Listing!.Status);
    }
}
