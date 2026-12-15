using System.IO.Compression;
using System.Net;
using System.Security.Claims;
using System.Text;
using AloBall.Web.Controllers;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AloBall.Tests;

public class CoreSecurityHardeningTests
{
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class TestTempDataProvider : Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
    {
        private readonly Dictionary<string, object> _store = new();
        public IDictionary<string, object> LoadTempData(HttpContext context) => _store;
        public void SaveTempData(HttpContext context, IDictionary<string, object> values)
        {
            _store.Clear();
            foreach (var kv in values) _store[kv.Key] = kv.Value;
        }
    }

    private static ApplicationDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"SecTest_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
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

    private static void SetUser(Controller controller, ApplicationUser? user)
    {
        var claims = new List<Claim>();
        if (user != null)
        {
            claims.Add(new Claim(ClaimTypes.NameIdentifier, user.Id));
            claims.Add(new Claim(ClaimTypes.Name, user.UserName ?? user.Email ?? "user"));
        }
        var principal = new ClaimsPrincipal(user != null ? new ClaimsIdentity(claims, "TestAuth") : new ClaimsIdentity());
        var httpContext = new DefaultHttpContext { User = principal };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(httpContext, new TestTempDataProvider());
    }

    // -------------------------------------------------------------------------
    // 1. ClaimProfile InviteToken Bypass Prevention (CRITICAL CWE-287 / CWE-863)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task ClaimProfile_OutsiderWithoutToken_IsBlocked_AndValidTokenSucceeds()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);
        var auth = new TeamAuthorizationService(db);

        var stranger = new ApplicationUser { Id = "u-stranger", UserName = "stranger@test.vn", Email = "stranger@test.vn", FullName = "Người Lạ" };
        var realPlayerUser = new ApplicationUser { Id = "u-real", UserName = "real@test.vn", Email = "real@test.vn", FullName = "Cầu Thủ Thật" };
        db.Users.AddRange(stranger, realPlayerUser);

        var team = new Team { Id = Guid.NewGuid(), Name = "FC Bảo Mật", Slug = "fc-bao-mat" };
        db.Teams.Add(team);

