using System.Net;
using System.Text.Json;
using AloBall.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Tests;

public class TeamInviteCodeTests
{
    [Fact]
    public async Task ExistingPlayerInAnotherTeam_CanAcceptTeamInvite_OneTapWithExistingProfile()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        // Thiết lập mã mời cho TeamB và tạo hồ sơ có sẵn cho 'member' ở TeamA (đã seed sẵn PlayerA)
        await app.WithDb(async db =>
        {
            var teamB = await db.Teams.FindAsync(app.TeamB);
            teamB!.JoinInviteCode = "TB-998877";
            teamB.IsInviteCodeEnabled = true;

            var playerA = await db.Players.FindAsync(app.PlayerA);
            playerA!.Position = "Tiền vệ trung tâm";
            playerA.KitNumber = 8;
            playerA.ShirtSize = "L";
            await db.SaveChangesAsync();
        });

        using var memberClient = app.Client("member");

        // 1. Dán mã mời ở /Teams/JoinByInviteCode -> redirect sang /Teams/Join?code=TB-998877
        var lookup = await app.Post(memberClient, "/Teams/JoinByInviteCode", new() { ["inviteCode"] = "TB-998877" });
        Assert.Equal(HttpStatusCode.Redirect, lookup.StatusCode);
        Assert.Contains("/Teams/Join?code=TB-998877", lookup.Headers.Location?.ToString());

        // 2. Mở GET /Teams/Join?code=TB-998877 -> nhận diện Case A (đã có thông tin, hiện nút 1 chạm)
        var joinPage = await memberClient.GetAsync("/Teams/Join?code=TB-998877");
        Assert.Equal(HttpStatusCode.OK, joinPage.StatusCode);
        var html = await joinPage.Content.ReadAsStringAsync();
        Assert.Contains("Chấp nhận vào", html);

        // 3. Bấm Chấp nhận 1 chạm (không cần nhập lại thông tin) -> tự kế thừa thông tin hiện có và vào TeamB
        var accept = await app.Post(memberClient, "/Teams/AcceptTeamInvite", new()
        {
            ["InviteCode"] = "TB-998877"
        });
        Assert.Equal(HttpStatusCode.Redirect, accept.StatusCode);

        await app.WithDb(async db =>
        {
            Assert.True(await db.TeamMembers.AnyAsync(tm => tm.TeamId == app.TeamB && tm.UserId == "member"));
            var newPlayer = await db.Players.FirstOrDefaultAsync(p => p.TeamId == app.TeamB && p.LinkedUserId == "member");
            Assert.NotNull(newPlayer);
            Assert.Equal("Cầu thủ A", newPlayer!.FullName);
            Assert.Equal("Tiền vệ trung tâm", newPlayer.Position);
            Assert.Equal(8, newPlayer.KitNumber);
            Assert.Equal("L", newPlayer.ShirtSize);
        });
    }

    [Fact]
    public async Task NewPlayerWithoutProfile_FillsInfoAndJoinsTeam_AndSavesProfileForNextTime()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        await app.WithDb(async db =>
        {
            db.Users.Add(new ApplicationUser { Id = "rookie", UserName = "rookie@test.local", FullName = "" });
            var teamA = await db.Teams.FindAsync(app.TeamA);
            teamA!.JoinInviteCode = "KLB-NEW123";
            teamA.IsInviteCodeEnabled = true;
            await db.SaveChangesAsync();
        });

        using var rookieClient = app.Client("rookie");

        // 1. Mở GET /Teams/Join?code=KLB-NEW123 -> Case B (hiện form nhập thông tin)
        var joinPage = await rookieClient.GetAsync("/Teams/Join?code=KLB-NEW123");
        Assert.Equal(HttpStatusCode.OK, joinPage.StatusCode);
        var html = await joinPage.Content.ReadAsStringAsync();
        Assert.Contains("Nhập thông tin cầu thủ của bạn", html);

        // 2. Nhập thông tin & bấm Hoàn tất -> tạo Player, TeamMember và lưu ngược thông tin vào ApplicationUser
        var accept = await app.Post(rookieClient, "/Teams/AcceptTeamInvite", new()
        {
            ["InviteCode"] = "KLB-NEW123",
            ["FullName"] = "Trần Tân Binh",
            ["PrimaryPosition"] = "Tiền đạo cắm",
            ["KitNumber"] = "19",
            ["ShirtName"] = "TAN BINH",
            ["ShirtSize"] = "XL",
            ["PreferredFoot"] = "Chân phải"
        });
        Assert.Equal(HttpStatusCode.Redirect, accept.StatusCode);

        await app.WithDb(async db =>
        {
            Assert.True(await db.TeamMembers.AnyAsync(tm => tm.TeamId == app.TeamA && tm.UserId == "rookie"));
            var p = await db.Players.FirstOrDefaultAsync(x => x.TeamId == app.TeamA && x.LinkedUserId == "rookie");
            Assert.NotNull(p);
            Assert.Equal("Trần Tân Binh", p!.FullName);
            Assert.Equal("Tiền đạo cắm", p.Position);
            Assert.Equal(19, p.KitNumber);

            var u = await db.Users.FindAsync("rookie");
            Assert.Equal("Trần Tân Binh", u!.FullName);
            Assert.Equal("Tiền đạo cắm", u.PrimaryPosition);
            Assert.True(u.HasCompletedOnboarding);
        });
    }

    [Fact]
    public async Task LeaderCanRegenerateAndToggleTeamInviteCode()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        using var ownerClient = app.Client("owner");
        ownerClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");

        var regen = await app.Post(ownerClient, "/Teams/RegenerateTeamInviteCode", new() { ["teamId"] = app.TeamA.ToString() });
        Assert.Equal(HttpStatusCode.OK, regen.StatusCode);
        using var regenDoc = JsonDocument.Parse(await regen.Content.ReadAsStringAsync());
        var newCode = regenDoc.RootElement.GetProperty("code").GetString();
        Assert.False(string.IsNullOrWhiteSpace(newCode));

        // Khóa mã mời
        var disable = await app.Post(ownerClient, "/Teams/ToggleTeamInviteCode", new()
        {
            ["teamId"] = app.TeamA.ToString(),
            ["enabled"] = "false"
        });
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);

        using var outsiderClient = app.Client("outsider");
        var blockedJoin = await outsiderClient.GetAsync($"/Teams/Join?code={newCode}");
        Assert.Equal(HttpStatusCode.Redirect, blockedJoin.StatusCode);
        await app.WithDb(async db => Assert.False(await db.TeamMembers.AnyAsync(tm => tm.TeamId == app.TeamA && tm.UserId == "outsider")));
    }
}
