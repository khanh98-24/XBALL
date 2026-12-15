using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Security.Claims;

namespace AloBall.Web.Data;

/// <summary>
/// Safe 3-role account initializer & one-time Admin bootstrap:
/// - Seeds the 3 canonical account roles: Admin, TeamLeader, Player.
/// - Migrates any legacy RBAC roles (SuperAdmin, PlatformAdmin, OperationsMod, ContentModerator) to Admin
///   and assigns TeamLeader / Player to existing users based on TeamMember leadership.
/// - Safely provisions an initial Admin from environment variables if none exists yet.
/// </summary>
public static class AdminBootstrap
{
    public const string SuperAdminRole = AdminRoles.Admin;
    public const string PlatformAdminRole = AdminRoles.Admin;
    public const string PlatformAdminClaimType = AdminRoles.Admin;
    private static readonly SemaphoreSlim _bootstrapLock = new(1, 1);

    public static async Task EnsureAdminRolesSeededAsync(RoleManager<IdentityRole> roleManager)
    {
        foreach (var roleName in AdminRoles.AllAccountRoles)
        {
            if (!await roleManager.RoleExistsAsync(roleName))
            {
                await roleManager.CreateAsync(new IdentityRole(roleName));
            }
        }
    }

    public static async Task EnsureAccountRolesAndMigrateAsync(IServiceProvider serviceProvider)
    {
        using var scope = serviceProvider.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await EnsureAdminRolesSeededAsync(roleManager);

        var leaderUserIds = (await db.TeamMembers.AsNoTracking()
            .Where(m => m.Role == TeamRole.Owner || m.Role == TeamRole.Manager)
            .Select(m => m.UserId)
            .Distinct()
            .ToListAsync())
            .ToHashSet(StringComparer.Ordinal);

        var users = await db.Users.ToListAsync();
        foreach (var user in users)
        {
            var currentRoles = await userManager.GetRolesAsync(user);
            bool isLegacyOrCurrentAdmin = currentRoles.Any(AdminRoles.IsAdminRole)
                || string.Equals(user.UserName, "admin@xball.vn", StringComparison.OrdinalIgnoreCase)
                || string.Equals(user.UserName, "admin@aloball.vn", StringComparison.OrdinalIgnoreCase);

            string targetRole = isLegacyOrCurrentAdmin
                ? AdminRoles.Admin
                : (leaderUserIds.Contains(user.Id) || currentRoles.Any(r => string.Equals(r, AdminRoles.TeamLeader, StringComparison.OrdinalIgnoreCase))
                    ? AdminRoles.TeamLeader
                    : AdminRoles.Player);

            var rolesToRemove = currentRoles
                .Where(r => !string.Equals(r, targetRole, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (rolesToRemove.Count > 0)
            {
                await userManager.RemoveFromRolesAsync(user, rolesToRemove);
            }
            if (!currentRoles.Any(r => string.Equals(r, targetRole, StringComparison.OrdinalIgnoreCase)))
            {
                await userManager.AddToRoleAsync(user, targetRole);
            }
        }

        // Remove deprecated legacy roles if they exist in AspNetRoles
        foreach (var legacyRoleName in AdminRoles.LegacyAdminRoles)
        {
            var legacyRole = await roleManager.FindByNameAsync(legacyRoleName);
            if (legacyRole != null)
            {
                await roleManager.DeleteAsync(legacyRole);
            }
        }
    }

    public static async Task ProvisionSuperAdminAsync(
        IServiceProvider serviceProvider,
        string? overrideEmail = null,
        string? overridePassword = null)
    {
        await _bootstrapLock.WaitAsync();
        try
        {
            using var scope = serviceProvider.CreateScope();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var logger = scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("AdminBootstrap");

            await EnsureAdminRolesSeededAsync(roleManager);

            var promoteEmail = Environment.GetEnvironmentVariable("SUPER_ADMIN_PROMOTE_EMAIL")?.Trim();
            var adminEmail = (overrideEmail
                ?? promoteEmail
                ?? Environment.GetEnvironmentVariable("SUPER_ADMIN_EMAIL")
                ?? Environment.GetEnvironmentVariable("ADMIN_EMAIL"))?.Trim();
            var adminPassword = overridePassword
                ?? Environment.GetEnvironmentVariable("SUPER_ADMIN_PASSWORD")
                ?? Environment.GetEnvironmentVariable("ADMIN_PASSWORD");

            if (string.IsNullOrWhiteSpace(adminEmail))
            {
                return;
            }

            var adminRole = await roleManager.FindByNameAsync(AdminRoles.Admin);
            bool anyAdminExists = adminRole != null && await db.UserRoles.AnyAsync(ur => ur.RoleId == adminRole.Id);

            var existingUser = await userManager.FindByEmailAsync(adminEmail)
                ?? await userManager.FindByNameAsync(adminEmail);

            if (existingUser != null)
            {
                if (!anyAdminExists && (overridePassword == null || !string.IsNullOrWhiteSpace(promoteEmail)))
                {
                    await GrantSuperAdminRoleAndClaimsAsync(userManager, existingUser);
                    logger?.LogInformation("Safe one-time Admin promotion completed for existing account: {Email}",
                        InputSecurityHelper.SanitizeLogValue(adminEmail, 128));
                }
                return;
            }

            if (string.IsNullOrWhiteSpace(adminPassword))
            {
                return;
            }

            if (anyAdminExists)
            {
                logger?.LogInformation("Admin bootstrap skipped: Admin role is already assigned.");
                return;
            }

            var claimAssigned = await db.UserClaims.AnyAsync(uc =>
                uc.ClaimType == AdminRoles.Admin ||
                uc.ClaimType == AdminRoles.PlatformAdmin ||
                uc.ClaimType == AdminRoles.SuperAdmin ||
                (uc.ClaimType == ClaimTypes.Role && (uc.ClaimValue == AdminRoles.Admin || uc.ClaimValue == AdminRoles.PlatformAdmin || uc.ClaimValue == AdminRoles.SuperAdmin)));
            if (claimAssigned)
            {
                logger?.LogInformation("Admin bootstrap skipped: Admin claim is already assigned to an existing user.");
                return;
            }

            var newAdmin = new ApplicationUser
            {
                UserName = adminEmail,
                Email = adminEmail,
                FullName = "System Administrator",
                EmailConfirmed = true,
                HasCompletedOnboarding = true,
                OnboardingCompletedAt = DateTime.UtcNow
            };

            var result = await userManager.CreateAsync(newAdmin, adminPassword);
            if (result.Succeeded)
            {
                await GrantSuperAdminRoleAndClaimsAsync(userManager, newAdmin);
                logger?.LogInformation("Admin bootstrap completed successfully for account: {Email}",
                    InputSecurityHelper.SanitizeLogValue(adminEmail, 128));
            }
            else if (result.Errors.Any(e => e.Code == "DuplicateUserName" || e.Code == "DuplicateEmail"))
            {
                logger?.LogInformation("Concurrent bootstrap safely detected: user {Email} already created.",
                    InputSecurityHelper.SanitizeLogValue(adminEmail, 128));
            }
            else
            {
                logger?.LogWarning("Admin bootstrap failed: {Errors}",
                    string.Join(", ", result.Errors.Select(e => e.Description)));
            }
        }
        catch (Exception ex)
        {
            var logger = serviceProvider.GetService<ILoggerFactory>()?.CreateLogger("AdminBootstrap");
            logger?.LogError(ex, "Error occurred during AdminBootstrap.ProvisionSuperAdminAsync.");
        }
        finally
        {
            _bootstrapLock.Release();
        }
    }

    private static async Task GrantSuperAdminRoleAndClaimsAsync(UserManager<ApplicationUser> userManager, ApplicationUser user)
    {
        var currentRoles = await userManager.GetRolesAsync(user);
        var toRemove = currentRoles.Where(r => !string.Equals(r, AdminRoles.Admin, StringComparison.OrdinalIgnoreCase)).ToList();
        if (toRemove.Count > 0)
            await userManager.RemoveFromRolesAsync(user, toRemove);

        if (!await userManager.IsInRoleAsync(user, AdminRoles.Admin))
            await userManager.AddToRoleAsync(user, AdminRoles.Admin);

        var existingClaims = await userManager.GetClaimsAsync(user);
        if (!existingClaims.Any(c => c.Type == AdminRoles.Admin && c.Value == "true"))
            await userManager.AddClaimAsync(user, new Claim(AdminRoles.Admin, "true"));
        if (!existingClaims.Any(c => c.Type == ClaimTypes.Role && c.Value == AdminRoles.Admin))
            await userManager.AddClaimAsync(user, new Claim(ClaimTypes.Role, AdminRoles.Admin));

        await userManager.UpdateSecurityStampAsync(user);
    }
}