        var playerWithToken = new Player
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            FullName = "Nguyễn Văn Tùng",
            InviteToken = "SECRET99",
            IsPublicProfile = true
        };
        var playerWithoutToken = new Player
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            FullName = "Trần Văn Nam",
            InviteToken = null,
            IsPublicProfile = true
        };
        db.Players.AddRange(playerWithToken, playerWithoutToken);
        await db.SaveChangesAsync();

        var controller = new TeamsController(db, userManager, auth);

        // 1a. Outsider omits token on tokenized player -> MUST be blocked
        SetUser(controller, stranger);
        await controller.ClaimProfile(playerWithToken.Id, token: null);
        Assert.Null((await db.Players.FindAsync(playerWithToken.Id))!.LinkedUserId);
        Assert.False(await db.TeamMembers.AnyAsync(m => m.TeamId == team.Id && m.UserId == stranger.Id));

        // 1b. Outsider supplies wrong token -> MUST be blocked
        await controller.ClaimProfile(playerWithToken.Id, token: "WRONG123");
        Assert.Null((await db.Players.FindAsync(playerWithToken.Id))!.LinkedUserId);

        // 1c. Outsider tries to claim untokenized player -> MUST be blocked
        await controller.ClaimProfile(playerWithoutToken.Id, token: null);
        Assert.Null((await db.Players.FindAsync(playerWithoutToken.Id))!.LinkedUserId);

        // 1d. Real player supplies exact InviteToken -> SUCCEEDS
        SetUser(controller, realPlayerUser);
        await controller.ClaimProfile(playerWithToken.Id, token: "secret99");
        Assert.Equal(realPlayerUser.Id, (await db.Players.FindAsync(playerWithToken.Id))!.LinkedUserId);
        Assert.True(await db.TeamMembers.AnyAsync(m => m.TeamId == team.Id && m.UserId == realPlayerUser.Id));
    }

    // -------------------------------------------------------------------------
    // 2. Direct Messaging IDOR & Hardcoded Password Backdoor Prevention
    // -------------------------------------------------------------------------

    [Fact]
    public async Task DirectMessaging_BlocksCrossMemberIdor_AndNonMemberTarget()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);
        var auth = new TeamAuthorizationService(db);

        var memberA = new ApplicationUser { Id = "m-a", UserName = "a@test.vn", Email = "a@test.vn", FullName = "Member A" };
        var memberB = new ApplicationUser { Id = "m-b", UserName = "b@test.vn", Email = "b@test.vn", FullName = "Member B" };
        var memberC = new ApplicationUser { Id = "m-c", UserName = "c@test.vn", Email = "c@test.vn", FullName = "Member C" };
        var outsider = new ApplicationUser { Id = "u-out", UserName = "out@test.vn", Email = "out@test.vn", FullName = "Outsider" };
        db.Users.AddRange(memberA, memberB, memberC, outsider);

        var team = new Team { Id = Guid.NewGuid(), Name = "FC Chat", Slug = "fc-chat" };
        db.Teams.Add(team);
        db.TeamMembers.AddRange(
            new TeamMember { TeamId = team.Id, UserId = memberA.Id, Role = TeamRole.Member },
            new TeamMember { TeamId = team.Id, UserId = memberB.Id, Role = TeamRole.Member },
            new TeamMember { TeamId = team.Id, UserId = memberC.Id, Role = TeamRole.Member });

        var privateConvId = Guid.NewGuid();
        db.TeamMessages.Add(new TeamMessage
        {
            TeamId = team.Id,
            ConversationId = privateConvId,
            SenderUserId = memberA.Id,
            RecipientUserId = memberB.Id,
            MessageType = TeamMessageType.Direct,
            Title = "DM",
            Content = "Nội dung riêng tư giữa A và B"
        });
        await db.SaveChangesAsync();

        var controller = new TeamsController(db, userManager, auth);

        // 2a. Member C attempts to read private conversation between A & B -> Forbid
        SetUser(controller, memberC);
        var readAttempt = await controller.Chat(team.Id, conversationId: privateConvId, playerId: null, targetUserId: null);
        Assert.IsType<ForbidResult>(readAttempt);

        // 2b. Member C attempts to inject a reply into A & B's conversation -> Forbid
        var replyAttempt = await controller.ReplyMessage(team.Id, privateConvId, "Injected message");
        Assert.IsType<ForbidResult>(replyAttempt);

        // 2c. Member A attempts to send DM to non-member outsider -> Forbid
        SetUser(controller, memberA);
        var spamOutsider = await controller.SendDirectMessage(team.Id, Guid.NewGuid(), outsider.Id, "Spam");
        Assert.IsType<ForbidResult>(spamOutsider);

        // 2d. Member C attempts to inject via SendDirectMessage using A & B's conversationId -> Forbid
        SetUser(controller, memberC);
        var hijackConv = await controller.SendDirectMessage(team.Id, privateConvId, memberB.Id, "Hijack");
        Assert.IsType<ForbidResult>(hijackConv);
    }

    [Fact]
    public async Task Chat_WithUnclaimedPlayer_CreatesPasswordlessLockedPlaceholder_NotHardcodedPassword()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);
        var auth = new TeamAuthorizationService(db);

        var captain = new ApplicationUser { Id = "cap-1", UserName = "cap@test.vn", Email = "cap@test.vn", FullName = "Captain" };
        db.Users.Add(captain);

        var team = new Team { Id = Guid.NewGuid(), Name = "FC Shadow", Slug = "fc-shadow" };
        db.Teams.Add(team);
        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = captain.Id, Role = TeamRole.Owner });

        var unclaimed = new Player { Id = Guid.NewGuid(), TeamId = team.Id, FullName = "Cầu Thủ Chưa Claim", KitNumber = 9 };
        db.Players.Add(unclaimed);
        await db.SaveChangesAsync();

        var controller = new TeamsController(db, userManager, auth);
        SetUser(controller, captain);

        await controller.Chat(team.Id, conversationId: null, playerId: unclaimed.Id, targetUserId: null);

        var refreshed = await db.Players.FindAsync(unclaimed.Id);
        Assert.NotNull(refreshed!.LinkedUserId);
        var shadowUser = await userManager.FindByIdAsync(refreshed.LinkedUserId!);
        Assert.NotNull(shadowUser);
        Assert.Null(shadowUser!.PasswordHash);
        Assert.False(await userManager.CheckPasswordAsync(shadowUser, "AloBall@123456"));
        Assert.True(shadowUser.LockoutEnabled);
        Assert.Equal(DateTimeOffset.MaxValue, shadowUser.LockoutEnd);
    }

    // -------------------------------------------------------------------------
    // 3. SSRF, Redirect SSRF, IPv6 Bypass & SVG XSS Prevention
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("http://example.com:8080/avatar.png")]
    [InlineData("http://example.com:22/avatar.png")]
    [InlineData("http://[2002:7f00:0001::1]/avatar.png")]
    [InlineData("http://[64:ff9b::127.0.0.1]/avatar.png")]
    [InlineData("http://metadata.internal/latest")]
    public async Task SafeImageProxy_BlocksNonStandardPorts_AndIpv6TransitionPrivateAddresses(string url)
    {
        var check = await SafeImageProxyService.ValidateExternalImageUriAsync(url);
        Assert.False(check.IsValid);
    }

    [Fact]
    public async Task SafeImageProxy_BlocksRedirectToCloudMetadata_AndBlocksSvgXss()
    {
        // 3a. Redirect 302 -> AWS/GCP metadata IP must be blocked BEFORE calling internal target
        var redirectHandler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.Host == "93.184.216.34")
            {
                var res = new HttpResponseMessage(HttpStatusCode.Found);
                res.Headers.Location = new Uri("http://169.254.169.254/latest/meta-data/");
                return res;
            }
            throw new InvalidOperationException("SSRF BREACH: Proxy attempted to connect to internal redirect target!");
        });

        var proxyRedirect = new SafeImageProxyService(new StubHttpClientFactory(redirectHandler), Options.Create(new SecurityOptions()));
        var redirectResult = await proxyRedirect.FetchExternalRasterImageAsync("https://93.184.216.34/start.png");
        Assert.False(redirectResult.Success);
        Assert.True(redirectResult.IsSecurityBlock);
        Assert.Equal(StatusCodes.Status400BadRequest, redirectResult.StatusCode);

        // 3b. Upstream returns image/svg+xml -> MUST be rejected (prevents same-origin XSS)
        var svgHandler = new StubHttpMessageHandler(_ =>
        {
            var res = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<svg xmlns='http://www.w3.org/2000/svg' onload='alert(1)'/>", Encoding.UTF8, "image/svg+xml")
            };
            return res;
        });

        var proxySvg = new SafeImageProxyService(new StubHttpClientFactory(svgHandler), Options.Create(new SecurityOptions()));
        var svgResult = await proxySvg.FetchExternalRasterImageAsync("https://93.184.216.34/xss.svg");
        Assert.False(svgResult.Success);
        Assert.True(svgResult.IsSecurityBlock);
    }

    [Fact]
    public async Task ShareCardProxy_BlocksLocalSvgFile()
    {
        using var db = CreateDb();
        var controller = new ShareCardController(db, CreateUserManager(db), new TeamAuthorizationService(db), new StubHttpClientFactory(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))));
        var result = await controller.ProxyImage("/favicon.svg");
        Assert.IsType<BadRequestObjectResult>(result);
    }

    // -------------------------------------------------------------------------
    // 4. Privacy Enforcement on Avatar, PlayStyles, and Private Match Posters
    // -------------------------------------------------------------------------

    [Fact]
    public async Task PrivatePlayerAvatar_AndPlayStyles_AreHiddenFromAnonymousCallers()
    {
        using var db = CreateDb();
        var userManager = CreateUserManager(db);
        var auth = new TeamAuthorizationService(db);

        var team = new Team { Id = Guid.NewGuid(), Name = "FC Privacy", Slug = "fc-privacy" };
        db.Teams.Add(team);

        var bytes = new byte[512];
        byte[] pngSig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Buffer.BlockCopy(pngSig, 0, bytes, 0, pngSig.Length);
        var validPng = "data:image/png;base64," + Convert.ToBase64String(bytes);

        var privatePlayer = new Player
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            FullName = "Cầu Thủ Ẩn",
            PhotoUrl = validPng,
            PlayStyles = "FINESSE+",
            IsPublicProfile = false,
            PublicPhoto = false
        };
        db.Players.Add(privatePlayer);
        await db.SaveChangesAsync();

        var miniFaceSvc = new AiMiniFaceService(new ConfigurationBuilder().Build(), new StubHttpClientFactory(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))), NullLogger<AiMiniFaceService>.Instance);
        var avatarCtrl = new AvatarController(db, userManager, auth, miniFaceSvc);
        SetUser(avatarCtrl, null);
        Assert.IsType<NotFoundResult>(await avatarCtrl.GetPlayerAvatar(privatePlayer.Id, CancellationToken.None));

        var teamsCtrl = new TeamsController(db, userManager, auth);
        SetUser(teamsCtrl, null);
        Assert.IsType<NotFoundObjectResult>(await teamsCtrl.GetPlayerPlayStyles(privatePlayer.Id));
    }

    [Fact]
    public async Task PrivateMatchPoster_IsHiddenFromAnonymousCallers()
    {
        using var db = CreateDb();
        var teamA = new Team { Id = Guid.NewGuid(), Name = "Secret FC", Slug = "secret-fc", IsPublic = false };
        db.Teams.Add(teamA);

        var match = new MatchGame
        {
            Id = Guid.NewGuid(),
            TeamAId = teamA.Id,
            ScoreA = 2,
            ScoreB = 1,
            Status = MatchStatus.Completed,
            ConfirmedByTeamA = true,
            ConfirmedByTeamB = true,
            IsPublic = false
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync();

        var ctrl = new ShareCardController(db, CreateUserManager(db), new TeamAuthorizationService(db), new StubHttpClientFactory(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))));
        SetUser(ctrl, null);
        var res = await ctrl.GetMatchPoster(match.Id);
        Assert.IsType<BadRequestObjectResult>(res);
    }

    // -------------------------------------------------------------------------
    // 5. Spreadsheet Formula Injection & Zip Bomb Defense
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("=CMD|' /C calc'!A0", "'=CMD|' /C calc'!A0")]
    [InlineData("+SUM(A1:A2)", "'+SUM(A1:A2)")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@HYPERLINK(\"http://evil\")", "'@HYPERLINK(\"http://evil\")")]
    [InlineData("Nguyễn Quang Hải", "Nguyễn Quang Hải")]
    public void SpreadsheetSecurityGuard_NeutralizesFormulaInjection(string raw, string expected)
    {
        Assert.Equal(expected, SpreadsheetSecurityGuard.SanitizeCellText(raw));
    }

    [Fact]
    public void SpreadsheetSecurityGuard_BlocksZipBombArchive()
    {
        // Build a valid ZIP archive containing a highly compressible payload (10 MB of zeros compresses to ~10 KB -> ratio ~1000x)
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var ct = zip.CreateEntry("[Content_Types].xml", CompressionLevel.SmallestSize);
            using (var w = new StreamWriter(ct.Open())) w.Write("<Types/>");

            var bomb = zip.CreateEntry("xl/sheet1.xml", CompressionLevel.SmallestSize);
            using var s = bomb.Open();
            var zeros = new byte[1024 * 1024];
            for (int i = 0; i < 10; i++) s.Write(zeros, 0, zeros.Length); // 10 MB uncompressed
        }

        ms.Position = 0;
        var check = SpreadsheetSecurityGuard.ValidateXlsxStream(ms, ms.Length, new SecurityOptions
        {
            MaxExcelUploadBytes = 5 * 1024 * 1024,
            MaxExcelUncompressedBytes = 25 * 1024 * 1024,
            MaxExcelCompressionRatio = 100.0
        });

        Assert.False(check.IsValid);
        Assert.Contains("Zip Bomb", check.Error, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // 6. Input Security Helper (Magic Bytes, Path Traversal, Slugs, Log Forging)
    // -------------------------------------------------------------------------

    [Fact]
    public void InputSecurityHelper_EnforcesStrictImageSignatures_PathConfinement_AndSlugSafety()
    {
        byte[] pngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
        byte[] svgHeader = Encoding.UTF8.GetBytes("<svg xmlns='x'>");

        Assert.True(InputSecurityHelper.MatchesDeclaredImageSignature(pngHeader, ".png", "image/png"));
        Assert.False(InputSecurityHelper.MatchesDeclaredImageSignature(pngHeader, ".jpg", "image/jpeg")); // extension mismatch!
        Assert.False(InputSecurityHelper.MatchesDeclaredImageSignature(svgHeader, ".png", "image/png"));

        Assert.True(InputSecurityHelper.IsSafeSlug("klb-fc-2026"));
        Assert.False(InputSecurityHelper.IsSafeSlug("../admin"));
        Assert.False(InputSecurityHelper.IsSafeSlug("//evil.com"));
        Assert.False(InputSecurityHelper.IsSafeSlug("abc\r\nSet-Cookie: x=1"));

        var baseDir = Path.Combine(Path.GetTempPath(), "aloball_uploads");
        Assert.True(InputSecurityHelper.IsPathWithinDirectory(Path.Combine(baseDir, "logo.png"), baseDir));
        Assert.False(InputSecurityHelper.IsPathWithinDirectory(Path.Combine(Path.GetTempPath(), "aloball_uploads_evil", "logo.png"), baseDir));

        Assert.Equal("user admin injected", InputSecurityHelper.SanitizeLogValue("user\r\nadmin\ninjected"));
    }

    // -------------------------------------------------------------------------
    // 7. Concierge Free Trial Anti-Abuse
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Concierge_ActivatePlusTrial_CannotBeAbusedInfinitely()
    {
        using var db = CreateDb();
        var auth = new TeamAuthorizationService(db);
        var svc = new MatchConciergeService(db, auth);

        var captain = new ApplicationUser { Id = "cap-trial", UserName = "cap@trial.vn" };
        var team = new Team { Id = Guid.NewGuid(), Name = "Trial FC", Slug = "trial-fc" };
        db.Users.Add(captain);
        db.Teams.Add(team);
        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = captain.Id, Role = TeamRole.Owner });
        await db.SaveChangesAsync();

        var first = await svc.ActivatePlusTrialAsync(team.Id, captain.Id, PlanTier.Plus);
        Assert.True(first.Success);

        var second = await svc.ActivatePlusTrialAsync(team.Id, captain.Id, PlanTier.Pro);
        Assert.False(second.Success);
    }

    // -------------------------------------------------------------------------
    // 8. End-to-End Integration: Security Headers, Legal Pages, Register Consent
    // -------------------------------------------------------------------------

    [Fact]
    public async Task WebApp_EmitsSecurityHeaders_AndServesLegalCenterPages()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();
        using var client = app.Client(null);

        foreach (var route in new[] { "/Home/Privacy", "/Home/Terms", "/Home/Disclaimer", "/Account/Register" })
        {
            var response = await client.GetAsync(route);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            // Verify Core Security Headers
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").First());
            Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").First());
            Assert.Equal("strict-origin-when-cross-origin", response.Headers.GetValues("Referrer-Policy").First());
            Assert.True(response.Headers.Contains("Content-Security-Policy"));
            Assert.True(response.Headers.Contains("Permissions-Policy"));
            Assert.Equal("same-origin", response.Headers.GetValues("Cross-Origin-Opener-Policy").First());
        }

        // Verify mandatory Legal Policy clauses in Vietnam
        var privacyHtml = await client.GetStringAsync("/Home/Privacy");
        Assert.Contains("91/2025/QH15", privacyHtml);
        Assert.Contains("13/2023/NĐ-CP", privacyHtml);

        var termsHtml = await client.GetStringAsync("/Home/Terms");
        Assert.Contains("147/2024/NĐ-CP", termsHtml);
        Assert.Contains("XB Coin", termsHtml);
        Assert.Contains("24 giờ", termsHtml);

        var disclaimerHtml = await client.GetStringAsync("/Home/Disclaimer");
        Assert.Contains("VietQR", disclaimerHtml);
        Assert.Contains("KHÔNG thu hộ", disclaimerHtml);

        var registerHtml = await client.GetStringAsync("/Account/Register");
        Assert.Contains("AcceptTerms", registerHtml);
    }
}
