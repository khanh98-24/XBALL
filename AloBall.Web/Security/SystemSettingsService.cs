using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace AloBall.Web.Security;

public static class SystemSettingKeys
{
    public const string RequireConfirmedEmailOnLogin = "Security.RequireConfirmedEmailOnLogin";
    public const string RequireVerifiedPhoneForPublicPosts = "Security.RequireVerifiedPhoneForPublicPosts";
    public const string MaintenanceMode = "Ops.MaintenanceMode";
    public const string MaintenanceMessage = "Ops.MaintenanceMessage";
    public const string BannerEnabled = "Ops.BannerEnabled";
    public const string BannerText = "Ops.BannerText";
    public const string BannerType = "Ops.BannerType";

    public const string EntityName = "Legal.EntityName";
    public const string TaxCode = "Legal.TaxCode";
    public const string Address = "Legal.Address";
    public const string LegalRepresentative = "Legal.LegalRepresentative";
    public const string SupportEmail = "Legal.SupportEmail";
    public const string PrivacyEmail = "Legal.PrivacyEmail";
    public const string LegalEmail = "Legal.LegalEmail";
    public const string SecurityEmail = "Legal.SecurityEmail";
    public const string Hotline = "Legal.Hotline";
    public const string CurrentPolicyVersion = "Legal.CurrentPolicyVersion";

    public const string LoanDepositCoins = "Rules.LoanDepositCoins";
    public const string MaxDailyMatchmakingPosts = "Rules.MaxDailyMatchmakingPosts";
}

/// <summary>
/// Live effective snapshot merging appsettings/env defaults with No-Code DB overrides.
/// </summary>
public sealed class EffectiveSystemSettings
{
    // Security & Ops Feature Flags
    public bool RequireConfirmedEmailOnLogin { get; set; }
    public bool RequireVerifiedPhoneForPublicPosts { get; set; }
    public bool MaintenanceMode { get; set; }
    public string MaintenanceMessage { get; set; } = "Hệ thống Xball đang bảo trì nâng cấp ngắn hạn. Vui lòng quay lại sau ít phút!";
    public bool BannerEnabled { get; set; }
    public string BannerText { get; set; } = string.Empty;
    public string BannerType { get; set; } = "info"; // info | success | warning

    // Legal Entity & Compliance Disclosure
    public string EntityName { get; set; } = string.Empty;
    public string TaxCode { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string LegalRepresentative { get; set; } = string.Empty;
    public string SupportEmail { get; set; } = string.Empty;
    public string PrivacyEmail { get; set; } = string.Empty;
    public string LegalEmail { get; set; } = string.Empty;
    public string SecurityEmail { get; set; } = string.Empty;
    public string Hotline { get; set; } = string.Empty;
    public string RegistrationNotice { get; set; } = string.Empty;
    public string CurrentPolicyVersion { get; set; } = "2026-12-01";

    // Platform Gameplay & Economy Params
    public int LoanDepositCoins { get; set; } = 5;
    public int MaxDailyMatchmakingPosts { get; set; } = 5;
}

public interface ISystemSettingsService
{
    Task<EffectiveSystemSettings> GetEffectiveSettingsAsync(CancellationToken ct = default);
    Task UpsertSettingsAsync(IDictionary<string, (string Value, string Group)> updates, string actorUserId, CancellationToken ct = default);
    void InvalidateCache();
}

/// <summary>
/// No-Code Runtime Configuration Engine backed by PostgreSQL/SQLite SystemSettings table
/// with 60-second IMemoryCache and immediate invalidation upon Admin mutation.
/// </summary>
public sealed class SystemSettingsService : ISystemSettingsService
{
    private const string CacheKey = "Xball.EffectiveSystemSettings.v1";

    private readonly ApplicationDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly SecurityOptions _securityDefaults;
    private readonly LegalEntityOptions _legalDefaults;

    public SystemSettingsService(
        ApplicationDbContext db,
        IMemoryCache cache,
        IOptions<SecurityOptions> securityDefaults,
        IOptions<LegalEntityOptions> legalDefaults)
    {
        _db = db;
        _cache = cache;
        _securityDefaults = securityDefaults.Value;
        _legalDefaults = legalDefaults.Value;
    }

