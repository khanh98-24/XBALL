namespace AloBall.Web.Security;

/// <summary>
/// 3-role account architecture for Xball:
/// - Admin: System Administrator (full Command Studio, user/team governance, settings, moderation, pitches & referees)
/// - TeamLeader: Team Captain / Leader (create & manage clubs, players, matchmaking, tournaments, promote players to TeamLeader)
/// - Player: Standard Player (profile, Miniface, join clubs, RSVP, loan market availability & applications)
/// </summary>
public static class AdminRoles
{
    public const string Admin = "Admin";
    public const string TeamLeader = "TeamLeader";
    public const string Player = "Player";

    // Legacy role constants kept for migration & backward compatibility
    public const string SuperAdmin = "SuperAdmin";
    public const string PlatformAdmin = "PlatformAdmin";
    public const string OperationsMod = "OperationsMod";
    public const string ContentModerator = "ContentModerator";
    public const string LegacyAdmin = "Admin";

    public static readonly string[] AllAccountRoles =
    [
        Admin,
        TeamLeader,
        Player
    ];

    public static readonly string[] LegacyAdminRoles =
    [
        SuperAdmin,
        PlatformAdmin,
        OperationsMod,
        ContentModerator
    ];

    public static readonly string[] AllAdminRoles =
    [
        Admin
    ];

    public static readonly string[] AssignableOptions =
    [
        Admin,
        TeamLeader,
        Player
    ];

    public static bool IsAdminRole(string? role) =>
        !string.IsNullOrWhiteSpace(role) &&
        (role.Equals(Admin, StringComparison.OrdinalIgnoreCase) ||
         role.Equals(SuperAdmin, StringComparison.OrdinalIgnoreCase) ||
         role.Equals(PlatformAdmin, StringComparison.OrdinalIgnoreCase) ||
         role.Equals(OperationsMod, StringComparison.OrdinalIgnoreCase) ||
         role.Equals(ContentModerator, StringComparison.OrdinalIgnoreCase));

    public static string NormalizeDisplayRole(string? role) =>
        role switch
        {
            var r when IsAdminRole(r) => Admin,
            var r when string.Equals(r, TeamLeader, StringComparison.OrdinalIgnoreCase) => TeamLeader,
            _ => Player
        };

    public static int GetRank(string? role) =>
        NormalizeDisplayRole(role) switch
        {
            Admin => 4,
            TeamLeader => 1,
            _ => 0
        };

    public static string GetVietnameseTitle(string? role) =>
        NormalizeDisplayRole(role) switch
        {
            Admin => "Admin hệ thống",
            TeamLeader => "Lãnh đội",
            _ => "Người chơi"
        };

    // Permission checks: Admin holds full Command Studio permissions
    public static bool CanAccessPortal(string? role) => NormalizeDisplayRole(role) == Admin;
    public static bool CanManageUsers(string? role) => NormalizeDisplayRole(role) == Admin;
    public static bool CanAssignAdminRoles(string? role) => NormalizeDisplayRole(role) == Admin;
    public static bool CanManageTeams(string? role) => NormalizeDisplayRole(role) == Admin;
    public static bool CanManageCoins(string? role) => NormalizeDisplayRole(role) == Admin;
    public static bool CanViewSettings(string? role) => NormalizeDisplayRole(role) == Admin;
    public static bool CanEditSettings(string? role) => NormalizeDisplayRole(role) == Admin;
    public static bool CanViewAuditLogs(string? role) => NormalizeDisplayRole(role) == Admin;
    public static bool CanManageOperations(string? role) => NormalizeDisplayRole(role) == Admin;
    public static bool CanModerateContent(string? role) => NormalizeDisplayRole(role) == Admin;
}
