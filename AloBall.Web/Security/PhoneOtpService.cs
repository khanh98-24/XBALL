using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AloBall.Web.Security;

public sealed record PhoneOtpRequestResult(bool Success, string Message, string? DevOtpPreview = null);
public sealed record PhoneOtpVerifyResult(bool Success, string Message, string? NormalizedPhone = null);

public interface IPhoneOtpService
{
    Task<PhoneOtpRequestResult> RequestOtpAsync(string userId, string rawPhone, CancellationToken ct = default);
    Task<PhoneOtpVerifyResult> VerifyOtpAsync(string userId, string rawPhone, string otpCode, CancellationToken ct = default);
    Task<(bool Allowed, string? Reason)> CheckPublicPostingEligibilityAsync(string userId, CancellationToken ct = default);
}

/// <summary>
/// Vietnam Mobile Phone OTP Verification Service complying with Decree 147/2024/ND-CP (Task #9).
/// Validates VN mobile prefixes, enforces hourly rate limits (3/hr), stores salted SHA-256 OTP hashes only,
/// and supports Webhook SMS/ZNS gateways with Development/Fallback mode.
/// </summary>
public sealed partial class PhoneOtpService : IPhoneOtpService
{
    private static readonly Regex VietnamMobileRegex = VnMobilePattern();

    [GeneratedRegex(@"^(?:0|\+84)(?:3[2-9]|5[2689]|7[06-9]|8[1-9]|9[0-9])\d{7}$", RegexOptions.Compiled)]
    private static partial Regex VnMobilePattern();

    private readonly ApplicationDbContext _db;
    private readonly PhoneOtpOptions _otpOptions;
    private readonly SecurityOptions _securityOptions;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IHostEnvironment _env;
    private readonly ILogger<PhoneOtpService> _logger;
    private readonly ISystemSettingsService? _settingsService;

    public PhoneOtpService(
        ApplicationDbContext db,
        IOptions<PhoneOtpOptions> otpOptions,
        IOptions<SecurityOptions> securityOptions,
        IHttpClientFactory httpClientFactory,
        IHostEnvironment env,
        ILogger<PhoneOtpService> logger,
        ISystemSettingsService? settingsService = null)
    {
        _db = db;
        _otpOptions = otpOptions.Value;
        _securityOptions = securityOptions.Value;
        _httpClientFactory = httpClientFactory;
        _env = env;
        _logger = logger;
        _settingsService = settingsService;
    }

    public static string? NormalizeVietnamMobile(string? rawPhone)
    {
        if (string.IsNullOrWhiteSpace(rawPhone)) return null;
        var compact = Regex.Replace(rawPhone.Trim(), @"[\s\-\.\(\)]", "");
        if (compact.StartsWith("84") && compact.Length == 11)
        {
            compact = "+" + compact;
        }

        if (!VietnamMobileRegex.IsMatch(compact))
            return null;

        if (compact.StartsWith("0"))
            return "+84" + compact[1..];

        return compact;
    }

