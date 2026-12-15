using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AloBall.Tests;

/// <summary>
/// End-to-end security & functional verification for Xball Command Studio:
/// 4-tier RBAC, last-SuperAdmin guard, one-time SuperAdmin promote, No-Code Settings
/// (Maintenance 503, Live Banner, Legal Entity override), Dynamic Banned Keywords,
/// 24h Report Takedown, QuickSearch (Ctrl+K), and Formula-Safe CSV Audit Export.
/// </summary>
public class AdminCommandStudioTests
{
    private static string ExtractCsrf(string html)
    {
        var m = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        if (!m.Success)
        {
            m = Regex.Match(html, "<meta\\s+name=\"csrf-token\"\\s+content=\"([^\"]+)\"");
        }
        Assert.True(m.Success, "Expected anti-forgery token in HTML response.");
        return WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    private static async Task<string> SeedUserWithRoleAsync(RequirementsWebFactory app, string email, string? adminRole)
    {
        using var scope = app.Services.CreateScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var rm = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        await AdminBootstrap.EnsureAdminRolesSeededAsync(rm);

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FullName = $"Test {adminRole ?? "User"}",
            EmailConfirmed = true
        };
        var created = await um.CreateAsync(user, "StrongPass@2026");
        Assert.True(created.Succeeded);

        if (!string.IsNullOrWhiteSpace(adminRole))
        {
            Assert.True((await um.AddToRoleAsync(user, adminRole)).Succeeded);
        }

        return user.Id;
    }

    // =========================================================================
    // 1. 3-ACCOUNT-TYPE ACCESS MATRIX & PRIVILEGE ESCALATION PROTECTION
    // =========================================================================

    [Fact]
    public async Task RbacMatrix_StrictlyEnforces3AccountRoles_AndBlocksPrivilegeEscalation()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        var adminId = await SeedUserWithRoleAsync(app, "admin@studio.test", AdminRoles.Admin);
        var leaderId = await SeedUserWithRoleAsync(app, "leader@studio.test", AdminRoles.TeamLeader);
        var playerId = await SeedUserWithRoleAsync(app, "player@studio.test", AdminRoles.Player);

        // Player -> 403 on EVERY admin endpoint, and redirected away from /Teams/Create
        using var playerClient = app.Client(playerId);
        foreach (var route in new[] { "/Admin/Dashboard", "/Admin/Users", "/Admin/Teams", "/Admin/Moderation", "/Admin/PitchVenues", "/Admin/Settings", "/Admin/AuditLogs", "/Admin/QuickSearch" })
        {
            var res = await playerClient.GetAsync(route);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }
        var playerCreateTeam = await playerClient.GetAsync("/Teams/Create");
        Assert.Equal(HttpStatusCode.Redirect, playerCreateTeam.StatusCode);

        // TeamLeader -> 403 on EVERY admin endpoint, but CAN access /Teams/Create
        using var leaderClient = app.Client(leaderId);
        foreach (var route in new[] { "/Admin/Dashboard", "/Admin/Users", "/Admin/PitchVenues", "/Admin/Moderation", "/Admin/Settings" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await leaderClient.GetAsync(route)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await leaderClient.GetAsync("/Teams/Create")).StatusCode);

