using AloBall.Web.Data.Entities;
using AloBall.Web.Hubs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

public partial class TeamsController
{
    private static bool IsPollExpired(TeamPoll poll) =>
        poll.ExpiresAt.HasValue && poll.ExpiresAt.Value <= DateTime.UtcNow;

    private static string? FormatPollExpiresLabel(TeamPoll poll)
    {
        if (!poll.ExpiresAt.HasValue) return null;
        var local = poll.ExpiresAt.Value.Kind == DateTimeKind.Utc
            ? poll.ExpiresAt.Value.AddHours(7)
            : poll.ExpiresAt.Value;
        return IsPollExpired(poll)
            ? $"Đã hết hạn lúc {local:HH:mm dd/MM}"
            : $"Hết hạn {local:HH:mm dd/MM}";
    }

    private async Task<object> BuildPollPayloadAsync(TeamPoll poll, string? currentUserId)
    {
        var allVotes = await _db.TeamPollVotes.AsNoTracking()
            .Where(v => v.PollId == poll.Id)
            .ToListAsync();

        var voterNameMap = new Dictionary<string, string>();
        if (!poll.IsAnonymous && allVotes.Any())
        {
            var voterIds = allVotes.Select(v => v.VoterUserId).Distinct().ToList();
            var players = await _db.Players.AsNoTracking()
                .Where(p => p.TeamId == poll.TeamId && p.LinkedUserId != null && voterIds.Contains(p.LinkedUserId))
                .Select(p => new { p.LinkedUserId, p.FullName, p.KitNumber })
                .ToListAsync();
            foreach (var p in players)
            {
                if (!string.IsNullOrEmpty(p.LinkedUserId) && !voterNameMap.ContainsKey(p.LinkedUserId))
                {
                    voterNameMap[p.LinkedUserId] = p.KitNumber.HasValue ? $"#{p.KitNumber} {p.FullName}" : p.FullName;
                }
            }

            var missingIds = voterIds.Where(id => !voterNameMap.ContainsKey(id)).ToList();
            if (missingIds.Any())
            {
                var users = await _db.Users.AsNoTracking()
                    .Where(u => missingIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.FullName, u.UserName })
                    .ToListAsync();
                foreach (var u in users)
                {
                    voterNameMap[u.Id] = string.IsNullOrWhiteSpace(u.FullName) ? (u.UserName ?? "Thành viên") : u.FullName;
                }
            }
        }

        int totalVotes = allVotes.Count;
        int totalVoters = allVotes.Select(v => v.VoterUserId).Distinct().Count();
        var myOptionIds = string.IsNullOrEmpty(currentUserId)
            ? new List<Guid>()
            : allVotes.Where(v => v.VoterUserId == currentUserId).Select(v => v.OptionId).Distinct().ToList();

        int denom = poll.AllowMultipleChoices ? totalVoters : totalVotes;
        bool effectiveClosed = poll.IsClosed || IsPollExpired(poll);

        var options = poll.Options
            .OrderBy(o => o.DisplayOrder)
            .Select(o =>
            {
                var optVotes = allVotes.Where(v => v.OptionId == o.Id).ToList();
                int count = optVotes.Count;
                int pct = denom > 0 ? (int)Math.Round(count * 100.0 / denom) : 0;
                var voters = poll.IsAnonymous
                    ? new List<string>()
                    : optVotes.Select(v => voterNameMap.GetValueOrDefault(v.VoterUserId, "Thành viên")).Distinct().ToList();
                return new
                {
                    id = o.Id,
                    label = o.Label,
                    votes = count,
                    pct,
                    isMine = myOptionIds.Contains(o.Id),
                    voters
                };
            })
            .ToList();

