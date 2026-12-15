using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

public partial class TeamsController
{
    [HttpGet, Authorize]
    public async Task<IActionResult> Edit(Guid id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.HasManagerAccessAsync(id, user.Id)) return Forbid();
        var team = await _db.Teams.FindAsync(id);
        if (team == null) return NotFound();
        return View(new TeamProfileInput { Id = id, Name = team.Name, EstablishedDate = team.EstablishedDate,
            LogoUrl = team.LogoUrl, ActivityArea = team.ActivityArea, HomePitch = team.HomePitch,
            Description = team.Description, BankCode = team.BankCode, AccountNumber = team.AccountNumber,
            AccountHolderName = team.AccountHolderName, IsPublic = team.IsPublic });
    }

    [HttpPost, Authorize, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(TeamProfileInput input)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.HasManagerAccessAsync(input.Id, user.Id)) return Forbid();

        // Xử lý upload ảnh logo nếu có file tải lên
        if (input.LogoFile != null && input.LogoFile.Length > 0)
        {
            var (isValid, errorMsg) = ValidateImageFile(input.LogoFile, 5 * 1024 * 1024);
            if (!isValid)
            {
                ModelState.AddModelError(nameof(input.LogoFile), errorMsg ?? "File ảnh không hợp lệ.");
                return View(input);
            }

            var ext = Path.GetExtension(input.LogoFile.FileName).ToLowerInvariant();
            var safeFileName = $"team_logo_{Guid.NewGuid():N}{ext}";

            var webRoot = GetWebRootPath();
            var uploadDir = Path.Combine(webRoot, "uploads", "teams");
            Directory.CreateDirectory(uploadDir);

            var fullPath = Path.Combine(uploadDir, safeFileName);
            using (var stream = new FileStream(fullPath, FileMode.Create))
            {
                await input.LogoFile.CopyToAsync(stream);
            }

            input.LogoUrl = $"/uploads/teams/{safeFileName}";
        }
        if (!CompetitionRules.SafeImageUrl(input.LogoUrl)) ModelState.AddModelError(nameof(input.LogoUrl), "Dùng đường dẫn ảnh bắt đầu bằng https://.");
        if (input.EstablishedDate > CompetitionRules.LocalNow.Date) ModelState.AddModelError(nameof(input.EstablishedDate), "Ngày thành lập không được ở tương lai.");

        var cleanBank = input.BankCode?.Trim();
        var cleanAcc = string.IsNullOrWhiteSpace(input.AccountNumber) ? null : System.Text.RegularExpressions.Regex.Replace(input.AccountNumber.Trim(), @"\s+", "");
        var cleanHolder = string.IsNullOrWhiteSpace(input.AccountHolderName) ? null : input.AccountHolderName.Trim().ToUpperInvariant();
        if ((!string.IsNullOrWhiteSpace(cleanBank) && string.IsNullOrWhiteSpace(cleanAcc)) ||
            (string.IsNullOrWhiteSpace(cleanBank) && !string.IsNullOrWhiteSpace(cleanAcc)))
        {
            ModelState.AddModelError(nameof(input.AccountNumber), "Vui lòng chọn ngân hàng và nhập đầy đủ số tài khoản nhận tiền.");
        }
        else if (!string.IsNullOrWhiteSpace(cleanAcc) && !System.Text.RegularExpressions.Regex.IsMatch(cleanAcc, @"^[a-zA-Z0-9]{4,35}$"))
        {
            ModelState.AddModelError(nameof(input.AccountNumber), "Số tài khoản ngân hàng chỉ gồm chữ hoặc số (4-35 ký tự).");
        }

        if (!ModelState.IsValid) return View(input);
        var team = await _db.Teams.FindAsync(input.Id);
        if (team == null) return NotFound();
        team.Name = input.Name.Trim(); team.LogoUrl = input.LogoUrl?.Trim();
        team.EstablishedDate = input.EstablishedDate; team.ActivityArea = input.ActivityArea?.Trim();
        team.HomePitch = input.HomePitch?.Trim(); team.Description = input.Description?.Trim();
        team.BankCode = cleanBank; team.AccountNumber = cleanAcc; team.AccountHolderName = cleanHolder;
        team.IsPublic = input.IsPublic;
        await _db.SaveChangesAsync();
        TempData["Success"] = "Đã cập nhật hồ sơ đội bóng.";
        return RedirectToAction(nameof(Dashboard), new { id = team.Id });
    }

    [HttpGet, Authorize]
    public async Task<IActionResult> PlayerEditor(Guid teamId, Guid? id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.HasManagerAccessAsync(teamId, user.Id)) return Forbid();
        ViewBag.Team = await _db.Teams.FindAsync(teamId);
        if (ViewBag.Team == null) return NotFound();
        if (!id.HasValue) return View(new PlayerProfileInput { TeamId = teamId });
        var p = await _db.Players.FirstOrDefaultAsync(p => p.Id == id && p.TeamId == teamId);
        if (p == null) return NotFound();
        return View(new PlayerProfileInput { Id = p.Id, TeamId = teamId, FullName = p.FullName, KitNumber = p.KitNumber,
            Position = p.Position, HeightCm = p.HeightCm, WeightKg = p.WeightKg, ShirtName = p.ShirtName,
            ShirtSize = p.ShirtSize, ShortSize = p.ShortSize, IsActive = p.IsActive, IsPublicProfile = p.IsPublicProfile,
            PublicKitNumber = p.PublicKitNumber, PublicPosition = p.PublicPosition, PublicHeightWeight = p.PublicHeightWeight,
            PreferredFoot = p.PreferredFoot, Experience = p.Experience, Region = p.Region, PhotoUrl = p.PhotoUrl,
            PublicPreferredFoot = p.PublicPreferredFoot, PublicExperience = p.PublicExperience });
    }

    [HttpPost, Authorize, ValidateAntiForgeryToken]
    public async Task<IActionResult> PlayerEditor(PlayerProfileInput input)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.HasManagerAccessAsync(input.TeamId, user.Id)) return Forbid();
        ViewBag.Team = await _db.Teams.FindAsync(input.TeamId);
        if (ViewBag.Team == null) return NotFound();
        if (!ModelState.IsValid) return View(input);

        if (input.KitNumber.HasValue && input.IsActive)
        {
            var conflict = await _db.Players
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.TeamId == input.TeamId 
                                       && p.IsActive 
                                       && p.KitNumber == input.KitNumber.Value 
                                       && (!input.Id.HasValue || p.Id != input.Id.Value));
            if (conflict != null)
            {
                ModelState.AddModelError(nameof(input.KitNumber), $"Số áo #{input.KitNumber.Value} đã thuộc về cầu thủ {conflict.FullName}. Vui lòng chọn số áo khác.");
                return View(input);
            }
        }

        var player = input.Id.HasValue
            ? await _db.Players.FirstOrDefaultAsync(p => p.Id == input.Id && p.TeamId == input.TeamId)
            : new Player { TeamId = input.TeamId, IsClaimed = false, InviteToken = Guid.NewGuid().ToString("N")[..12] };
        if (player == null) return NotFound();
        player.FullName = input.FullName.Trim(); player.KitNumber = input.KitNumber; player.Position = input.Position?.Trim();
        player.HeightCm = input.HeightCm; player.WeightKg = input.WeightKg; player.ShirtName = input.ShirtName?.Trim();
        player.ShirtSize = input.ShirtSize?.Trim(); player.ShortSize = input.ShortSize?.Trim();
        player.PreferredFoot = input.PreferredFoot?.Trim(); player.Experience = input.Experience?.Trim(); player.Region = input.Region?.Trim();
        player.IsActive = input.IsActive; player.InactiveDate = input.IsActive ? null : player.InactiveDate ?? DateTime.UtcNow;
        player.IsPublicProfile = input.IsPublicProfile; player.PublicKitNumber = input.PublicKitNumber;
        player.PublicPosition = input.PublicPosition; player.PublicHeightWeight = input.PublicHeightWeight;
        player.PublicPreferredFoot = input.PublicPreferredFoot; player.PublicExperience = input.PublicExperience;
        if (!input.Id.HasValue) _db.Players.Add(player);
        await _db.SaveChangesAsync();
        TempData["Success"] = "Đã lưu thông tin cầu thủ và đặt áo.";
        return RedirectToAction(nameof(Players), new { teamId = input.TeamId });
    }

    [HttpPost, Authorize, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveAchievement(AchievementInput input)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        if (!await _auth.HasManagerAccessAsync(input.TeamId, user.Id)) return Forbid();
        if (!ModelState.IsValid) return BadRequest(new { message = "Nhập đủ tên giải, mùa giải và thành tích." });
        var achievement = input.Id.HasValue ? await _db.CompetitionAchievements.FirstOrDefaultAsync(a => a.Id == input.Id && a.TeamId == input.TeamId) : new CompetitionAchievement { TeamId = input.TeamId };
        if (achievement == null) return NotFound();
        if (input.IsFeatured)
            foreach (var a in await _db.CompetitionAchievements.Where(a => a.TeamId == input.TeamId && a.IsFeatured).ToListAsync()) a.IsFeatured = false;
        achievement.TournamentName = input.TournamentName.Trim(); achievement.SeasonOrYear = input.SeasonOrYear.Trim();
        achievement.TitleOrRank = input.TitleOrRank.Trim(); achievement.IsFeatured = input.IsFeatured;
        if (!input.Id.HasValue) _db.CompetitionAchievements.Add(achievement);
        await _db.SaveChangesAsync();
        TempData["Success"] = "Đã lưu thành tích của đội.";
        return RedirectToAction("Index", "Matches", new { teamId = input.TeamId });
    }

    [HttpPost, Authorize, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteAchievement(Guid id)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();
        var achievement = await _db.CompetitionAchievements.FindAsync(id);
        if (achievement == null) return NotFound();
        if (!await _auth.HasManagerAccessAsync(achievement.TeamId, user.Id)) return Forbid();
        _db.CompetitionAchievements.Remove(achievement); await _db.SaveChangesAsync();
        TempData["Success"] = "Đã xóa thành tích.";
        return RedirectToAction("Index", "Matches", new { teamId = achievement.TeamId });
    }

    /// <summary>
    /// Cho phép Lãnh đội (hoặc Admin) nâng cấp 1 Người chơi đã liên kết trong đội lên làm Lãnh đội (TeamLeader).
    /// </summary>
    [HttpPost, Authorize, ValidateAntiForgeryToken]
    public async Task<IActionResult> PromoteToTeamLeader(Guid teamId, Guid playerId)
    {
        var actor = await _userManager.GetUserAsync(User);
        if (actor == null) return Challenge();
        if (!await _auth.HasManagerAccessAsync(teamId, actor.Id)) return Forbid();

        var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId && p.TeamId == teamId);
        if (player == null || string.IsNullOrWhiteSpace(player.LinkedUserId))
        {
            TempData["Error"] = "Cầu thủ này chưa liên kết tài khoản trên hệ thống nên chưa thể nâng cấp lên Lãnh đội.";
            return RedirectToAction(nameof(Players), new { teamId });
        }

        var targetUser = await _userManager.FindByIdAsync(player.LinkedUserId);
        if (targetUser == null)
        {
            TempData["Error"] = "Không tìm thấy tài khoản người chơi.";
            return RedirectToAction(nameof(Players), new { teamId });
        }

        // Cập nhật quyền trong CLB lên Manager (nếu đang là Member)
        var membership = await _db.TeamMembers.FirstOrDefaultAsync(m => m.TeamId == teamId && m.UserId == targetUser.Id);
        if (membership == null)
        {
            _db.TeamMembers.Add(new TeamMember
            {
                TeamId = teamId,
                UserId = targetUser.Id,
                Role = TeamRole.Manager
            });
        }
        else if (membership.Role == TeamRole.Member)
        {
            membership.Role = TeamRole.Manager;
        }
        await _db.SaveChangesAsync();

        // Nâng cấp Identity Role từ Player -> TeamLeader (giữ nguyên nếu đã là Admin)
        if (!await _auth.IsPlatformAdminAsync(targetUser.Id))
        {
            var currentRoles = await _userManager.GetRolesAsync(targetUser);
            var rolesToRemove = currentRoles
                .Where(r => !string.Equals(r, AloBall.Web.Security.AdminRoles.TeamLeader, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (rolesToRemove.Count > 0)
            {
                await _userManager.RemoveFromRolesAsync(targetUser, rolesToRemove);
            }
            if (!currentRoles.Any(r => string.Equals(r, AloBall.Web.Security.AdminRoles.TeamLeader, StringComparison.OrdinalIgnoreCase)))
            {
                await _userManager.AddToRoleAsync(targetUser, AloBall.Web.Security.AdminRoles.TeamLeader);
            }
            await _userManager.UpdateSecurityStampAsync(targetUser);
        }

        TempData["Success"] = $"Đã nâng cấp tài khoản của {player.FullName} lên Lãnh đội.";
        return RedirectToAction(nameof(Players), new { teamId });
    }

    /// <summary>
    /// Lãnh đội bổ nhiệm / đổi chức vụ nội bộ trong đội 1 chạm: Thành viên / Thủ quỹ / Thống kê / Lãnh đội.
    /// Giữ nguyên 3 loại tài khoản hệ thống (Admin / TeamLeader / Player).
    /// </summary>
    [HttpPost, Authorize, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateMemberTeamRole(Guid teamId, Guid playerId, TeamRole role)
    {
        var actor = await _userManager.GetUserAsync(User);
        if (actor == null) return Challenge();
        if (!await _auth.HasManagerAccessAsync(teamId, actor.Id)) return Forbid();

        if (role == TeamRole.Owner || !Enum.IsDefined(typeof(TeamRole), role))
        {
            TempData["Error"] = "Chức vụ không hợp lệ.";
            return RedirectToAction(nameof(Players), new { teamId });
        }

        var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId && p.TeamId == teamId);
        if (player == null || string.IsNullOrWhiteSpace(player.LinkedUserId))
        {
            TempData["Error"] = "Cầu thủ này chưa liên kết tài khoản nên chưa thể phân công chức vụ.";
            return RedirectToAction(nameof(Players), new { teamId });
        }

        var targetUser = await _userManager.FindByIdAsync(player.LinkedUserId);
        if (targetUser == null)
        {
            TempData["Error"] = "Không tìm thấy tài khoản người chơi.";
            return RedirectToAction(nameof(Players), new { teamId });
        }

        var membership = await _db.TeamMembers.FirstOrDefaultAsync(m => m.TeamId == teamId && m.UserId == targetUser.Id);
        if (membership?.Role == TeamRole.Owner)
        {
            TempData["Error"] = "Không thể thay đổi chức vụ của Chủ đội (Owner).";
            return RedirectToAction(nameof(Players), new { teamId });
        }

        if (membership == null)
        {
            membership = new TeamMember
            {
                TeamId = teamId,
                UserId = targetUser.Id,
                Role = role
            };
            _db.TeamMembers.Add(membership);
        }
        else
        {
            membership.Role = role;
        }
        await _db.SaveChangesAsync();

        // Chỉ nâng Identity Role lên TeamLeader khi bổ nhiệm làm Lãnh đội (Manager).
        // Thủ quỹ (Treasurer) và Thống kê (Statistician) giữ nguyên tài khoản Player ở tầng hệ thống.
        if (role == TeamRole.Manager && !await _auth.IsPlatformAdminAsync(targetUser.Id))
        {
            var currentRoles = await _userManager.GetRolesAsync(targetUser);
            var rolesToRemove = currentRoles
                .Where(r => !string.Equals(r, AloBall.Web.Security.AdminRoles.TeamLeader, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (rolesToRemove.Count > 0)
            {
                await _userManager.RemoveFromRolesAsync(targetUser, rolesToRemove);
            }
            if (!currentRoles.Any(r => string.Equals(r, AloBall.Web.Security.AdminRoles.TeamLeader, StringComparison.OrdinalIgnoreCase)))
            {
                await _userManager.AddToRoleAsync(targetUser, AloBall.Web.Security.AdminRoles.TeamLeader);
            }
            await _userManager.UpdateSecurityStampAsync(targetUser);
        }

        string roleLabel = role switch
        {
            TeamRole.Manager => "Lãnh đội",
            TeamRole.Treasurer => "Thủ quỹ",
            TeamRole.Statistician => "Thống kê",
            _ => "Thành viên"
        };

        TempData["Success"] = $"Đã cập nhật chức vụ của {player.FullName} thành {roleLabel}.";
        return RedirectToAction(nameof(Players), new { teamId });
    }

    /// <summary>
    /// Cập nhật trạng thái sẵn sàng của cầu thủ (Sẵn sàng / Chấn thương / Tạm nghỉ) — tự động miễn nhắc & miễn phạt khi chấn thương/nghỉ.
    /// </summary>
    [HttpPost, Authorize, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdatePlayerAvailability(Guid teamId, Guid playerId, int status, string? note = null, DateTime? expectedReturnDate = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId && p.TeamId == teamId);
        if (player == null) return NotFound(new { success = false, message = "Không tìm thấy cầu thủ." });

        bool isManager = await _auth.HasManagerAccessAsync(teamId, user.Id);
        bool isSelf = !string.IsNullOrEmpty(player.LinkedUserId) && player.LinkedUserId == user.Id;
        if (!isManager && !isSelf) return Forbid();

        if (!Enum.IsDefined(typeof(PlayerAvailabilityStatus), status))
            return BadRequest(new { success = false, message = "Trạng thái không hợp lệ." });

        var newStatus = (PlayerAvailabilityStatus)status;
        player.AvailabilityStatus = newStatus;
        player.AvailabilityNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        player.ExpectedReturnDate = newStatus == PlayerAvailabilityStatus.Available ? null : expectedReturnDate;
        await _db.SaveChangesAsync();

        string label = newStatus switch
        {
            PlayerAvailabilityStatus.Injured => "Chấn thương",
            PlayerAvailabilityStatus.OnLeave => "Tạm nghỉ",
            _ => "Sẵn sàng"
        };

        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest" ||
            Request.Headers["Accept"].ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase))
        {
            return Json(new
            {
                success = true,
                playerId,
                status = (int)newStatus,
                label,
                note = player.AvailabilityNote,
                message = $"Đã cập nhật trạng thái {player.FullName}: {label}."
            });
        }

        TempData["Success"] = $"Đã cập nhật trạng thái {player.FullName}: {label}.";
        return RedirectToAction(nameof(Players), new { teamId });
    }
}