    public async Task<PhoneOtpRequestResult> RequestOtpAsync(string userId, string rawPhone, CancellationToken ct = default)
    {
        var normalized = NormalizeVietnamMobile(rawPhone);
        if (normalized == null)
        {
            return new PhoneOtpRequestResult(false, "Số điện thoại di động Việt Nam không hợp lệ (VD: 0912345678 hoặc +84912345678).");
        }

        var oneHourAgo = DateTime.UtcNow.AddHours(-1);
        int recentCount = await _db.PhoneOtpChallenges
            .CountAsync(c => (c.UserId == userId || c.NormalizedPhone == normalized) && c.CreatedAtUtc >= oneHourAgo, ct);

        int maxPerHour = Math.Max(1, _otpOptions.MaxRequestsPerHour);
        if (recentCount >= maxPerHour)
        {
            return new PhoneOtpRequestResult(false, $"Bạn đã yêu cầu quá {maxPerHour} mã OTP trong 1 giờ. Vui lòng thử lại sau.");
        }

        // Invalidate previous unconsumed challenges for this user
        var active = await _db.PhoneOtpChallenges
            .Where(c => c.UserId == userId && !c.IsConsumed)
            .ToListAsync(ct);
        foreach (var old in active)
        {
            old.IsConsumed = true;
        }

        string code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        string salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        string hash = ComputeOtpHash(code, salt);

        var challenge = new PhoneOtpChallenge
        {
            UserId = userId,
            NormalizedPhone = normalized,
            OtpSalt = salt,
            OtpCodeHash = hash,
            CreatedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(Math.Clamp(_otpOptions.OtpTtlMinutes, 2, 15)),
            AttemptCount = 0,
            IsConsumed = false
        };

        _db.PhoneOtpChallenges.Add(challenge);
        await _db.SaveChangesAsync(ct);

        bool sentExternal = false;
        var webhookUrl = !string.IsNullOrWhiteSpace(_otpOptions.WebhookUrl)
            ? _otpOptions.WebhookUrl
            : Environment.GetEnvironmentVariable("PHONE_OTP_WEBHOOK_URL");

        if (string.Equals(_otpOptions.Provider, "Webhook", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(webhookUrl))
        {
            try
            {
                var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(8);
                using var req = new HttpRequestMessage(HttpMethod.Post, webhookUrl);
                var apiKey = _otpOptions.WebhookApiKey ?? Environment.GetEnvironmentVariable("PHONE_OTP_WEBHOOK_API_KEY");
                if (!string.IsNullOrWhiteSpace(apiKey))
                    req.Headers.TryAddWithoutValidation("X-Api-Key", apiKey);

                var body = JsonSerializer.Serialize(new { phone = normalized, otp = code, ttlMinutes = _otpOptions.OtpTtlMinutes });
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var res = await client.SendAsync(req, ct);
                sentExternal = res.IsSuccessStatusCode;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SMS/ZNS OTP webhook delivery failed; falling back safely.");
            }
        }

        _logger.LogInformation(
            "[SECURITY_OTP] Issued OTP challenge for User={UserId} PhoneTail={Tail} ExternalSent={Sent}",
            InputSecurityHelper.SanitizeLogValue(userId, 64),
            normalized[^4..],
            sentExternal);

        string? devPreview = (!sentExternal && (_env.IsDevelopment() || _env.IsEnvironment("Testing"))) ? code : null;
        string msg = sentExternal
            ? $"Đã gửi mã xác thực 6 số tới số điện thoại kết thúc bằng ****{normalized[^4..]}."
            : (devPreview != null
                ? $"[Chế độ Dev/Fallback] Mã OTP xác thực của bạn là: {devPreview} (hiệu lực {_otpOptions.OtpTtlMinutes} phút)."
                : "Đã tạo yêu cầu OTP. Hệ thống đang ở chế độ dự phòng (chưa cấu hình cổng SMS/ZNS).");

        return new PhoneOtpRequestResult(true, msg, devPreview);
    }

    public async Task<PhoneOtpVerifyResult> VerifyOtpAsync(string userId, string rawPhone, string otpCode, CancellationToken ct = default)
    {
        var normalized = NormalizeVietnamMobile(rawPhone);
        if (normalized == null)
            return new PhoneOtpVerifyResult(false, "Số điện thoại di động Việt Nam không hợp lệ.");

        var trimmedCode = otpCode?.Trim() ?? string.Empty;
        if (trimmedCode.Length != 6 || !trimmedCode.All(char.IsDigit))
            return new PhoneOtpVerifyResult(false, "Mã OTP phải gồm đúng 6 chữ số.");

        var challenge = await _db.PhoneOtpChallenges
            .Where(c => c.UserId == userId && c.NormalizedPhone == normalized && !c.IsConsumed)
            .OrderByDescending(c => c.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);

        if (challenge == null)
            return new PhoneOtpVerifyResult(false, "Không tìm thấy yêu cầu OTP hợp lệ. Vui lòng bấm gửi lại mã.");

        if (DateTime.UtcNow > challenge.ExpiresAtUtc)
        {
            challenge.IsConsumed = true;
            await _db.SaveChangesAsync(ct);
            return new PhoneOtpVerifyResult(false, "Mã OTP đã hết hạn. Vui lòng yêu cầu mã mới.");
        }

        int maxAttempts = Math.Max(3, _otpOptions.MaxVerifyAttempts);
        if (challenge.AttemptCount >= maxAttempts)
        {
            challenge.IsConsumed = true;
            await _db.SaveChangesAsync(ct);
            return new PhoneOtpVerifyResult(false, "Bạn đã nhập sai OTP quá số lần cho phép. Vui lòng yêu cầu mã mới.");
        }

        challenge.AttemptCount++;
        var providedHash = ComputeOtpHash(trimmedCode, challenge.OtpSalt);

        if (!InputSecurityHelper.FixedTimeTokenEquals(challenge.OtpCodeHash, providedHash, ignoreCase: false))
        {
            if (challenge.AttemptCount >= maxAttempts)
                challenge.IsConsumed = true;
            await _db.SaveChangesAsync(ct);
            return new PhoneOtpVerifyResult(false, "Mã OTP không chính xác.");
        }

        challenge.IsConsumed = true;
        challenge.VerifiedAtUtc = DateTime.UtcNow;

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user != null)
        {
            user.PhoneNumber = normalized;
            user.PhoneNumberConfirmed = true;
        }

        await _db.SaveChangesAsync(ct);
        return new PhoneOtpVerifyResult(true, "Đã xác thực số điện thoại Việt Nam thành công theo Nghị định 147/2024/NĐ-CP!", normalized);
    }

    public async Task<(bool Allowed, string? Reason)> CheckPublicPostingEligibilityAsync(string userId, CancellationToken ct = default)
    {
        bool requirePhone = _securityOptions.RequireVerifiedPhoneForPublicPosts;
        if (_settingsService != null)
        {
            var effective = await _settingsService.GetEffectiveSettingsAsync(ct);
            requirePhone = effective.RequireVerifiedPhoneForPublicPosts;
        }

        if (!requirePhone)
            return (true, null);

        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user == null)
            return (false, "Vui lòng đăng nhập để thực hiện thao tác này.");

        if (!user.PhoneNumberConfirmed || string.IsNullOrWhiteSpace(user.PhoneNumber))
        {
            return (false, "Theo Nghị định 147/2024/NĐ-CP, bạn cần xác thực số điện thoại di động Việt Nam trong Hồ sơ cá nhân trước khi đăng tin công khai hoặc đánh giá.");
        }

        return (true, null);
    }

    private static string ComputeOtpHash(string code, string salt)
    {
        var input = Encoding.UTF8.GetBytes($"{salt}:{code}");
        return Convert.ToHexString(SHA256.HashData(input));
    }
}
