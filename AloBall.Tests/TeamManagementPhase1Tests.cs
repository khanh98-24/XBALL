using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AloBall.Web.Controllers;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AloBall.Tests;

public class TeamManagementPhase1Tests
{
    private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        var match = Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""");
        Assert.True(match.Success, $"Antiforgery token not found at {url}");
        return match.Groups[1].Value;
    }

    private static async Task<HttpResponseMessage> PostJsonWithTokenAsync(HttpClient client, string tokenPageUrl, string postUrl, object payload)
    {
        var token = await GetAntiforgeryTokenAsync(client, tokenPageUrl);
        using var req = new HttpRequestMessage(HttpMethod.Post, postUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        req.Headers.Add("RequestVerificationToken", token);
        return await client.SendAsync(req);
    }

    private static async Task<HttpResponseMessage> PostFormWithTokenAsync(HttpClient client, string tokenPageUrl, string postUrl, Dictionary<string, string> fields)
    {
        var token = await GetAntiforgeryTokenAsync(client, tokenPageUrl);
        fields["__RequestVerificationToken"] = token;
        return await client.PostAsync(postUrl, new FormUrlEncodedContent(fields));
    }

    [Fact]
    public async Task QD01_BatchUpdateRecordStatuses_SavesAtomically_AndRejectsPartialInvalidPayload()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        Guid sessionId = Guid.NewGuid();
        Guid recAId = Guid.NewGuid();
        Guid recBId = Guid.NewGuid();
        Guid recCId = Guid.NewGuid();

        await app.WithDb(async db =>
        {
            var pC = new Player { Id = Guid.NewGuid(), TeamId = app.TeamA, FullName = "QA 1209 C", KitNumber = 33, IsActive = true };
            db.Players.Add(pC);

            var session = new AttendanceSession
            {
                Id = sessionId,
                TeamId = app.TeamA,
                Title = "QA 1209 - Luồng quản lý đội",
                PitchName = "Sân QA 5 người",
                PitchType = "5 người",
                SessionDateTime = CompetitionRules.LocalNow.AddDays(2),
                ResponseDeadline = CompetitionRules.LocalNow.AddDays(1),
                StatisticalPeriod = CompetitionRules.LocalNow.ToString("yyyy-MM"),
                Status = SessionStatus.Draft
            };
            db.AttendanceSessions.Add(session);
            db.AttendanceRecords.AddRange(
                new AttendanceRecord { Id = recAId, SessionId = sessionId, PlayerId = app.PlayerA, Response = ResponseStatus.NotRecorded, Actual = ActualStatus.NotChecked },
                new AttendanceRecord { Id = recBId, SessionId = sessionId, PlayerId = app.PlayerB, Response = ResponseStatus.NotRecorded, Actual = ActualStatus.NotChecked },
                new AttendanceRecord { Id = recCId, SessionId = sessionId, PlayerId = pC.Id, Response = ResponseStatus.NotRecorded, Actual = ActualStatus.NotChecked }
            );
            await db.SaveChangesAsync();
        });

        using var managerClient = app.Client();

        // 1. Payload có 1 bản ghi không tồn tại -> phải từ chối nguyên tử, không lưu dở dang bản ghi A
        var invalidResp = await PostJsonWithTokenAsync(managerClient, $"/Attendance/Detail/{sessionId}", "/Attendance/BatchUpdateRecordStatuses", new
        {
            sessionId,
            items = new object[]
            {
                new { recordId = recAId, responseStatus = (int)ResponseStatus.Attending, actualStatus = (int)ActualStatus.Present },
                new { recordId = Guid.NewGuid(), responseStatus = (int)ResponseStatus.Excused, actualStatus = (int)ActualStatus.Absent }
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalidResp.StatusCode);

        await app.WithDb(async db =>
        {
            var rA = await db.AttendanceRecords.FindAsync(recAId);
            Assert.Equal(ActualStatus.NotChecked, rA!.Actual);
        });

        // 2. Lưu đồng thời A (Có mặt) và B (Vắng mặt) trong 1 batch nguyên tử
        var okResp = await PostJsonWithTokenAsync(managerClient, $"/Attendance/Detail/{sessionId}", "/Attendance/BatchUpdateRecordStatuses", new
        {
            sessionId,
            items = new object[]
            {
                new { recordId = recAId, responseStatus = (int)ResponseStatus.Attending, actualStatus = (int)ActualStatus.Present },
                new { recordId = recBId, responseStatus = (int)ResponseStatus.Excused, actualStatus = (int)ActualStatus.Absent }
            }
        });
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);

        using var doc = JsonDocument.Parse(await okResp.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(2, doc.RootElement.GetProperty("savedCount").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("presentCount").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("absentCount").GetInt32());
        Assert.Equal(2, doc.RootElement.GetProperty("checkedCount").GetInt32());

        // 3. Tải lại trang chi tiết điểm danh -> kiểm tra bảo vệ rời trang & số đếm khớp DB
        var detailHtml = await managerClient.GetStringAsync($"/Attendance/Detail/{sessionId}");
        Assert.Contains("beforeunload", detailHtml);
        Assert.Contains("BatchUpdateRecordStatuses", detailHtml);
        Assert.Contains("saveAttendanceErrorBanner", detailHtml);

        await app.WithDb(async db =>
        {
            var records = await db.AttendanceRecords.Where(r => r.SessionId == sessionId).ToListAsync();
            Assert.Equal(1, records.Count(r => r.Actual == ActualStatus.Present));
            Assert.Equal(1, records.Count(r => r.Actual == ActualStatus.Absent));
            Assert.Equal(1, records.Count(r => r.Actual == ActualStatus.NotChecked));
        });
    }

    [Fact]
    public async Task QD02_DraftVsFinalizedLineup_HandlesShortHandedAndFullSquadAcrossReload()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        Guid sessionId = Guid.NewGuid();
        var extraPlayerIds = new List<Guid>();

        await app.WithDb(async db =>
        {
            var session = new AttendanceSession
            {
                Id = sessionId,
                TeamId = app.TeamA,
                Title = "QA 1209 - Sân 5 thiếu quân",
                PitchName = "Sân 5 QA",
                PitchType = "5 người",
                SessionDateTime = CompetitionRules.LocalNow.AddDays(2),
                ResponseDeadline = CompetitionRules.LocalNow.AddDays(1),
                StatisticalPeriod = CompetitionRules.LocalNow.ToString("yyyy-MM"),
                Status = SessionStatus.Draft
            };
            db.AttendanceSessions.Add(session);
            db.AttendanceRecords.AddRange(
                new AttendanceRecord { SessionId = sessionId, PlayerId = app.PlayerA, Response = ResponseStatus.Attending, Actual = ActualStatus.Present },
                new AttendanceRecord { SessionId = sessionId, PlayerId = app.PlayerB, Response = ResponseStatus.Excused, Actual = ActualStatus.Absent }
            );
            await db.SaveChangesAsync();
        });

        using var managerClient = app.Client();

        // 1. Tạo trận từ buổi chỉ có 1 người có mặt (sân 5 cần 10 người)
        var createResp = await PostFormWithTokenAsync(managerClient, $"/Attendance/Detail/{sessionId}", "/Attendance/CreateMatchForSession", new Dictionary<string, string>
        {
            ["sessionId"] = sessionId.ToString()
        });
        Assert.Equal(HttpStatusCode.Redirect, createResp.StatusCode);

        Guid matchId = Guid.Empty;
        await app.WithDb(async db =>
        {
            var session = await db.AttendanceSessions.FindAsync(sessionId);
            Assert.NotNull(session?.MatchId);
            matchId = session!.MatchId!.Value;
            var match = await db.Matches.FindAsync(matchId);
            Assert.NotNull(match);
            Assert.False(match!.IsLineupFinalized);
        });

        // 2. Chốt đội hình (IsDraft = false) khi chỉ có 1 người -> phải bị từ chối và báo số thiếu
        var finalizeFailResp = await PostJsonWithTokenAsync(managerClient, $"/Matches/Detail/{matchId}", "/Matches/ConfirmInternalDivision", new MatchesController.ConfirmDivisionRequestDto
        {
            MatchId = matchId,
            FormationCode = "5_121",
            ExpectedRevision = 1,
            AllowCustomPositions = true,
            IsDraft = false,
            Assignments = new List<MatchesController.ConfirmSlotAssignmentDto>
            {
                new() { PlayerId = app.PlayerA, TeamSide = "A", SlotCode = "GK" }
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, finalizeFailResp.StatusCode);
        var finalizeFailBody = await finalizeFailResp.Content.ReadAsStringAsync();
        Assert.Contains("9", finalizeFailBody);

        // 3. Lưu nháp (IsDraft = true) khi chỉ có 1 người -> thành công, trạng thái vẫn là nháp
        var draftResp = await PostJsonWithTokenAsync(managerClient, $"/Matches/Detail/{matchId}", "/Matches/ConfirmInternalDivision", new MatchesController.ConfirmDivisionRequestDto
        {
            MatchId = matchId,
            FormationCode = "5_121",
            ExpectedRevision = 1,
            AllowCustomPositions = true,
            IsDraft = true,
            Assignments = new List<MatchesController.ConfirmSlotAssignmentDto>
            {
                new() { PlayerId = app.PlayerA, TeamSide = "A", SlotCode = "GK" }
            }
        });
        Assert.Equal(HttpStatusCode.OK, draftResp.StatusCode);
        using (var draftDoc = JsonDocument.Parse(await draftResp.Content.ReadAsStringAsync()))
        {
            Assert.True(draftDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.False(draftDoc.RootElement.GetProperty("isFinalized").GetBoolean());
            Assert.Equal(9, draftDoc.RootElement.GetProperty("missingCount").GetInt32());
        }

        var draftHtml = await managerClient.GetStringAsync($"/Matches/Detail/{matchId}");
        Assert.Contains("Đội hình nháp (chưa chốt)", draftHtml);

        // 4. Bổ sung đủ 10 cầu thủ thuộc TeamA cho sân 5 (5v5) rồi Chốt đội hình -> thành công & giữ trạng thái khi tải lại
        await app.WithDb(async db =>
        {
            for (int i = 1; i <= 9; i++)
            {
                var p = new Player { Id = Guid.NewGuid(), TeamId = app.TeamA, FullName = $"QA 5v5 {i}", KitNumber = 40 + i, IsActive = true };
                db.Players.Add(p);
                extraPlayerIds.Add(p.Id);
            }
            await db.SaveChangesAsync();
        });

        var allTen = new List<Guid> { app.PlayerA };
        allTen.AddRange(extraPlayerIds);
        var slots = new[] { "GK", "CB", "LM", "RM", "ST" };
        var fullAssignments = new List<MatchesController.ConfirmSlotAssignmentDto>();
        for (int i = 0; i < 5; i++)
        {
            fullAssignments.Add(new() { PlayerId = allTen[i], TeamSide = "A", SlotCode = slots[i] });
            fullAssignments.Add(new() { PlayerId = allTen[i + 5], TeamSide = "B", SlotCode = slots[i] });
        }

        var finalizeOkResp = await PostJsonWithTokenAsync(managerClient, $"/Matches/Detail/{matchId}", "/Matches/ConfirmInternalDivision", new MatchesController.ConfirmDivisionRequestDto
        {
            MatchId = matchId,
            FormationCode = "5_121",
            ExpectedRevision = 2,
            AllowCustomPositions = true,
            IsDraft = false,
            Assignments = fullAssignments
        });
        Assert.Equal(HttpStatusCode.OK, finalizeOkResp.StatusCode);
        using (var finalDoc = JsonDocument.Parse(await finalizeOkResp.Content.ReadAsStringAsync()))
        {
            Assert.True(finalDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.True(finalDoc.RootElement.GetProperty("isFinalized").GetBoolean());
            Assert.Equal(0, finalDoc.RootElement.GetProperty("missingCount").GetInt32());
        }

        var finalizedHtml = await managerClient.GetStringAsync($"/Matches/Detail/{matchId}");
        Assert.Contains("Đã chốt đội hình", finalizedHtml);
    }

    [Fact]
    public async Task AB07_ExpiredDeadlineAndCompletedMatch_SeparatesStatuses_AndBlocksPlayerRsvp()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        Guid expiredSessionId = Guid.NewGuid();
        Guid expiredMatchId = Guid.NewGuid();
        Guid completedMatchId = Guid.NewGuid();
        Guid completedSessionId = Guid.NewGuid();
        Guid playerMemberRecordId = Guid.NewGuid();
        string memberUserId = "member";

        await app.WithDb(async db =>
        {
            var playerA = await db.Players.FindAsync(app.PlayerA);
            playerA!.LinkedUserId = memberUserId;
            playerA.IsClaimed = true;

            db.Matches.Add(new MatchGame
            {
                Id = expiredMatchId,
                TeamAId = app.TeamA,
                Category = MatchCategory.Internal,
                Status = MatchStatus.Scheduled,
                PitchType = "5 người",
                MatchDateTime = CompetitionRules.LocalNow.AddHours(3),
                RsvpToken = "tok-ab07-exp"
            });
            db.AttendanceSessions.Add(new AttendanceSession
            {
                Id = expiredSessionId,
                TeamId = app.TeamA,
                MatchId = expiredMatchId,
                Title = "QA AB07 - Quá hạn phản hồi",
                PitchType = "5 người",
                SessionDateTime = CompetitionRules.LocalNow.AddHours(3),
                ResponseDeadline = CompetitionRules.LocalNow.AddHours(-2),
                StatisticalPeriod = CompetitionRules.LocalNow.ToString("yyyy-MM"),
                Status = SessionStatus.Draft
            });
            db.AttendanceRecords.Add(new AttendanceRecord
            {
                Id = playerMemberRecordId,
                SessionId = expiredSessionId,
                PlayerId = app.PlayerA,
                Response = ResponseStatus.NotRecorded,
                Actual = ActualStatus.NotChecked
            });

            db.Matches.Add(new MatchGame
            {
                Id = completedMatchId,
                TeamAId = app.TeamA,
                Category = MatchCategory.Internal,
                Status = MatchStatus.Completed,
                PitchType = "5 người",
                MatchDateTime = CompetitionRules.LocalNow.AddDays(-1),
                RsvpToken = "tok-ab07-done"
            });
            db.AttendanceSessions.Add(new AttendanceSession
            {
                Id = completedSessionId,
                TeamId = app.TeamA,
                MatchId = completedMatchId,
                Title = "QA AB07 - Trận đã kết thúc",
                PitchType = "5 người",
                SessionDateTime = CompetitionRules.LocalNow.AddDays(-1),
                ResponseDeadline = CompetitionRules.LocalNow.AddDays(-1).AddHours(-3),
                StatisticalPeriod = CompetitionRules.LocalNow.ToString("yyyy-MM"),
                Status = SessionStatus.Draft
            });
            db.AttendanceRecords.Add(new AttendanceRecord
            {
                SessionId = completedSessionId,
                PlayerId = app.PlayerB,
                Response = ResponseStatus.NotRecorded,
                Actual = ActualStatus.NotChecked
            });

            await db.SaveChangesAsync();
        });

        using var managerClient = app.Client();
        using var playerClient = app.Client(memberUserId);
        using var guestClient = app.Client(null);

        // 1. Lãnh đội xem Lịch Sinh hoạt & Chi tiết buổi quá hạn -> phải thấy "Hết hạn phản hồi · Chờ chốt sổ"
        var sessionsHtml = WebUtility.HtmlDecode(await managerClient.GetStringAsync($"/Attendance/Sessions?teamId={app.TeamA}"));
        Assert.Contains("Hết hạn phản hồi · Chờ chốt sổ", sessionsHtml);

        var detailHtml = WebUtility.HtmlDecode(await managerClient.GetStringAsync($"/Attendance/Detail/{expiredSessionId}"));
        Assert.Contains("Hết hạn phản hồi · Chờ chốt sổ", detailHtml);

        // 2. Cầu thủ thường xem Matchday quá hạn -> thấy thông báo đã hết hạn, không thấy nút phản hồi
        var playerMatchHtml = WebUtility.HtmlDecode(await playerClient.GetStringAsync($"/Matches/Detail/{expiredMatchId}"));
        Assert.Contains("Đã hết hạn phản hồi", playerMatchHtml);
        Assert.DoesNotContain("Tôi sẽ tham gia", playerMatchHtml);

        // 3. Cầu thủ thường gửi POST SubmitMatchRsvp sau hạn -> server chặn, không đổi trạng thái DB
        var postExpiredResp = await PostFormWithTokenAsync(playerClient, $"/Matches/Detail/{expiredMatchId}", "/Matches/SubmitMatchRsvp", new Dictionary<string, string>
        {
            ["matchId"] = expiredMatchId.ToString(),
            ["recordId"] = playerMemberRecordId.ToString(),
            ["responseStatus"] = ((int)ResponseStatus.Attending).ToString()
        });
        Assert.Equal(HttpStatusCode.Redirect, postExpiredResp.StatusCode);

        await app.WithDb(async db =>
        {
            var rec = await db.AttendanceRecords.FindAsync(playerMemberRecordId);
            Assert.Equal(ResponseStatus.NotRecorded, rec!.Response);
        });

        // 4. Trận đã kết thúc (Completed) -> khách xem không thấy nút "Có mặt ⚽" / "Xin nghỉ"
        var completedHtml = WebUtility.HtmlDecode(await guestClient.GetStringAsync($"/Matches/Detail/{completedMatchId}"));
        Assert.Contains("Trận đấu đã kết thúc", completedHtml);
        Assert.DoesNotContain("Có mặt ⚽", completedHtml);
        Assert.DoesNotContain("Xin nghỉ", completedHtml);
    }

    [Fact]
    public async Task QD03_ViewOnlyMode_HidesEditButtons_WhileCaptainRetainsThem()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        Guid matchId = Guid.NewGuid();
        string memberUserId = "member";

        await app.WithDb(async db =>
        {
            db.Matches.Add(new MatchGame
            {
                Id = matchId,
                TeamAId = app.TeamA,
                Category = MatchCategory.Internal,
                Status = MatchStatus.Scheduled,
                PitchType = "5 người",
                MatchDateTime = CompetitionRules.LocalNow.AddDays(1),
                IsPublic = true
            });
            await db.SaveChangesAsync();
        });

        using var guestClient = app.Client(null);
        using var memberClient = app.Client(memberUserId);
        using var captainClient = app.Client();

        // Khách (chưa đăng nhập) -> chế độ xem, KHÔNG có nút Lưu nháp / Chốt đội hình / Cài đặt quân số
        var guestHtml = await guestClient.GetStringAsync($"/Matches/Detail/{matchId}");
        Assert.Contains("Thành viên (Chế độ xem", guestHtml);
        Assert.DoesNotContain("id=\"btnParticipantSettings\"", guestHtml);
        Assert.DoesNotContain("id=\"btnSaveDraftLineup\"", guestHtml);
        Assert.DoesNotContain("id=\"btnFinalizeLineup\"", guestHtml);

        // Thành viên thường -> chế độ xem, KHÔNG có nút chỉnh sửa đội hình
        var memberHtml = await memberClient.GetStringAsync($"/Matches/Detail/{matchId}");
        Assert.Contains("Thành viên (Chế độ xem", memberHtml);
        Assert.DoesNotContain("id=\"btnParticipantSettings\"", memberHtml);
        Assert.DoesNotContain("id=\"btnSaveDraftLineup\"", memberHtml);
        Assert.DoesNotContain("id=\"btnFinalizeLineup\"", memberHtml);

        // Đội trưởng / Lãnh đội -> CÓ đủ các nút chỉnh sửa đội hình
        var captainHtml = await captainClient.GetStringAsync($"/Matches/Detail/{matchId}");
        Assert.Contains("Quyền Đội trưởng", captainHtml);
        Assert.Contains("id=\"btnParticipantSettings\"", captainHtml);
        Assert.Contains("id=\"btnSaveDraftLineup\"", captainHtml);
        Assert.Contains("id=\"btnFinalizeLineup\"", captainHtml);
    }

    [Fact]
    public async Task AB10_And_AB11_BulkAddRosterAndPlayerSearch_WorkAsExpected()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        using var managerClient = app.Client();

        // 1. Kiểm tra UI Cầu thủ & áo đấu (AB-10 field name + preview, AB-11 nút Tìm + empty state + xóa lọc)
        var playersHtmlBefore = await managerClient.GetStringAsync($"/Teams/Players?teamId={app.TeamA}");
        Assert.Contains("name=\"rosterText\"", playersHtmlBefore);
        Assert.Contains("previewBulkRoster()", playersHtmlBefore);
        Assert.Contains("oninput=\"filterMembers()\"", playersHtmlBefore);
        Assert.Contains("id=\"btnSearchMembers\"", playersHtmlBefore);
        Assert.Contains("id=\"btnClearMemberFilter\"", playersHtmlBefore);
        Assert.Contains("id=\"memberEmptyState\"", playersHtmlBefore);
        Assert.Contains("Không tìm thấy cầu thủ", playersHtmlBefore);
        Assert.Contains("clearMemberFilters()", playersHtmlBefore);

        // 2. Dán 2 dòng hợp lệ + 1 dòng sai định dạng + 1 dòng trùng số áo (AB-10)
        var bulkInput = string.Join("\n", new[]
        {
            "QA Nhanh A - 10 - Tiền đạo",
            "#7 QA Nhanh B - Tiền vệ",
            "--- 123 ---",
            "QA Trung Ao - 10 - Hậu vệ"
        });

        var postResp = await PostFormWithTokenAsync(managerClient, $"/Teams/Players?teamId={app.TeamA}", "/Teams/BulkAddRoster", new Dictionary<string, string>
        {
            ["teamId"] = app.TeamA.ToString(),
            ["rosterText"] = bulkInput
        });
        Assert.Equal(HttpStatusCode.Redirect, postResp.StatusCode);

        // 3. Đối chiếu DB sau tải lại
        await app.WithDb(async db =>
        {
            var players = await db.Players.Where(p => p.TeamId == app.TeamA && p.FullName.StartsWith("QA ")).ToListAsync();
            Assert.Equal(3, players.Count);

            var pA = players.Single(p => p.FullName == "QA Nhanh A");
            Assert.Equal(10, pA.KitNumber);
            Assert.Equal("Tiền đạo", pA.Position);

            var pB = players.Single(p => p.FullName == "QA Nhanh B");
            Assert.Equal(7, pB.KitNumber);
            Assert.Equal("Tiền vệ", pB.Position);

            var pDup = players.Single(p => p.FullName == "QA Trung Ao");
            Assert.Null(pDup.KitNumber); // Trùng số áo #10 nên bỏ trống số áo theo quy tắc hiện hành
            Assert.Equal("Hậu vệ", pDup.Position);
        });

        var playersHtmlAfter = await managerClient.GetStringAsync($"/Teams/Players?teamId={app.TeamA}");
        Assert.Contains("QA Nhanh A", playersHtmlAfter);
        Assert.Contains("QA Nhanh B", playersHtmlAfter);
        Assert.Contains("QA Trung Ao", playersHtmlAfter);
    }
}
