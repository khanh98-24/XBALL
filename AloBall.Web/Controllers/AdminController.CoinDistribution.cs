using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

public partial class AdminController
{
    [HttpGet]
    public async Task<IActionResult> CoinDistribution(string? search = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null || !await _auth.IsPlatformAdminAsync(user.Id))
            return Forbid();

        var cleanSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();

        var captainMembers = await _db.TeamMembers
            .Include(tm => tm.Team)
            .Include(tm => tm.User)
            .Where(tm => tm.Role == TeamRole.Owner || tm.Role == TeamRole.Manager)
            .OrderBy(tm => tm.Team.Name)
            .ThenBy(tm => tm.Role)
            .ToListAsync();

        var captainUserIds = captainMembers
            .Select(tm => tm.UserId)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var linkedPlayers = captainUserIds.Count > 0
            ? await _db.Players
                .Where(p => p.LinkedUserId != null && captainUserIds.Contains(p.LinkedUserId))
                .ToListAsync()
            : new List<Player>();

        var playerIds = linkedPlayers.Select(p => p.Id).ToList();

        var abByPlayer = playerIds.Count > 0
            ? await _db.PlayerAbJournalEntries
                .Where(e => playerIds.Contains(e.PlayerId))
                .GroupBy(e => e.PlayerId)
                .Select(g => new
                {
                    PlayerId = g.Key,
                    TotalAb = g.Sum(x => x.Points),
                    AdminGranted = g.Where(x => x.SourceDomain == AbSourceDomain.AdminGrant).Sum(x => x.Points)
                })
                .ToDictionaryAsync(x => x.PlayerId, x => (x.TotalAb, x.AdminGranted))
            : new Dictionary<Guid, (int TotalAb, int AdminGranted)>();

