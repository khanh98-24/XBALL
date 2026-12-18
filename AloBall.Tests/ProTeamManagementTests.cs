using System.Net;
using System.Text.Json;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AloBall.Tests;

public class ProTeamManagementTests
{
    [Fact]
    public async Task Phase1_TeamsIndexHidesCreateForPlayer_AndWorkspaceHasTwoSections()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        // Seed role Player cho 'member'
        using (var scope = app.Services.CreateScope())
        {
            var rm = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            if (!await rm.RoleExistsAsync(AdminRoles.Player))
                await rm.CreateAsync(new IdentityRole(AdminRoles.Player));
            var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var u = await um.FindByIdAsync("member");
            await um.AddToRoleAsync(u!, AdminRoles.Player);
        }

        using var memberClient = app.Client("member");
        var idxHtml = WebUtility.HtmlDecode(await memberClient.GetStringAsync("/Teams"));
        Assert.DoesNotContain(">Tạo đội mới", idxHtml);
        Assert.Contains("Phòng thay đồ của tôi", idxHtml);
        Assert.DoesNotContain(">Quản lý đội", idxHtml);

        var memberWsHtml = WebUtility.HtmlDecode(await memberClient.GetStringAsync($"/Teams/Dashboard/{app.TeamA}"));
        Assert.Contains("playerLockerRoot", memberWsHtml);
        Assert.DoesNotContain("teamHubPanelManage", memberWsHtml);
        Assert.Contains("Bình chọn nhanh trong đội", memberWsHtml);

