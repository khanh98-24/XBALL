using System.Security.Claims;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

public partial class AdminController
{
    [HttpGet]
    public async Task<IActionResult> Users(string? search = null, string roleFilter = "ALL", string statusFilter = "ALL")
    {
        var (actor, actorRole) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanManageUsers(actorRole))
            return Forbid();

        var allUsers = await _db.Users
            .AsNoTracking()
            .OrderByDescending(u => u.CreatedAt)
            .ToListAsync();

        var userRolesRaw = await (
            from ur in _db.UserRoles.AsNoTracking()
            join r in _db.Roles.AsNoTracking() on ur.RoleId equals r.Id
            where r.Name != null
            select new { ur.UserId, RoleName = r.Name! }
        ).ToListAsync();

        var rolesByUser = userRolesRaw
            .GroupBy(x => x.UserId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.RoleName).ToList());

        var teamCounts = await _db.TeamMembers
            .AsNoTracking()
            .GroupBy(m => m.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UserId, x => x.Count);

        var coinByUser = await (
            from p in _db.Players.AsNoTracking()
            where p.LinkedUserId != null
            join j in _db.PlayerAbJournalEntries.AsNoTracking() on p.Id equals j.PlayerId
            group j by p.LinkedUserId! into g
            select new { UserId = g.Key, Total = g.Sum(x => x.Points) }
        ).ToDictionaryAsync(x => x.UserId, x => x.Total);

        var cleanSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        var rows = new List<AdminUserRowDto>(allUsers.Count);
        int adminCount = 0;
        int lockedCount = 0;

        var leaderUserIds = (await _db.TeamMembers
            .AsNoTracking()
            .Where(m => m.Role == TeamRole.Owner || m.Role == TeamRole.Manager)
            .Select(m => m.UserId)
            .Distinct()
            .ToListAsync())
            .ToHashSet(StringComparer.Ordinal);

        foreach (var u in allUsers)
        {
            var rList = rolesByUser.TryGetValue(u.Id, out var rl) ? rl : [];
            var resolvedRole = ResolveDisplayRoleFromList(rList, u.UserName, leaderUserIds.Contains(u.Id));
            bool isLocked = u.LockoutEnd.HasValue && u.LockoutEnd.Value > DateTimeOffset.UtcNow;

            if (AdminRoles.IsAdminRole(resolvedRole)) adminCount++;
            if (isLocked) lockedCount++;

            if (!string.Equals(roleFilter, "ALL", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(resolvedRole, roleFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(statusFilter, "Locked", StringComparison.OrdinalIgnoreCase) && !isLocked) continue;
            if (string.Equals(statusFilter, "PhoneVerified", StringComparison.OrdinalIgnoreCase) && !u.PhoneNumberConfirmed) continue;
            if (string.Equals(statusFilter, "Unverified", StringComparison.OrdinalIgnoreCase) && (u.EmailConfirmed && u.PhoneNumberConfirmed)) continue;

            if (cleanSearch != null)
            {
                bool matches =
                    (u.FullName?.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase) == true) ||
                    (u.Email?.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase) == true) ||
                    (u.PhoneNumber?.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase) == true);
                if (!matches) continue;
            }

            rows.Add(new AdminUserRowDto
            {
                Id = u.Id,
                FullName = string.IsNullOrWhiteSpace(u.FullName) ? (u.Email ?? u.UserName ?? "Người dùng") : u.FullName,
                Email = u.Email ?? u.UserName ?? string.Empty,
                PhoneNumber = u.PhoneNumber,
                EmailConfirmed = u.EmailConfirmed,
                PhoneNumberConfirmed = u.PhoneNumberConfirmed,
                IsLocked = isLocked,
                HighestRole = resolvedRole,
                TeamCount = teamCounts.TryGetValue(u.Id, out var tc) ? tc : 0,
                AbCoinBalance = Math.Max(0, coinByUser.TryGetValue(u.Id, out var cb) ? cb : 0),
                CreatedAt = u.CreatedAt
            });
        }

        return View(new AdminUsersViewModel
        {
            HighestRole = actorRole!,
            Search = cleanSearch,
            RoleFilter = roleFilter,
            StatusFilter = statusFilter,
            TotalCount = allUsers.Count,
            AdminUsersCount = adminCount,
            LockedUsersCount = lockedCount,
            Users = rows.Take(250).ToList()
        });
    }

    [HttpGet]
    public async Task<IActionResult> UserInspector(string id)
    {
        var (actor, actorRole) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanManageUsers(actorRole))
            return Forbid();

        var target = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
        if (target == null) return NotFound();

        var targetRole = await _auth.GetAccountRoleAsync(target.Id);
        var adminCount = await CountAdminsAsync();
        bool isLastSuperAdmin = targetRole == AdminRoles.Admin && adminCount <= 1;

        var memberships = await _db.TeamMembers
            .AsNoTracking()
            .Include(m => m.Team)
            .Where(m => m.UserId == target.Id)
            .Select(m => $"{m.Team.Name} ({m.Role})")
            .ToListAsync();

        var coinSum = await (
            from p in _db.Players.AsNoTracking()
            where p.LinkedUserId == target.Id
            join j in _db.PlayerAbJournalEntries.AsNoTracking() on p.Id equals j.PlayerId
            select (int?)j.Points
        ).SumAsync() ?? 0;

        var recentAudits = await _db.AdminAuditLogs
            .AsNoTracking()
            .Where(a => a.TargetId == target.Id || a.ActorUserId == target.Id)
            .OrderByDescending(a => a.CreatedAtUtc)
            .Take(8)
            .Select(a => new
            {
                a.Action,
                a.ActorEmail,
                a.Reason,
                createdAt = a.CreatedAtUtc.ToLocalTime().ToString("dd/MM HH:mm")
            })
            .ToListAsync();

        return Json(new
        {
            id = target.Id,
            fullName = target.FullName,
            email = target.Email ?? target.UserName ?? string.Empty,
            phoneNumber = target.PhoneNumber,
            emailConfirmed = target.EmailConfirmed,
            phoneConfirmed = target.PhoneNumberConfirmed,
            isLocked = target.LockoutEnd.HasValue && target.LockoutEnd.Value > DateTimeOffset.UtcNow,
            highestRole = targetRole,
            canAssignRoles = AdminRoles.CanAssignAdminRoles(actorRole),
            isLastSuperAdmin,
            teamsSummary = memberships.Count > 0 ? string.Join(", ", memberships) : "Chưa tham gia CLB",
            abCoinBalance = Math.Max(0, coinSum),
            createdAt = target.CreatedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm"),
            recentAudits
        });
    }

    /// <summary>
    /// SuperAdmin-only RBAC role assignment endpoint.
    /// Prevents demoting the last SuperAdmin, cleanly updates Identity Roles & Claims,
    /// rotates SecurityStamp so new permissions take effect immediately, and logs to AdminAuditLogs.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> UpdateUserRole(string userId, string newRole, string? reason)
    {
        var (actor, actorRole) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanAssignAdminRoles(actorRole))
            return Forbid();

        if (string.IsNullOrWhiteSpace(userId) || !AdminRoles.AssignableOptions.Contains(newRole, StringComparer.OrdinalIgnoreCase))
        {
            TempData["Error"] = "Vai trò quản trị không hợp lệ.";
            return RedirectToAction(nameof(Users));
        }

        var normalizedNewRole = AdminRoles.NormalizeDisplayRole(newRole);
        var target = await _userManager.FindByIdAsync(userId);
        if (target == null)
        {
            TempData["Error"] = "Không tìm thấy tài khoản mục tiêu.";
            return RedirectToAction(nameof(Users));
        }

        var currentRole = await _auth.GetAccountRoleAsync(target.Id);
        if (currentRole == AdminRoles.Admin && normalizedNewRole != AdminRoles.Admin)
        {
            int adminCount = await CountAdminsAsync();
            if (adminCount <= 1 || target.Id == actor.Id)
            {
                TempData["Error"] = "Khóa an toàn: Không thể hạ quyền Admin hệ thống duy nhất còn lại hoặc tự hạ quyền của chính mình.";
                return RedirectToAction(nameof(Users));
            }
        }

        var roleManager = HttpContext?.RequestServices?.GetService<RoleManager<IdentityRole>>();
        if (roleManager != null)
        {
            await AdminBootstrap.EnsureAdminRolesSeededAsync(roleManager);
        }

        // Remove all existing account/legacy roles & admin claims cleanly before applying target role
        var currentRoles = await _userManager.GetRolesAsync(target);
        if (currentRoles.Count > 0)
        {
            await _userManager.RemoveFromRolesAsync(target, currentRoles);
        }

        var existingClaims = await _userManager.GetClaimsAsync(target);
        var roleClaimsToRemove = existingClaims.Where(c =>
            c.Type == AdminRoles.Admin ||
            c.Type == AdminRoles.SuperAdmin ||
            c.Type == AdminRoles.PlatformAdmin ||
            c.Type == ClaimTypes.Role).ToList();
        if (roleClaimsToRemove.Count > 0)
        {
            await _userManager.RemoveClaimsAsync(target, roleClaimsToRemove);
        }

        await _userManager.AddToRoleAsync(target, normalizedNewRole);
        await _userManager.AddClaimAsync(target, new Claim(ClaimTypes.Role, normalizedNewRole));
        if (normalizedNewRole == AdminRoles.Admin)
        {
            await _userManager.AddClaimAsync(target, new Claim(AdminRoles.Admin, "true"));
        }

        await _userManager.UpdateSecurityStampAsync(target);

        var cleanReason = string.IsNullOrWhiteSpace(reason) ? "Cập nhật phân quyền RBAC" : reason.Trim();
        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, actorRole!, "USER.ROLE_CHANGE", "User", target.Id,
                target.Email ?? target.UserName,
                $"{currentRole} -> {normalizedNewRole} | {cleanReason}",
                HttpContext);
        }

        TempData["Success"] = $"Đã cập nhật vai trò cho {target.Email} thành {normalizedNewRole} và xoay SecurityStamp.";
        return RedirectToAction(nameof(Users));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> ToggleUserLock(string userId, bool lockAccount, string? reason)
    {
        var (actor, actorRole) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanManageUsers(actorRole))
            return Forbid();

        var target = await _userManager.FindByIdAsync(userId);
        if (target == null)
        {
            TempData["Error"] = "Không tìm thấy tài khoản.";
            return RedirectToAction(nameof(Users));
        }

        var targetRole = await _auth.GetAccountRoleAsync(target.Id);
        if (lockAccount && (targetRole == AdminRoles.Admin || target.Id == actor.Id))
        {
            TempData["Error"] = "Không thể khóa tài khoản Admin hệ thống hoặc tự khóa tài khoản của chính mình.";
            return RedirectToAction(nameof(Users));
        }

        target.LockoutEnabled = true;
        target.LockoutEnd = lockAccount ? DateTimeOffset.MaxValue : null;
        await _userManager.UpdateSecurityStampAsync(target);
        await _userManager.UpdateAsync(target);

        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, actorRole!,
                lockAccount ? "USER.LOCK" : "USER.UNLOCK",
                "User", target.Id, target.Email ?? target.UserName,
                string.IsNullOrWhiteSpace(reason) ? (lockAccount ? "Khóa tài khoản vi phạm" : "Mở khóa tài khoản") : reason,
                HttpContext);
        }

        TempData["Success"] = lockAccount
            ? $"Đã khóa tài khoản {target.Email} và vô hiệu hóa toàn bộ phiên đăng nhập."
            : $"Đã mở khóa tài khoản {target.Email}.";
        return RedirectToAction(nameof(Users));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> ForceUserSignOut(string userId)
    {
        var (actor, actorRole) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanManageUsers(actorRole))
            return Forbid();

        var target = await _userManager.FindByIdAsync(userId);
        if (target == null)
        {
            TempData["Error"] = "Không tìm thấy tài khoản.";
            return RedirectToAction(nameof(Users));
        }

        await _userManager.UpdateSecurityStampAsync(target);
        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, actorRole!, "USER.FORCE_SIGNOUT", "User", target.Id,
                target.Email ?? target.UserName, "Xoay vòng SecurityStamp ép đăng xuất mọi thiết bị", HttpContext);
        }

        TempData["Success"] = $"Đã ép đăng xuất tất cả thiết bị của {target.Email}.";
        return RedirectToAction(nameof(Users));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> VerifyUserContact(string userId, string type)
    {
        var (actor, actorRole) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanManageUsers(actorRole))
            return Forbid();

        var target = await _userManager.FindByIdAsync(userId);
        if (target == null)
        {
            TempData["Error"] = "Không tìm thấy tài khoản.";
            return RedirectToAction(nameof(Users));
        }

        if (string.Equals(type, "email", StringComparison.OrdinalIgnoreCase))
        {
            target.EmailConfirmed = true;
            await _userManager.UpdateAsync(target);
            if (AdminAuditSvc != null)
                await AdminAuditSvc.RecordAsync(actor, actorRole!, "USER.VERIFY_EMAIL", "User", target.Id, target.Email, "Xác thực hộ Email qua CSKH Admin", HttpContext);
            TempData["Success"] = $"Đã xác thực Email cho {target.Email}.";
        }
        else if (string.Equals(type, "phone", StringComparison.OrdinalIgnoreCase))
        {
            target.PhoneNumberConfirmed = true;
            await _userManager.UpdateAsync(target);
            if (AdminAuditSvc != null)
                await AdminAuditSvc.RecordAsync(actor, actorRole!, "USER.VERIFY_PHONE", "User", target.Id, target.Email, "Xác thực hộ SĐT qua CSKH Admin", HttpContext);
            TempData["Success"] = $"Đã xác thực SĐT cho {target.Email}.";
        }

        return RedirectToAction(nameof(Users));
    }

    private async Task<int> CountAdminsAsync()
    {
        var adminRole = await _db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Name == AdminRoles.Admin);
        if (adminRole == null) return 0;
        return await _db.UserRoles.AsNoTracking().CountAsync(ur => ur.RoleId == adminRole.Id);
    }

    private string ResolveDisplayRoleFromList(List<string> roles, string? userName, bool isTeamLeaderByMembership = false)
    {
        if (roles.Any(AdminRoles.IsAdminRole))
            return AdminRoles.Admin;

        var env = HttpContext?.RequestServices?.GetService<IHostEnvironment>();
        if ((env == null || env.IsDevelopment()) &&
            string.Equals(userName, "admin@xball.vn", StringComparison.OrdinalIgnoreCase))
        {
            return AdminRoles.Admin;
        }

        if (isTeamLeaderByMembership || roles.Any(r => string.Equals(r, AdminRoles.TeamLeader, StringComparison.OrdinalIgnoreCase)))
            return AdminRoles.TeamLeader;

        return AdminRoles.Player;
    }
}
