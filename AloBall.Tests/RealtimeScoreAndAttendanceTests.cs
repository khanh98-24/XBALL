using System.Net;
using System.Text.Json;
using AloBall.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Tests;

public class RealtimeScoreAndAttendanceTests
{
    [Fact]
    public async Task MatchParticipant_CanUpdateScore_ViaAjax_AndOutsiderIsForbidden()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        // Member (cầu thủ tham gia trận) được cập nhật tỉ số qua AJAX (không redirect)
        using var memberClient = app.Client("member");
        memberClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        memberClient.DefaultRequestHeaders.Add("Accept", "application/json");

        var initialRev = 0;
        await app.WithDb(async db => initialRev = (await db.Matches.FindAsync(app.Match))!.Revision);

        var res = await app.Post(memberClient, "/Matches/UpdateScore", new()
        {
            ["matchId"] = app.Match.ToString(),
            ["scoreA"] = "4",
            ["scoreB"] = "2",
            ["expectedRevision"] = initialRev.ToString(),
            ["clientRequestId"] = Guid.NewGuid().ToString("N")
        });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(4, doc.RootElement.GetProperty("data").GetProperty("scoreA").GetInt32());
        Assert.Equal(2, doc.RootElement.GetProperty("data").GetProperty("scoreB").GetInt32());