        // Admin -> full access to all Command Studio endpoints and can promote Player -> TeamLeader, rotating SecurityStamp & logging Audit
        string stampBefore;
        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            stampBefore = (await um.GetSecurityStampAsync((await um.FindByIdAsync(playerId))!))!;
        }

        using var adminClient = app.Client(adminId);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/Admin/Dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/Admin/PitchVenues")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/Admin/Referees")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/Admin/Moderation")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/Admin/Settings")).StatusCode);

        var adminUsersHtml = await adminClient.GetStringAsync("/Admin/Users");
        var adminCsrf = ExtractCsrf(adminUsersHtml);

        var promoteRes = await adminClient.PostAsync("/Admin/UpdateUserRole", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = adminCsrf,
            ["userId"] = playerId,
            ["newRole"] = AdminRoles.TeamLeader,
            ["reason"] = "Bo nhiem lanh doi moi"
        }));
        Assert.Equal(HttpStatusCode.Redirect, promoteRes.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var auth = scope.ServiceProvider.GetRequiredService<ITeamAuthorizationService>();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var updatedUser = await um.FindByIdAsync(playerId);
            Assert.Equal(AdminRoles.TeamLeader, await auth.GetAccountRoleAsync(playerId));
            Assert.NotEqual(stampBefore, await um.GetSecurityStampAsync(updatedUser!));
            Assert.True(await db.AdminAuditLogs.AnyAsync(l => l.Action == "USER.ROLE_CHANGE" && l.TargetId == playerId));
        }

        // Last Admin protection: Admin CANNOT demote or lock the sole Admin
        await adminClient.PostAsync("/Admin/UpdateUserRole", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = adminCsrf,
            ["userId"] = adminId,
            ["newRole"] = AdminRoles.Player,
            ["reason"] = "Accidental self-demotion"
        }));

        await adminClient.PostAsync("/Admin/ToggleUserLock", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = adminCsrf,
            ["userId"] = adminId,
            ["lockAccount"] = "true",
            ["reason"] = "Accidental self-lock"
        }));

        using (var scope = app.Services.CreateScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<ITeamAuthorizationService>();
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True(await auth.IsPlatformAdminAsync(adminId));
            Assert.Null((await um.FindByIdAsync(adminId))!.LockoutEnd);
        }
    }

    // =========================================================================
    // 2. SAFE ONE-TIME SUPERADMIN PROMOTE FOR EXISTING REGISTERED ACCOUNT
    // =========================================================================

    [Fact]
    public async Task AdminBootstrap_PromotesAlreadyRegisteredOwner_WithoutOverwritingPassword()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        var existingId = await SeedUserWithRoleAsync(app, "founder@xball.vn", null);

        await AdminBootstrap.ProvisionSuperAdminAsync(app.Services, overrideEmail: "founder@xball.vn", overridePassword: null);

        using var scope = app.Services.CreateScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var auth = scope.ServiceProvider.GetRequiredService<ITeamAuthorizationService>();

        var founder = await um.FindByIdAsync(existingId);
        Assert.NotNull(founder);
        Assert.True(await um.CheckPasswordAsync(founder!, "StrongPass@2026")); // Password untouched
        Assert.True(await auth.IsSuperAdminAsync(existingId));
        Assert.True(await auth.IsPlatformAdminAsync(existingId));
    }

    // =========================================================================
    // 3. NO-CODE SETTINGS: MAINTENANCE 503 GATE, LIVE BANNER & LEGAL OVERRIDE
    // =========================================================================

    [Fact]
    public async Task NoCodeSettings_ControlsMaintenance503_LiveBanner_AndLegalDisclosureInRealTime()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();
        var superId = await SeedUserWithRoleAsync(app, "super-set@studio.test", AdminRoles.Admin);

        using var superClient = app.Client(superId);
        using var anonClient = app.Client(null);

        var settingsHtml = await superClient.GetStringAsync("/Admin/Settings?tab=ops");
        var csrf = ExtractCsrf(settingsHtml);

        // Turn ON MaintenanceMode + Global Announcement Banner
        var saveOps = await superClient.PostAsync("/Admin/SaveOpsSettings", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf,
            ["requireConfirmedEmailOnLogin"] = "false",
            ["requireVerifiedPhoneForPublicPosts"] = "true",
            ["maintenanceMode"] = "true",
            ["maintenanceMessage"] = "Nang cap may chu 5 phut",
            ["bannerEnabled"] = "true",
            ["bannerText"] = "Giai Xball Summer Cup 2026 mo dang ky!",
            ["bannerType"] = "success"
        }));
        Assert.Equal(HttpStatusCode.Redirect, saveOps.StatusCode);

        // Save Legal Entity & PolicyVersion No-Code overrides
        var saveLegal = await superClient.PostAsync("/Admin/SaveLegalSettings", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf,
            ["entityName"] = "Cong ty TNHH The thao Xball VN",
            ["taxCode"] = "0109988776",
            ["address"] = "Cau Giay, Ha Noi",
            ["legalRepresentative"] = "Nguyen Hoang Tung",
            ["supportEmail"] = "support@xball.vn",
            ["privacyEmail"] = "dpo@xball.vn",
            ["legalEmail"] = "legal@xball.vn",
            ["securityEmail"] = "sec@xball.vn",
            ["hotline"] = "19008866",
            ["currentPolicyVersion"] = "2026-12-20"
        }));
        Assert.Equal(HttpStatusCode.Redirect, saveLegal.StatusCode);

        // While MaintenanceMode = true: regular visitor gets 503, Admin & /api/health & /Account/Login still get 200
        var anonExplore = await anonClient.GetAsync("/kham-pha");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, anonExplore.StatusCode);
        Assert.Contains("Nang cap may chu 5 phut", await anonExplore.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await anonClient.GetAsync("/api/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonClient.GetAsync("/Account/Login")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await superClient.GetAsync("/Admin/Dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await superClient.GetAsync("/kham-pha")).StatusCode);

        // Turn OFF MaintenanceMode via QuickToggleSetting
        var toggleOff = await superClient.PostAsync("/Admin/QuickToggleSetting", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf,
            ["key"] = SystemSettingKeys.MaintenanceMode,
            ["value"] = "false"
        }));
        Assert.Equal(HttpStatusCode.Redirect, toggleOff.StatusCode);

        // Anonymous visitor now gets 200 with Live Banner AND dynamic Legal Entity + Policy Version!
        var exploreLive = WebUtility.HtmlDecode(await anonClient.GetStringAsync("/kham-pha"));
        Assert.Contains("Giai Xball Summer Cup 2026 mo dang ky!", exploreLive);
        Assert.Contains("Cong ty TNHH The thao Xball VN", exploreLive);
        Assert.Contains("0109988776", exploreLive);

        var privacyLive = WebUtility.HtmlDecode(await anonClient.GetStringAsync("/Home/Privacy"));
        Assert.Contains("2026-12-20", privacyLive);
        Assert.Contains("dpo@xball.vn", privacyLive);
    }

    // =========================================================================
    // 4. DYNAMIC BANNED KEYWORDS, 24H REPORT TAKEDOWN, QUICKSEARCH & SAFE CSV
    // =========================================================================

    [Fact]
    public async Task DynamicKeywords_ModerationTakedown_QuickSearch_AndFormulaSafeAuditCsv_WorkEndToEnd()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();
        var superId = await SeedUserWithRoleAsync(app, "super-mod@studio.test", AdminRoles.Admin);
        var modId = await SeedUserWithRoleAsync(app, "mod-24h@studio.test", AdminRoles.Admin);

        // Create a matchmaking post + violation report in DB
        Guid postId = Guid.NewGuid();
        Guid reportId = Guid.NewGuid();
        await app.WithDb(async db =>
        {
            db.MatchmakingPosts.Add(new MatchmakingPost
            {
                Id = postId,
                TeamId = app.TeamA,
                Area = "Cau Giay",
                MatchDate = DateTime.UtcNow.AddDays(1),
                StartTime = TimeSpan.FromHours(19),
                EndTime = TimeSpan.FromHours(20.5),
                Notes = "Bai dang vi pham cho xu ly",
                Status = MatchmakingStatus.Open
            });
            db.ContentViolationReports.Add(new ContentViolationReport
            {
                Id = reportId,
                ReporterUserId = "member",
                TargetType = "MatchmakingPost",
                TargetId = postId,
                ReasonCategory = "Gambling",
                Details = "Co dau hieu ca do",
                Status = ContentReportStatus.Pending,
                CreatedAtUtc = DateTime.UtcNow.AddHours(-2)
            });
            db.AdminAuditLogs.Add(new AdminAuditLog
            {
                ActorUserId = superId,
                ActorEmail = "super-mod@studio.test",
                ActorRole = AdminRoles.Admin,
                Action = "TEST.FORMULA",
                TargetType = "System",
                Reason = "=CMD|' /C calc'!A0"
            });
            await db.SaveChangesAsync();
        });

        using var modClient = app.Client(modId);
        var modHtml = await modClient.GetStringAsync("/Admin/Moderation");
        var modCsrf = ExtractCsrf(modHtml);

        // 4a. ContentModerator adds dynamic banned keyword "sunwin88"
        var addKw = await modClient.PostAsync("/Admin/AddBannedKeyword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = modCsrf,
            ["keyword"] = "SunWin88",
            ["category"] = "Gambling"
        }));
        Assert.Equal(HttpStatusCode.Redirect, addKw.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var moderation = scope.ServiceProvider.GetRequiredService<IContentModerationService>();
            var check = moderation.EvaluateText("Moi vao choi sunwin88 ngay hom nay");
            Assert.False(check.IsAllowed);
            Assert.Equal("dynamic:sunwin88", check.MatchedRule);
        }

        // 4b. ContentModerator takes down offending MatchmakingPost within 24h SLA
        var resolveRes = await modClient.PostAsync("/Admin/ResolveViolationReport", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = modCsrf,
            ["reportId"] = reportId.ToString(),
            ["status"] = ContentReportStatus.ActionTaken.ToString(),
            ["takedownContent"] = "true",
            ["lockAuthor"] = "false",
            ["adminNote"] = "Da go bai theo ND 147"
        }));
        Assert.Equal(HttpStatusCode.Redirect, resolveRes.StatusCode);

        await app.WithDb(async db =>
        {
            var post = await db.MatchmakingPosts.FindAsync(postId);
            Assert.Equal(MatchmakingStatus.Cancelled, post!.Status);
            var rpt = await db.ContentViolationReports.FindAsync(reportId);
            Assert.Equal(ContentReportStatus.ActionTaken, rpt!.Status);
        });

        // 4c. SuperAdmin tests Ctrl+K QuickSearch JSON & Formula-Safe Audit CSV Export
        using var superClient = app.Client(superId);
        var searchJson = await superClient.GetStringAsync("/Admin/QuickSearch?q=super-mod");
        using (var doc = JsonDocument.Parse(searchJson))
        {
            Assert.True(doc.RootElement.GetProperty("items").GetArrayLength() >= 1);
        }

        var csvRes = await superClient.GetAsync("/Admin/ExportAuditCsv");
        Assert.Equal(HttpStatusCode.OK, csvRes.StatusCode);
        Assert.Contains("no-store", csvRes.Headers.CacheControl?.ToString() ?? "");
        var csvText = await csvRes.Content.ReadAsStringAsync();
        Assert.Contains("\"'=CMD|' /C calc'!A0\"", csvText); // Neutralized CWE-1236 formula injection!
    }
}
