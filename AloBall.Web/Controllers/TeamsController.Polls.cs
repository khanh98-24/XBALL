using AloBall.Web.Data.Entities;
using AloBall.Web.Hubs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

public partial class TeamsController
{
    // 8a. Lãnh đội tạo khảo sát / bình chọn nhanh trong đội (Team Polls)
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePoll(Guid teamId, string question, List<string>? options)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.HasManagerAccessAsync(teamId, user.Id)) return Forbid();

        var cleanQuestion = (question ?? string.Empty).Trim();
        var cleanOptions = (options ?? new List<string>())
            .Select(o => (o ?? string.Empty).Trim())
            .Where(o => !string.IsNullOrWhiteSpace(o))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .ToList();

        if (string.IsNullOrWhiteSpace(cleanQuestion) || cleanOptions.Count < 2)
        {
            return BadRequest(new { success = false, message = "Vui lòng nhập câu hỏi và ít nhất 2 lựa chọn." });
        }

        if (cleanQuestion.Length > 200) cleanQuestion = cleanQuestion[..200];

        var poll = new TeamPoll
        {
            TeamId = teamId,
            Question = cleanQuestion,
            CreatedByUserId = user.Id,
            IsClosed = false,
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
                string url = Url.Action(nameof(Dashboard), "Teams", new { id = teamId, tab = "manage" }) ?? $"/Teams/Dashboard/{teamId}";
                var dto = new AttendanceNudgeBroadcastDto(
                    poll.Id,
                    team?.Name ?? "CLB",
                    $"Bình chọn mới · {team?.Name}",
                    cleanQuestion,
                    url,
                    user.FullName ?? user.UserName ?? "Lãnh đội",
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
            return Json(new
            {
                success = true,
                pollId = poll.Id,
                question = poll.Question,
                options = poll.Options.OrderBy(o => o.DisplayOrder).Select(o => new { id = o.Id, label = o.Label, votes = 0, pct = 0 }),
                message = "Đã tạo khảo sát nhanh và gửi thông báo tới toàn đội!"
            });
        }

        TempData["Success"] = "Đã tạo khảo sát nhanh cho đội!";
        return RedirectToAction(nameof(Dashboard), new { id = teamId, tab = "manage" });
    }

    // 8b. Thành viên trong đội bấm 1 chạm để bình chọn (không reload trang)
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> VotePoll(Guid pollId, Guid optionId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var poll = await _db.TeamPolls
            .Include(p => p.Options)
            .FirstOrDefaultAsync(p => p.Id == pollId);
        if (poll == null) return NotFound(new { success = false, message = "Khảo sát không tồn tại." });

        if (!await _auth.HasMemberAccessAsync(poll.TeamId, user.Id)) return Forbid();
        if (poll.IsClosed) return Conflict(new { success = false, message = "Khảo sát đã đóng." });
        if (!poll.Options.Any(o => o.Id == optionId))
            return BadRequest(new { success = false, message = "Lựa chọn không hợp lệ." });

        var existingVote = await _db.TeamPollVotes
            .FirstOrDefaultAsync(v => v.PollId == pollId && v.VoterUserId == user.Id);
        if (existingVote == null)
        {
            _db.TeamPollVotes.Add(new TeamPollVote
            {
                PollId = pollId,
                OptionId = optionId,
                VoterUserId = user.Id,
                VotedAt = DateTime.UtcNow
            });
        }
        else
        {
            existingVote.OptionId = optionId;
            existingVote.VotedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync();

        var allVotes = await _db.TeamPollVotes.AsNoTracking().Where(v => v.PollId == pollId).ToListAsync();
        int totalVotes = allVotes.Count;
        var summary = poll.Options
            .OrderBy(o => o.DisplayOrder)
            .Select(o =>
            {
                int count = allVotes.Count(v => v.OptionId == o.Id);
                int pct = totalVotes > 0 ? (int)Math.Round(count * 100.0 / totalVotes) : 0;
                return new { id = o.Id, label = o.Label, votes = count, pct, isMine = o.Id == optionId };
            })
            .ToList();

        return Json(new
        {
            success = true,
            pollId,
            myOptionId = optionId,
            totalVotes,
            options = summary,
            message = "Đã ghi nhận lựa chọn của bạn!"
        });
    }

    // 8c. Lãnh đội đóng khảo sát nhanh
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ClosePoll(Guid pollId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var poll = await _db.TeamPolls.FindAsync(pollId);
        if (poll == null) return NotFound(new { success = false, message = "Khảo sát không tồn tại." });
        if (!await _auth.HasManagerAccessAsync(poll.TeamId, user.Id)) return Forbid();

        poll.IsClosed = true;
        await _db.SaveChangesAsync();

        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest" ||
            Request.Headers["Accept"].ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase))
        {
            return Json(new { success = true, pollId, message = "Đã đóng khảo sát." });
        }

        TempData["Success"] = "Đã đóng khảo sát.";
        return RedirectToAction(nameof(Dashboard), new { id = poll.TeamId, tab = "manage" });
    }
}