        var rows = new List<AdminCaptainCoinRowDto>();
        foreach (var tm in captainMembers)
        {
            if (tm.Team == null || tm.User == null) continue;

            var userPlayers = linkedPlayers.Where(p => p.LinkedUserId == tm.UserId).ToList();
            var teamPlayer = userPlayers.FirstOrDefault(p => p.TeamId == tm.TeamId);

            int currentBalance = userPlayers.Sum(p => abByPlayer.TryGetValue(p.Id, out var stat) ? stat.TotalAb : 0);
            int adminGrantedInTeam = teamPlayer != null && abByPlayer.TryGetValue(teamPlayer.Id, out var teamStat)
                ? teamStat.AdminGranted
                : 0;

            var captainName = !string.IsNullOrWhiteSpace(tm.User.FullName)
                ? tm.User.FullName
                : (tm.User.UserName ?? tm.User.Email ?? "Đội trưởng");
            var captainEmail = tm.User.Email ?? tm.User.UserName ?? string.Empty;

            if (!string.IsNullOrEmpty(cleanSearch))
            {
                bool matches = tm.Team.Name.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase)
                               || captainName.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase)
                               || captainEmail.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase)
                               || (tm.Team.ActivityArea?.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase) == true);
                if (!matches) continue;
            }

            rows.Add(new AdminCaptainCoinRowDto
            {
                TeamId = tm.TeamId,
                TeamName = tm.Team.Name,
                TeamSlug = tm.Team.Slug,
                ActivityArea = tm.Team.ActivityArea,
                CaptainUserId = tm.UserId,
                CaptainName = captainName,
                CaptainEmail = captainEmail,
                Role = tm.Role,
                LinkedPlayerId = teamPlayer?.Id,
                CurrentAbCoinBalance = Math.Max(0, currentBalance),
                AdminGrantedTotal = adminGrantedInTeam
            });
        }

        var adminEntries = await _db.PlayerAbJournalEntries
            .Include(e => e.Team)
            .Include(e => e.Player).ThenInclude(p => p.LinkedUser)
            .Where(e => e.SourceDomain == AbSourceDomain.AdminGrant)
            .OrderByDescending(e => e.CreatedAt)
            .Take(50)
            .ToListAsync();

        var totalAdminDistributed = await _db.PlayerAbJournalEntries
            .Where(e => e.SourceDomain == AbSourceDomain.AdminGrant)
            .SumAsync(e => (int?)e.Points) ?? 0;

        var totalAdminTx = await _db.PlayerAbJournalEntries
            .CountAsync(e => e.SourceDomain == AbSourceDomain.AdminGrant);

        var vm = new AdminCoinDistributionViewModel
        {
            SearchQuery = cleanSearch,
            TotalTeams = captainMembers.Select(tm => tm.TeamId).Distinct().Count(),
            TotalCaptains = captainUserIds.Count,
            TotalDistributedCoins = totalAdminDistributed,
            TotalTransactions = totalAdminTx,
            Captains = rows,
            RecentTransactions = adminEntries.Select(e => new AdminCoinHistoryRowDto
            {
                EntryId = e.Id,
                CreatedAt = e.CreatedAt,
                TeamName = e.Team?.Name ?? "CLB Xball",
                CaptainName = !string.IsNullOrWhiteSpace(e.Player?.LinkedUser?.FullName)
                    ? e.Player!.LinkedUser!.FullName!
                    : (e.Player?.FullName ?? "Đội trưởng"),
                CaptainEmail = e.Player?.LinkedUser?.Email ?? e.Player?.LinkedUser?.UserName,
                Points = e.Points,
                SourceRole = e.SourceRole,
                Reason = e.AdjustmentReason ?? string.Empty
            }).ToList()
        };

        return View("CoinDistribution", vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DistributeCoin(
        Guid teamId,
        string captainUserId,
        int amount,
        string? reason,
        string? search = null)
    {
        var adminUser = await _userManager.GetUserAsync(User);
        if (adminUser == null || !await _auth.IsPlatformAdminAsync(adminUser.Id))
            return Forbid();

        if (amount == 0 || amount < -100000 || amount > 100000)
        {
            TempData["Error"] = "Số lượng XB Coin phân phối phải khác 0 và nằm trong khoảng -100.000 đến +100.000.";
            return RedirectToAction(nameof(CoinDistribution), new { search });
        }

        if (string.IsNullOrWhiteSpace(captainUserId))
        {
            TempData["Error"] = "Vui lòng chọn đội trưởng nhận XB Coin.";
            return RedirectToAction(nameof(CoinDistribution), new { search });
        }

        var captainMember = await _db.TeamMembers
            .Include(tm => tm.Team)
            .Include(tm => tm.User)
            .FirstOrDefaultAsync(tm => tm.TeamId == teamId
                                       && tm.UserId == captainUserId
                                       && (tm.Role == TeamRole.Owner || tm.Role == TeamRole.Manager));

        if (captainMember == null || captainMember.Team == null || captainMember.User == null)
        {
            TempData["Error"] = "Không tìm thấy Đội trưởng / Quản lý hợp lệ cho đội bóng này.";
            return RedirectToAction(nameof(CoinDistribution), new { search });
        }

        var captainPlayer = await EnsureCaptainLinkedPlayerAsync(captainMember);

        var allUserPlayerIds = await _db.Players
            .Where(p => p.LinkedUserId == captainUserId)
            .Select(p => p.Id)
            .ToListAsync();
        if (!allUserPlayerIds.Contains(captainPlayer.Id))
        {
            allUserPlayerIds.Add(captainPlayer.Id);
        }

        var currentBalance = await _db.PlayerAbJournalEntries
            .Where(e => allUserPlayerIds.Contains(e.PlayerId))
            .SumAsync(e => (int?)e.Points) ?? 0;

        if (amount < 0 && currentBalance + amount < 0)
        {
            TempData["Error"] = $"Không thể thu hồi {Math.Abs(amount):N0} XB Coin vì số dư hiện tại của đội trưởng chỉ còn {Math.Max(0, currentBalance):N0} XB Coin.";
            return RedirectToAction(nameof(CoinDistribution), new { search });
        }

        var adminTag = adminUser.Email ?? adminUser.UserName ?? "PlatformAdmin";
        var cleanReason = string.IsNullOrWhiteSpace(reason)
            ? (amount > 0 ? "Admin phân phối XB Coin cho đội trưởng" : "Admin điều chỉnh thu hồi XB Coin")
            : reason.Trim();

        var entry = new PlayerAbJournalEntry
        {
            TeamId = teamId,
            PlayerId = captainPlayer.Id,
            StatisticalPeriod = CompetitionRules.LocalNow.ToString("yyyy-MM"),
            SourceDomain = AbSourceDomain.AdminGrant,
            SourceId = Guid.NewGuid(),
            SourceRole = amount > 0 ? "AdminCoinGrant" : "AdminCoinAdjust",
            SourceRevision = 1,
            OperationKey = $"{teamId}_AdminGrant_{Guid.NewGuid():N}",
            Points = amount,
            RegulationVersion = 1,
            AdjustmentReason = $"[Admin {adminTag}] {cleanReason}",
            EventDate = CompetitionRules.LocalNow
        };

        _db.PlayerAbJournalEntries.Add(entry);
        await _db.SaveChangesAsync();

        HttpContext?.RequestServices?.GetService<AloBall.Web.Security.ISecurityAuditLogger>()?.LogEvent(
            AloBall.Web.Security.SecurityEventType.AdminPrivilegeAction, HttpContext, adminUser.Id,
            $"DistributeCoin amount={amount}", $"Team:{teamId}/Captain:{captainUserId}");

        var newBalance = Math.Max(0, currentBalance + amount);
        var captainDisplay = !string.IsNullOrWhiteSpace(captainMember.User.FullName)
            ? captainMember.User.FullName
            : (captainMember.User.Email ?? captainMember.User.UserName);

        TempData["Success"] = amount > 0
            ? $"Đã phân phối +{amount:N0} XB Coin cho đội trưởng {captainDisplay} ({captainMember.Team.Name}). Số dư mới: {newBalance:N0} XB Coin."
            : $"Đã điều chỉnh {amount:N0} XB Coin của đội trưởng {captainDisplay} ({captainMember.Team.Name}). Số dư mới: {newBalance:N0} XB Coin.";

        return RedirectToAction(nameof(CoinDistribution), new { search });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DistributeCoinBulk(int amount, string? reason)
    {
        var adminUser = await _userManager.GetUserAsync(User);
        if (adminUser == null || !await _auth.IsPlatformAdminAsync(adminUser.Id))
            return Forbid();

        if (amount <= 0 || amount > 50000)
        {
            TempData["Error"] = "Số lượng phân phối hàng loạt phải từ 1 đến 50.000 XB Coin.";
            return RedirectToAction(nameof(CoinDistribution));
        }

        // Lấy danh sách đại diện 1 chủ đội (ưu tiên Owner, nếu không có thì Manager đầu tiên) cho mỗi CLB
        var allManagers = await _db.TeamMembers
            .Include(tm => tm.Team)
            .Include(tm => tm.User)
            .Where(tm => tm.Role == TeamRole.Owner || tm.Role == TeamRole.Manager)
            .OrderBy(tm => tm.Role)
            .ThenBy(tm => tm.JoinedAt)
            .ToListAsync();

        var primaryCaptains = allManagers
            .Where(tm => tm.Team != null && tm.User != null)
            .GroupBy(tm => tm.TeamId)
            .Select(g => g.First())
            .GroupBy(tm => tm.UserId, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();

        if (primaryCaptains.Count == 0)
        {
            TempData["Error"] = "Chưa có đội trưởng nào trong hệ thống để phân phối XB Coin.";
            return RedirectToAction(nameof(CoinDistribution));
        }

        var adminTag = adminUser.Email ?? adminUser.UserName ?? "PlatformAdmin";
        var cleanReason = string.IsNullOrWhiteSpace(reason)
            ? "Phân phối XB Coin định kỳ cho toàn bộ đội trưởng CLB"
            : reason.Trim();
        var batchId = Guid.NewGuid();
        var period = CompetitionRules.LocalNow.ToString("yyyy-MM");
        var eventDate = CompetitionRules.LocalNow;

        foreach (var captainMember in primaryCaptains)
        {
            var captainPlayer = await EnsureCaptainLinkedPlayerAsync(captainMember);
            _db.PlayerAbJournalEntries.Add(new PlayerAbJournalEntry
            {
                TeamId = captainMember.TeamId,
                PlayerId = captainPlayer.Id,
                StatisticalPeriod = period,
                SourceDomain = AbSourceDomain.AdminGrant,
                SourceId = batchId,
                SourceRole = "AdminCoinBulkGrant",
                SourceRevision = 1,
                OperationKey = $"{captainMember.TeamId}_AdminBulk_{batchId:N}_{captainPlayer.Id:N}",
                Points = amount,
                RegulationVersion = 1,
                AdjustmentReason = $"[Admin {adminTag}] {cleanReason}",
                EventDate = eventDate
            });
        }

        await _db.SaveChangesAsync();

        HttpContext?.RequestServices?.GetService<AloBall.Web.Security.ISecurityAuditLogger>()?.LogEvent(
            AloBall.Web.Security.SecurityEventType.AdminPrivilegeAction, HttpContext, adminUser.Id,
            $"DistributeCoinBulk amount={amount} recipients={primaryCaptains.Count}", $"Batch:{batchId}");

        TempData["Success"] = $"Đã phân phối +{amount:N0} XB Coin cho {primaryCaptains.Count} đội trưởng CLB (Tổng: +{amount * primaryCaptains.Count:N0} XB Coin).";
        return RedirectToAction(nameof(CoinDistribution));
    }

    private async Task<Player> EnsureCaptainLinkedPlayerAsync(TeamMember captainMember)
    {
        var existing = await _db.Players
            .FirstOrDefaultAsync(p => p.TeamId == captainMember.TeamId && p.LinkedUserId == captainMember.UserId);

        if (existing != null)
        {
            if (!existing.IsActive) existing.IsActive = true;
            return existing;
        }

        var displayName = !string.IsNullOrWhiteSpace(captainMember.User?.FullName)
            ? captainMember.User!.FullName!
            : (captainMember.User?.UserName ?? captainMember.User?.Email ?? "Đội trưởng");

        var newPlayer = new Player
        {
            TeamId = captainMember.TeamId,
            LinkedUserId = captainMember.UserId,
            FullName = displayName,
            Position = captainMember.User?.PrimaryPosition ?? "MID",
            StandardPrimaryPosition = captainMember.User?.PrimaryPosition ?? "MID",
            PreferredFoot = captainMember.User?.PreferredFoot ?? "Phải",
            Experience = captainMember.User?.Experience ?? "Phong trào",
            Region = captainMember.User?.Region ?? captainMember.Team?.ActivityArea ?? "Hà Nội",
            IsActive = true,
            IsClaimed = true,
            InternalNotes = "Tự động liên kết hồ sơ đội trưởng khi Admin phân phối XB Coin"
        };

        _db.Players.Add(newPlayer);
        await _db.SaveChangesAsync();
        return newPlayer;
    }
}
