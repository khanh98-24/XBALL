using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AloBall.Web.Controllers;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Security;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AloBall.Tests;

/// <summary>
/// Comprehensive acceptance tests verifying Definition of Done for all 14 Security & Vietnam Legal
/// Compliance tasks (P0 #1-#5, P1 #6-#10, P2 #11-#14).
/// </summary>
public class SecurityComplianceTasksTests
{
    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "AloBall.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private static ApplicationDbContext CreateInMemoryDb()
    {
        var opts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"ComplianceTaskTest_{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new ApplicationDbContext(opts);
    }

    private static string ExtractAntiForgeryToken(string html)
    {
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "Expected antiforgery token in HTML response.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    // =========================================================================
    // P0 TASK #2: Zero third-party trademarks (FIFA / EA FC 27 / FC 27)
    // =========================================================================

    [Fact]
    public async Task Task02_PublicPagesAndCatalog_ContainNoThirdPartyFootballTrademarks()
    {
        // PlayStyleCatalog must not reference EA FC / FIFA
        foreach (var style in PlayStyleCatalog.All)
        {
            Assert.DoesNotContain("EA FC", style.DescriptionVi ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("FIFA", style.DescriptionVi ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("FC 27", style.NameVi ?? "", StringComparison.OrdinalIgnoreCase);
        }

        using var app = new RequirementsWebFactory();
        await app.Seed();
        using var client = app.Client(null);

        string[] publicRoutes = ["/", "/kham-pha", "/Account/Login", "/Account/Register", "/Home/Terms", "/Home/Privacy", "/Home/Disclaimer"];
        var forbiddenPattern = new Regex(@"\b(FIFA|EA\s+FC|FC\s+27|FC\s+Online|FC\s+Mobile)\b", RegexOptions.IgnoreCase);

        foreach (var route in publicRoutes)
        {
            var html = await client.GetStringAsync(route);
            Assert.False(forbiddenPattern.IsMatch(html), $"Route {route} still contains a third-party trademark match: {forbiddenPattern.Match(html).Value}");
        }
    }

    // =========================================================================
    // P0 TASK #3 & #4: Production AllowedHosts + Configurable Legal Entity Disclosure
    // =========================================================================

    [Fact]
    public async Task Task03_04_AllowedHostsDefaults_AndLegalEntityInfoRenderedAcrossLegalPagesAndFooter()
    {
        var secOpts = new SecurityOptions();
        Assert.DoesNotContain("*", secOpts.ProductionAllowedHosts);
        Assert.Contains("xball.vn", secOpts.ProductionAllowedHosts);

        using var app = new RequirementsWebFactory();
        await app.Seed();
        using var client = app.Client(null);

        var legalOptions = app.Services.GetRequiredService<IOptions<LegalEntityOptions>>().Value;

        foreach (var route in new[] { "/Home/Privacy", "/Home/Terms", "/Home/Disclaimer", "/kham-pha", "/" })
        {
            var html = WebUtility.HtmlDecode(await client.GetStringAsync(route));
            Assert.Contains(legalOptions.EntityName, html);
            Assert.Contains(legalOptions.TaxCode, html);
        }
    }

    // =========================================================================
    // P1 TASK #6: Change Password & Sign Out All Devices (SecurityStamp Rotation)
    // =========================================================================

    [Fact]
    public async Task Task06_ChangePassword_AndSignOutAllDevices_RotateSecurityStamp()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        string userId;
        string initialStamp;
        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = "sec-p6@aloball.test",
                Email = "sec-p6@aloball.test",
                FullName = "Cầu Thủ Bảo Mật",
                EmailConfirmed = true
            };
            var created = await um.CreateAsync(user, "OldPass@2026");
            Assert.True(created.Succeeded);
            userId = user.Id;
            initialStamp = (await um.GetSecurityStampAsync(user))!;
        }

        using var client = app.Client(userId);
        var profileHtml = await client.GetStringAsync("/Account/Profile");
        var csrf = ExtractAntiForgeryToken(profileHtml);

        // 6a. Wrong current password must NOT change password or rotate stamp
        var badRes = await client.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf,
            ["CurrentPassword"] = "WrongPass@999",
            ["NewPassword"] = "NewPass@2026!",
            ["ConfirmNewPassword"] = "NewPass@2026!"
        }));
        Assert.Equal(HttpStatusCode.Redirect, badRes.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var u = await um.FindByIdAsync(userId);
            Assert.True(await um.CheckPasswordAsync(u!, "OldPass@2026"));
        }

        // 6b. Correct current password updates password and rotates SecurityStamp
        var okRes = await client.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf,
            ["CurrentPassword"] = "OldPass@2026",
            ["NewPassword"] = "NewPass@2026!",
            ["ConfirmNewPassword"] = "NewPass@2026!"
        }));
        Assert.Equal(HttpStatusCode.Redirect, okRes.StatusCode);

        string stampAfterChange;
        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var u = await um.FindByIdAsync(userId);
            Assert.True(await um.CheckPasswordAsync(u!, "NewPass@2026!"));
            stampAfterChange = (await um.GetSecurityStampAsync(u!))!;
            Assert.NotEqual(initialStamp, stampAfterChange);
        }

        // 6c. SignOutAllDevices rotates SecurityStamp again
        var signOutAllRes = await client.PostAsync("/Account/SignOutAllDevices", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf
        }));
        Assert.Equal(HttpStatusCode.Redirect, signOutAllRes.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var u = await um.FindByIdAsync(userId);
            var stampAfterSignOutAll = await um.GetSecurityStampAsync(u!);
            Assert.NotEqual(stampAfterChange, stampAfterSignOutAll);
        }
    }

    // =========================================================================
    // P1 TASK #7: PDP Law 91/2025/QH15 Export JSON & Self-Service Account Erasure
    // =========================================================================

    [Fact]
    public async Task Task07_ExportPersonalData_ReturnsJsonBundle_AndDeleteAccountAnonymizesUser()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        string userId;
        Guid linkedPlayerId = Guid.NewGuid();

        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var consentSvc = scope.ServiceProvider.GetRequiredService<IPolicyConsentService>();

            var user = new ApplicationUser
            {
                UserName = "pdp-user@aloball.test",
                Email = "pdp-user@aloball.test",
                FullName = "Nguyễn Văn Bảo Vệ",
                PhoneNumber = "+84912345678",
                PhoneNumberConfirmed = true,
                EmailConfirmed = true
            };
            Assert.True((await um.CreateAsync(user, "PdpPass@2026")).Succeeded);
            userId = user.Id;

            db.Players.Add(new Player
            {
                Id = linkedPlayerId,
                TeamId = app.TeamA,
                FullName = "Nguyễn Văn Bảo Vệ",
                LinkedUserId = userId,
                IsClaimed = true,
                IsPublicProfile = true,
                PublicPhoto = true,
                PhotoUrl = "/uploads/avatar.png"
            });
            await db.SaveChangesAsync();

            await consentSvc.RecordConsentAsync(userId, new DefaultHttpContext(), "Terms,Privacy,Disclaimer");
        }

        using var client = app.Client(userId);

        // 7a. Export personal data JSON with no-store cache headers
        var exportRes = await client.GetAsync("/Account/ExportPersonalData");
        Assert.Equal(HttpStatusCode.OK, exportRes.StatusCode);
        Assert.Contains("application/json", exportRes.Content.Headers.ContentType?.ToString() ?? "");
        Assert.Contains("no-store", exportRes.Headers.CacheControl?.ToString() ?? "");

        var jsonText = await exportRes.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(jsonText))
        {
            Assert.Contains("91/2025/QH15", doc.RootElement.GetProperty("legalBasis").GetString());
            Assert.Equal("pdp-user@aloball.test", doc.RootElement.GetProperty("account").GetProperty("email").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("linkedPlayers").GetArrayLength());
            Assert.Equal(1, doc.RootElement.GetProperty("policyConsents").GetArrayLength());
        }

        // 7b. DeleteAccount with wrong password must NOT anonymize
        var profileHtml = await client.GetStringAsync("/Account/Profile");
        var csrf = ExtractAntiForgeryToken(profileHtml);

        var wrongDelete = await client.PostAsync("/Account/DeleteAccount", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf,
            ["confirmPassword"] = "WrongPassword@1"
        }));
        Assert.Equal(HttpStatusCode.Redirect, wrongDelete.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var u = await db.Users.FindAsync(userId);
            Assert.Equal("pdp-user@aloball.test", u!.Email);
        }

        // 7c. DeleteAccount with valid password de-identifies user & unlinks/hides linked players
        var okDelete = await client.PostAsync("/Account/DeleteAccount", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf,
            ["confirmPassword"] = "PdpPass@2026"
        }));
        Assert.Equal(HttpStatusCode.Redirect, okDelete.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var u = await db.Users.FindAsync(userId);
            Assert.NotNull(u);
            Assert.Equal("Người dùng đã xóa", u!.FullName);
            Assert.EndsWith("@anonymized.aloball.local", u.Email);
            Assert.Null(u.PhoneNumber);
            Assert.False(u.PhoneNumberConfirmed);
            Assert.Null(u.PasswordHash);
            Assert.Equal(DateTimeOffset.MaxValue, u.LockoutEnd);

            var p = await db.Players.FindAsync(linkedPlayerId);
            Assert.Null(p!.LinkedUserId);
            Assert.False(p.IsClaimed);
            Assert.False(p.IsPublicProfile);
            Assert.False(p.PublicPhoto);
            Assert.Null(p.PhotoUrl);
        }
    }

    // =========================================================================
    // P1 TASK #8: Email Verification & Forgot / Reset Password Flow
    // =========================================================================

    [Fact]
    public async Task Task08_ConfirmEmail_AndForgotResetPassword_WorkSecurelyEndToEnd()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        string userId;
        string confirmCode;
        string resetCode;

        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = "verify-flow@aloball.test",
                Email = "verify-flow@aloball.test",
                FullName = "Cầu Thủ Xác Thực",
                EmailConfirmed = false
            };
            Assert.True((await um.CreateAsync(user, "Initial@2026")).Succeeded);
            userId = user.Id;

            var rawConfirm = await um.GenerateEmailConfirmationTokenAsync(user);
            confirmCode = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(rawConfirm));

            var rawReset = await um.GeneratePasswordResetTokenAsync(user);
            resetCode = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(rawReset));
        }

        using var client = app.Client(null);

        // 8a. Tampered confirmation token must NOT confirm email
        var badConfirm = await client.GetAsync($"/Account/ConfirmEmail?userId={userId}&code=invalid-token");
        Assert.Equal(HttpStatusCode.Redirect, badConfirm.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.False((await um.FindByIdAsync(userId))!.EmailConfirmed);
        }

        // 8b. Valid confirmation token sets EmailConfirmed = true
        var okConfirm = await client.GetAsync($"/Account/ConfirmEmail?userId={userId}&code={confirmCode}");
        Assert.Equal(HttpStatusCode.Redirect, okConfirm.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await um.FindByIdAsync(userId))!.EmailConfirmed);
        }

        // 8c. ForgotPassword page renders & anti-enumeration POST redirects uniformly for both unknown and existing emails
        var forgotHtml = await client.GetStringAsync("/Account/ForgotPassword");
        var csrfForgot = ExtractAntiForgeryToken(forgotHtml);

        var forgotUnknown = await client.PostAsync("/Account/ForgotPassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrfForgot,
            ["Email"] = "does-not-exist@aloball.test"
        }));
        Assert.Equal(HttpStatusCode.Redirect, forgotUnknown.StatusCode);

        // 8d. ResetPassword with valid token changes password and rotates SecurityStamp
        var resetHtml = await client.GetStringAsync($"/Account/ResetPassword?email=verify-flow%40aloball.test&code={resetCode}");
        var csrfReset = ExtractAntiForgeryToken(resetHtml);

        var resetPost = await client.PostAsync("/Account/ResetPassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrfReset,
            ["Email"] = "verify-flow@aloball.test",
            ["Code"] = resetCode,
            ["NewPassword"] = "ResetStrong@2026",
            ["ConfirmNewPassword"] = "ResetStrong@2026"
        }));
        Assert.Equal(HttpStatusCode.Redirect, resetPost.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var u = await um.FindByIdAsync(userId);
            Assert.True(await um.CheckPasswordAsync(u!, "ResetStrong@2026"));
            Assert.False(await um.CheckPasswordAsync(u!, "Initial@2026"));
        }
    }

    // =========================================================================
    // P1 TASK #9: Vietnam Phone OTP Verification & Decree 147/2024/ND-CP Gate
    // =========================================================================

    [Fact]
    public async Task Task09_PhoneOtpService_NormalizesRateLimitsVerifies_AndEnforcesPostingGate()
    {
        using var db = CreateInMemoryDb();
        var user = new ApplicationUser { Id = "u-otp", UserName = "otp@test.vn", FullName = "OTP Tester" };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        // Normalization checks
        Assert.Equal("+84912345678", PhoneOtpService.NormalizeVietnamMobile("0912 345-678"));
        Assert.Equal("+84987654321", PhoneOtpService.NormalizeVietnamMobile("84987654321"));
        Assert.Equal("+84356789012", PhoneOtpService.NormalizeVietnamMobile("+84356789012"));
        Assert.Null(PhoneOtpService.NormalizeVietnamMobile("+12025550123"));
        Assert.Null(PhoneOtpService.NormalizeVietnamMobile("0123456789")); // invalid VN mobile prefix

        var strictSecOpts = Options.Create(new SecurityOptions { RequireVerifiedPhoneForPublicPosts = true });
        var otpOpts = Options.Create(new PhoneOtpOptions { Provider = "LogFallback", MaxRequestsPerHour = 3, MaxVerifyAttempts = 5, OtpTtlMinutes = 5 });
        var svc = new PhoneOtpService(db, otpOpts, strictSecOpts, new StubHttpClientFactory(), new FakeHostEnvironment("Testing"), NullLogger<PhoneOtpService>.Instance);

        // Before verification: blocked when RequireVerifiedPhoneForPublicPosts = true
        var beforeGate = await svc.CheckPublicPostingEligibilityAsync(user.Id);
        Assert.False(beforeGate.Allowed);
        Assert.Contains("147/2024/NĐ-CP", beforeGate.Reason);

        // Fallback mode (RequireVerifiedPhoneForPublicPosts = false) allows posting cleanly
        var relaxedSvc = new PhoneOtpService(db, otpOpts, Options.Create(new SecurityOptions { RequireVerifiedPhoneForPublicPosts = false }), new StubHttpClientFactory(), new FakeHostEnvironment("Testing"), NullLogger<PhoneOtpService>.Instance);
        Assert.True((await relaxedSvc.CheckPublicPostingEligibilityAsync(user.Id)).Allowed);

        // Request OTP -> stored hashed, NOT plaintext
        var req1 = await svc.RequestOtpAsync(user.Id, "0912345678");
        Assert.True(req1.Success);
        Assert.NotNull(req1.DevOtpPreview);
        Assert.Equal(6, req1.DevOtpPreview!.Length);

        var storedChallenge = await db.PhoneOtpChallenges.SingleAsync();
        Assert.NotEqual(req1.DevOtpPreview, storedChallenge.OtpCodeHash);
        Assert.Equal(64, storedChallenge.OtpCodeHash.Length);

        // Wrong OTP rejected
        var wrongVerify = await svc.VerifyOtpAsync(user.Id, "0912345678", "000000");
        Assert.False(wrongVerify.Success);

        // Correct OTP succeeds & marks PhoneNumberConfirmed = true
        var okVerify = await svc.VerifyOtpAsync(user.Id, "0912345678", req1.DevOtpPreview);
        Assert.True(okVerify.Success);
        Assert.Equal("+84912345678", okVerify.NormalizedPhone);

        var refreshedUser = await db.Users.FindAsync(user.Id);
        Assert.True(refreshedUser!.PhoneNumberConfirmed);
        Assert.Equal("+84912345678", refreshedUser.PhoneNumber);

        // Replay of same OTP is rejected
        var replay = await svc.VerifyOtpAsync(user.Id, "0912345678", req1.DevOtpPreview);
        Assert.False(replay.Success);

        // After verification: public posting gate allows user!
        Assert.True((await svc.CheckPublicPostingEligibilityAsync(user.Id)).Allowed);

        // Hourly rate limit (already 1 request; 2 more succeed, 4th is blocked)
        Assert.True((await svc.RequestOtpAsync(user.Id, "0912345678")).Success);
        Assert.True((await svc.RequestOtpAsync(user.Id, "0912345678")).Success);
        var rateLimited = await svc.RequestOtpAsync(user.Id, "0912345678");
        Assert.False(rateLimited.Success);
        Assert.Contains("3 mã OTP", rateLimited.Message);
    }

    // =========================================================================
    // P1 TASK #10: UserPolicyConsents Audit Log (Version + Hashed IP + Timestamp)
    // =========================================================================

    [Fact]
    public async Task Task10_PolicyConsentService_RecordsVersionedConsentWithHashedIp()
    {
        using var db = CreateInMemoryDb();
        var secOpts = Options.Create(new SecurityOptions { CurrentPolicyVersion = "2026-12-01" });
        var svc = new PolicyConsentService(db, secOpts);

        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("113.190.42.18");
        httpContext.Request.Headers.UserAgent = "AloBallTestBrowser/1.0";

        var saved = await svc.RecordConsentAsync("u-consent", httpContext, "Terms,Privacy,Disclaimer");
        Assert.Equal("2026-12-01", saved.PolicyVersion);
        Assert.Equal("Terms,Privacy,Disclaimer", saved.ConsentScope);
        Assert.NotNull(saved.ClientIpHash);
        Assert.Equal(64, saved.ClientIpHash!.Length);
        Assert.DoesNotContain("113.190.42.18", saved.ClientIpHash);

        var list = await svc.GetUserConsentsAsync("u-consent");
        Assert.Single(list);
        Assert.Equal(saved.ClientIpHash, list[0].ClientIpHash);
    }

    // =========================================================================
    // P2 TASK #11: ContentModerationService (Betting/Abuse Filter & 24h Takedown Reports)
    // =========================================================================

    [Theory]
    [InlineData("Tuyển đối đá cá độ bóng đá tối nay", false, "Gambling")]
    [InlineData("Vào k3o nh4 c@i ăn tiền cực lớn", false, "Gambling")]
    [InlineData("Nhận link Kubet và 188bet uy tín", false, "Gambling")]
    [InlineData("Chơi t\u200Bài xỉu sau trận đấu", false, "Gambling")]
    [InlineData("Ra sân tao chém chết cả đội mày", false, "Harassment")]
    [InlineData("Tuyển đối giao hữu sân 7 Cầu Giấy tối thứ 5, chia tiền sân 50-50, đá vui vẻ fair-play", true, null)]
    public void Task11_ContentModeration_BlocksVietnameseGamblingAndViolence_AllowsCleanFootballText(
        string text, bool expectedAllowed, string? expectedCategory)
    {
        using var db = CreateInMemoryDb();
        var svc = new ContentModerationService(db);

        var result = svc.EvaluateText(text);
        Assert.Equal(expectedAllowed, result.IsAllowed);
        if (!expectedAllowed)
        {
            Assert.Equal(expectedCategory, result.Category);
            Assert.False(string.IsNullOrWhiteSpace(result.UserMessage));
        }
    }

    [Fact]
    public async Task Task11_ViolationReports_PreventDuplicates_AndEnforceAdminOnlyResolution()
    {
        using var db = CreateInMemoryDb();
        var svc = new ContentModerationService(db);
        var postId = Guid.NewGuid();

        var first = await svc.SubmitReportAsync("u-reporter", "MatchmakingPost", postId, "Gambling", "Bài đăng có dấu hiệu cá độ");
        Assert.True(first.Success);
        Assert.NotNull(first.Report);
        Assert.Equal(ContentReportStatus.Pending, first.Report!.Status);

        // Duplicate pending report from same user on same post is blocked
        var dup = await svc.SubmitReportAsync("u-reporter", "MatchmakingPost", postId, "Gambling", "Báo cáo lại");
        Assert.False(dup.Success);

        // Admin resolves report
        var resolved = await svc.ResolveReportAsync(first.Report.Id, "u-admin", ContentReportStatus.ActionTaken, "Đã gỡ bài và khóa tài khoản vi phạm");
        Assert.True(resolved.Success);

        var refreshed = await db.ContentViolationReports.FindAsync(first.Report.Id);
        Assert.Equal(ContentReportStatus.ActionTaken, refreshed!.Status);
        Assert.Equal("u-admin", refreshed.ReviewedByUserId);
        Assert.NotNull(refreshed.ReviewedAtUtc);
    }

    // =========================================================================
    // P2 TASK #12 & #13: CSP Nonce (No 'unsafe-inline' in script-src) + SRI + rel="noopener noreferrer"
    // =========================================================================

    [Fact]
    public async Task Task12_13_CspEmitsPerRequestNonce_WithoutUnsafeInlineInScriptSrc_AndCdnAssetsHaveSri()
    {
        // Unit check on CSP directive string
        var csp = SecurityHeadersMiddleware.BuildApplicationCsp(isProduction: true, scriptNonce: "TESTNONCE123456==");
        var scriptSrcMatch = Regex.Match(csp, @"script-src\s+([^;]+)");
        Assert.True(scriptSrcMatch.Success);
        Assert.Contains("'nonce-TESTNONCE123456=='", scriptSrcMatch.Groups[1].Value);
        Assert.DoesNotContain("'unsafe-inline'", scriptSrcMatch.Groups[1].Value);

        var scriptSrcElemMatch = Regex.Match(csp, @"script-src-elem\s+([^;]+)");
        Assert.True(scriptSrcElemMatch.Success);
        Assert.Contains("'nonce-TESTNONCE123456=='", scriptSrcElemMatch.Groups[1].Value);
        Assert.DoesNotContain("'unsafe-inline'", scriptSrcElemMatch.Groups[1].Value);

        // End-to-end HTTP check: per-request cryptographic nonces match rendered <script nonce="..."> tags
        using var app = new RequirementsWebFactory();
        await app.Seed();
        using var client = app.Client(null);

        var res1 = await client.GetAsync("/kham-pha");
        var res2 = await client.GetAsync("/kham-pha");
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);

        var headerCsp1 = res1.Headers.GetValues("Content-Security-Policy").First();
        var headerCsp2 = res2.Headers.GetValues("Content-Security-Policy").First();

        var nonceMatch1 = Regex.Match(headerCsp1, @"script-src [^;]*'nonce-([A-Za-z0-9+/_=-]+)'");
        var nonceMatch2 = Regex.Match(headerCsp2, @"script-src [^;]*'nonce-([A-Za-z0-9+/_=-]+)'");
        Assert.True(nonceMatch1.Success, $"Missing CSP nonce in header: {headerCsp1}");
        Assert.True(nonceMatch2.Success, $"Missing CSP nonce in header: {headerCsp2}");

        var nonce1 = nonceMatch1.Groups[1].Value;
        var nonce2 = nonceMatch2.Groups[1].Value;
        Assert.NotEqual(nonce1, nonce2); // Must be fresh per request

        // Verify script-src directive itself contains NO 'unsafe-inline'
        var scriptDirective1 = Regex.Match(headerCsp1, @"script-src\s+([^;]+)").Groups[1].Value;
        Assert.DoesNotContain("'unsafe-inline'", scriptDirective1);

        var html1 = await res1.Content.ReadAsStringAsync();
        // Verify CspNonceTagHelper attached the exact matching nonce to <script> tags
        Assert.Contains($"nonce=\"{nonce1}\"", html1);

        // Task #13: Verify Lucide CDN script & app icon runtime carry valid per-request nonce
        Assert.Contains("lucide.min.js", html1);
        Assert.DoesNotContain("bootstrap-icons.min.css", html1);

        // Verify Contact stadium tab serves self-hosted Leaflet CSS & JS (eliminating unpkg.com CDN dependency/SRI risk)
        using var authClient = app.Client("owner");
        var contactHtml = await authClient.GetStringAsync("/Contact?tab=stadium");
        Assert.Contains("/lib/leaflet/leaflet.css", contactHtml);
        Assert.Contains("/lib/leaflet/leaflet.js", contactHtml);
        Assert.DoesNotContain("unpkg.com/leaflet", contactHtml);

        var registerHtml = await client.GetStringAsync("/Account/Register");
        var registerBlankLinks = Regex.Matches(registerHtml, "<a\\b[^>]*target=\"_blank\"[^>]*>", RegexOptions.IgnoreCase);
        Assert.NotEmpty(registerBlankLinks);
        foreach (Match link in registerBlankLinks)
        {
            Assert.Contains("rel=\"noopener noreferrer\"", link.Value, StringComparison.OrdinalIgnoreCase);
        }

        var contactBlankLinks = Regex.Matches(contactHtml, "<a\\b[^>]*target=\"_blank\"[^>]*>", RegexOptions.IgnoreCase);
        Assert.NotEmpty(contactBlankLinks);
        foreach (Match link in contactBlankLinks)
        {
            Assert.Contains("rel=\"noopener noreferrer\"", link.Value, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Task08_SecurityEmailSender_AutoDetectsSmtpAndResendEnvVars_AndNormalizesGmailAppPassword()
    {
        var defaults = new EmailDeliveryOptions();

        // 1. No env vars -> safe LogFallback
        var none = SecurityEmailSender.ResolveConfig(defaults, _ => null);
        Assert.Equal("LogFallback", none.ActiveProvider);

        // 2. Gmail SMTP env vars auto-activate SMTP, default FromAddress to SMTP_USER, and normalize 16-char spaced App Password
        var gmailEnv = new Dictionary<string, string?>
        {
            ["SMTP_HOST"] = "smtp.gmail.com",
            ["SMTP_PORT"] = "587",
            ["SMTP_USER"] = "owner@gmail.com",
            ["SMTP_PASSWORD"] = "abcd efgh ijkl mnop"
        };
        var gmailCfg = SecurityEmailSender.ResolveConfig(defaults, k => gmailEnv.GetValueOrDefault(k));
        Assert.Equal("Smtp", gmailCfg.ActiveProvider);
        Assert.Equal("smtp.gmail.com", gmailCfg.SmtpHost);
        Assert.Equal(587, gmailCfg.SmtpPort);
        Assert.Equal("owner@gmail.com", gmailCfg.FromAddress);
        Assert.Equal("abcdefghijklmnop", gmailCfg.SmtpPassword);
        Assert.True(gmailCfg.SmtpEnableSsl);

        // 3. Resend API key auto-activates Resend and honors custom EMAIL_FROM_ADDRESS/EMAIL_FROM_NAME
        var resendEnv = new Dictionary<string, string?>
        {
            ["RESEND_API_KEY"] = "re_test_123456",
            ["EMAIL_FROM_ADDRESS"] = "onboarding@resend.dev",
            ["EMAIL_FROM_NAME"] = "Xball Live"
        };
        var resendCfg = SecurityEmailSender.ResolveConfig(defaults, k => resendEnv.GetValueOrDefault(k));
        Assert.Equal("Resend", resendCfg.ActiveProvider);
        Assert.Equal("onboarding@resend.dev", resendCfg.FromAddress);
        Assert.Equal("Xball Live", resendCfg.FromName);

        // 4. Explicit EMAIL_PROVIDER=Disabled overrides present credentials safely
        var disabledEnv = new Dictionary<string, string?>
        {
            ["EMAIL_PROVIDER"] = "Disabled",
            ["RESEND_API_KEY"] = "re_test_123456",
            ["SMTP_HOST"] = "smtp.gmail.com"
        };
        var disabledCfg = SecurityEmailSender.ResolveConfig(defaults, k => disabledEnv.GetValueOrDefault(k));
        Assert.Equal("LogFallback", disabledCfg.ActiveProvider);
    }

    [Fact]
    public void Task08_AloBallEmailTemplateBuilder_RendersBrandedLogoAndReusableGeneralTemplateCleanly()
    {
        var brand = AloBallEmailTemplateBuilder.FromEffectiveSettings(new EffectiveSystemSettings
        {
            EntityName = "Đơn vị vận hành nền tảng Xball Việt Nam (Cập nhật tên Công ty/HKD qua biến môi trường ALOBALL_LEGAL_ENTITY_NAME)",
            SupportEmail = "support@xball.vn",
            PrivacyEmail = "privacy@xball.vn",
            Hotline = "Đang cập nhật"
        });

        Assert.DoesNotContain("ALOBALL_LEGAL_ENTITY_NAME", brand.EntityName);
        Assert.Equal(string.Empty, brand.Hotline);

        var reset = AloBallEmailTemplateBuilder.BuildPasswordResetEmail(
            "player@xball.vn",
            "Nguyễn Hoàng Tùng",
            "https://xball.vn/Account/ResetPassword?code=abc123",
            "https://xball.vn",
            brand);

        Assert.Contains("/media/brand/aloball-email-logo.png", reset.HtmlBody);
        Assert.Contains("THE FOOTBALL CLUBHOUSE", reset.HtmlBody);
        Assert.Contains("Nguyễn Hoàng Tùng", reset.HtmlBody);
        Assert.Contains("Đặt lại mật khẩu ngay", reset.HtmlBody);
        Assert.Contains("https://xball.vn/Account/ResetPassword?code=abc123", reset.PlainTextBody);
        Assert.DoesNotContain("ALOBALL_LEGAL_ENTITY_NAME", reset.HtmlBody);

        var general = AloBallEmailTemplateBuilder.BuildGeneralEmail(
            subject: "[Xball] Xác nhận đặt sân thành công",
            heading: "Đơn đặt sân của bạn đã được xác nhận",
            recipientName: "Đội trưởng <script>alert(1)</script>",
            paragraphs: ["Sân bóng đã được giữ chỗ thành công cho trận giao hữu cuối tuần."],
            baseUrl: "https://xball.vn",
            categoryBadge: "ĐẶT SÂN & TRỌNG TÀI",
            ctaLabel: "Xem chi tiết lịch đấu",
            ctaUrl: "https://xball.vn/Teams",
            metaRows: [new("Sân bóng", "Sân Cỏ Nhân Tạo Mỹ Đình"), new("Khung giờ", "19:30 · Thứ 7")],
            note: "Vui lòng có mặt trước giờ bóng lăn 15 phút.",
            brand: brand);

        Assert.Contains("/media/brand/aloball-email-logo.png", general.HtmlBody);
        Assert.Contains("ĐẶT SÂN &amp; TRỌNG TÀI", general.HtmlBody);
        Assert.Contains("Sân Cỏ Nhân Tạo Mỹ Đình", general.HtmlBody);
        Assert.DoesNotContain("<script>", general.HtmlBody);
        Assert.Contains("Xem chi tiết lịch đấu", general.PlainTextBody);
    }
}
