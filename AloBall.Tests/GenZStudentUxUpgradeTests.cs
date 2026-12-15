using System.Net;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Security;
using AloBall.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AloBall.Tests;

public class GenZStudentUxUpgradeTests
{
    [Fact]
    public async Task PublicDiscoveryAndGuestPreviews_HaveZeroDevLeaks_AndOpenBeforeLogin()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();
        using var guest = app.Client(null);

        // 1. /Contact & /Concierge must be browseable by guests (no premature auth redirect!)
        var contactRes = await guest.GetAsync("/Contact");
        Assert.Equal(HttpStatusCode.OK, contactRes.StatusCode);
        var contactHtml = WebUtility.HtmlDecode(await contactRes.Content.ReadAsStringAsync());
        Assert.Contains("Đặt sân 3 chạm", contactHtml);

        var conciergeRes = await guest.GetAsync("/Concierge");
        Assert.Equal(HttpStatusCode.OK, conciergeRes.StatusCode);
        var conciergeHtml = WebUtility.HtmlDecode(await conciergeRes.Content.ReadAsStringAsync());
        Assert.Contains("Xball Free", conciergeHtml);
        Assert.Contains("Club Plus", conciergeHtml);
        Assert.Contains("Club Pro", conciergeHtml);

        // 2. Landing page offers direct solo-player pickup entry
        var landingHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/"));
        Assert.Contains("/LoanMarket", landingHtml);
        Assert.Contains("/Matchmaking", landingHtml);
        Assert.Contains("Tìm kèo đá ké", landingHtml);
        Assert.DoesNotContain("ALOBALL_LEGAL_", landingHtml);

        // 3. Explore surfaces pickup ("đá ké") listings
        var exploreHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/kham-pha"));
        Assert.Contains("Đội đang thiếu người", exploreHtml);
        Assert.DoesNotContain("ALOBALL_LEGAL_", exploreHtml);

        // 4. LoanMarket has clear XB Coin explainer, Vietnamese title, and no "Chân Chân" duplication
        var loanHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/LoanMarket"));
        Assert.Contains("XB Coin là điểm uy tín MIỄN PHÍ", loanHtml);
        Assert.Contains("Chợ Cầu Thủ Đá Ké & Mượn Quân", loanHtml);
        Assert.DoesNotContain("Mercenary Market", loanHtml);
        Assert.DoesNotContain("Chân Chân", loanHtml);

        // 5. Tournaments, PartnerPortal, Leaderboard have zero PHASE 4A/4B or typo leaks
        var tournamentsHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/Tournaments"));
        Assert.DoesNotContain("PHASE 4A", tournamentsHtml);

        var partnerHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/PartnerPortal"));
        Assert.DoesNotContain("PHASE 4B", partnerHtml);