        // Outsider (không thuộc đội A/B và không tham gia trận) bị chặn 403
        using var outsiderClient = app.Client("outsider");
        outsiderClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        var outsiderRes = await app.Post(outsiderClient, "/Matches/UpdateScore", new()
        {
            ["matchId"] = app.Match.ToString(),
            ["scoreA"] = "9",
            ["scoreB"] = "9"
        });
        Assert.Equal(HttpStatusCode.Forbidden, outsiderRes.StatusCode);
    }

    [Fact]
    public async Task SimultaneousScoreUpdates_DeduplicateSameScore_AndConflictOnDifferentScore()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        var initialRev = 0;
        await app.WithDb(async db => initialRev = (await db.Matches.FindAsync(app.Match))!.Revision);

        using var ownerClient = app.Client("owner");
        ownerClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        ownerClient.DefaultRequestHeaders.Add("Accept", "application/json");

        using var memberClient = app.Client("member");
        memberClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        memberClient.DefaultRequestHeaders.Add("Accept", "application/json");

        // 1. Người thứ nhất cập nhật 3-1 trên expectedRevision = initialRev
        var first = await app.Post(ownerClient, "/Matches/UpdateScore", new()
        {
            ["matchId"] = app.Match.ToString(),
            ["scoreA"] = "3",
            ["scoreB"] = "1",
            ["expectedRevision"] = initialRev.ToString(),
            ["clientRequestId"] = Guid.NewGuid().ToString("N")
        });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        // 2. Người thứ hai cũng bấm lưu cùng tỉ số 3-1 với revision cũ -> gộp thành công, deduplicated = true
        var sameScore = await app.Post(memberClient, "/Matches/UpdateScore", new()
        {
            ["matchId"] = app.Match.ToString(),
            ["scoreA"] = "3",
            ["scoreB"] = "1",
            ["expectedRevision"] = initialRev.ToString(),
            ["clientRequestId"] = Guid.NewGuid().ToString("N")
        });
        Assert.Equal(HttpStatusCode.OK, sameScore.StatusCode);
        using (var sameDoc = JsonDocument.Parse(await sameScore.Content.ReadAsStringAsync()))
        {
            Assert.True(sameDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.True(sameDoc.RootElement.GetProperty("deduplicated").GetBoolean());
        }

        // 3. Người thứ hai gửi tỉ số KHÁC (2-3) với revision cũ -> 409 Conflict (SCORE_CONFLICT), không ghi đè âm thầm
        var conflict = await app.Post(memberClient, "/Matches/UpdateScore", new()
        {
            ["matchId"] = app.Match.ToString(),
            ["scoreA"] = "2",
            ["scoreB"] = "3",
            ["expectedRevision"] = initialRev.ToString(),
            ["clientRequestId"] = Guid.NewGuid().ToString("N")
        });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using (var conflictDoc = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync()))
        {
            Assert.Equal("SCORE_CONFLICT", conflictDoc.RootElement.GetProperty("code").GetString());
            Assert.Equal(3, conflictDoc.RootElement.GetProperty("currentScoreA").GetInt32());
            Assert.Equal(1, conflictDoc.RootElement.GetProperty("currentScoreB").GetInt32());
        }
    }

    [Fact]
    public async Task AttendanceSelfVote_AutoSyncsActualStatus_AndNudgeNotifiesUnvotedPlayers()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        var draftSessionId = Guid.NewGuid();
        var memberRecordId = Guid.NewGuid();
        var unvotedPlayerId = Guid.NewGuid();
        var unvotedRecordId = Guid.NewGuid();

        await app.WithDb(async db =>
        {
            db.Users.Add(new ApplicationUser { Id = "member2", UserName = "member2@test.local", FullName = "Cầu thủ chưa chọn" });
            db.TeamMembers.Add(new TeamMember { TeamId = app.TeamA, UserId = "member2", Role = TeamRole.Member });
            db.Players.Add(new Player { Id = unvotedPlayerId, TeamId = app.TeamA, FullName = "Cầu thủ chưa chọn", LinkedUserId = "member2", IsActive = true });
            var dt = DateTime.Now.AddDays(2);
            db.AttendanceSessions.Add(new AttendanceSession
            {
                Id = draftSessionId,
                TeamId = app.TeamA,
                Title = "Đá giao hữu cuối tuần",
                SessionDateTime = dt,
                ResponseDeadline = dt.AddHours(-4),
                StatisticalPeriod = dt.ToString("yyyy-MM"),
                Status = SessionStatus.Draft
            });
            db.AttendanceRecords.AddRange(
                new AttendanceRecord { Id = memberRecordId, SessionId = draftSessionId, PlayerId = app.PlayerA, Response = ResponseStatus.NotRecorded, Actual = ActualStatus.NotChecked },
                new AttendanceRecord { Id = unvotedRecordId, SessionId = draftSessionId, PlayerId = unvotedPlayerId, Response = ResponseStatus.NotRecorded, Actual = ActualStatus.NotChecked }
            );
            await db.SaveChangesAsync();
        });

        // 1. Cầu thủ 'member' tự bình chọn Đi được -> tự động đồng bộ Actual = Present
        using var memberClient = app.Client("member");
        memberClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        var voteRes = await app.Post(memberClient, "/Attendance/SubmitSelfVote", new()
        {
            ["recordId"] = memberRecordId.ToString(),
            ["responseStatus"] = ((int)ResponseStatus.Attending).ToString()
        });
        Assert.Equal(HttpStatusCode.OK, voteRes.StatusCode);

        await app.WithDb(async db =>
        {
            var rec = await db.AttendanceRecords.FindAsync(memberRecordId);
            Assert.Equal(ResponseStatus.Attending, rec!.Response);
            // Điểm danh tại sân (Actual) phải giữ nguyên Chưa điểm danh để Lãnh đội xác nhận khi ra sân thực tế
            Assert.Equal(ActualStatus.NotChecked, rec.Actual);
        });

        // 2. Cầu thủ 'member' không được bấm nút thúc giục của lãnh đội -> 403
        var memberNudge = await app.Post(memberClient, "/Attendance/NudgeUnvotedPlayers", new()
        {
            ["sessionId"] = draftSessionId.ToString()
        });
        Assert.Equal(HttpStatusCode.Forbidden, memberNudge.StatusCode);

        // 3. Lãnh đội 'owner' bấm nút thúc giục -> chỉ gửi tới 1 tài khoản chưa bình chọn ('member2')
        using var ownerClient = app.Client("owner");
        ownerClient.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        var nudgeRes = await app.Post(ownerClient, "/Attendance/NudgeUnvotedPlayers", new()
        {
            ["sessionId"] = draftSessionId.ToString()
        });
        Assert.Equal(HttpStatusCode.OK, nudgeRes.StatusCode);
        using var nudgeDoc = JsonDocument.Parse(await nudgeRes.Content.ReadAsStringAsync());
        Assert.True(nudgeDoc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(1, nudgeDoc.RootElement.GetProperty("nudgedCount").GetInt32());
        Assert.Equal(1, nudgeDoc.RootElement.GetProperty("totalUnvoted").GetInt32());
    }

    [Fact]
    public async Task CreateSession_AndCreateInternalMatch_AutomaticallyNotifyTeamMembers()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        using var ownerClient = app.Client("owner");
        var dt = DateTime.Now.AddDays(3);

        // 1. Tạo buổi sinh hoạt mới -> tự động đăng thông báo cho anh em trong đội vào điểm danh
        var createSessionRes = await app.Post(ownerClient, "/Attendance/CreateSession", new()
        {
            ["teamId"] = app.TeamA.ToString(),
            ["title"] = "Sinh hoạt tối thứ 6",
            ["sessionDateTime"] = dt.ToString("yyyy-MM-ddTHH:mm"),
            ["responseDeadline"] = dt.AddHours(-4).ToString("yyyy-MM-ddTHH:mm"),
            ["statisticalPeriod"] = dt.ToString("yyyy-MM"),
            ["pitchName"] = "Sân PVV",
            ["pitchType"] = "7 người"
        });
        Assert.Equal(HttpStatusCode.Redirect, createSessionRes.StatusCode);

        Guid newSessionId = Guid.Empty;
        await app.WithDb(async db =>
        {
            var session = await db.AttendanceSessions.FirstOrDefaultAsync(s => s.Title == "Sinh hoạt tối thứ 6");
            Assert.NotNull(session);
            newSessionId = session!.Id;

            var announcements = await db.TeamMessages
                .Where(m => m.TeamId == app.TeamA && m.Title.Contains("Buổi sinh hoạt mới"))
                .ToListAsync();
            Assert.NotEmpty(announcements);
        });

        // 2. Tạo trận nội bộ từ buổi sinh hoạt -> tự động gửi thông báo trận nội bộ mới
        var createMatchRes = await app.Post(ownerClient, "/Attendance/CreateMatchForSession", new()
        {
            ["sessionId"] = newSessionId.ToString()
        });
        Assert.Equal(HttpStatusCode.Redirect, createMatchRes.StatusCode);

        await app.WithDb(async db =>
        {
            var matchAnnouncements = await db.TeamMessages
                .Where(m => m.TeamId == app.TeamA && m.Title.Contains("Trận đấu nội bộ mới"))
                .ToListAsync();
            Assert.NotEmpty(matchAnnouncements);
        });
    }
}
