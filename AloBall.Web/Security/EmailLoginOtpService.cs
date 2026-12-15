using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Security;

public sealed record EmailOtpRequestResult(
    bool Success,
    string Message,
    bool SentViaExternalProvider = false,
    string? DevOtpPreview = null);

public sealed record EmailOtpVerifyResult(
    bool Success,
    string Message,
    string? NormalizedEmail = null,
    string? RequestedFullName = null);

public interface IEmailLoginOtpService
{
    Task<EmailOtpRequestResult> RequestOtpAsync(
        string rawEmail,
        string? fullName,
        string baseUrl,
        string? clientIp,
        CancellationToken ct = default);

    Task<EmailOtpVerifyResult> VerifyOtpAsync(
        string rawEmail,
        string rawOtpCode,
        CancellationToken ct = default);
}

/// <summary>
/// Passwordless 6-digit Email OTP login &amp; instant sign-up service.
/// Stores salted SHA-256 hashes only in PostgreSQL/SQLite so verification is stateless across
/// serverless instances, protected by per-email &amp; per-IP hourly rate limits, 10-minute expiry,
/// 5-attempt lockout, and constant-time digest comparison.
/// </summary>
public sealed class EmailLoginOtpService : IEmailLoginOtpService
{
    public const int OtpTtlMinutes = 10;
    public const int MaxRequestsPerEmailPerHour = 12;
    public const int MaxRequestsPerIpPerHour = 30;
    public const int MaxVerifyAttempts = 5;

    private static readonly EmailAddressAttribute EmailValidator = new();

    private readonly ApplicationDbContext _db;
    private readonly ISecurityEmailSender _emailSender;
    private readonly ISystemSettingsService? _settingsService;
    private readonly IHostEnvironment _env;
    private readonly ILogger<EmailLoginOtpService> _logger;

    public EmailLoginOtpService(
        ApplicationDbContext db,
        ISecurityEmailSender emailSender,
        IHostEnvironment env,
        ILogger<EmailLoginOtpService> logger,
        ISystemSettingsService? settingsService = null)
    {
        _db = db;
        _emailSender = emailSender;
        _env = env;
        _logger = logger;
        _settingsService = settingsService;
    }

    public static string? NormalizeEmail(string? rawEmail)
    {
        if (string.IsNullOrWhiteSpace(rawEmail)) return null;
        var trimmed = rawEmail.Trim();
        if (trimmed.Length > 254 || !EmailValidator.IsValid(trimmed))
            return null;
        return trimmed.ToLowerInvariant();
    }

    public async Task<EmailOtpRequestResult> RequestOtpAsync(
        string rawEmail,
        string? fullName,
        string baseUrl,
        string? clientIp,
        CancellationToken ct = default)
    {
        var normalized = NormalizeEmail(rawEmail);
        if (normalized == null)
        {
            return new EmailOtpRequestResult(false, "Địa chỉ Email không hợp lệ. Vui lòng kiểm tra lại (VD: ban@gmail.com).");
        }

        var oneHourAgo = DateTime.UtcNow.AddHours(-1);
        int recentForEmail = await _db.EmailOtpChallenges
            .CountAsync(c => c.NormalizedEmail == normalized && c.CreatedAtUtc >= oneHourAgo, ct);
        if (recentForEmail >= MaxRequestsPerEmailPerHour)
        {
            return new EmailOtpRequestResult(false, $"Bạn đã yêu cầu quá {MaxRequestsPerEmailPerHour} mã OTP trong 1 giờ cho email này. Vui lòng thử lại sau.");
        }

        var ipHash = string.IsNullOrWhiteSpace(clientIp) ? null : ComputeSha256Hex(clientIp.Trim());
        if (!string.IsNullOrEmpty(ipHash))
        {
            int recentForIp = await _db.EmailOtpChallenges
                .CountAsync(c => c.ClientIpHash == ipHash && c.CreatedAtUtc >= oneHourAgo, ct);
            if (recentForIp >= MaxRequestsPerIpPerHour)
            {
                return new EmailOtpRequestResult(false, "Thiết bị của bạn đã gửi quá nhiều yêu cầu mã OTP. Vui lòng thử lại sau ít phút.");
            }
        }

        // Invalidate previous unconsumed challenges for this email
        var previous = await _db.EmailOtpChallenges
            .Where(c => c.NormalizedEmail == normalized && !c.IsConsumed)
            .ToListAsync(ct);
        foreach (var old in previous)
        {
            old.IsConsumed = true;
        }

        string code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        string salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        string hash = ComputeOtpHash(code, salt);
        string? cleanName = string.IsNullOrWhiteSpace(fullName)
            ? null
            : fullName.Trim()[..Math.Min(100, fullName.Trim().Length)];

        var challenge = new EmailOtpChallenge
        {
            NormalizedEmail = normalized,
            RequestedFullName = cleanName,
            OtpSalt = salt,
            OtpCodeHash = hash,
            ClientIpHash = ipHash,
            CreatedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(OtpTtlMinutes),
            AttemptCount = 0,
            IsConsumed = false
        };

        _db.EmailOtpChallenges.Add(challenge);
        await _db.SaveChangesAsync(ct);

        EffectiveSystemSettings? liveSettings = _settingsService != null
            ? await _settingsService.GetEffectiveSettingsAsync()
            : null;
        var brand = AloBallEmailTemplateBuilder.FromEffectiveSettings(liveSettings);

        var rendered = AloBallEmailTemplateBuilder.BuildEmailOtpLoginEmail(
            recipientEmail: normalized,
            recipientName: cleanName,
            otpCode: code,
            ttlMinutes: OtpTtlMinutes,
            baseUrl: baseUrl,
            brand: brand);

        var sendResult = await _emailSender.SendEmailAsync(
            normalized,
            rendered.Subject,
            rendered.HtmlBody,
            rendered.PlainTextBody,
            ct);

        _logger.LogInformation(
            "[EMAIL_OTP_ISSUED] EmailHash={EmailHash} ExternalSent={Sent} Provider={Provider}",
            ComputeSha256Hex(normalized)[..12],
            sendResult.SentViaExternalProvider,
            sendResult.ProviderUsed);

        string? devPreview = (!sendResult.SentViaExternalProvider && (_env.IsDevelopment() || _env.IsEnvironment("Testing")))
            ? code
            : null;

        string message = sendResult.SentViaExternalProvider
            ? $"Đã gửi mã OTP 6 số tới {normalized}. Hãy kiểm tra hộp thư (hoặc mục Quảng cáo/Spam) và nhập mã trong {OtpTtlMinutes} phút."
            : (devPreview != null
                ? $"[Môi trường phát triển] Mã OTP đăng nhập của bạn là: {devPreview}"
                : $"Đã gửi mã OTP 6 số tới {normalized}. Vui lòng kiểm tra hộp thư của bạn.");

        return new EmailOtpRequestResult(true, message, sendResult.SentViaExternalProvider, devPreview);
    }

