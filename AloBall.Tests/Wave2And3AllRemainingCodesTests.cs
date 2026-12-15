using System.Net;
using System.Text.RegularExpressions;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AloBall.Tests;

public class Wave2And3AllRemainingCodesTests
{
    private static async Task<string> GetTokenAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        var match = Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""");
        Assert.True(match.Success, $"Antiforgery token not found at {url}");
        return match.Groups[1].Value;
    }

    [Fact]
    public async Task AB04_RegisterWithPassword_RejectsUncheckedTerms_AndSucceedsWhenChecked()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();
        using var guest = app.Client(null);

        // Kiểm tra HTML không còn data-val-range lỗi trên checkbox AcceptTerms
        var regPage = await guest.GetStringAsync("/Account/Register");
        Assert.DoesNotContain("data-val-range-min=\"True\"", regPage);

        var tok1 = await GetTokenAsync(guest, "/Account/Register");
        var uncheckedResp = await guest.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = tok1,
            ["FullName"] = "QA AB04 Unchecked",
            ["Email"] = "qa.ab04.unchecked@test.local",
            ["Password"] = "StrongPass@123",
            ["ConfirmPassword"] = "StrongPass@123",
            ["AcceptTerms"] = "false"
        }));
        Assert.Equal(HttpStatusCode.OK, uncheckedResp.StatusCode);
        var uncheckedHtml = WebUtility.HtmlDecode(await uncheckedResp.Content.ReadAsStringAsync());
        Assert.Contains("Bạn cần đồng ý Điều khoản", uncheckedHtml);

        var tok2 = await GetTokenAsync(guest, "/Account/Register");
        var checkedResp = await guest.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = tok2,
            ["FullName"] = "QA AB04 Valid",
            ["Email"] = "qa.ab04.valid@test.local",
            ["Password"] = "StrongPass@123",
            ["ConfirmPassword"] = "StrongPass@123",
            ["AcceptTerms"] = "true"
        }));
        Assert.Equal(HttpStatusCode.Redirect, checkedResp.StatusCode);

        await app.WithDb(async db =>
        {
            var created = await db.Users.FirstOrDefaultAsync(u => u.Email == "qa.ab04.valid@test.local");
            Assert.NotNull(created);
        });
    }

    [Fact]
    public async Task AB05_And_AB14_LoanMarket_DeepLinkPreservesListingId_AndTabSwitchPreservesZeroDepositFilter()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        Guid openListingId = Guid.NewGuid();
        await app.WithDb(async db =>
        {
            db.PlayerLoanListings.Add(new PlayerLoanListing
            {
                Id = openListingId,
                ListingType = LoanListingType.TeamRecruiting,
                TeamId = app.TeamA,
                Region = "Cầu Giấy, Hà Nội",
                PitchName = "Sân QA AB05",
                PlayDate = CompetitionRules.LocalNow.Date.AddDays(1),
                TimeSlot = "19:00 - 20:30",
                PositionsNeeded = "GK",
                FeeType = LoanFeeType.SplitPitch,
                EscrowAbCoin = 0,
                Status = LoanListingStatus.Open
            });
            await db.SaveChangesAsync();
        });

        using var guest = app.Client(null);

        // AB-05: Zalo share link chứa listingId, và nút Ứng tuyển giữ listingId qua OTP/Login
        var marketHtml = WebUtility.HtmlDecode(await guest.GetStringAsync($"/LoanMarket?tab=teams&listingId={openListingId}"));
        Assert.Contains($"listingId={openListingId}", marketHtml);

        // AB-05: Kèo không tồn tại / hết hạn hiện thông báo rõ ràng
        var missingHtml = WebUtility.HtmlDecode(await guest.GetStringAsync($"/LoanMarket?tab=teams&listingId={Guid.NewGuid()}"));
        Assert.Contains("focusedListingNotice", missingHtml);
        Assert.Contains("đã hết hạn", missingHtml);

        // AB-14: Đổi tab giữ nguyên quickFilter=nocoin
        var nocoinHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/LoanMarket?tab=teams&quickFilter=nocoin"));
        Assert.Contains("tab=players", nocoinHtml);
        Assert.Contains("quickFilter=nocoin", nocoinHtml);
    }

    [Fact]
    public async Task AB06_SosFromAttendance_OpensWithContextForUpcoming_AndDisablesForPast()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        Guid upcomingSessionId = Guid.NewGuid();
        Guid pastSessionId = Guid.NewGuid();

        await app.WithDb(async db =>
        {
            db.AttendanceSessions.AddRange(
                new AttendanceSession
                {
                    Id = upcomingSessionId,
                    TeamId = app.TeamA,
                    Title = "Buổi SOS còn hạn",
                    PitchName = "Sân Mỹ Đình QA",
                    PitchType = "7 người",
                    SessionDateTime = CompetitionRules.LocalNow.AddDays(2),
                    ResponseDeadline = CompetitionRules.LocalNow.AddDays(1),
                    StatisticalPeriod = CompetitionRules.LocalNow.ToString("yyyy-MM"),
                    Status = SessionStatus.Draft
                },
                new AttendanceSession
                {
                    Id = pastSessionId,
                    TeamId = app.TeamA,
                    Title = "Buổi SOS đã qua",
                    PitchName = "Sân Cũ QA",
                    PitchType = "5 người",
                    SessionDateTime = CompetitionRules.LocalNow.AddDays(-2),
                    ResponseDeadline = CompetitionRules.LocalNow.AddDays(-3),
                    StatisticalPeriod = CompetitionRules.LocalNow.ToString("yyyy-MM"),
                    Status = SessionStatus.Draft
                });
            await db.SaveChangesAsync();
        });

        using var captain = app.Client();

        // Buổi còn hạn -> link SOS có openRecruit=true & đúng sân/ngày
        var upcomingHtml = WebUtility.HtmlDecode(await captain.GetStringAsync($"/Attendance/Detail/{upcomingSessionId}"));
        Assert.Contains("openRecruit=true", upcomingHtml);
        Assert.Contains("S%C3%A2n%20M%E1%BB%B9%20%C4%90%C3%ACnh%20QA", upcomingHtml);

        // Buổi đã qua -> không còn nút gọi SOS hoạt động, hiện nhãn đã đóng
        var pastHtml = WebUtility.HtmlDecode(await captain.GetStringAsync($"/Attendance/Detail/{pastSessionId}"));
        Assert.Contains("sosExpiredBadge", pastHtml);
        Assert.DoesNotContain("openRecruit=true", pastHtml);
    }

    [Fact]
    public async Task AB09_AB12_AB13_AB16_AB17_FiltersRematchTimeslotsAndAccentInsensitiveSearch()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        Guid venueHcmId = Guid.NewGuid();
        Guid venueHnId = Guid.NewGuid();
        await app.WithDb(async db =>
        {
            db.PitchVenues.AddRange(
                new PitchVenue
                {
                    Id = venueHcmId,
                    Name = "Sân Phú Mỹ Hưng QA",
                    City = "TP.HCM",
                    District = "Quận 7",
                    FullAddress = "Nguyễn Văn Linh, Quận 7, TP.HCM",
                    SupportedFormats = "5, 7",
                    SurfaceType = "Cỏ nhân tạo",
                    IndicativePricePerHour = 550000m,
                    IsActive = true
                },
                new PitchVenue
                {
                    Id = venueHnId,
                    Name = "Sân Cầu Giấy Hà Nội QA",
                    City = "Hà Nội",
                    District = "Cầu Giấy",
                    FullAddress = "Trần Thái Tông, Cầu Giấy, Hà Nội",
                    SupportedFormats = "7",
                    SurfaceType = "Cỏ nhân tạo",
                    IndicativePricePerHour = 500000m,
                    IsActive = true
                });
            await db.SaveChangesAsync();
        });

        using var guest = app.Client(null);

        // AB-09: Matchmaking giữ area=Cầu Giấy trên chip Dưỡng sinh
        var mmHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/Matchmaking?area=C%E1%BA%A7u%20Gi%E1%BA%A5y"));
        Assert.Contains("quick=casual", mmHtml);
        Assert.Contains("area=C%E1%BA%A7u%20Gi%E1%BA%A5y", mmHtml);

        // AB-13: Mời tái đấu từ H2H giữ rivalTeamId & rivalTeamName trên Matchmaking
        var rematchHtml = WebUtility.HtmlDecode(await guest.GetStringAsync($"/Matchmaking?rivalTeamId={app.TeamB}&rivalTeamName=TeamB"));
        Assert.Contains("rematchContextBanner", rematchHtml);

        // AB-16: Lọc TP.HCM -> chip Giá <= 600k/h giữ nguyên city=TP.HCM và không trả sân Hà Nội
        var hcmHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/Contact?tab=stadium&city=TP.HCM"));
        Assert.Contains("maxPrice=600000", hcmHtml);
        Assert.Contains("city=TP.HCM", hcmHtml);

        var hcmUnder600Html = WebUtility.HtmlDecode(await guest.GetStringAsync("/Contact?tab=stadium&city=TP.HCM&maxPrice=600000"));
        Assert.Contains("Sân Phú Mỹ Hưng QA", hcmUnder600Html);
        Assert.DoesNotContain("Sân Cầu Giấy Hà Nội QA", hcmUnder600Html);

        // AB-17: Tìm không dấu "Phu My Hung" trả về cùng sân "Sân Phú Mỹ Hưng QA"
        var noAccentHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/Contact?tab=stadium&search=Phu+My+Hung"));
        Assert.Contains("Sân Phú Mỹ Hưng QA", noAccentHtml);

        // AB-12: Hai khung giờ khác nhau (17:30-19:00 vs 20:30-22:00) mang đúng start/end qua bước đăng nhập
        Assert.Contains($"venueId={venueHcmId}", hcmHtml);
        Assert.Contains("start=17%3A30", hcmHtml);
        Assert.Contains("start=20%3A30", hcmHtml);
    }
}