        var leaderboardHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/Leaderboard"));
        Assert.DoesNotContain("ĐIỂM Ảo", leaderboardHtml);
        Assert.Contains("CHỐNG CÀY ĐIỂM ẢO", leaderboardHtml);
    }

    [Fact]
    public void PersonalScheduleConflictDetector_FlagsOverlappingMultiTeamGames_AndIgnoresSafeGaps()
    {
        var day = new DateTime(2026, 12, 10, 0, 0, 0);
        var items = new List<PersonalScheduleItemDto>
        {
            new() { StartAt = day.AddHours(19), SourceType = "Điểm danh CLB", TeamName = "FC Lớp CNTT-K69", Title = "Đá nội bộ" },
            new() { StartAt = day.AddHours(20), SourceType = "Kèo đá ké", TeamName = "FC Cầu Giấy", Title = "Đá tăng cường (MID)" },
            new() { StartAt = day.AddDays(2).AddHours(19), SourceType = "Trận đấu CLB", TeamName = "FC Bạn Cấp 3", Title = "vs Old Boys" }
        };

        int conflicts = PersonalScheduleItemDto.DetectConflicts(items);
        Assert.Equal(2, conflicts);
        Assert.True(items[0].HasConflict);
        Assert.True(items[1].HasConflict);
        Assert.Contains("FC Cầu Giấy", items[0].ConflictNote);
        Assert.Contains("FC Lớp CNTT-K69", items[1].ConflictNote);
        Assert.False(items[2].HasConflict);
        Assert.Null(items[2].ConflictNote);
    }

    [Fact]
    public void ResolveSafeLogoUrl_DropsMissingLocalUploads_PreservesValidExternalAndStatic()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "aloball-logo-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            Assert.Null(AloBall.Web.Services.AloballStarsService.ResolveSafeLogoUrl("/uploads/teams/missing.png", tempRoot));
            Assert.Equal("https://cdn.example.com/logo.png", AloBall.Web.Services.AloballStarsService.ResolveSafeLogoUrl("https://cdn.example.com/logo.png", tempRoot));
            Assert.Equal("/images/default-team.png", AloBall.Web.Services.AloballStarsService.ResolveSafeLogoUrl("/images/default-team.png", tempRoot));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task EmailLoginOtpService_StoresOnlySaltedHash_VerifiesOnce_AndLocksOutAfter5WrongAttempts()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        using var scope = app.Services.CreateScope();
        var otpSvc = scope.ServiceProvider.GetRequiredService<IEmailLoginOtpService>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var email = "sinhvien.k69@example.com";
        var req = await otpSvc.RequestOtpAsync(email, "Nguyễn Minh Hải", "https://xball.vn", "127.0.0.1");
        Assert.True(req.Success);
        Assert.NotNull(req.DevOtpPreview);
        Assert.Equal(6, req.DevOtpPreview!.Length);

        var row = await db.EmailOtpChallenges.OrderByDescending(x => x.CreatedAtUtc).FirstAsync(x => x.NormalizedEmail == email);
        Assert.DoesNotContain(req.DevOtpPreview, row.OtpCodeHash);
        Assert.NotEmpty(row.OtpSalt);

        // Wrong code increments attempt count
        var wrong = await otpSvc.VerifyOtpAsync(email, "000000");
        Assert.False(wrong.Success);

        // Correct code succeeds once
        var ok = await otpSvc.VerifyOtpAsync(email, req.DevOtpPreview);
        Assert.True(ok.Success);
        Assert.Equal(email, ok.NormalizedEmail);
        Assert.Equal("Nguyễn Minh Hải", ok.RequestedFullName);

        // Replay must fail
        var replay = await otpSvc.VerifyOtpAsync(email, req.DevOtpPreview);
        Assert.False(replay.Success);

        // New challenge locks out after 5 bad guesses
        var req2 = await otpSvc.RequestOtpAsync(email, null, "https://xball.vn", "127.0.0.1");
        Assert.True(req2.Success);
        var badCode = req2.DevOtpPreview == "111111" ? "222222" : "111111";
        for (int i = 0; i < EmailLoginOtpService.MaxVerifyAttempts; i++)
        {
            var res = await otpSvc.VerifyOtpAsync(email, badCode);
            Assert.False(res.Success);
        }
        var lockedOut = await otpSvc.VerifyOtpAsync(email, req2.DevOtpPreview!);
        Assert.False(lockedOut.Success);
    }

    [Fact]
    public async Task PasswordlessEmailOtp_EndToEnd_RequiresConsentForNewUser_ThenAutoProvisionsAndSignsIn()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();
        using var guest = app.Client(null);

        var loginHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/Account/Login"));
        Assert.Contains("RequestEmailOtp", loginHtml);
        Assert.Contains("10 giây", loginHtml);

        var otpPageRes = await guest.GetAsync("/Account/OtpLogin");
        Assert.Equal(HttpStatusCode.OK, otpPageRes.StatusCode);

        var newEmail = $"fresh.student.{Guid.NewGuid():N}@aloball.test";
        using var scope = app.Services.CreateScope();
        var otpSvc = scope.ServiceProvider.GetRequiredService<IEmailLoginOtpService>();
        var issued = await otpSvc.RequestOtpAsync(newEmail, "Trần Văn Nam", "https://xball.vn", "10.0.0.1");
        Assert.True(issued.Success);
        var code = issued.DevOtpPreview!;

        // Submitting without acceptTerms must NOT create user or consume OTP
        var otpFormHtml = await guest.GetStringAsync($"/Account/OtpLogin?email={Uri.EscapeDataString(newEmail)}&intent=player");
        var csrf = ExtractCsrfToken(otpFormHtml);
        var noConsentResp = await guest.PostAsync("/Account/VerifyEmailOtp", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf,
            ["email"] = newEmail,
            ["code"] = code,
            ["intent"] = "player",
            ["acceptTerms"] = "false"
        }));
        Assert.Equal(HttpStatusCode.Redirect, noConsentResp.StatusCode);

        using (var checkScope = app.Services.CreateScope())
        {
            var dbCheck = checkScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Null(await dbCheck.Users.FirstOrDefaultAsync(u => u.Email == newEmail));
        }

        // Now submit WITH acceptTerms=true => auto-creates user, records consent, signs in, redirects to /LoanMarket
        var okResp = await guest.PostAsync("/Account/VerifyEmailOtp", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf,
            ["email"] = newEmail,
            ["code"] = code,
            ["intent"] = "player",
            ["acceptTerms"] = "true"
        }));
        Assert.Equal(HttpStatusCode.Redirect, okResp.StatusCode);
        Assert.Contains("/LoanMarket", okResp.Headers.Location?.ToString() ?? string.Empty);

        using (var verifyScope = app.Services.CreateScope())
        {
            var dbVerify = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var created = await dbVerify.Users.FirstOrDefaultAsync(u => u.Email == newEmail);
            Assert.NotNull(created);
            Assert.True(created!.EmailConfirmed);
            Assert.Equal("Trần Văn Nam", created.FullName);
            Assert.True(await dbVerify.UserPolicyConsents.AnyAsync(c => c.UserId == created.Id));
        }
    }

    [Fact]
    public async Task BrandedOtpEmail_AndPersonalCalendarIcs_AndQuickSplitTools_RenderCleanly()
    {
        var email = AloBallEmailTemplateBuilder.BuildEmailOtpLoginEmail(
            "sv@example.com", "Hải K69", "482913", 10, "https://xball.vn");
        Assert.Contains("482913", email.HtmlBody);
        Assert.Contains("482913", email.PlainTextBody);
        Assert.Contains("MÃ XÁC THỰC 6 CHỮ SỐ", email.HtmlBody);

        var items = new List<PersonalScheduleItemDto>
        {
            new() { StartAt = new DateTime(2026, 12, 10, 19, 30, 0), SourceType = "Điểm danh CLB", TeamName = "FC Lớp CNTT", Title = "Đá giao hữu", Location = "Sân Thành Phát" }
        };
        var ics = PersonalScheduleItemDto.BuildIcsCalendar(items);
        Assert.Contains("BEGIN:VCALENDAR", ics);
        Assert.Contains("BEGIN:VEVENT", ics);
        Assert.Contains("TRIGGER:-PT60M", ics);
        Assert.Contains("END:VCALENDAR", ics);

        var zaloSummary = PersonalScheduleItemDto.BuildZaloSummary(items);
        Assert.Contains("FC Lớp CNTT", zaloSummary);
        Assert.Contains("Sân Thành Phát", zaloSummary);

        using var app = new RequirementsWebFactory();
        await app.Seed();
        using (var seedScope = app.Services.CreateScope())
        {
            var dbSeed = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            if (!await dbSeed.PitchVenues.AnyAsync())
            {
                dbSeed.PitchVenues.Add(new PitchVenue
                {
                    Name = "Sân bóng Thành Phát Test",
                    City = "Hà Nội",
                    District = "Cầu Giấy",
                    FullAddress = "Số 2 Hoàng Minh Giám, Cầu Giấy, Hà Nội",
                    SupportedFormats = "7 người",
                    SurfaceType = "Cỏ nhân tạo",
                    IndicativePricePerHour = 600_000m,
                    TotalPitches = 4,
                    IsActive = true
                });
                await dbSeed.SaveChangesAsync();
            }
        }
        using var guest = app.Client(null);

        var contactHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/Contact"));
        Assert.Contains("ab-venue-per-player", contactHtml);
        Assert.Contains("js-open-split-calc", contactHtml);
        Assert.Contains("abQuickSplitModal", contactHtml);
        Assert.Contains("abCommandPaletteModal", contactHtml);
        Assert.DoesNotContain("<b>PRO</b>", contactHtml);

        string ownerId;
        using (var uScope = app.Services.CreateScope())
        {
            var dbUser = uScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            ownerId = (await dbUser.Users.FirstAsync()).Id;
        }
        using var authed = app.Client(ownerId);
        var icsRes = await authed.GetAsync("/Teams/ExportPersonalCalendarIcs");
        Assert.Equal(HttpStatusCode.OK, icsRes.StatusCode);
        Assert.StartsWith("text/calendar", icsRes.Content.Headers.ContentType?.MediaType ?? string.Empty);
        var icsBody = await icsRes.Content.ReadAsStringAsync();
        Assert.Contains("BEGIN:VCALENDAR", icsBody);
    }

    [Fact]
    public async Task RefreshExpiredDemoListings_OnlyRollsDemoShowcaseItems_PreservesRealUserPosts()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var pastDate = CompetitionRules.LocalNow.Date.AddDays(-12);

        var demoTeam = await db.Teams.FirstOrDefaultAsync(t => t.Slug == "klb-fc");
        if (demoTeam == null)
        {
            demoTeam = new Team
            {
                Name = "KLB FC",
                Slug = "klb-fc",
                ActivityArea = "Cầu Giấy, Hà Nội",
                IsPublic = true
            };
            db.Teams.Add(demoTeam);
        }
        var realTeam = new Team
        {
            Name = "FC Sinh Viên Real",
            Slug = "fc-sv-real-" + Guid.NewGuid().ToString("N")[..6],
            ActivityArea = "Cầu Giấy",
            IsPublic = true
        };
        db.Teams.Add(realTeam);
        await db.SaveChangesAsync();

        var demoPost = new MatchmakingPost
        {
            TeamId = demoTeam.Id,
            MatchDate = pastDate,
            StartTime = new TimeSpan(19, 30, 0),
            EndTime = new TimeSpan(21, 0, 0),
            Area = "Cầu Giấy",
            PitchType = "7 người",
            DesiredLevel = "Trung bình",
            CostSharing = "50-50",
            Status = MatchmakingStatus.Open
        };
        var realPost = new MatchmakingPost
        {
            TeamId = realTeam.Id,
            MatchDate = pastDate,
            StartTime = new TimeSpan(19, 30, 0),
            EndTime = new TimeSpan(21, 0, 0),
            Area = "Cầu Giấy",
            PitchType = "7 người",
            DesiredLevel = "Trung bình",
            CostSharing = "50-50",
            Status = MatchmakingStatus.Open
        };
        db.MatchmakingPosts.AddRange(demoPost, realPost);
        await db.SaveChangesAsync();

        int rolled = await DbInitializer.RefreshExpiredDemoListingsAsync(db);
        Assert.True(rolled >= 1);

        var reloadedDemo = await db.MatchmakingPosts.AsNoTracking().FirstAsync(p => p.Id == demoPost.Id);
        var reloadedReal = await db.MatchmakingPosts.AsNoTracking().FirstAsync(p => p.Id == realPost.Id);

        Assert.True(reloadedDemo.MatchDate.Date >= CompetitionRules.LocalNow.Date);
        Assert.Equal(pastDate, reloadedReal.MatchDate.Date);
    }

    [Fact]
    public async Task VietnameseFonts_SelfHostedLeaflet_AndNationwide63ProvinceCatalog_WorkCleanly()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();
        using var guest = app.Client(null);

        // 1. Vietnamese sports typography: Barlow Condensed + Be Vietnam Pro + JetBrains Mono
        var contactHtml = await guest.GetStringAsync("/Contact");
        Assert.Contains("Barlow+Condensed", contactHtml);
        Assert.Contains("Be+Vietnam+Pro", contactHtml);
        Assert.Contains("JetBrains+Mono", contactHtml);

        // 2. Self-hosted Leaflet + MarkerCluster (ZERO flaky unpkg.com CDN!) + clean single-bar map chrome
        Assert.Contains("/lib/leaflet/leaflet.js", contactHtml);
        Assert.Contains("/lib/leaflet/leaflet.markercluster.js", contactHtml);
        Assert.DoesNotContain("unpkg.com/leaflet", contactHtml);
        Assert.Contains("radarProvinceSelect", contactHtml);
        Assert.Contains("radarLayerSelect", contactHtml);
        Assert.DoesNotContain("btnMapFullscreenFloat", contactHtml);

        // 3. Nationwide 63-province built-in Vietnam pitch catalog JSON
        var jsonRes = await guest.GetAsync("/data/vietnam-pitches.json");
        Assert.Equal(HttpStatusCode.OK, jsonRes.StatusCode);
        var jsonText = await jsonRes.Content.ReadAsStringAsync();
        using var doc = System.Text.Json.JsonDocument.Parse(jsonText);
        var provinces = doc.RootElement.GetProperty("provinces");
        var pitches = doc.RootElement.GetProperty("pitches");
        Assert.Equal(63, provinces.GetArrayLength());
        Assert.True(pitches.GetArrayLength() >= 300, $"Expected >=300 built-in Vietnam pitches, got {pitches.GetArrayLength()}");

        // 4. Server-side Pitch Radar API bounds validation (out-of-Vietnam returns safe empty JSON)
        var outOfVn = await guest.GetAsync("/api/pitches/nearby?lat=0&lng=0&radiusKm=10");
        Assert.Equal(HttpStatusCode.OK, outOfVn.StatusCode);
        var outBody = await outOfVn.Content.ReadAsStringAsync();
        Assert.Contains("out-of-vietnam", outBody);

        var emptyGeo = await guest.GetAsync("/api/pitches/geocode?q=a");
        Assert.Equal(HttpStatusCode.OK, emptyGeo.StatusCode);
        Assert.Equal("[]", (await emptyGeo.Content.ReadAsStringAsync()).Trim());

        var badTileStyle = await guest.GetAsync("/api/pitches/tile/evil/10/10/10.png");
        Assert.Equal(HttpStatusCode.BadRequest, badTileStyle.StatusCode);
        var badTileZoom = await guest.GetAsync("/api/pitches/tile/roadmap/25/10/10.png");
        Assert.Equal(HttpStatusCode.BadRequest, badTileZoom.StatusCode);
    }

    [Fact]
    public async Task HighSchooler10PersonaUpgrades_WorkEndToEnd()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();
        using var guest = app.Client(null);

        // 1. /Home/Explore redirects cleanly to /kham-pha (zero 404) & sequential numbering 01-04
        var legacyRes = await guest.GetAsync("/Home/Explore");
        Assert.Equal(HttpStatusCode.Redirect, legacyRes.StatusCode);
        Assert.Equal("/kham-pha", legacyRes.Headers.Location?.ToString());

        var exploreHtml = await guest.GetStringAsync("/kham-pha");
        Assert.Contains(">01<", exploreHtml);
        Assert.Contains(">02<", exploreHtml);
        Assert.Contains(">03<", exploreHtml);
        Assert.Contains(">04<", exploreHtml);
        Assert.DoesNotContain(">00<", exploreHtml);

        // 2. Inclusive Matchmaking quick filters: afternoon, school, women
        var mmSchool = await guest.GetStringAsync("/Matchmaking?quick=school");
        Assert.Contains("Chiều tan học", mmSchool);
        Assert.Contains("Học đường (U18/SV)", mmSchool);
        Assert.Contains("Bóng đá nữ", mmSchool);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/Matchmaking?quick=women")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/Matchmaking?quick=afternoon")).StatusCode);

        // 3. LoanMarket newcomer zero-escrow quick filter & XB Coin clarity
        var loanHtml = await guest.GetStringAsync("/LoanMarket?quickFilter=nocoin");
        Assert.Contains("Tân binh (0 cọc)", loanHtml);

        // 4. Tournaments guest-visible bracket preview
        var trHtml = await guest.GetStringAsync("/Tournaments");
        Assert.Contains("trBracketDemoBox", trHtml);
        Assert.Contains("Xem mẫu nhánh đấu", trHtml);

        // 5. Leaderboard Miniface player tab & 9:16 Story PNG exporter
        var lbPlayers = await guest.GetStringAsync("/Leaderboard?tab=players");
        Assert.Contains("BXH Cầu Thủ &amp; Thẻ Miniface", lbPlayers);
        Assert.Contains("js-export-story-card", lbPlayers);
        Assert.Contains("Tải Story 9:16", lbPlayers);

        // 6. Referee budget/city filter & Contact community pitch contribution API
        var refHtml = await guest.GetStringAsync("/Contact?tab=referee&refTier=youth");
        Assert.Contains("Học đường / Giá mềm", refHtml);

        var badContrib = await guest.PostAsync("/api/pitches/contribute",
            new StringContent("{\"pitchName\":\"\"}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, badContrib.StatusCode);

        var okContrib = await guest.PostAsync("/api/pitches/contribute",
            new StringContent("{\"pitchName\":\"Sân bóng Trường Thi\",\"province\":\"Nghệ An\",\"studentHourlyPriceVnd\":250000,\"hasBrightLighting\":true,\"hasWomenLockerRoom\":true}",
                System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, okContrib.StatusCode);
        var okContribBody = await okContrib.Content.ReadAsStringAsync();
        Assert.Contains("\"success\":true", okContribBody);

        // 7. Expanded 63-province nationwide pitch catalog (>= 400 pitches)
        var jsonText = await guest.GetStringAsync("/data/vietnam-pitches.json");
        using var doc = System.Text.Json.JsonDocument.Parse(jsonText);
        Assert.Equal(63, doc.RootElement.GetProperty("provinces").GetArrayLength());
        Assert.True(doc.RootElement.GetProperty("pitches").GetArrayLength() >= 400);
    }

    [Fact]
    public async Task OfficeWorker10PersonaUpgrades_CoexistCleanlyWithStudentUpgrades()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();
        using var guest = app.Client(null);

        // 1. Test artifact filter hides "Manchester United" as well as student-flagged test names
        Assert.True(AloBall.Web.Controllers.HomeController.IsLikelyTestArtifactName("Manchester United"));
        Assert.True(AloBall.Web.Controllers.HomeController.IsLikelyTestArtifactName("Đọi bóng test"));
        Assert.False(AloBall.Web.Controllers.HomeController.IsLikelyTestArtifactName("FC Bách Khoa 2012"));

        // 2. Landing page top nav exposes direct /kham-pha link while preserving student/solo links
        var landingHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/"));
        Assert.Contains("href=\"/kham-pha\">Khám phá</a>", landingHtml);
        Assert.Contains("/LoanMarket", landingHtml);

        // 3. Matchmaking preserves ALL 3 THPT chips AND adds Evening + Office Fair-play chips
        var mmEvening = WebUtility.HtmlDecode(await guest.GetStringAsync("/Matchmaking?quick=evening"));
        Assert.Contains("Chiều tan học", mmEvening);
        Assert.Contains("Học đường (U18/SV)", mmEvening);
        Assert.Contains("Bóng đá nữ", mmEvening);
        Assert.Contains("Sau giờ làm (18h30–22h)", mmEvening);
        Assert.Contains("Văn phòng · Fair-play", mmEvening);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync("/Matchmaking?quick=office")).StatusCode);

        // 4. Concierge renders guest quick budget estimator (zero login wall) alongside Free / Plus / Pro
        var cgHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/Concierge"));
        Assert.Contains("cgGuestEstimator", cgHtml);
        Assert.Contains("Hoàn cọc 100% trước 12h", cgHtml);
        Assert.Contains("Xball Free", cgHtml);
        Assert.Contains("Club Pro", cgHtml);

        // 5. Quick VietQR modal preserves student 35k preset AND includes office 65k preset
        var exploreHtml = WebUtility.HtmlDecode(await guest.GetStringAsync("/kham-pha"));
        Assert.Contains("Học sinh · Sân 5 (35k)", exploreHtml);
        Assert.Contains("Văn phòng · Sân 7 (65k)", exploreHtml);

        // 6. Leaderboard keeps Miniface players tab AND drops duplicate star character inside .lb-star-pill
        var lbClubs = WebUtility.HtmlDecode(await guest.GetStringAsync("/Leaderboard?tab=clubs&preview=true"));
        Assert.DoesNotMatch(@"lb-star-pill""[^>]*><i class=""bi bi-star-fill""></i>[^<]*★", lbClubs);
        Assert.Contains("text-nowrap", lbClubs);

        // 7. Full-site QA debug regression checks: test player filter, empty-src QR img fixed, referee badge flex-shrink-0, map JS delegation
        Assert.True(AloBall.Web.Controllers.HomeController.IsLikelyTestArtifactName("Test Trùng Số Áo"));
        Assert.DoesNotContain("id=\"abSplitQrImg\" src=\"\"", exploreHtml);
        var mapJs = await guest.GetStringAsync("/js/pitch-radar-map.js");
        Assert.Contains("closest('.js-contribute-pitch')", mapJs);
        Assert.DoesNotContain("window.abShowToast", mapJs);
    }

    private static string ExtractCsrfToken(string html)
    {
        var m = System.Text.RegularExpressions.Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""");
        Assert.True(m.Success, "Missing __RequestVerificationToken in HTML.");
        return m.Groups[1].Value;
    }
}
