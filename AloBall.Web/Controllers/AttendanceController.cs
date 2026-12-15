using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Hubs;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

[Authorize]
[ServiceFilter(typeof(DomainMutationFilter))]
public class AttendanceController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ITeamAuthorizationService _auth;
    private readonly IAttendanceCalculationEngine _calcEngine;
    private readonly IFireKeepingService _fireKeeping;
    private readonly IHubContext<MatchScoreHub>? _hub;
    private readonly ITeamMessagingService? _messaging;

    public AttendanceController(
        ApplicationDbContext db,
        UserManager<ApplicationUser> userManager,
        ITeamAuthorizationService auth,
        IAttendanceCalculationEngine calcEngine,
        IFireKeepingService fireKeeping,
        IHubContext<MatchScoreHub>? hub = null,
        ITeamMessagingService? messaging = null)
    {
        _db = db;
        _userManager = userManager;
        _auth = auth;
        _calcEngine = calcEngine;
        _fireKeeping = fireKeeping;
        _hub = hub;
        _messaging = messaging;
    }

    // 1. Danh sách các buổi tập / thi đấu
    [HttpGet]
    public async Task<IActionResult> Sessions(Guid teamId, string? period = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasMemberAccessAsync(teamId, user.Id))
            return Forbid();

        var team = await _db.Teams.FindAsync(teamId);
        if (team == null) return NotFound();

        period ??= DateTime.Today.ToString("yyyy-MM");

        var sessions = await _db.AttendanceSessions
            .Include(s => s.Records)
            .Where(s => s.TeamId == teamId && s.StatisticalPeriod == period)
            .OrderByDescending(s => s.SessionDateTime)
            .ToListAsync();

        ViewBag.Team = team;
        ViewBag.Period = period;
        ViewBag.IsManager = await _auth.HasStatsAccessAsync(teamId, user.Id);
        ViewBag.HasAnyPriorSession = sessions.Any() || await _db.AttendanceSessions.AsNoTracking().AnyAsync(s => s.TeamId == teamId && s.Status != SessionStatus.Cancelled);

        return View(sessions);
    }

    // 2. Chi tiết & Trực tiếp Điểm danh buổi (Mobile-first Touch UI)
    [HttpGet]
    public async Task<IActionResult> Detail(Guid id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var session = await _db.AttendanceSessions
            .Include(s => s.Team)
            .Include(s => s.Match)
            .Include(s => s.Records)
            .ThenInclude(r => r.Player)
            .FirstOrDefaultAsync(s => s.Id == id);

        if (session == null) return NotFound();

        if (!await _auth.HasMemberAccessAsync(session.TeamId, user.Id))
            return Forbid();

        // Đảm bảo mọi cầu thủ đang active của đội đều có record trong session
        var allPlayers = await _db.Players
            .Where(p => p.TeamId == session.TeamId && p.IsActive)
            .ToListAsync();

        bool hasNew = false;
        bool canManage = await _auth.HasStatsAccessAsync(session.TeamId, user.Id);
        bool canPopulate = canManage && session.Status == SessionStatus.Draft && !await CompetitionRules.IsClosedAsync(_db, session.TeamId, session.StatisticalPeriod);
        foreach (var p in allPlayers.Where(_ => canPopulate))
        {
            if (!session.Records.Any(r => r.PlayerId == p.Id))
            {
                session.Records.Add(new AttendanceRecord
                {
                    SessionId = session.Id,
                    PlayerId = p.Id,
                    Response = ResponseStatus.NotRecorded,
                    Actual = ActualStatus.NotChecked
                });
                hasNew = true;
            }
        }

        if (hasNew)
        {
            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Xử lý race condition/concurrency khi có request khác đã chèn record đồng thời
                _db.ChangeTracker.Clear();
                session = await _db.AttendanceSessions
                    .Include(s => s.Team)
                    .Include(s => s.Match)
                    .Include(s => s.Records)
                    .ThenInclude(r => r.Player)
                    .FirstOrDefaultAsync(s => s.Id == id);
                if (session == null) return NotFound();
            }
        }

        ViewBag.IsManager = await _auth.HasStatsAccessAsync(session.TeamId, user.Id);
        ViewBag.CurrentUserId = user.Id;
        return View(session);
    }

    // 2.0. Snapshot trạng thái điểm danh nhẹ (JSON) để đảm bảo đồng bộ liên tục kể cả khi WebSocket tạm gián đoạn
    [HttpGet]
    public async Task<IActionResult> LiveSnapshot(Guid id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var session = await _db.AttendanceSessions
            .AsNoTracking()
            .Where(s => s.Id == id)
            .Select(s => new { s.Id, s.TeamId })
            .FirstOrDefaultAsync();

        if (session == null) return NotFound();
        if (!await _auth.HasMemberAccessAsync(session.TeamId, user.Id)) return Forbid();

        var records = await _db.AttendanceRecords
            .AsNoTracking()
            .Where(r => r.SessionId == id)
            .Select(r => new
            {
                recordId = r.Id,
                responseStatus = (int)r.Response,
                actualStatus = (int)r.Actual
            })
            .ToListAsync();

        int presentCount = records.Count(r => r.actualStatus == (int)ActualStatus.Present);
        int absentCount = records.Count(r => r.actualStatus == (int)ActualStatus.Absent);
        int unvotedCount = records.Count(r => r.responseStatus == (int)ResponseStatus.NotRecorded || r.responseStatus == (int)ResponseStatus.NoResponse);

        return Json(new
        {
            success = true,
            sessionId = id,
            presentCount,
            absentCount,
            checkedCount = presentCount + absentCount,
            totalCount = records.Count,
            unvotedCount,
            records
        });
    }

    // 2.1. Tạo trận đấu nội bộ từ buổi sinh hoạt
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateMatchForSession(Guid sessionId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var session = await _db.AttendanceSessions
            .Include(s => s.Records)
            .FirstOrDefaultAsync(s => s.Id == sessionId);
        if (session == null) return NotFound();

        if (!await _auth.HasStatsAccessAsync(session.TeamId, user.Id))
            return Forbid();

        if (session.MatchId.HasValue)
        {
            return RedirectToAction("Detail", "Matches", new { id = session.MatchId.Value });
        }

        if (session.Status == SessionStatus.Cancelled || await CompetitionRules.IsClosedAsync(_db, session.TeamId, session.StatisticalPeriod))
            return Conflict(new { message = "Buổi đã hủy hoặc kỳ đã chốt. Không thể tạo trận." });

        // Tạo trận đấu nội bộ
        var match = new MatchGame
        {
            TeamAId = session.TeamId,
            MatchDateTime = session.SessionDateTime,
            PitchName = string.IsNullOrEmpty(session.PitchName) ? "Sân bóng sinh hoạt" : session.PitchName,
            PitchType = string.IsNullOrEmpty(session.PitchType) ? "7 người" : session.PitchType,
            Category = MatchCategory.Internal,
            Status = MatchStatus.Scheduled,
            IsPublic = true,
            Notes = $"Trận đấu sinh hoạt thuộc buổi: {session.Title}"
        };

        _db.Matches.Add(match);
        await _db.SaveChangesAsync();

        // Gán vào session
        session.MatchId = match.Id;

        // Tự động đưa các cầu thủ có mặt (Actual == Present) vào đội hình trận (mặc định chia Bên A)
        var presentPlayers = session.Records.Where(r => r.Actual == ActualStatus.Present).ToList();
        int idx = 0;
        foreach (var r in presentPlayers)
        {
            // Chia đều A và B: chẵn vào A, lẻ vào B
            string side = (idx % 2 == 0) ? "A" : "B";
            _db.MatchPlayerLineups.Add(new MatchPlayerLineup
            {
                MatchId = match.Id,
                TeamId = session.TeamId,
                PlayerId = r.PlayerId,
                TeamSide = side,
                IsStarting = true
            });
            idx++;
        }

        await _db.SaveChangesAsync();

        // Tự động gửi thông báo tới toàn bộ thành viên trong đội về trận nội bộ mới
        string matchUrl = Url.Action("Detail", "Matches", new { id = match.Id }) ?? $"/Matches/Detail/{match.Id}";
        await NotifyTeamMembersAsync(
            session.TeamId,
            session.Id,
            user,
            "Trận đấu nội bộ mới",
            $"vừa tạo trận đấu nội bộ \"{session.Title}\" ({session.SessionDateTime:dd/MM HH:mm}). Anh em vào xem đội hình & điểm danh nhé!",
            matchUrl);

        var formation = AloBall.Web.Services.TeamDivision.FormationRegistry.GetByCode(match.FormationCode, match.PitchType);
        int neededTotal = formation.PlayersPerSide * 2;
        if (presentPlayers.Count < neededTotal)
        {
            int missing = neededTotal - presentPlayers.Count;
            TempData["Warning"] = $"Đã tạo trận nháp ({presentPlayers.Count}/{neededTotal} cầu thủ có mặt cho {formation.PitchType}, còn thiếu {missing} người). Đội hình đang ở trạng thái nháp và chưa chốt.";
        }
        else
        {
            TempData["Success"] = $"Đã khởi tạo trận đấu nội bộ ({presentPlayers.Count}/{neededTotal} cầu thủ sẵn sàng). Hãy kiểm tra sơ đồ và bấm Chốt đội hình.";
        }
        return RedirectToAction("Detail", "Matches", new { id = match.Id });
    }

    public class BatchAttendanceUpdateRequestDto
    {
        public Guid SessionId { get; set; }
        public List<BatchAttendanceItemDto> Items { get; set; } = new();
    }

    public class BatchAttendanceItemDto
    {
        public Guid RecordId { get; set; }
        public int? ResponseStatus { get; set; }
        public int? ActualStatus { get; set; }
    }

    // 3a. Lưu đồng thời toàn bộ thay đổi điểm danh trong 1 giao dịch nguyên tử (QĐ-01)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BatchUpdateRecordStatuses([FromBody] BatchAttendanceUpdateRequestDto req)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (req == null || req.SessionId == Guid.Empty || req.Items == null || req.Items.Count == 0)
            return BadRequest(new { success = false, savedIds = Array.Empty<Guid>(), message = "Không có bản ghi điểm danh nào cần lưu." });

        var session = await _db.AttendanceSessions.FindAsync(req.SessionId);
        if (session == null)
            return NotFound(new { success = false, savedIds = Array.Empty<Guid>(), message = "Buổi điểm danh không tồn tại." });

        bool isManager = await _auth.HasStatsAccessAsync(session.TeamId, user.Id);
        if (!isManager) return Forbid();

        if (await CompetitionRules.IsClosedAsync(_db, session.TeamId, session.StatisticalPeriod))
            return Conflict(new { success = false, savedIds = Array.Empty<Guid>(), message = "Kỳ đã chốt. Hãy mở lại kỳ trong Giữ Lửa trước khi sửa điểm danh." });

        if (session.Status == SessionStatus.Cancelled)
            return BadRequest(new { success = false, savedIds = Array.Empty<Guid>(), message = "Buổi sinh hoạt đã bị hủy, không thể lưu điểm danh." });

        var requestedIds = req.Items.Select(i => i.RecordId).Distinct().ToList();
        var records = await _db.AttendanceRecords
            .Include(r => r.Player)
            .Where(r => r.SessionId == req.SessionId && requestedIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id);

        if (records.Count != requestedIds.Count)
            return BadRequest(new { success = false, savedIds = Array.Empty<Guid>(), message = "Một số hồ sơ điểm danh không hợp lệ hoặc không thuộc buổi này." });

        foreach (var item in req.Items)
        {
            if ((item.ResponseStatus.HasValue && !Enum.IsDefined(typeof(ResponseStatus), item.ResponseStatus.Value)) ||
                (item.ActualStatus.HasValue && !Enum.IsDefined(typeof(ActualStatus), item.ActualStatus.Value)))
            {
                return BadRequest(new { success = false, savedIds = Array.Empty<Guid>(), message = "Trạng thái điểm danh không hợp lệ." });
            }
        }

        using var tx = _db.Database.CurrentTransaction == null ? await _db.Database.BeginTransactionAsync() : null;
        try
        {
            var localNow = CompetitionRules.LocalNow;
            var utcNow = DateTime.UtcNow;

            foreach (var item in req.Items)
            {
                var record = records[item.RecordId];
                bool isLockedByMemberAccount = !string.IsNullOrEmpty(record.Player?.LinkedUserId)
                    && record.Player.LinkedUserId != user.Id;

                if (item.ResponseStatus.HasValue && !isLockedByMemberAccount)
                {
                    record.Response = (ResponseStatus)item.ResponseStatus.Value;
                    record.ResponseTime = utcNow;
                    record.IsResponseLate = localNow > session.ResponseDeadline;
                }

                if (item.ActualStatus.HasValue)
                {
                    record.Actual = (ActualStatus)item.ActualStatus.Value;
                }
            }

            await _db.SaveChangesAsync();

            await _calcEngine.RecalculateSessionPenaltiesAsync(req.SessionId);
            if (session.Status == SessionStatus.Finalized)
                await _fireKeeping.SyncAttendanceSessionPointsAsync(req.SessionId, user.Id);

            if (tx != null) await tx.CommitAsync();

            var allSessionRecords = await _db.AttendanceRecords
                .Include(r => r.Player)
                .Where(r => r.SessionId == req.SessionId)
                .ToListAsync();

            int presentCount = allSessionRecords.Count(r => r.Actual == ActualStatus.Present);
            int absentCount = allSessionRecords.Count(r => r.Actual == ActualStatus.Absent);
            int unvotedCount = allSessionRecords.Count(r => r.Response == ResponseStatus.NotRecorded || r.Response == ResponseStatus.NoResponse);

            if (_hub != null)
            {
                string actorName = !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName : (user.UserName ?? "Lãnh đội");
                foreach (var recId in requestedIds)
                {
                    if (records.TryGetValue(recId, out var updatedRec))
                    {
                        var dto = new AttendanceRecordBroadcastDto(
                            req.SessionId,
                            updatedRec.Id,
                            updatedRec.Player?.FullName ?? "Cầu thủ",
                            (int)updatedRec.Response,
                            (int)updatedRec.Actual,
                            presentCount,
                            absentCount,
                            presentCount + absentCount,
                            allSessionRecords.Count,
                            unvotedCount,
                            actorName,
                            false);
                        try
                        {
                            await _hub.Clients.Group(MatchScoreHub.AttendanceSessionGroup(req.SessionId))
                                .SendAsync("AttendanceUpdated", dto);
                        }
                        catch { }
                    }
                }
            }

            return Json(new
            {
                success = true,
                savedIds = requestedIds,
                savedCount = requestedIds.Count,
                presentCount,
                absentCount,
                checkedCount = presentCount + absentCount,
                totalCount = allSessionRecords.Count,
                unvotedCount,
                message = $"Đã lưu đồng bộ {requestedIds.Count} hồ sơ điểm danh."
            });
        }
        catch (Exception ex)
        {
            if (tx != null) await tx.RollbackAsync();
            return StatusCode(500, new
            {
                success = false,
                savedIds = Array.Empty<Guid>(),
                message = "Không thể lưu trọn vẹn danh sách điểm danh. Các thay đổi chưa lưu vẫn được giữ để bạn thử lại. (" + ex.Message + ")"
            });
        }
    }

    // 3. Cập nhật trực tiếp trạng thái Phản hồi hoặc Điểm danh thực tế (Ajax / Mobile-first click)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateRecordStatus(Guid recordId, int? responseStatus, int? actualStatus)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var record = await _db.AttendanceRecords
            .Include(r => r.Session)
            .Include(r => r.Player)
            .FirstOrDefaultAsync(r => r.Id == recordId);

        if (record == null) return NotFound(new { success = false, message = "Bản ghi không tồn tại." });

        bool isManager = await _auth.HasStatsAccessAsync(record.Session.TeamId, user.Id);

        if (!isManager) return Forbid();
        if (await CompetitionRules.IsClosedAsync(_db, record.Session.TeamId, record.Session.StatisticalPeriod))
            return Conflict(new { success = false, message = "Kỳ đã chốt. Hãy mở lại kỳ trong Giữ Lửa trước khi sửa điểm danh." });
        if (record.Session.Status == SessionStatus.Cancelled ||
            (responseStatus.HasValue && !Enum.IsDefined(typeof(ResponseStatus), responseStatus.Value)) ||
            (actualStatus.HasValue && !Enum.IsDefined(typeof(ActualStatus), actualStatus.Value))) return BadRequest();

        bool isLockedByMemberAccount = !string.IsNullOrEmpty(record.Player?.LinkedUserId)
            && record.Player.LinkedUserId != user.Id;

        if (responseStatus.HasValue && !isLockedByMemberAccount)
        {
            record.Response = (ResponseStatus)responseStatus.Value;
            record.ResponseTime = DateTime.UtcNow;
            record.IsResponseLate = CompetitionRules.LocalNow > record.Session.ResponseDeadline;
        }

        if (actualStatus.HasValue && isManager)
        {
            record.Actual = (ActualStatus)actualStatus.Value;
        }

        // Tự động tính lại quy chế ngay tại server
        await _calcEngine.RecalculateSessionPenaltiesAsync(record.SessionId);
        if (record.Session.Status == SessionStatus.Finalized)
            await _fireKeeping.SyncAttendanceSessionPointsAsync(record.SessionId, user.Id);

        // Lấy lại bản ghi sau tính toán
        var updated = await _db.AttendanceRecords.FindAsync(recordId);

        return Json(new
        {
            success = true,
            response = updated?.Response.ToString(),
            actual = updated?.Actual.ToString(),
            fineAmount = updated?.FineAmount ?? 0,
            penaltyReason = updated?.PenaltyReason,
            needsConfirmation = updated?.NeedsConfirmation ?? false
        });
    }

    // 3b. Cầu thủ tự bình chọn ra sân trên tài khoản của mình -> Tự động đồng bộ trạng thái & phát real-time lên màn hình Lãnh đội
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SubmitSelfVote(Guid recordId, int responseStatus)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var record = await _db.AttendanceRecords
            .Include(r => r.Session)
            .Include(r => r.Player)
            .FirstOrDefaultAsync(r => r.Id == recordId);

        if (record == null)
            return NotFound(new { success = false, message = "Bản ghi điểm danh không tồn tại." });

        bool isSelf = !string.IsNullOrEmpty(record.Player.LinkedUserId) && record.Player.LinkedUserId == user.Id;
        bool isManager = await _auth.HasStatsAccessAsync(record.Session.TeamId, user.Id);
        if (!isSelf && !isManager)
            return Forbid();

        if (await CompetitionRules.IsClosedAsync(_db, record.Session.TeamId, record.Session.StatisticalPeriod))
            return Conflict(new { success = false, message = "Kỳ thống kê đã chốt. Không thể thay đổi bình chọn." });

        if (record.Session.Status == SessionStatus.Cancelled)
            return BadRequest(new { success = false, message = "Buổi sinh hoạt đã bị hủy." });

        if (!isManager && record.Session.Status == SessionStatus.Finalized)
            return BadRequest(new { success = false, message = "Buổi điểm danh đã chốt sổ. Hãy liên hệ lãnh đội nếu cần sửa." });

        if (responseStatus != (int)ResponseStatus.Attending && responseStatus != (int)ResponseStatus.Excused)
            return BadRequest(new { success = false, message = "Vui lòng chọn Đi được hoặc Báo bận." });

        var newResponse = (ResponseStatus)responseStatus;
        record.Response = newResponse;
        record.ResponseTime = DateTime.UtcNow;
        record.IsResponseLate = CompetitionRules.LocalNow > record.Session.ResponseDeadline;
        // Không tự động gán Actual (Có mặt/Vắng mặt) — phần điểm danh tại sân chỉ do Lãnh đội bấm khi ra sân thực tế

        await _db.SaveChangesAsync();
        await _calcEngine.RecalculateSessionPenaltiesAsync(record.SessionId);

        var allRecs = await _db.AttendanceRecords.AsNoTracking().Where(r => r.SessionId == record.SessionId).ToListAsync();
        int presentCount = allRecs.Count(r => r.Actual == ActualStatus.Present);
        int absentCount = allRecs.Count(r => r.Actual == ActualStatus.Absent);
        int unvotedCount = allRecs.Count(r => r.Response == ResponseStatus.NotRecorded || r.Response == ResponseStatus.NoResponse);
        string actorName = !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName : (user.UserName ?? record.Player.FullName);

        var dto = new AttendanceRecordBroadcastDto(
            record.SessionId,
            record.Id,
            record.Player.FullName,
            (int)record.Response,
            (int)record.Actual,
            presentCount,
            absentCount,
            presentCount + absentCount,
            allRecs.Count,
            unvotedCount,
            actorName,
            isSelf);

        if (_hub != null)
        {
            try
            {
                await _hub.Clients.Group(MatchScoreHub.AttendanceSessionGroup(record.SessionId))
                    .SendAsync("AttendanceUpdated", dto);
            }
            catch { }
        }

        return Json(new
        {
            success = true,
            data = dto,
            message = newResponse == ResponseStatus.Attending
                ? "Đã xác nhận Đi được và tự động đồng bộ lên bảng điểm danh của lãnh đội!"
                : "Đã gửi Báo bận và tự động đồng bộ lên bảng điểm danh của lãnh đội."
        });
    }

    // 3c. Lãnh đội bấm nút "Thúc giục bình chọn ra sân" -> Gửi thông báo nhỏ tới các tài khoản chưa bình chọn
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> NudgeUnvotedPlayers(Guid sessionId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var session = await _db.AttendanceSessions
            .Include(s => s.Team)
            .Include(s => s.Records)
                .ThenInclude(r => r.Player)
            .FirstOrDefaultAsync(s => s.Id == sessionId);

        if (session == null)
            return NotFound(new { success = false, message = "Không tìm thấy buổi sinh hoạt." });

        if (!await _auth.HasStatsAccessAsync(session.TeamId, user.Id))
            return Forbid();

        if (session.Status == SessionStatus.Cancelled)
            return BadRequest(new { success = false, message = "Buổi sinh hoạt đã bị hủy." });

        var unvotedRecords = session.Records
            .Where(r => (r.Response == ResponseStatus.NotRecorded || r.Response == ResponseStatus.NoResponse)
                        && (r.Player == null || r.Player.AvailabilityStatus == PlayerAvailabilityStatus.Available))
            .ToList();

        if (unvotedRecords.Count == 0)
        {
            return Json(new
            {
                success = true,
                nudgedCount = 0,
                unlinkedCount = 0,
                totalUnvoted = 0,
                message = "Tất cả cầu thủ đều đã bình chọn ra sân rồi!"
            });
        }

        string senderName = !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName : (user.UserName ?? "Lãnh đội");
        string teamName = session.Team?.Name ?? "Đội bóng";
        string sessionUrl = Url.Action(nameof(Detail), "Attendance", new { id = session.Id }) ?? $"/Attendance/Detail/{session.Id}";
        string title = $"Nhắc bình chọn ra sân · {teamName}";
        string shortBody = $"{senderName} nhắc bạn xác nhận lịch \"{session.Title}\" ({session.SessionDateTime:dd/MM HH:mm}). Bấm để chọn Đi được / Báo bận ngay!";

        int nudgedCount = 0;
        int unlinkedCount = 0;

        foreach (var rec in unvotedRecords)
        {
            var targetUserId = rec.Player?.LinkedUserId;
            if (string.IsNullOrWhiteSpace(targetUserId))
            {
                unlinkedCount++;
                continue;
            }

            // 1. Gửi thông báo nhỏ real-time qua SignalR nếu cầu thủ đang mở web
            if (_hub != null)
            {
                try
                {
                    var nudgeDto = new AttendanceNudgeBroadcastDto(
                        session.Id,
                        teamName,
                        title,
                        shortBody,
                        sessionUrl,
                        senderName,
                        DateTime.UtcNow.ToString("O"));
                    await _hub.Clients.User(targetUserId).SendAsync("AttendanceNudge", nudgeDto);
                }
                catch { }
            }

            // 2. Lưu thông báo ngắn vào hộp thư nội bộ để cầu thủ thấy ngay cả khi đang offline
            if (_messaging != null && targetUserId != user.Id)
            {
                try
                {
                    await _messaging.SendLeadershipToMemberMessageAsync(
                        session.TeamId,
                        user.Id,
                        targetUserId,
                        title,
                        shortBody);
                }
                catch { }
            }

            nudgedCount++;
        }

        string summary = nudgedCount > 0
            ? $"Đã gửi thông báo thúc giục tới {nudgedCount} tài khoản chưa bình chọn."
            : "Các cầu thủ chưa bình chọn hiện chưa liên kết tài khoản Xball.";
        if (nudgedCount > 0 && unlinkedCount > 0)
            summary += $" ({unlinkedCount} cầu thủ chưa liên kết tài khoản.)";

        return Json(new
        {
            success = true,
            nudgedCount,
            unlinkedCount,
            totalUnvoted = unvotedRecords.Count,
            message = summary
        });
    }

    // 3d. Lãnh đội 1 chạm đánh dấu toàn bộ người đã báo "Đi được" thành "Có mặt" tại sân
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllAttendingAsPresent(Guid sessionId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var session = await _db.AttendanceSessions
            .Include(s => s.Records).ThenInclude(r => r.Player)
            .FirstOrDefaultAsync(s => s.Id == sessionId);
        if (session == null) return NotFound(new { success = false, message = "Không tìm thấy buổi sinh hoạt." });
        if (!await _auth.HasStatsAccessAsync(session.TeamId, user.Id)) return Forbid();
        if (session.Status == SessionStatus.Cancelled)
            return BadRequest(new { success = false, message = "Buổi sinh hoạt đã bị hủy." });
        if (await CompetitionRules.IsClosedAsync(_db, session.TeamId, session.StatisticalPeriod))
            return Conflict(new { success = false, message = "Kỳ đã chốt. Hãy mở lại kỳ trong Giữ Lửa trước." });

        var toUpdate = session.Records
            .Where(r => r.Response == ResponseStatus.Attending && r.Actual != ActualStatus.Present)
            .ToList();

        foreach (var r in toUpdate)
        {
            r.Actual = ActualStatus.Present;
        }

        await _db.SaveChangesAsync();
        await _calcEngine.RecalculateSessionPenaltiesAsync(session.Id);
        if (session.Status == SessionStatus.Finalized)
            await _fireKeeping.SyncAttendanceSessionPointsAsync(session.Id, user.Id);

        int presentCount = session.Records.Count(r => r.Actual == ActualStatus.Present);
        int absentCount = session.Records.Count(r => r.Actual == ActualStatus.Absent);
        int unvotedCount = session.Records.Count(r => r.Response == ResponseStatus.NotRecorded || r.Response == ResponseStatus.NoResponse);
        string actorName = !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName : (user.UserName ?? "Lãnh đội");

        if (_hub != null)
        {
            foreach (var r in toUpdate)
            {
                try
                {
                    await _hub.Clients.Group(MatchScoreHub.AttendanceSessionGroup(session.Id)).SendAsync("AttendanceUpdated",
                        new AttendanceRecordBroadcastDto(
                            session.Id, r.Id, r.Player?.FullName ?? "Cầu thủ",
                            (int)r.Response, (int)r.Actual,
                            presentCount, absentCount, presentCount + absentCount, session.Records.Count, unvotedCount,
                            actorName, false));
                }
                catch { }
            }
        }

        return Json(new
        {
            success = true,
            updatedCount = toUpdate.Count,
            updatedIds = toUpdate.Select(r => r.Id).ToList(),
            presentCount,
            absentCount,
            checkedCount = presentCount + absentCount,
            totalCount = session.Records.Count,
            message = toUpdate.Count > 0
                ? $"Đã đánh dấu Có mặt cho {toUpdate.Count} cầu thủ đã báo đi!"
                : "Tất cả cầu thủ báo đi đã ở trạng thái Có mặt rồi."
        });
    }

    // 3e. 1 chạm "Lặp lại buổi tuần trước" (+7 ngày, giữ nguyên sân/giờ, tự động miễn cho cầu thủ đang chấn thương/nghỉ)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RepeatLastSession(Guid teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.HasStatsAccessAsync(teamId, user.Id)) return Forbid();

        var last = await _db.AttendanceSessions
            .AsNoTracking()
            .Where(s => s.TeamId == teamId && s.Status != SessionStatus.Cancelled)
            .OrderByDescending(s => s.SessionDateTime)
            .FirstOrDefaultAsync();

        if (last == null)
        {
            TempData["Error"] = "Đội chưa có buổi sinh hoạt nào trước đó để lặp lại.";
            return RedirectToAction(nameof(Sessions), new { teamId });
        }

        var nextDate = last.SessionDateTime.AddDays(7);
        while (nextDate < CompetitionRules.LocalNow)
            nextDate = nextDate.AddDays(7);

        var leadSpan = last.SessionDateTime - last.ResponseDeadline;
        if (leadSpan.TotalMinutes <= 0 || leadSpan.TotalDays > 7) leadSpan = TimeSpan.FromHours(6);

        var period = nextDate.ToString("yyyy-MM");
        if (await CompetitionRules.IsClosedAsync(_db, teamId, period))
        {
            TempData["Error"] = $"Kỳ {period} đã chốt sổ. Hãy mở lại kỳ trong Giữ Lửa trước khi tạo buổi mới.";
            return RedirectToAction(nameof(Sessions), new { teamId, period });
        }

        var session = new AttendanceSession
        {
            TeamId = teamId,
            Title = last.Title,
            SessionDateTime = nextDate,
            ResponseDeadline = nextDate - leadSpan,
            StatisticalPeriod = period,
            PitchName = last.PitchName,
            PitchType = last.PitchType,
            Status = SessionStatus.Draft,
            Notes = last.Notes
        };

        _db.AttendanceSessions.Add(session);
        await _db.SaveChangesAsync();

        var players = await _db.Players.Where(p => p.TeamId == teamId && p.IsActive).ToListAsync();
        foreach (var p in players)
        {
            bool isOut = p.AvailabilityStatus != PlayerAvailabilityStatus.Available &&
                         (!p.ExpectedReturnDate.HasValue || p.ExpectedReturnDate.Value.Date >= nextDate.Date);
            _db.AttendanceRecords.Add(new AttendanceRecord
            {
                SessionId = session.Id,
                PlayerId = p.Id,
                Response = isOut ? ResponseStatus.Excused : ResponseStatus.NotRecorded,
                Actual = ActualStatus.NotChecked,
                PenaltyReason = isOut ? (p.AvailabilityStatus == PlayerAvailabilityStatus.Injured ? "Đang chấn thương" : "Tạm nghỉ phép") : null
            });
        }
        await _db.SaveChangesAsync();

        string sessionUrl = Url.Action(nameof(Detail), "Attendance", new { id = session.Id }) ?? $"/Attendance/Detail/{session.Id}";
        int notifiedMembers = await NotifyTeamMembersAsync(
            teamId,
            session.Id,
            user,
            "Lịch tuần mới · Anh em điểm danh",
            $"vừa lên lịch lặp lại \"{session.Title}\" lúc {session.SessionDateTime:dd/MM HH:mm} tại {(string.IsNullOrWhiteSpace(session.PitchName) ? "sân đội" : session.PitchName)}. Anh em vào điểm danh ngay!",
            sessionUrl);

        TempData["Success"] = $"Đã tạo nhanh buổi tuần mới ({nextDate:dd/MM HH:mm}) và thông báo tới {notifiedMembers} thành viên!";
        return RedirectToAction(nameof(Detail), new { id = session.Id });
    }

    // 4. Tạo buổi tập / trận đấu mới
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateSession(Guid teamId, string title, DateTime sessionDateTime, DateTime? responseDeadline, string? statisticalPeriod, string? pitchName, string? pitchType, string? notes)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasStatsAccessAsync(teamId, user.Id))
            return Forbid();

        var deadline = responseDeadline ?? sessionDateTime.Date.AddHours(12);
        var period = string.IsNullOrEmpty(statisticalPeriod) ? sessionDateTime.ToString("yyyy-MM") : statisticalPeriod;
        if (period != sessionDateTime.ToString("yyyy-MM")) return BadRequest(new { message = "Kỳ thống kê phải trùng tháng sinh hoạt." });
        if (await CompetitionRules.IsClosedAsync(_db, teamId, period)) return Conflict(new { message = "Kỳ đã chốt. Hãy mở lại kỳ trước khi tạo buổi." });

        var session = new AttendanceSession
        {
            TeamId = teamId,
            Title = string.IsNullOrWhiteSpace(title) ? "Buổi sinh hoạt bóng đá" : title.Trim(),
            SessionDateTime = sessionDateTime,
            ResponseDeadline = deadline,
            StatisticalPeriod = period,
            PitchName = pitchName?.Trim() ?? string.Empty,
            PitchType = string.IsNullOrWhiteSpace(pitchType) ? "7 người" : pitchType.Trim(),
            Status = SessionStatus.Draft,
            Notes = notes
        };

        _db.AttendanceSessions.Add(session);
        await _db.SaveChangesAsync();

        // Tạo sẵn các bản ghi cho toàn bộ cầu thủ active
        var players = await _db.Players.Where(p => p.TeamId == teamId && p.IsActive).ToListAsync();
        foreach (var p in players)
        {
            _db.AttendanceRecords.Add(new AttendanceRecord
            {
                SessionId = session.Id,
                PlayerId = p.Id,
                Response = ResponseStatus.NotRecorded,
                Actual = ActualStatus.NotChecked
            });
        }
        await _db.SaveChangesAsync();

        // Tự động gửi thông báo tới toàn bộ thành viên trong đội vào điểm danh
        string sessionUrl = Url.Action(nameof(Detail), "Attendance", new { id = session.Id }) ?? $"/Attendance/Detail/{session.Id}";
        int notifiedMembers = await NotifyTeamMembersAsync(
            teamId,
            session.Id,
            user,
            "Buổi sinh hoạt mới · Anh em điểm danh",
            $"vừa tạo buổi sinh hoạt mới \"{session.Title}\" lúc {session.SessionDateTime:dd/MM HH:mm} (hạn báo quân {session.ResponseDeadline:dd/MM HH:mm}). Anh em vào điểm danh ngay!",
            sessionUrl);

        TempData["Success"] = notifiedMembers > 0
            ? $"Đã tạo buổi sinh hoạt và gửi thông báo điểm danh tới {notifiedMembers} thành viên trong đội!"
            : "Đã tạo buổi sinh hoạt thành công!";
        return RedirectToAction(nameof(Detail), new { id = session.Id });
    }

    private async Task<int> NotifyTeamMembersAsync(
        Guid teamId,
        Guid sessionId,
        ApplicationUser sender,
        string subjectPrefix,
        string actionSummary,
        string targetUrl)
    {
        var team = await _db.Teams.AsNoTracking().FirstOrDefaultAsync(t => t.Id == teamId);
        string teamName = team?.Name ?? "Đội bóng";
        string senderName = !string.IsNullOrWhiteSpace(sender.FullName) ? sender.FullName : (sender.UserName ?? "Lãnh đội");
        string fullTitle = $"{subjectPrefix} · {teamName}";
        string fullMessage = $"{senderName} {actionSummary}";

        // Tập hợp tất cả tài khoản thành viên trong đội (cả TeamMembers lẫn Player có LinkedUserId), trừ người tạo
        var memberUserIds = await _db.TeamMembers
            .AsNoTracking()
            .Where(tm => tm.TeamId == teamId)
            .Select(tm => tm.UserId)
            .ToListAsync();

        var linkedPlayerUserIds = await _db.Players
            .AsNoTracking()
            .Where(p => p.TeamId == teamId && p.IsActive && !string.IsNullOrEmpty(p.LinkedUserId))
            .Select(p => p.LinkedUserId!)
            .ToListAsync();

        var recipientIds = memberUserIds
            .Concat(linkedPlayerUserIds)
            .Where(uid => !string.IsNullOrWhiteSpace(uid) && uid != sender.Id)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // 1. Gửi thông báo nhỏ real-time qua SignalR cho các thành viên đang mở web
        if (_hub != null && recipientIds.Count > 0)
        {
            var toastDto = new AttendanceNudgeBroadcastDto(
                sessionId,
                teamName,
                fullTitle,
                fullMessage,
                targetUrl,
                senderName,
                DateTime.UtcNow.ToString("O"));

            foreach (var uid in recipientIds)
            {
                try
                {
                    await _hub.Clients.User(uid).SendAsync("AttendanceNudge", toastDto);
                }
                catch { }
            }
        }

        // 2. Tự động đăng thông báo vào hộp thư đội để thành viên chưa online vẫn thấy khi đăng nhập
        bool announced = false;
        if (_messaging != null)
        {
            try
            {
                var res = await _messaging.SendTeamAnnouncementAsync(teamId, sender.Id, fullTitle, fullMessage);
                announced = res.Success;
            }
            catch { }
        }

        if (!announced)
        {
            try
            {
                _db.TeamMessages.Add(new TeamMessage
                {
                    TeamId = teamId,
                    SenderUserId = sender.Id,
                    MessageType = TeamMessageType.Announcement,
                    Title = fullTitle.Length > 200 ? fullTitle[..200] : fullTitle,
                    Content = fullMessage.Length > 2000 ? fullMessage[..2000] : fullMessage,
                    CreatedAt = DateTime.UtcNow
                });
                await _db.SaveChangesAsync();
            }
            catch { }
        }

        return recipientIds.Count;
    }

    // 5. Chốt sổ điểm danh buổi sinh hoạt -> Kích hoạt ghi sổ điểm AB
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FinalizeSession(Guid id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var session = await _db.AttendanceSessions.FindAsync(id);
        if (session == null) return NotFound();

        if (!await _auth.HasStatsAccessAsync(session.TeamId, user.Id))
            return Forbid();

        if (session.SessionDateTime > CompetitionRules.LocalNow) return BadRequest(new { message = "Chỉ chốt điểm danh sau giờ sinh hoạt." });
        if (await CompetitionRules.IsClosedAsync(_db, session.TeamId, session.StatisticalPeriod)) return Conflict(new { message = "Kỳ đã chốt. Hãy mở lại kỳ trước khi chốt buổi." });
        session.Status = SessionStatus.Finalized;
        await _db.SaveChangesAsync();

        // Đồng bộ điểm chuyên cần vào Sổ AB
        await _fireKeeping.SyncAttendanceSessionPointsAsync(session.Id, user.Id);

        TempData["Success"] = "Đã chốt sổ điểm danh và ghi nhận điểm AB giữ lửa cho cầu thủ có mặt!";
        return RedirectToAction(nameof(Detail), new { id = session.Id });
    }

    // 6. Hủy buổi sinh hoạt -> Thu hồi an toàn điểm AB chuyên cần
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelSession(Guid id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var session = await _db.AttendanceSessions.FindAsync(id);
        if (session == null) return NotFound();

        if (!await _auth.HasStatsAccessAsync(session.TeamId, user.Id))
            return Forbid();

        if (await CompetitionRules.IsClosedAsync(_db, session.TeamId, session.StatisticalPeriod)) return Conflict(new { message = "Kỳ đã chốt. Hãy mở lại kỳ trước khi hủy buổi." });
        session.Status = SessionStatus.Cancelled;
        await _db.SaveChangesAsync();

        // Thu hồi điểm trong sổ AB
        await _fireKeeping.SyncAttendanceSessionPointsAsync(session.Id, user.Id);

        TempData["Success"] = "Đã hủy buổi sinh hoạt và thu hồi điểm AB liên quan.";
        return RedirectToAction(nameof(Sessions), new { teamId = session.TeamId });
    }
}