        using var ownerClient = app.Client("owner");
        var ownerWsHtml = WebUtility.HtmlDecode(await ownerClient.GetStringAsync($"/Teams/Dashboard/{app.TeamA}"));
        Assert.Contains("teamHubPanelManage", ownerWsHtml);
        Assert.Contains("teamHubPanelInfo", ownerWsHtml);
    }

    [Fact]
    public async Task Phase1And2_RepeatLastSession_MarkAllAttending_AndInjuredPlayerExemption()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        var injuredPlayerId = Guid.NewGuid();
        var oldSessionId = Guid.NewGuid();
        await app.WithDb(async db =>
        {
            db.Users.Add(new ApplicationUser { Id = "injuredUser", UserName = "injured@test.local", FullName = "Nguyễn Chấn Thương" });
            db.TeamMembers.Add(new TeamMember { TeamId = app.TeamA, UserId = "injuredUser", Role = TeamRole.Member });
            db.Players.Add(new Player
            {
                Id = injuredPlayerId,
                TeamId = app.TeamA,
                FullName = "Nguyễn Chấn Thương",
                LinkedUserId = "injuredUser",
                IsActive = true,
                AvailabilityStatus = PlayerAvailabilityStatus.Injured
            });
            var dt = DateTime.Now.Date.AddDays(1).AddHours(19);
            db.AttendanceSessions.Add(new AttendanceSession
            {
                Id = oldSessionId,
                TeamId = app.TeamA,
                Title = "Đá thứ 4 hàng tuần",
                PitchName = "Sân PVV",
                PitchType = "7 người",
                SessionDateTime = dt,
                ResponseDeadline = dt.AddHours(-5),
                StatisticalPeriod = dt.ToString("yyyy-MM"),
                Status = SessionStatus.Draft
            });
            await db.SaveChangesAsync();
        });

        using var ownerClient = app.Client("owner");

        // 1. Lặp lại buổi tuần trước
        var repeatRes = await app.Post(ownerClient, "/Attendance/RepeatLastSession", new() { ["teamId"] = app.TeamA.ToString() });
        Assert.Equal(HttpStatusCode.Redirect, repeatRes.StatusCode);

        Guid newSessionId = Guid.Empty;
        Guid attendingRecordId = Guid.Empty;
        await app.WithDb(async db =>
        {
            var repeated = await db.AttendanceSessions
                .Include(s => s.Records)
                .Where(s => s.TeamId == app.TeamA && s.Id != app.Session && s.Id != oldSessionId)
                .OrderByDescending(s => s.SessionDateTime)
                .FirstOrDefaultAsync();
            Assert.NotNull(repeated);
            newSessionId = repeated!.Id;

            var injuredRec = repeated.Records.FirstOrDefault(r => r.PlayerId == injuredPlayerId);
            Assert.NotNull(injuredRec);
            Assert.Equal(ResponseStatus.Excused, injuredRec!.Response);

            var healthyRec = repeated.Records.First(r => r.PlayerId == app.PlayerA);
            healthyRec.Response = ResponseStatus.Attending;
            attendingRecordId = healthyRec.Id;
            await db.SaveChangesAsync();
        });

        // 2. 1 chạm "Tất cả đi được -> Có mặt"
        ownerClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        var bulkRes = await app.Post(ownerClient, "/Attendance/MarkAllAttendingAsPresent", new() { ["sessionId"] = newSessionId.ToString() });
        Assert.Equal(HttpStatusCode.OK, bulkRes.StatusCode);

        await app.WithDb(async db =>
        {
            var rec = await db.AttendanceRecords.FindAsync(attendingRecordId);
            Assert.Equal(ActualStatus.Present, rec!.Actual);
        });
    }

    [Fact]
    public async Task Phase2_TeamPoll_And_PlayerAvailabilityToggle_WorkViaAjax()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        using var ownerClient = app.Client("owner");
        ownerClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");

        // 1. UpdatePlayerAvailability
        var availRes = await app.Post(ownerClient, "/Teams/UpdatePlayerAvailability", new()
        {
            ["teamId"] = app.TeamA.ToString(),
            ["playerId"] = app.PlayerA.ToString(),
            ["status"] = ((int)PlayerAvailabilityStatus.OnLeave).ToString()
        });
        Assert.Equal(HttpStatusCode.OK, availRes.StatusCode);
        await app.WithDb(async db => Assert.Equal(PlayerAvailabilityStatus.OnLeave, (await db.Players.FindAsync(app.PlayerA))!.AvailabilityStatus));

        // 2. CreatePoll -> VotePoll -> ClosePoll
        var createPoll = await app.Post(ownerClient, "/Teams/CreatePoll", new()
        {
            ["teamId"] = app.TeamA.ToString(),
            ["question"] = "Tuần này đá 19h hay 20h?",
            ["options"] = "19h00"
        });
        // Send 2 options with explicit form content
        var detailHtml = await ownerClient.GetStringAsync($"/Teams/Dashboard/{app.TeamA}");
        var match = System.Text.RegularExpressions.Regex.Match(detailHtml, @"__RequestVerificationToken[^>]+value=""([^""]+)""");
        var formContent = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("__RequestVerificationToken", match.Groups[1].Value),
            new KeyValuePair<string, string>("teamId", app.TeamA.ToString()),
            new KeyValuePair<string, string>("question", "Tuần này đá 19h hay 20h?"),
            new KeyValuePair<string, string>("options", "19h00"),
            new KeyValuePair<string, string>("options", "20h00")
        });
        var req = new HttpRequestMessage(HttpMethod.Post, "/Teams/CreatePoll") { Content = formContent };
        req.Headers.Add("X-Requested-With", "XMLHttpRequest");
        var pollResp = await ownerClient.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, pollResp.StatusCode);
        using var pollDoc = JsonDocument.Parse(await pollResp.Content.ReadAsStringAsync());
        var pollId = pollDoc.RootElement.GetProperty("pollId").GetGuid();
        var opt0Id = pollDoc.RootElement.GetProperty("options")[0].GetProperty("id").GetGuid();

        using var memberClient = app.Client("member");
        memberClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        var voteRes = await app.Post(memberClient, "/Teams/VotePoll", new()
        {
            ["pollId"] = pollId.ToString(),
            ["optionId"] = opt0Id.ToString()
        });
        Assert.Equal(HttpStatusCode.OK, voteRes.StatusCode);
        using var voteDoc = JsonDocument.Parse(await voteRes.Content.ReadAsStringAsync());
        Assert.Equal(1, voteDoc.RootElement.GetProperty("totalVotes").GetInt32());
        Assert.Equal(100, voteDoc.RootElement.GetProperty("options")[0].GetProperty("pct").GetInt32());

        var closeRes = await app.Post(ownerClient, "/Teams/ClosePoll", new() { ["pollId"] = pollId.ToString() });
        Assert.Equal(HttpStatusCode.OK, closeRes.StatusCode);
    }

    [Fact]
    public async Task Phase3_MotmVote_SeasonStats_And_ConsolidatedFinanceVietQr()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        await app.WithDb(async db =>
        {
            var teamA = await db.Teams.FindAsync(app.TeamA);
            teamA!.BankCode = "VCB";
            teamA.AccountNumber = "0123456789";
            teamA.AccountHolderName = "NGUYEN VAN CHU TICH";

            var exp = new MatchExpense
            {
                MatchId = app.Match,
                TeamId = app.TeamA,
                PitchFee = 600000m,
                MatchTotalPayable = 600000m,
                MatchPerPersonShare = 100000m
            };
            db.MatchExpenses.Add(exp);
            db.MatchExpenseShares.Add(new MatchExpenseShare
            {
                MatchExpenseId = exp.Id,
                PlayerId = app.PlayerA,
                LinkedUserId = "member",
                MatchAmount = 100000m,
                TotalAmount = 100000m,
                PaymentStatus = ExpenseSharePaymentStatus.Unpaid
            });
            await db.SaveChangesAsync();
        });

        using var memberClient = app.Client("member");
        memberClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");

        // 1. Vote MOTM
        var motmRes = await app.Post(memberClient, "/Matches/VoteMotm", new()
        {
            ["matchId"] = app.Match.ToString(),
            ["nomineePlayerId"] = app.PlayerA.ToString()
        });
        Assert.Equal(HttpStatusCode.OK, motmRes.StatusCode);
        using var motmDoc = JsonDocument.Parse(await motmRes.Content.ReadAsStringAsync());
        Assert.Equal(1, motmDoc.RootElement.GetProperty("totalVotes").GetInt32());

        // 2. Outsider cannot vote MOTM
        using var outsiderClient = app.Client("outsider");
        outsiderClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        var outsiderMotm = await app.Post(outsiderClient, "/Matches/VoteMotm", new()
        {
            ["matchId"] = app.Match.ToString(),
            ["nomineePlayerId"] = app.PlayerA.ToString()
        });
        Assert.Equal(HttpStatusCode.Forbidden, outsiderMotm.StatusCode);

        // 3. Matches/Index shows Season Stats
        var matchesHtml = await memberClient.GetStringAsync($"/Matches?teamId={app.TeamA}");
        Assert.Contains("clubSeasonStatsBand", matchesHtml);
        Assert.Contains("CẦU THỦ HAY NHẤT (MOTM)", matchesHtml);

        // 4. Finance/TeamReport shows Consolidated Personal Debt VietQR & Transparent Receipts tab
        var financeHtml = await memberClient.GetStringAsync($"/Finance/TeamReport?teamId={app.TeamA}");
        Assert.Contains("CÔNG NỢ CÁ NHÂN CỦA BẠN", financeHtml);
        Assert.Contains("100,000đ", financeHtml);
        Assert.Contains("img.vietqr.io", financeHtml);
        Assert.Contains("Hóa Đơn &amp; Thu Chi Minh Bạch", financeHtml);

        // 5. Leader sends 1-tap SplitBill reminder
        using var ownerClient = app.Client("owner");
        ownerClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        var remRes = await app.Post(ownerClient, "/Matches/SendSplitBillReminders", new()
        {
            ["matchId"] = app.Match.ToString(),
            ["teamId"] = app.TeamA.ToString()
        });
        Assert.Equal(HttpStatusCode.OK, remRes.StatusCode);
        using var remDoc = JsonDocument.Parse(await remRes.Content.ReadAsStringAsync());
        Assert.Equal(1, remDoc.RootElement.GetProperty("remindedCount").GetInt32());
    }

    [Fact]
    public async Task ZaloStylePoll_MultiChoice_AddOption_AndMemberVoteChange()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        using var ownerClient = app.Client("owner");
        ownerClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        using var memberClient = app.Client("member");
        memberClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");

        // 1. Leader tạo bình chọn kiểu Zalo: chọn nhiều + cho thành viên thêm phương án + không ẩn danh
        var ownerDashHtml = await ownerClient.GetStringAsync($"/Teams/Dashboard/{app.TeamA}");
        var ownerToken = System.Text.RegularExpressions.Regex.Match(ownerDashHtml, @"__RequestVerificationToken[^>]+value=""([^""]+)""").Groups[1].Value;
        var createForm = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", ownerToken),
            new("teamId", app.TeamA.ToString()),
            new("question", "Tăng 2 ăn gì anh em?"),
            new("options", "Lẩu bò"),
            new("options", "Bia hơi"),
            new("allowMultipleChoices", "true"),
            new("allowAddOptions", "true"),
            new("isAnonymous", "false"),
            new("durationPreset", "24h")
        };
        var createRes = await ownerClient.PostAsync("/Teams/CreatePoll", new FormUrlEncodedContent(createForm));
        Assert.Equal(HttpStatusCode.OK, createRes.StatusCode);
        using var createDoc = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync());
        Assert.True(createDoc.RootElement.GetProperty("success").GetBoolean());
        var pollId = createDoc.RootElement.GetProperty("pollId").GetGuid();
        var opt1 = createDoc.RootElement.GetProperty("options")[0].GetProperty("id").GetGuid();
        var opt2 = createDoc.RootElement.GetProperty("options")[1].GetProperty("id").GetGuid();

        // 2. Thành viên (không phải người tạo) tự thêm phương án mới
        var addRes = await app.Post(memberClient, "/Teams/AddPollOption", new()
        {
            ["pollId"] = pollId.ToString(),
            ["label"] = "Nướng than hoa"
        });
        Assert.Equal(HttpStatusCode.OK, addRes.StatusCode);
        using var addDoc = JsonDocument.Parse(await addRes.Content.ReadAsStringAsync());
        var addedOpts = addDoc.RootElement.GetProperty("poll").GetProperty("options");
        Assert.Equal(3, addedOpts.GetArrayLength());
        var opt3 = addedOpts[2].GetProperty("id").GetGuid();

        // 3. Thành viên chọn nhiều phương án (opt1 + opt3)
        var memberDashHtml = await memberClient.GetStringAsync($"/Teams/Dashboard/{app.TeamA}");
        var memberToken = System.Text.RegularExpressions.Regex.Match(memberDashHtml, @"__RequestVerificationToken[^>]+value=""([^""]+)""").Groups[1].Value;
        var voteForm = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", memberToken),
            new("pollId", pollId.ToString()),
            new("optionIds", opt1.ToString()),
            new("optionIds", opt3.ToString())
        };
        var voteRes = await memberClient.PostAsync("/Teams/VotePoll", new FormUrlEncodedContent(voteForm));
        Assert.Equal(HttpStatusCode.OK, voteRes.StatusCode);
        using var voteDoc = JsonDocument.Parse(await voteRes.Content.ReadAsStringAsync());
        Assert.Equal(2, voteDoc.RootElement.GetProperty("totalVotes").GetInt32());
        Assert.Equal(1, voteDoc.RootElement.GetProperty("totalVoters").GetInt32());

        // 4. Thành viên đổi bình chọn sang chỉ opt2 → không trùng phiếu cũ
        var changeForm = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", memberToken),
            new("pollId", pollId.ToString()),
            new("optionIds", opt2.ToString())
        };
        var changeRes = await memberClient.PostAsync("/Teams/VotePoll", new FormUrlEncodedContent(changeForm));
        Assert.Equal(HttpStatusCode.OK, changeRes.StatusCode);
        using var changeDoc = JsonDocument.Parse(await changeRes.Content.ReadAsStringAsync());
        Assert.Equal(1, changeDoc.RootElement.GetProperty("totalVotes").GetInt32());
        Assert.Equal(1, changeDoc.RootElement.GetProperty("totalVoters").GetInt32());
        Assert.Equal(opt2, changeDoc.RootElement.GetProperty("myOptionId").GetGuid());

        // 5. Thành viên bấm "Bỏ bình chọn" → xóa hết phiếu, tổng người tham gia về 0
        var unvoteRes = await app.Post(memberClient, "/Teams/UnvotePoll", new()
        {
            ["pollId"] = pollId.ToString()
        });
        Assert.Equal(HttpStatusCode.OK, unvoteRes.StatusCode);
        using var unvoteDoc = JsonDocument.Parse(await unvoteRes.Content.ReadAsStringAsync());
        Assert.Equal(0, unvoteDoc.RootElement.GetProperty("poll").GetProperty("totalVotes").GetInt32());
        Assert.Equal(0, unvoteDoc.RootElement.GetProperty("poll").GetProperty("totalVoters").GetInt32());

        // 6. API LatestPoll trả về đúng trạng thái mới nhất
        var latestRes = await ownerClient.GetAsync($"/Teams/LatestPoll?teamId={app.TeamA}");
        Assert.Equal(HttpStatusCode.OK, latestRes.StatusCode);
        using var latestDoc = JsonDocument.Parse(await latestRes.Content.ReadAsStringAsync());
        Assert.Equal(pollId, latestDoc.RootElement.GetProperty("poll").GetProperty("pollId").GetGuid());
        Assert.Equal(0, latestDoc.RootElement.GetProperty("poll").GetProperty("totalVotes").GetInt32());
    }
}