        return new
        {
            pollId = poll.Id,
            teamId = poll.TeamId,
            question = poll.Question,
            isClosed = effectiveClosed,
            allowMultipleChoices = poll.AllowMultipleChoices,
            allowAddOptions = poll.AllowAddOptions,
            isAnonymous = poll.IsAnonymous,
            expiresAt = poll.ExpiresAt?.ToString("O"),
            expiresLabel = FormatPollExpiresLabel(poll),
            totalVotes,
            totalVoters,
            myOptionId = myOptionIds.FirstOrDefault() == Guid.Empty ? (Guid?)null : myOptionIds.First(),
            myOptionIds,
            options
        };
    }

    private async Task BroadcastPollUpdatedAsync(TeamPoll poll, string eventType, string actorName)
    {
        var hub = HttpContext?.RequestServices?.GetService<IHubContext<MatchScoreHub>>();
        if (hub == null) return;
        try
        {
            var snapshot = await BuildPollPayloadAsync(poll, null);
            var payload = new
            {
                eventType,
                actorName,
                sentAtIso = DateTime.UtcNow.ToString("O"),
                poll = snapshot
            };

            // Phát đồng thời tới SignalR TeamGroup và danh sách User của đội để đảm bảo 100% thành viên nhận tức thì
            await hub.Clients.Group(MatchScoreHub.TeamGroup(poll.TeamId)).SendAsync("TeamPollUpdated", payload);

            var memberIds = await _db.TeamMembers.AsNoTracking()
                .Where(tm => tm.TeamId == poll.TeamId)
                .Select(tm => tm.UserId)
                .Distinct()
                .ToListAsync();
            if (memberIds.Any())
            {
                await hub.Clients.Users(memberIds).SendAsync("TeamPollUpdated", payload);
            }
        }
        catch { }
    }

    // 8. Lấy nhanh bình chọn mới nhất của đội (dùng đồng bộ tức thì khi reconnect / mở lại tab)
    [HttpGet]
    [Authorize]
    public async Task<IActionResult> LatestPoll(Guid teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.HasMemberAccessAsync(teamId, user.Id)) return Forbid();

        var latest = await _db.TeamPolls
            .AsNoTracking()
            .Include(p => p.Options.OrderBy(o => o.DisplayOrder))
            .Include(p => p.Votes)
            .Where(p => p.TeamId == teamId)
            .OrderBy(p => p.IsClosed)
            .ThenByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync();

        if (latest == null)
            return Json(new { success = true, poll = (object?)null });

        var payload = await BuildPollPayloadAsync(latest, user.Id);
        return Json(new { success = true, poll = payload });
    }

    // 8a. Lãnh đội tạo khảo sát / bình chọn nhanh chuẩn Zalo trong đội (Team Polls)
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePoll(
        Guid teamId,
        string question,
        List<string>? options,
        bool allowMultipleChoices = false,
        bool allowAddOptions = false,
        bool isAnonymous = false,
        string? durationPreset = null,
        DateTime? expiresAt = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.HasManagerAccessAsync(teamId, user.Id)) return Forbid();

        var cleanQuestion = (question ?? string.Empty).Trim();
        var cleanOptions = (options ?? new List<string>())
            .Select(o => (o ?? string.Empty).Trim())
            .Where(o => !string.IsNullOrWhiteSpace(o))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();

        if (string.IsNullOrWhiteSpace(cleanQuestion) || cleanOptions.Count < 2)
        {
            return BadRequest(new { success = false, message = "Vui lòng nhập câu hỏi và ít nhất 2 phương án." });
        }

        if (cleanQuestion.Length > 200) cleanQuestion = cleanQuestion[..200];

        DateTime? resolvedExpiresAt = null;
        if (string.Equals(durationPreset, "24h", StringComparison.OrdinalIgnoreCase))
        {
            resolvedExpiresAt = DateTime.UtcNow.AddHours(24);
        }
        else if (string.Equals(durationPreset, "72h", StringComparison.OrdinalIgnoreCase))
        {
            resolvedExpiresAt = DateTime.UtcNow.AddHours(72);
        }
        else if (string.Equals(durationPreset, "custom", StringComparison.OrdinalIgnoreCase) && expiresAt.HasValue)
        {
            // Browser datetime-local gửi giờ địa phương (UTC+7)
            var utc = expiresAt.Value.Kind == DateTimeKind.Utc
                ? expiresAt.Value
                : DateTime.SpecifyKind(expiresAt.Value.AddHours(-7), DateTimeKind.Utc);
            if (utc > DateTime.UtcNow.AddMinutes(5))
                resolvedExpiresAt = utc;
        }

        var poll = new TeamPoll
        {
            TeamId = teamId,
            Question = cleanQuestion,
            CreatedByUserId = user.Id,
            IsClosed = false,
            AllowMultipleChoices = allowMultipleChoices,
            AllowAddOptions = allowAddOptions,
            IsAnonymous = isAnonymous,
            ExpiresAt = resolvedExpiresAt,
            CreatedAt = DateTime.UtcNow
        };

        int idx = 0;
        foreach (var label in cleanOptions)
        {
            poll.Options.Add(new TeamPollOption
            {
                PollId = poll.Id,
                Label = label.Length > 120 ? label[..120] : label,
                DisplayOrder = idx++
            });
        }

        _db.TeamPolls.Add(poll);
        await _db.SaveChangesAsync();

        string actorName = string.IsNullOrWhiteSpace(user.FullName) ? (user.UserName ?? "Lãnh đội") : user.FullName;
        await BroadcastPollUpdatedAsync(poll, "created", actorName);

        var hub = HttpContext?.RequestServices?.GetService<IHubContext<MatchScoreHub>>();
        if (hub != null)
        {
            try
            {
                var team = await _db.Teams.AsNoTracking().FirstOrDefaultAsync(t => t.Id == teamId);
                var memberIds = await _db.TeamMembers.AsNoTracking()
                    .Where(tm => tm.TeamId == teamId && tm.UserId != user.Id)
                    .Select(tm => tm.UserId)
                    .ToListAsync();
                string url = Url.Action(nameof(Dashboard), "Teams", new { id = teamId }) ?? $"/Teams/Dashboard/{teamId}";
                var dto = new AttendanceNudgeBroadcastDto(
                    poll.Id,
                    team?.Name ?? "CLB",
                    $"Bình chọn mới · {team?.Name}",
                    cleanQuestion,
                    url,
                    actorName,
                    DateTime.UtcNow.ToString("O"));
                foreach (var uid in memberIds)
                {
                    await hub.Clients.User(uid).SendAsync("AttendanceNudge", dto);
                }
            }
            catch { }
        }

        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest" ||
            Request.Headers["Accept"].ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase))
        {
            var payload = await BuildPollPayloadAsync(poll, user.Id);
            return Json(new
            {
                success = true,
                pollId = poll.Id,
                question = poll.Question,
                poll = payload,
                options = poll.Options.OrderBy(o => o.DisplayOrder).Select(o => new { id = o.Id, label = o.Label, votes = 0, pct = 0 }),
                message = "Đã tạo bình chọn và hiển thị ngay tới toàn đội!"
            });
        }

        TempData["Success"] = "Đã tạo bình chọn cho đội!";
        return RedirectToAction(nameof(Dashboard), new { id = teamId, tab = "manage" });
    }

    // 8b. Thành viên trong đội bình chọn (hỗ trợ cả chọn 1 & chọn nhiều chuẩn Zalo + phát Real-time)
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> VotePoll(Guid pollId, Guid? optionId = null, List<Guid>? optionIds = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var poll = await _db.TeamPolls
            .Include(p => p.Options)
            .FirstOrDefaultAsync(p => p.Id == pollId);
        if (poll == null) return NotFound(new { success = false, message = "Cuộc bình chọn không tồn tại." });

        if (!await _auth.HasMemberAccessAsync(poll.TeamId, user.Id)) return Forbid();
        if (poll.IsClosed || IsPollExpired(poll))
            return Conflict(new { success = false, message = "Cuộc bình chọn đã đóng hoặc đã hết hạn." });

        var chosenIds = new List<Guid>();
        if (optionIds != null && optionIds.Any())
            chosenIds.AddRange(optionIds);
        if (optionId.HasValue && optionId.Value != Guid.Empty && !chosenIds.Contains(optionId.Value))
            chosenIds.Add(optionId.Value);

        var validOptionIds = poll.Options.Select(o => o.Id).ToHashSet();
        chosenIds = chosenIds.Where(id => validOptionIds.Contains(id)).Distinct().ToList();

        if (!chosenIds.Any())
            return BadRequest(new { success = false, message = "Vui lòng chọn ít nhất 1 phương án hợp lệ." });

        if (!poll.AllowMultipleChoices && chosenIds.Count > 1)
            chosenIds = new List<Guid> { chosenIds[0] };

        var existingVotes = await _db.TeamPollVotes
            .Where(v => v.PollId == pollId && v.VoterUserId == user.Id)
            .ToListAsync();
        if (existingVotes.Any())
        {
            _db.TeamPollVotes.RemoveRange(existingVotes);
            await _db.SaveChangesAsync();
        }

        var now = DateTime.UtcNow;
        foreach (var oid in chosenIds)
        {
            _db.TeamPollVotes.Add(new TeamPollVote
            {
                PollId = pollId,
                OptionId = oid,
                VoterUserId = user.Id,
                VotedAt = now
            });
        }

        await _db.SaveChangesAsync();

        string actorName = string.IsNullOrWhiteSpace(user.FullName) ? (user.UserName ?? "Thành viên") : user.FullName;
        await BroadcastPollUpdatedAsync(poll, "voted", actorName);

        var payload = await BuildPollPayloadAsync(poll, user.Id);
        // Trả về cả cấu trúc phẳng (tương thích ngược) lẫn object `poll` đầy đủ
        var allVotes = await _db.TeamPollVotes.AsNoTracking().Where(v => v.PollId == pollId).ToListAsync();
        int totalVotes = allVotes.Count;
        int totalVoters = allVotes.Select(v => v.VoterUserId).Distinct().Count();
        int denom = poll.AllowMultipleChoices ? totalVoters : totalVotes;
        var summary = poll.Options
            .OrderBy(o => o.DisplayOrder)
            .Select(o =>
            {
                int count = allVotes.Count(v => v.OptionId == o.Id);
                int pct = denom > 0 ? (int)Math.Round(count * 100.0 / denom) : 0;
                return new { id = o.Id, label = o.Label, votes = count, pct, isMine = chosenIds.Contains(o.Id) };
            })
            .ToList();

        return Json(new
        {
            success = true,
            pollId,
            myOptionId = chosenIds.First(),
            myOptionIds = chosenIds,
            totalVotes,
            totalVoters,
            options = summary,
            poll = payload,
            message = existingVotes.Any() ? "Đã cập nhật lựa chọn bình chọn của bạn!" : "Đã ghi nhận bình chọn của bạn!"
        });
    }

    // 8b2. Thành viên rút / bỏ toàn bộ bình chọn của mình (giống Zalo "Bỏ bình chọn")
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UnvotePoll(Guid pollId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var poll = await _db.TeamPolls
            .Include(p => p.Options)
            .FirstOrDefaultAsync(p => p.Id == pollId);
        if (poll == null) return NotFound(new { success = false, message = "Cuộc bình chọn không tồn tại." });

        if (!await _auth.HasMemberAccessAsync(poll.TeamId, user.Id)) return Forbid();
        if (poll.IsClosed || IsPollExpired(poll))
            return Conflict(new { success = false, message = "Cuộc bình chọn đã đóng hoặc đã hết hạn." });

        var existingVotes = await _db.TeamPollVotes
            .Where(v => v.PollId == pollId && v.VoterUserId == user.Id)
            .ToListAsync();
        if (existingVotes.Any())
        {
            _db.TeamPollVotes.RemoveRange(existingVotes);
            await _db.SaveChangesAsync();
        }

        string actorName = string.IsNullOrWhiteSpace(user.FullName) ? (user.UserName ?? "Thành viên") : user.FullName;
        await BroadcastPollUpdatedAsync(poll, "unvoted", actorName);

        var payload = await BuildPollPayloadAsync(poll, user.Id);
        return Json(new
        {
            success = true,
            pollId,
            myOptionId = (Guid?)null,
            myOptionIds = Array.Empty<Guid>(),
            poll = payload,
            message = "Đã bỏ bình chọn của bạn."
        });
    }

    // 8c. Thành viên thêm phương án mới ngay trong cuộc bình chọn (nếu AllowAddOptions = true hoặc là Lãnh đội)
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddPollOption(Guid pollId, string label)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var poll = await _db.TeamPolls
            .Include(p => p.Options)
            .FirstOrDefaultAsync(p => p.Id == pollId);
        if (poll == null) return NotFound(new { success = false, message = "Cuộc bình chọn không tồn tại." });

        bool isManager = await _auth.HasManagerAccessAsync(poll.TeamId, user.Id);
        if (!await _auth.HasMemberAccessAsync(poll.TeamId, user.Id)) return Forbid();
        if (!poll.AllowAddOptions && !isManager)
            return Forbid();
        if (poll.IsClosed || IsPollExpired(poll))
            return Conflict(new { success = false, message = "Cuộc bình chọn đã đóng hoặc đã hết hạn." });

        var cleanLabel = (label ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanLabel))
            return BadRequest(new { success = false, message = "Vui lòng nhập nội dung phương án." });
        if (cleanLabel.Length > 120) cleanLabel = cleanLabel[..120];

        if (poll.Options.Count >= 10)
            return BadRequest(new { success = false, message = "Tối đa 10 phương án cho mỗi cuộc bình chọn." });

        if (poll.Options.Any(o => string.Equals(o.Label.Trim(), cleanLabel, StringComparison.OrdinalIgnoreCase)))
            return Conflict(new { success = false, message = "Phương án này đã có sẵn." });

        int nextOrder = poll.Options.Any() ? poll.Options.Max(o => o.DisplayOrder) + 1 : 0;
        var opt = new TeamPollOption
        {
            PollId = poll.Id,
            Label = cleanLabel,
            DisplayOrder = nextOrder
        };
        _db.TeamPollOptions.Add(opt);
        await _db.SaveChangesAsync();

        string actorName = string.IsNullOrWhiteSpace(user.FullName) ? (user.UserName ?? "Thành viên") : user.FullName;
        await BroadcastPollUpdatedAsync(poll, "option_added", actorName);

        var payload = await BuildPollPayloadAsync(poll, user.Id);
        return Json(new
        {
            success = true,
            poll = payload,
            message = $"Đã thêm phương án \"{cleanLabel}\"!"
        });
    }

    // 8d. Lãnh đội đóng khảo sát nhanh
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ClosePoll(Guid pollId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var poll = await _db.TeamPolls
            .Include(p => p.Options)
            .FirstOrDefaultAsync(p => p.Id == pollId);
        if (poll == null) return NotFound(new { success = false, message = "Cuộc bình chọn không tồn tại." });
        if (!await _auth.HasManagerAccessAsync(poll.TeamId, user.Id)) return Forbid();

        poll.IsClosed = true;
        await _db.SaveChangesAsync();

        string actorName = string.IsNullOrWhiteSpace(user.FullName) ? (user.UserName ?? "Lãnh đội") : user.FullName;
        await BroadcastPollUpdatedAsync(poll, "closed", actorName);

        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest" ||
            Request.Headers["Accept"].ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase))
        {
            var payload = await BuildPollPayloadAsync(poll, user.Id);
            return Json(new { success = true, pollId, poll = payload, message = "Đã đóng cuộc bình chọn." });
        }

        TempData["Success"] = "Đã đóng cuộc bình chọn.";
        return RedirectToAction(nameof(Dashboard), new { id = poll.TeamId, tab = "manage" });
    }
}
