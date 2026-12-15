using System.Net;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using AloBall.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AloBall.Tests;

public class TeamStaffRolePermissionsTests
{
    [Fact]
    public async Task TeamAuthorization_TreasurerAndStatistician_HaveScopedTeamPermissions_AndStayPlayerAccount()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        Guid teamId;
        string treasurerUserId;
        string statsUserId;

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var team = await db.Teams.FirstAsync();
            teamId = team.Id;

            var treasurer = new ApplicationUser
            {
                Id = Guid.NewGuid().ToString(),
                UserName = "thuquy.test@xball.vn",
                NormalizedUserName = "THUQUY.TEST@xball.vn",
                Email = "thuquy.test@xball.vn",
                NormalizedEmail = "THUQUY.TEST@xball.vn",
                FullName = "Nguyễn Thủ Quỹ",
                EmailConfirmed = true
            };
            var stats = new ApplicationUser
            {
                Id = Guid.NewGuid().ToString(),
                UserName = "thongke.test@xball.vn",
                NormalizedUserName = "THONGKE.TEST@xball.vn",
                Email = "thongke.test@xball.vn",
                NormalizedEmail = "THONGKE.TEST@xball.vn",
                FullName = "Trần Thống Kê",
                EmailConfirmed = true
            };

            db.Users.AddRange(treasurer, stats);
            db.TeamMembers.AddRange(
                new TeamMember { TeamId = teamId, UserId = treasurer.Id, Role = TeamRole.Treasurer },
                new TeamMember { TeamId = teamId, UserId = stats.Id, Role = TeamRole.Statistician }
            );
            await db.SaveChangesAsync();

            treasurerUserId = treasurer.Id;
            statsUserId = stats.Id;

            var auth = scope.ServiceProvider.GetRequiredService<ITeamAuthorizationService>();

            // Account-level role stays Player (3-account architecture preserved)
            Assert.Equal(AdminRoles.Player, await auth.GetAccountRoleAsync(treasurerUserId));
            Assert.Equal(AdminRoles.Player, await auth.GetAccountRoleAsync(statsUserId));

            // Treasurer: Finance YES, Stats NO, Core Manager NO
            Assert.True(await auth.HasFinanceAccessAsync(teamId, treasurerUserId));
            Assert.False(await auth.HasStatsAccessAsync(teamId, treasurerUserId));
            Assert.False(await auth.HasManagerAccessAsync(teamId, treasurerUserId));

            // Statistician: Stats YES, Finance NO, Core Manager NO
            Assert.True(await auth.HasStatsAccessAsync(teamId, statsUserId));
            Assert.False(await auth.HasFinanceAccessAsync(teamId, statsUserId));
            Assert.False(await auth.HasManagerAccessAsync(teamId, statsUserId));
        }

        // HTTP-level verification for Treasurer
        using var treasurerClient = app.Client(treasurerUserId);
        var treasurerCsv = await treasurerClient.GetAsync($"/Finance/ExportCsv?teamId={teamId}");
        Assert.Equal(HttpStatusCode.OK, treasurerCsv.StatusCode);

        var treasurerEditTeam = await treasurerClient.GetAsync($"/Teams/Edit/{teamId}");
        Assert.Equal(HttpStatusCode.Forbidden, treasurerEditTeam.StatusCode);

        // HTTP-level verification for Statistician
        using var statsClient = app.Client(statsUserId);
        var statsCsv = await statsClient.GetAsync($"/Finance/ExportCsv?teamId={teamId}");
        Assert.Equal(HttpStatusCode.Forbidden, statsCsv.StatusCode);

        var statsEditTeam = await statsClient.GetAsync($"/Teams/Edit/{teamId}");
        Assert.Equal(HttpStatusCode.Forbidden, statsEditTeam.StatusCode);

        var statsFireKeeping = await statsClient.GetAsync($"/FireKeeping/Index?teamId={teamId}");
        Assert.Equal(HttpStatusCode.OK, statsFireKeeping.StatusCode);
    }

    [Fact]
    public async Task Leader_CanAssignTreasurerAndStatistician_ViaUpdateMemberTeamRole()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        Guid teamId;
        Guid playerId;
        string leaderEmail;
        string targetUserId;

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var ownerMember = await db.TeamMembers
                .Include(m => m.User)
                .FirstAsync(m => m.Role == TeamRole.Owner);
            teamId = ownerMember.TeamId;
            leaderEmail = ownerMember.UserId;

            var targetUser = new ApplicationUser
            {
                Id = Guid.NewGuid().ToString(),
                UserName = "player.staff@xball.vn",
                NormalizedUserName = "PLAYER.STAFF@xball.vn",
                Email = "player.staff@xball.vn",
                NormalizedEmail = "PLAYER.STAFF@xball.vn",
                FullName = "Phạm Cán Sự",
                EmailConfirmed = true
            };
            db.Users.Add(targetUser);
            var player = new Player
            {
                TeamId = teamId,
                FullName = "Phạm Cán Sự",
                Position = "Tiền vệ",
                LinkedUserId = targetUser.Id,
                IsActive = true
            };
            db.Players.Add(player);
            db.TeamMembers.Add(new TeamMember { TeamId = teamId, UserId = targetUser.Id, Role = TeamRole.Member });
            await db.SaveChangesAsync();

            playerId = player.Id;
            targetUserId = targetUser.Id;
        }

        using var leaderClient = app.Client(leaderEmail);
        var playersPage = await leaderClient.GetStringAsync($"/Teams/Players?teamId={teamId}");
        Assert.Contains("UpdateMemberTeamRole", playersPage);
        Assert.Contains("Thủ quỹ", playersPage);
        Assert.Contains("Thống kê", playersPage);

        // Assign Treasurer (3)
        var resTreasurer = await app.Post(leaderClient, "/Teams/UpdateMemberTeamRole", new Dictionary<string, string>
        {
            ["teamId"] = teamId.ToString(),
            ["playerId"] = playerId.ToString(),
            ["role"] = ((int)TeamRole.Treasurer).ToString()
        });
        Assert.Equal(HttpStatusCode.Redirect, resTreasurer.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var member = await db.TeamMembers.FirstAsync(m => m.TeamId == teamId && m.UserId == targetUserId);
            Assert.Equal(TeamRole.Treasurer, member.Role);
        }

        // Switch to Statistician (4)
        var resStats = await app.Post(leaderClient, "/Teams/UpdateMemberTeamRole", new Dictionary<string, string>
        {
            ["teamId"] = teamId.ToString(),
            ["playerId"] = playerId.ToString(),
            ["role"] = ((int)TeamRole.Statistician).ToString()
        });
        Assert.Equal(HttpStatusCode.Redirect, resStats.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var member = await db.TeamMembers.FirstAsync(m => m.TeamId == teamId && m.UserId == targetUserId);
            Assert.Equal(TeamRole.Statistician, member.Role);
        }

        // Workspace displays Ban cán sự with Thủ quỹ & Thống kê
        var workspaceHtml = await leaderClient.GetStringAsync($"/Teams/Dashboard/{teamId}");
        Assert.Contains("BAN CÁN SỰ", workspaceHtml);
        Assert.Contains("Thủ quỹ:", workspaceHtml);
        Assert.Contains("Thống kê:", workspaceHtml);
    }
}
