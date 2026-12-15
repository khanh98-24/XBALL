using System.Security.Cryptography;
using System.Text;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AloBall.Web.Security;

public interface IPolicyConsentService
{
    Task<UserPolicyConsent> RecordConsentAsync(
        string userId,
        HttpContext? httpContext,
        string? consentScope = null,
        string? policyVersion = null,
        CancellationToken ct = default);

    Task<List<UserPolicyConsent>> GetUserConsentsAsync(string userId, CancellationToken ct = default);
}

/// <summary>
/// Persists auditable legal proof of explicit user consent (Law 91/2025/QH15 & Decree 13/2023/ND-CP) (Task #10).
/// </summary>
public sealed class PolicyConsentService : IPolicyConsentService
{
    private readonly ApplicationDbContext _db;
    private readonly SecurityOptions _options;
    private readonly ISystemSettingsService? _settingsService;

    public PolicyConsentService(
        ApplicationDbContext db,
        IOptions<SecurityOptions> options,
        ISystemSettingsService? settingsService = null)
    {
        _db = db;
        _options = options.Value;
        _settingsService = settingsService;
    }

    public static string HashClientIp(string? ip)
    {
        var raw = string.IsNullOrWhiteSpace(ip) ? "unknown" : ip.Trim();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"Xball.ConsentIp.v1:{raw}"));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task<UserPolicyConsent> RecordConsentAsync(
        string userId,
        HttpContext? httpContext,
        string? consentScope = null,
        string? policyVersion = null,
        CancellationToken ct = default)
    {
        var ip = InputSecurityHelper.GetClientIp(httpContext);
        var ua = InputSecurityHelper.SanitizeLogValue(httpContext?.Request?.Headers.UserAgent.ToString(), 250);
        var effectiveVersion = policyVersion;
        if (string.IsNullOrWhiteSpace(effectiveVersion))
        {
            effectiveVersion = _settingsService != null
                ? (await _settingsService.GetEffectiveSettingsAsync(ct)).CurrentPolicyVersion
                : _options.CurrentPolicyVersion;
        }

        var consent = new UserPolicyConsent
        {
            UserId = userId,
            PolicyVersion = effectiveVersion.Trim(),
            ConsentScope = string.IsNullOrWhiteSpace(consentScope) ? "Terms,Privacy,Disclaimer" : consentScope.Trim(),
            AcceptedAtUtc = DateTime.UtcNow,
            ClientIpHash = HashClientIp(ip),
            UserAgent = string.IsNullOrWhiteSpace(ua) ? null : ua
        };

        _db.UserPolicyConsents.Add(consent);
        await _db.SaveChangesAsync(ct);
        return consent;
    }

    public Task<List<UserPolicyConsent>> GetUserConsentsAsync(string userId, CancellationToken ct = default)
    {
        return _db.UserPolicyConsents
            .AsNoTracking()
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.AcceptedAtUtc)
            .ToListAsync(ct);
    }
}
