using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace AloBall.Web.Security;

public sealed record ModerationCheckResult(bool IsAllowed, string? Category = null, string? UserMessage = null, string? MatchedRule = null);

public interface IContentModerationService
{
    ModerationCheckResult EvaluateText(params string?[] fields);
    void InvalidateKeywordCache();

    Task<(bool Success, string Message, ContentViolationReport? Report)> SubmitReportAsync(
        string reporterUserId,
        string targetType,
        Guid targetId,
        string reasonCategory,
        string? details,
        CancellationToken ct = default);

    Task<(bool Success, string Message)> ResolveReportAsync(
        Guid reportId,
        string adminUserId,
        ContentReportStatus newStatus,
        string? adminNote,
        CancellationToken ct = default);
}

/// <summary>
/// Vietnamese UGC Moderation Engine blocking illegal football betting/gambling, violent threats,
/// scam links, and managing 24-hour Notice & Takedown reports (Task #11 — Decree 147/2024/ND-CP).
/// </summary>
public sealed partial class ContentModerationService : IContentModerationService
{
    private static readonly HashSet<string> AllowedTargetTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "MatchmakingPost", "LoanListing", "TeamReview", "TeamProfile"
    };

    private static readonly HashSet<string> AllowedCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "Gambling", "Defamation", "Scam", "Copyright", "Harassment", "Other"
    };

    private static readonly (string Pattern, string Label)[] GamblingPatterns =
    [
        (@"\bca\s*do\b", "ca_do"),
        (@"\bca\s*cuoc\b", "ca_cuoc"),
        (@"\btai\s*xiu\b", "tai_xiu"),
        (@"\bnha\s*cai\b", "nha_cai"),
        (@"\bsoi\s*keo\b", "soi_keo"),
        (@"\bkeo\s*nha\s*cai\b", "keo_nha_cai"),
        (@"\bbong\s*co\b", "bong_co"),
        (@"\bno\s*hu\b", "no_hu"),
        (@"\blo\s*de\b", "lo_de"),
        (@"\bbat\s*do\b", "bat_do"),
        (@"\bdan\s*xep\s*ti\s*so\b", "dan_xep_ti_so"),
        (@"\b(kubet|f8bet|jun88|hi88|789bet|okvip|w88|m88|fun88|188bet|sbobet|fb88|bk8|shbet|new88|mb66|rr88)\b", "betting_brand"),
        (@"\bty\s*le\s*an\s*tien\b", "ty_le_an_tien"),
        (@"\bcasino\s*truc\s*tuyen\b", "casino_online")
    ];

    private static readonly (string Pattern, string Label)[] ViolenceAndAbusePatterns =
    [
        (@"\bchem\s*chet\b", "violence_threat"),
        (@"\bdam\s*chet\b", "violence_threat"),
        (@"\bgiet\s*ca\s*nha\b", "violence_threat"),
        (@"\bdo\s*mau\s*tren\s*san\b", "violence_incitement"),
        (@"\blua\s*dao\s*chiem\s*doat\b", "scam_pattern")
    ];

    private const string DynamicKeywordsCacheKey = "Xball.DynamicBannedKeywords.v1";

    private readonly ApplicationDbContext _db;
    private readonly IMemoryCache? _cache;

    public ContentModerationService(ApplicationDbContext db, IMemoryCache? cache = null)
    {
        _db = db;
        _cache = cache;
    }

    public void InvalidateKeywordCache() => _cache?.Remove(DynamicKeywordsCacheKey);

    private List<(string NormalizedKeyword, string Category)> LoadDynamicKeywords()
    {
        if (_cache != null && _cache.TryGetValue(DynamicKeywordsCacheKey, out List<(string, string)>? cached) && cached != null)
        {
            return cached;
        }

        try
        {
            var list = _db.DynamicBannedKeywords
                .AsNoTracking()
                .Where(k => k.IsActive)
                .Select(k => new { k.NormalizedKeyword, k.Category })
                .ToList()
                .Select(k => (k.NormalizedKeyword, k.Category))
                .ToList();

            _cache?.Set(DynamicKeywordsCacheKey, list, TimeSpan.FromSeconds(60));
            return list;
        }
        catch
        {
            return [];
        }
    }

    public ModerationCheckResult EvaluateText(params string?[] fields)
    {
        var combined = string.Join(" ", fields.Where(f => !string.IsNullOrWhiteSpace(f)));
        if (string.IsNullOrWhiteSpace(combined))
            return new ModerationCheckResult(true);

        var normalizedDirect = NormalizeForModeration(combined, mapLeetspeak: false);
        var normalizedLeet = NormalizeForModeration(combined, mapLeetspeak: true);

        foreach (var (pattern, label) in GamblingPatterns)
        {
            if (Regex.IsMatch(normalizedDirect, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                Regex.IsMatch(normalizedLeet, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return new ModerationCheckResult(
                    IsAllowed: false,
                    Category: "Gambling",
                    UserMessage: "Nội dung chứa từ khóa liên quan đến cá độ, đánh bạc hoặc nhà cái — bị nghiêm cấm tuyệt đối trên Xball theo pháp luật Việt Nam.",
                    MatchedRule: label);
            }
        }

        foreach (var (pattern, label) in ViolenceAndAbusePatterns)
        {
            if (Regex.IsMatch(normalizedDirect, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                Regex.IsMatch(normalizedLeet, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return new ModerationCheckResult(
                    IsAllowed: false,
                    Category: "Harassment",
                    UserMessage: "Nội dung có dấu hiệu đe dọa bạo lực hoặc vi phạm chuẩn mực cộng đồng văn minh của Xball.",
                    MatchedRule: label);
            }
        }

        // Dynamic Admin-managed No-Code banned keywords
        foreach (var (dynNorm, dynCategory) in LoadDynamicKeywords())
        {
            if (string.IsNullOrWhiteSpace(dynNorm)) continue;
            var dynPattern = $@"\b{Regex.Escape(dynNorm)}\b";
            if (Regex.IsMatch(normalizedDirect, dynPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                Regex.IsMatch(normalizedLeet, dynPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return new ModerationCheckResult(
                    IsAllowed: false,
                    Category: dynCategory,
                    UserMessage: "Nội dung chứa từ khóa thuộc danh sách hạn chế của Ban quản trị Xball.",
                    MatchedRule: $"dynamic:{dynNorm}");
            }
        }

        return new ModerationCheckResult(true);
    }

    public async Task<(bool Success, string Message, ContentViolationReport? Report)> SubmitReportAsync(
        string reporterUserId,
        string targetType,
        Guid targetId,
        string reasonCategory,
        string? details,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reporterUserId) || targetId == Guid.Empty)
            return (false, "Thông tin báo cáo không hợp lệ.", null);

        var cleanType = targetType?.Trim() ?? string.Empty;
        if (!AllowedTargetTypes.Contains(cleanType))
            return (false, "Loại nội dung báo cáo không được hỗ trợ.", null);

        var cleanCategory = AllowedCategories.Contains(reasonCategory?.Trim() ?? string.Empty)
            ? reasonCategory!.Trim()
            : "Other";

        var recentDup = await _db.ContentViolationReports.AnyAsync(r =>
            r.ReporterUserId == reporterUserId &&
            r.TargetType == cleanType &&
            r.TargetId == targetId &&
            r.Status == ContentReportStatus.Pending, ct);

        if (recentDup)
            return (false, "Bạn đã gửi báo cáo cho nội dung này và Ban quản trị đang xử lý trong vòng 24 giờ.", null);

        var report = new ContentViolationReport
        {
            ReporterUserId = reporterUserId,
            TargetType = cleanType,
            TargetId = targetId,
            ReasonCategory = cleanCategory,
            Details = string.IsNullOrWhiteSpace(details) ? null : details.Trim()[..Math.Min(details.Trim().Length, 1000)],
            Status = ContentReportStatus.Pending,
            CreatedAtUtc = DateTime.UtcNow
        };

        _db.ContentViolationReports.Add(report);
        await _db.SaveChangesAsync(ct);

        return (true, "Đã tiếp nhận báo cáo vi phạm. Ban quản trị Xball sẽ kiểm tra và xử lý trong vòng 24 giờ theo quy chế.", report);
    }

    public async Task<(bool Success, string Message)> ResolveReportAsync(
        Guid reportId,
        string adminUserId,
        ContentReportStatus newStatus,
        string? adminNote,
        CancellationToken ct = default)
    {
        var report = await _db.ContentViolationReports.FirstOrDefaultAsync(r => r.Id == reportId, ct);
        if (report == null)
            return (false, "Không tìm thấy báo cáo vi phạm.");

        report.Status = newStatus;
        report.ReviewedByUserId = adminUserId;
        report.ReviewedAtUtc = DateTime.UtcNow;
        report.AdminResolutionNote = string.IsNullOrWhiteSpace(adminNote) ? null : adminNote.Trim()[..Math.Min(adminNote.Trim().Length, 500)];

        await _db.SaveChangesAsync(ct);
        return (true, "Đã cập nhật kết quả xử lý báo cáo vi phạm.");
    }

    public static string NormalizeForModeration(string input, bool mapLeetspeak = true)
    {
        // Remove zero-width / formatting chars used to evade filters
        var stripped = ZeroWidthPattern().Replace(input, string.Empty);

        // Normalize diacritics to ASCII lowercase
        var formD = stripped.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (char c in formD)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat != UnicodeCategory.NonSpacingMark)
            {
                char mapped = c switch
                {
                    'đ' or 'Đ' => 'd',
                    '@' when mapLeetspeak => 'a',
                    '0' when mapLeetspeak => 'o',
                    '1' when mapLeetspeak => 'i',
                    '3' when mapLeetspeak => 'e',
                    '4' when mapLeetspeak => 'a',
                    '5' when mapLeetspeak => 's',
                    _ => char.ToLowerInvariant(c)
                };
                sb.Append(mapped);
            }
        }

        // Keep alphanumerics and spaces
        var cleaned = NonAlphaNumPattern().Replace(sb.ToString(), " ");
        return MultiSpacePattern().Replace(cleaned, " ").Trim();
    }

    [GeneratedRegex(@"[\u200B-\u200D\uFEFF\u00AD]", RegexOptions.Compiled)]
    private static partial Regex ZeroWidthPattern();

    [GeneratedRegex(@"[^a-z0-9\s]", RegexOptions.Compiled)]
    private static partial Regex NonAlphaNumPattern();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex MultiSpacePattern();
}