    public async Task<EmailOtpVerifyResult> VerifyOtpAsync(
        string rawEmail,
        string rawOtpCode,
        CancellationToken ct = default)
    {
        var normalized = NormalizeEmail(rawEmail);
        if (normalized == null)
        {
            return new EmailOtpVerifyResult(false, "Địa chỉ Email không hợp lệ.");
        }

        var cleanCode = new string((rawOtpCode ?? string.Empty).Where(char.IsDigit).ToArray());
        if (cleanCode.Length != 6)
        {
            return new EmailOtpVerifyResult(false, "Mã OTP gồm đúng 6 chữ số. Vui lòng kiểm tra lại.");
        }

        var challenge = await _db.EmailOtpChallenges
            .Where(c => c.NormalizedEmail == normalized && !c.IsConsumed)
            .OrderByDescending(c => c.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);

        if (challenge == null)
        {
            return new EmailOtpVerifyResult(false, "Mã OTP không tồn tại hoặc đã được sử dụng. Hãy yêu cầu mã mới.");
        }

        if (challenge.ExpiresAtUtc < DateTime.UtcNow)
        {
            challenge.IsConsumed = true;
            await _db.SaveChangesAsync(ct);
            return new EmailOtpVerifyResult(false, "Mã OTP đã hết hạn (sau 10 phút). Vui lòng bấm gửi lại mã mới.");
        }

        if (challenge.AttemptCount >= MaxVerifyAttempts)
        {
            challenge.IsConsumed = true;
            await _db.SaveChangesAsync(ct);
            return new EmailOtpVerifyResult(false, "Bạn đã nhập sai mã quá 5 lần. Vui lòng yêu cầu mã OTP mới.");
        }

        var expected = Encoding.UTF8.GetBytes(challenge.OtpCodeHash);
        var actual = Encoding.UTF8.GetBytes(ComputeOtpHash(cleanCode, challenge.OtpSalt));
        bool matched = expected.Length == actual.Length && CryptographicOperations.FixedTimeEquals(expected, actual);

        if (!matched)
        {
            challenge.AttemptCount++;
            if (challenge.AttemptCount >= MaxVerifyAttempts)
            {
                challenge.IsConsumed = true;
            }
            await _db.SaveChangesAsync(ct);

            int remaining = Math.Max(0, MaxVerifyAttempts - challenge.AttemptCount);
            return new EmailOtpVerifyResult(false, remaining > 0
                ? $"Mã OTP chưa đúng. Bạn còn {remaining} lần thử."
                : "Bạn đã nhập sai quá 5 lần. Vui lòng bấm gửi mã OTP mới.");
        }

        challenge.IsConsumed = true;
        challenge.VerifiedAtUtc = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return new EmailOtpVerifyResult(true, "Xác thực mã OTP thành công!", normalized, challenge.RequestedFullName);
    }

    private static string ComputeOtpHash(string code, string salt)
        => ComputeSha256Hex($"{salt}:{code}");

    private static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes);
    }
}