    public async Task<EffectiveSystemSettings> GetEffectiveSettingsAsync(CancellationToken ct = default)
    {
        if (_cache.TryGetValue(CacheKey, out EffectiveSystemSettings? cached) && cached != null)
        {
            return cached;
        }

        var effective = new EffectiveSystemSettings
        {
            RequireConfirmedEmailOnLogin = _securityDefaults.RequireConfirmedEmailOnLogin,
            RequireVerifiedPhoneForPublicPosts = _securityDefaults.RequireVerifiedPhoneForPublicPosts,
            CurrentPolicyVersion = _securityDefaults.CurrentPolicyVersion,
            EntityName = _legalDefaults.EntityName,
            TaxCode = _legalDefaults.TaxCode,
            Address = _legalDefaults.Address,
            LegalRepresentative = _legalDefaults.LegalRepresentative,
            SupportEmail = _legalDefaults.SupportEmail,
            PrivacyEmail = _legalDefaults.PrivacyEmail,
            LegalEmail = _legalDefaults.LegalEmail,
            SecurityEmail = _legalDefaults.SecurityEmail,
            Hotline = _legalDefaults.Hotline,
            RegistrationNotice = _legalDefaults.RegistrationNotice
        };

        try
        {
            var rows = await _db.SystemSettings.AsNoTracking().ToListAsync(ct);
            var map = rows.ToDictionary(r => r.Key, r => r.Value, StringComparer.OrdinalIgnoreCase);

            static bool ReadBool(Dictionary<string, string> m, string key, bool fallback) =>
                m.TryGetValue(key, out var raw) && bool.TryParse(raw, out var parsed) ? parsed : fallback;

            static int ReadInt(Dictionary<string, string> m, string key, int fallback, int min, int max) =>
                m.TryGetValue(key, out var raw) && int.TryParse(raw, out var parsed) ? Math.Clamp(parsed, min, max) : fallback;

            static string ReadStr(Dictionary<string, string> m, string key, string fallback) =>
                m.TryGetValue(key, out var raw) && !string.IsNullOrWhiteSpace(raw) ? raw.Trim() : fallback;

            effective.RequireConfirmedEmailOnLogin = ReadBool(map, SystemSettingKeys.RequireConfirmedEmailOnLogin, effective.RequireConfirmedEmailOnLogin);
            effective.RequireVerifiedPhoneForPublicPosts = ReadBool(map, SystemSettingKeys.RequireVerifiedPhoneForPublicPosts, effective.RequireVerifiedPhoneForPublicPosts);
            effective.MaintenanceMode = ReadBool(map, SystemSettingKeys.MaintenanceMode, false);
            effective.MaintenanceMessage = ReadStr(map, SystemSettingKeys.MaintenanceMessage, effective.MaintenanceMessage);
            effective.BannerEnabled = ReadBool(map, SystemSettingKeys.BannerEnabled, false);
            effective.BannerText = map.TryGetValue(SystemSettingKeys.BannerText, out var bt) ? bt.Trim() : string.Empty;
            var bannerType = ReadStr(map, SystemSettingKeys.BannerType, "info");
            effective.BannerType = bannerType is "info" or "success" or "warning" ? bannerType : "info";

            effective.EntityName = ReadStr(map, SystemSettingKeys.EntityName, effective.EntityName);
            effective.TaxCode = ReadStr(map, SystemSettingKeys.TaxCode, effective.TaxCode);
            effective.Address = ReadStr(map, SystemSettingKeys.Address, effective.Address);
            effective.LegalRepresentative = ReadStr(map, SystemSettingKeys.LegalRepresentative, effective.LegalRepresentative);
            effective.SupportEmail = ReadStr(map, SystemSettingKeys.SupportEmail, effective.SupportEmail);
            effective.PrivacyEmail = ReadStr(map, SystemSettingKeys.PrivacyEmail, effective.PrivacyEmail);
            effective.LegalEmail = ReadStr(map, SystemSettingKeys.LegalEmail, effective.LegalEmail);
            effective.SecurityEmail = ReadStr(map, SystemSettingKeys.SecurityEmail, effective.SecurityEmail);
            effective.Hotline = ReadStr(map, SystemSettingKeys.Hotline, effective.Hotline);
            effective.CurrentPolicyVersion = ReadStr(map, SystemSettingKeys.CurrentPolicyVersion, effective.CurrentPolicyVersion);

            effective.LoanDepositCoins = ReadInt(map, SystemSettingKeys.LoanDepositCoins, 5, 0, 200);
            effective.MaxDailyMatchmakingPosts = ReadInt(map, SystemSettingKeys.MaxDailyMatchmakingPosts, 5, 1, 50);
        }
        catch
        {
            // Fallback cleanly to appsettings/env defaults if table has not been initialized yet
        }

        _cache.Set(CacheKey, effective, TimeSpan.FromSeconds(60));
        return effective;
    }

    public async Task UpsertSettingsAsync(
        IDictionary<string, (string Value, string Group)> updates,
        string actorUserId,
        CancellationToken ct = default)
    {
        if (updates.Count == 0) return;

        var keys = updates.Keys.ToList();
        var existing = await _db.SystemSettings
            .Where(s => keys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, StringComparer.OrdinalIgnoreCase, ct);

        var now = DateTime.UtcNow;
        foreach (var (key, (value, group)) in updates)
        {
            var trimmedVal = (value ?? string.Empty).Trim();
            if (trimmedVal.Length > 4000) trimmedVal = trimmedVal[..4000];

            if (existing.TryGetValue(key, out var entity))
            {
                entity.Value = trimmedVal;
                entity.Group = group;
                entity.UpdatedAtUtc = now;
                entity.UpdatedByUserId = actorUserId;
            }
            else
            {
                _db.SystemSettings.Add(new SystemSetting
                {
                    Key = key,
                    Value = trimmedVal,
                    Group = group,
                    UpdatedAtUtc = now,
                    UpdatedByUserId = actorUserId
                });
            }
        }

        await _db.SaveChangesAsync(ct);
        InvalidateCache();
    }

    public void InvalidateCache() => _cache.Remove(CacheKey);
}
