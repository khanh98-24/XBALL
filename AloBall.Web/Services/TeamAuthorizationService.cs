using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using System.Security.Claims;

namespace AloBall.Web.Services;

public interface ITeamAuthorizationService
{
    Task<bool> IsPlatformAdminAsync(string userId);
    Task<string?> GetHighestAdminRoleAsync(string userId);
    Task<string> GetAccountRoleAsync(string userId);
    Task<bool> IsTeamLeaderOrAdminAsync(string userId);
    Task<bool> IsSuperAdminAsync(string userId);
    Task<bool> HasAdminPortalAccessAsync(string userId);
    Task<bool> CanManageOperationsAsync(string userId);
    Task<bool> CanModerateContentAsync(string userId);

    Task<TeamRole?> GetUserRoleInTeamAsync(Guid teamId, string userId);
    Task<bool> HasManagerAccessAsync(Guid teamId, string userId);
    Task<bool> HasFinanceAccessAsync(Guid teamId, string userId);
    Task<bool> HasStatsAccessAsync(Guid teamId, string userId);
    Task<bool> HasMemberAccessAsync(Guid teamId, string userId);
    Task<bool> IsOwnerAsync(Guid teamId, string userId);
    Task<bool> CanTransferOwnershipAsync(Guid teamId, string currentUserId, string targetUserId);
}

public class TeamAuthorizationService : ITeamAuthorizationService
{
    private readonly ApplicationDbContext _db;
    private readonly IHostEnvironment? _environment;

    public TeamAuthorizationService(ApplicationDbContext db, IHostEnvironment? environment = null)
    {
        _db = db;
        _environment = environment;
    }

    public async Task<string?> GetHighestAdminRoleAsync(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return null;

        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null) return null;

        // 1. Development-only shortcut for seeded admin@xball.vn
        if (_environment == null || _environment.IsDevelopment())
        {
            if (user.UserName?.Equals("admin@xball.vn", StringComparison.OrdinalIgnoreCase) == true
            || user.UserName?.Equals("admin@aloball.vn", StringComparison.OrdinalIgnoreCase) == true)
                return AdminRoles.Admin;
        }

        // 2. Gather persisted ASP.NET Core Identity Roles & Claims
        var roleNames = await (
            from ur in _db.UserRoles.AsNoTracking()
            join r in _db.Roles.AsNoTracking() on ur.RoleId equals r.Id
            where ur.UserId == userId && r.Name != null
            select r.Name!
        ).ToListAsync();

        var claims = await _db.UserClaims.AsNoTracking()
            .Where(c => c.UserId == userId)
            .Select(c => new { c.ClaimType, c.ClaimValue })
            .ToListAsync();

        var candidates = new List<string>(roleNames);
        foreach (var c in claims)
        {
            if ((string.Equals(c.ClaimType, AdminRoles.Admin, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(c.ClaimType, AdminRoles.SuperAdmin, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(c.ClaimType, AdminRoles.PlatformAdmin, StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(c.ClaimValue, "true", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(AdminRoles.Admin);
            }
            else if (string.Equals(c.ClaimType, ClaimTypes.Role, StringComparison.OrdinalIgnoreCase) &&
                     !string.IsNullOrWhiteSpace(c.ClaimValue))
            {
                candidates.Add(c.ClaimValue);
            }
        }

        if (candidates.Any(AdminRoles.IsAdminRole))
            return AdminRoles.Admin;

        return null;
    }

    public async Task<string> GetAccountRoleAsync(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return AdminRoles.Player;

        var adminRole = await GetHighestAdminRoleAsync(userId);
        if (!string.IsNullOrEmpty(adminRole)) return AdminRoles.Admin;

        var isTeamLeaderRole = await (
            from ur in _db.UserRoles.AsNoTracking()
            join r in _db.Roles.AsNoTracking() on ur.RoleId equals r.Id
            where ur.UserId == userId && r.Name == AdminRoles.TeamLeader
            select ur.RoleId
        ).AnyAsync();
        if (isTeamLeaderRole) return AdminRoles.TeamLeader;

        var isTeamLeaderByTeam = await _db.TeamMembers.AsNoTracking()
            .AnyAsync(m => m.UserId == userId && (m.Role == TeamRole.Owner || m.Role == TeamRole.Manager));
        return isTeamLeaderByTeam ? AdminRoles.TeamLeader : AdminRoles.Player;
    }

    public async Task<bool> IsTeamLeaderOrAdminAsync(string userId)
    {
        var role = await GetAccountRoleAsync(userId);
        return role is AdminRoles.Admin or AdminRoles.TeamLeader;
    }

    public async Task<bool> IsPlatformAdminAsync(string userId)
    {
        var role = await GetHighestAdminRoleAsync(userId);
        return AdminRoles.IsAdminRole(role);
    }

    public async Task<bool> IsSuperAdminAsync(string userId)
    {
        var role = await GetHighestAdminRoleAsync(userId);
        return AdminRoles.IsAdminRole(role);
    }

    public async Task<bool> HasAdminPortalAccessAsync(string userId)
    {
        var role = await GetHighestAdminRoleAsync(userId);
        return AdminRoles.CanAccessPortal(role);
    }

    public async Task<bool> CanManageOperationsAsync(string userId)
    {
        var role = await GetHighestAdminRoleAsync(userId);
        return AdminRoles.CanManageOperations(role);
    }

    public async Task<bool> CanModerateContentAsync(string userId)
    {
        var role = await GetHighestAdminRoleAsync(userId);
        return AdminRoles.CanModerateContent(role);
    }

    public async Task<TeamRole?> GetUserRoleInTeamAsync(Guid teamId, string userId)
    {
        var membership = await _db.TeamMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.TeamId == teamId && m.UserId == userId);

        return membership?.Role;
    }

    public async Task<bool> HasManagerAccessAsync(Guid teamId, string userId)
    {
        if (await IsPlatformAdminAsync(userId)) return true;

        var role = await GetUserRoleInTeamAsync(teamId, userId);
        return role == TeamRole.Manager || role == TeamRole.Owner;
    }

    public async Task<bool> HasFinanceAccessAsync(Guid teamId, string userId)
    {
        if (await IsPlatformAdminAsync(userId)) return true;

        var role = await GetUserRoleInTeamAsync(teamId, userId);
        return role is TeamRole.Owner or TeamRole.Manager or TeamRole.Treasurer;
    }

    public async Task<bool> HasStatsAccessAsync(Guid teamId, string userId)
    {
        if (await IsPlatformAdminAsync(userId)) return true;

        var role = await GetUserRoleInTeamAsync(teamId, userId);
        return role is TeamRole.Owner or TeamRole.Manager or TeamRole.Statistician;
    }

    public async Task<bool> HasMemberAccessAsync(Guid teamId, string userId)
    {
        if (await IsPlatformAdminAsync(userId)) return true;

        var role = await GetUserRoleInTeamAsync(teamId, userId);
        return role.HasValue;
    }

    public async Task<bool> IsOwnerAsync(Guid teamId, string userId)
    {
        if (await IsPlatformAdminAsync(userId)) return true;

        var role = await GetUserRoleInTeamAsync(teamId, userId);
        return role == TeamRole.Owner;
    }

    public async Task<bool> CanTransferOwnershipAsync(Guid teamId, string currentUserId, string targetUserId)
    {
        if (!await IsOwnerAsync(teamId, currentUserId)) return false;

        var targetMembership = await _db.TeamMembers.FirstOrDefaultAsync(m => m.TeamId == teamId && m.UserId == targetUserId);
        return targetMembership != null;
    }
}
