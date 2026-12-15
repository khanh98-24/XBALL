using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace AloBall.Web.Security;

public sealed record EmailSendResult(bool SentViaExternalProvider, string ProviderUsed, string? DevPreviewNote = null);

public sealed record ResolvedEmailConfig(
    string ActiveProvider,
    string FromAddress,
    string FromName,
    string? ResendApiKey,
    string? SmtpHost,
    int SmtpPort,
    string? SmtpUser,
    string? SmtpPassword,
    bool SmtpEnableSsl);

public interface ISecurityEmailSender
{
    Task<EmailSendResult> SendEmailAsync(string toEmail, string subject, string htmlBody, string plainTextBody, CancellationToken ct = default);
}

/// <summary>
/// Pluggable transactional security email sender for Email Verification & Password Reset (Task #8).
/// Auto-activates Resend HTTP API or SMTP as soon as RESEND_API_KEY or SMTP_HOST environment variables
/// (or Xball:Email configuration) are present; falls back safely to LogFallback otherwise.
/// </summary>
public sealed class SecurityEmailSender : ISecurityEmailSender
{
    private const string DefaultFromAddress = "no-reply@xball.vn";

    private readonly EmailDeliveryOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<SecurityEmailSender> _logger;
    private readonly IHostEnvironment _env;

    public SecurityEmailSender(
        IOptions<EmailDeliveryOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<SecurityEmailSender> logger,
        IHostEnvironment env)
    {
        _options = options.Value;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _env = env;
    }

    public ResolvedEmailConfig ResolveConfig() => ResolveConfig(_options, Environment.GetEnvironmentVariable);

    public static ResolvedEmailConfig ResolveConfig(
        EmailDeliveryOptions options,
        Func<string, string?> getEnv)
    {
        string? Read(string? optVal, string envKey) =>
            !string.IsNullOrWhiteSpace(optVal) ? optVal.Trim() : getEnv(envKey)?.Trim();

        var explicitProvider = (getEnv("EMAIL_PROVIDER") ?? options.Provider ?? "LogFallback").Trim();
        var resendKey = Read(options.ResendApiKey, "RESEND_API_KEY");
        var smtpHost = Read(options.SmtpHost, "SMTP_HOST");
        var smtpUser = Read(options.SmtpUser, "SMTP_USER");
        var smtpPassRaw = Read(options.SmtpPassword, "SMTP_PASSWORD");

        // Normalize Gmail App Passwords copy-pasted as "xxxx xxxx xxxx xxxx"
        var smtpPass = NormalizeSmtpPassword(smtpHost, smtpPassRaw);

        int smtpPort = options.SmtpPort is >= 1 and <= 65535 ? options.SmtpPort : 587;
        var envPort = getEnv("SMTP_PORT")?.Trim();
        if (!string.IsNullOrWhiteSpace(envPort) && int.TryParse(envPort, out var parsedPort) && parsedPort is >= 1 and <= 65535)
        {
            smtpPort = parsedPort;
        }

        bool smtpSsl = options.SmtpEnableSsl;
        var envSsl = getEnv("SMTP_ENABLE_SSL")?.Trim();
        if (!string.IsNullOrWhiteSpace(envSsl) && bool.TryParse(envSsl, out var parsedSsl))
        {
            smtpSsl = parsedSsl;
        }

        var fromName = !string.IsNullOrWhiteSpace(getEnv("EMAIL_FROM_NAME"))
            ? getEnv("EMAIL_FROM_NAME")!.Trim()
            : (!string.IsNullOrWhiteSpace(options.FromName) ? options.FromName.Trim() : "Xball Security");

        var envFromAddr = getEnv("EMAIL_FROM_ADDRESS")?.Trim();
        var configuredFromAddr = !string.IsNullOrWhiteSpace(envFromAddr)
            ? envFromAddr
            : (!string.IsNullOrWhiteSpace(options.FromAddress) ? options.FromAddress.Trim() : DefaultFromAddress);

        // Decide active provider:
        // - Disabled/None forces LogFallback
        // - Explicit "Smtp" or "Resend" is respected when its credentials exist
        // - Default "LogFallback"/"Auto" auto-activates Resend or SMTP when env credentials are provided
        string activeProvider = "LogFallback";
        if (!string.Equals(explicitProvider, "Disabled", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(explicitProvider, "None", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(explicitProvider, "Smtp", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(smtpHost))
            {
                activeProvider = "Smtp";
            }
            else if (string.Equals(explicitProvider, "Resend", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(resendKey))
            {
                activeProvider = "Resend";
            }
            else if (!string.IsNullOrWhiteSpace(resendKey))
            {
                activeProvider = "Resend";
            }
            else if (!string.IsNullOrWhiteSpace(smtpHost))
            {
                activeProvider = "Smtp";
            }
        }

        // For Gmail/SMTP: if EMAIL_FROM_ADDRESS wasn't explicitly overridden, default FromAddress to SMTP_USER
        // so Gmail accepts & delivers the message cleanly without sender mismatch rejections.
        var finalFromAddress = configuredFromAddr;
        if (activeProvider == "Smtp" &&
            string.IsNullOrWhiteSpace(envFromAddr) &&
            string.Equals(configuredFromAddr, DefaultFromAddress, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(smtpUser) &&
            smtpUser.Contains('@'))
        {
            finalFromAddress = smtpUser;
        }

        return new ResolvedEmailConfig(
            activeProvider,
            finalFromAddress,
            fromName,
            resendKey,
            smtpHost,
            smtpPort,
            smtpUser,
            smtpPass,
            smtpSsl);
    }

    private static string? NormalizeSmtpPassword(string? smtpHost, string? password)
    {
        if (string.IsNullOrWhiteSpace(password)) return password;
        if (!string.IsNullOrWhiteSpace(smtpHost) &&
            smtpHost.Contains("gmail", StringComparison.OrdinalIgnoreCase))
        {
            var parts = password.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4 && parts.All(p => p.Length == 4))
            {
                return string.Concat(parts);
            }
        }
        return password;
    }

    public async Task<EmailSendResult> SendEmailAsync(
        string toEmail,
        string subject,
        string htmlBody,
        string plainTextBody,
        CancellationToken ct = default)
    {
        var cfg = ResolveConfig();

        if (cfg.ActiveProvider == "Resend" && !string.IsNullOrWhiteSpace(cfg.ResendApiKey))
        {
            try
            {
                var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);

                using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ResendApiKey);
                var payload = new
                {
                    from = $"{cfg.FromName} <{cfg.FromAddress}>",
                    to = new[] { toEmail },
                    subject,
                    html = htmlBody,
                    text = plainTextBody
                };
                req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                using var res = await client.SendAsync(req, ct);
                if (res.IsSuccessStatusCode)
                {
                    _logger.LogInformation(
                        "[SECURITY_EMAIL_SENT] Provider=Resend To={To} Subject={Subject}",
                        InputSecurityHelper.SanitizeLogValue(toEmail, 128),
                        InputSecurityHelper.SanitizeLogValue(subject, 160));
                    return new EmailSendResult(true, "Resend");
                }
                _logger.LogWarning(
                    "Resend email delivery failed with HTTP status {StatusCode} (From={From}); falling back to secure log.",
                    (int)res.StatusCode,
                    InputSecurityHelper.SanitizeLogValue(cfg.FromAddress, 128));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Resend email delivery threw an exception; falling back to secure log.");
            }
        }

        if (cfg.ActiveProvider == "Smtp" && !string.IsNullOrWhiteSpace(cfg.SmtpHost))
        {
            try
            {
                using var msg = new MailMessage
                {
                    From = new MailAddress(cfg.FromAddress, cfg.FromName, Encoding.UTF8),
                    Subject = subject,
                    SubjectEncoding = Encoding.UTF8,
                    BodyEncoding = Encoding.UTF8,
                    Body = plainTextBody,
                    IsBodyHtml = false
                };
                msg.To.Add(toEmail);
                msg.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(plainTextBody, Encoding.UTF8, MediaTypeNames.Text.Plain));

                var smtpHtmlBody = htmlBody;
                var logoFilePath = ResolveBrandLogoFilePath();
                MemoryStream? logoStream = null;
                LinkedResource? logoResource = null;
                if (!string.IsNullOrEmpty(logoFilePath) &&
                    smtpHtmlBody.Contains(AloBallEmailTemplateBuilder.BrandLogoRelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    smtpHtmlBody = Regex.Replace(
                        smtpHtmlBody,
                        @"https?://[^""'\s<>]+" + Regex.Escape(AloBallEmailTemplateBuilder.BrandLogoRelativePath),
                        $"cid:{AloBallEmailTemplateBuilder.BrandLogoCid}",
                        RegexOptions.IgnoreCase);
                    logoStream = new MemoryStream(await File.ReadAllBytesAsync(logoFilePath, ct));
                    logoResource = new LinkedResource(logoStream, "image/png")
                    {
                        ContentId = AloBallEmailTemplateBuilder.BrandLogoCid,
                        TransferEncoding = TransferEncoding.Base64
                    };
                    logoResource.ContentType.Name = "aloball-logo.png";
                }

                try
                {
                    var htmlView = AlternateView.CreateAlternateViewFromString(smtpHtmlBody, Encoding.UTF8, MediaTypeNames.Text.Html);
                    if (logoResource != null)
                    {
                        htmlView.LinkedResources.Add(logoResource);
                    }
                    msg.AlternateViews.Add(htmlView);

                    using var smtp = new SmtpClient(cfg.SmtpHost, cfg.SmtpPort)
                    {
                        DeliveryMethod = SmtpDeliveryMethod.Network,
                        EnableSsl = cfg.SmtpEnableSsl,
                        Timeout = 10_000,
                        UseDefaultCredentials = string.IsNullOrWhiteSpace(cfg.SmtpUser)
                    };
                    if (!string.IsNullOrWhiteSpace(cfg.SmtpUser))
                    {
                        smtp.Credentials = new NetworkCredential(cfg.SmtpUser, cfg.SmtpPassword);
                    }

                    await smtp.SendMailAsync(msg, ct);
                }
                finally
                {
                    logoResource?.Dispose();
                    logoStream?.Dispose();
                }

                _logger.LogInformation(
                    "[SECURITY_EMAIL_SENT] Provider=Smtp Host={Host}:{Port} To={To} Subject={Subject}",
                    InputSecurityHelper.SanitizeLogValue(cfg.SmtpHost, 128),
                    cfg.SmtpPort,
                    InputSecurityHelper.SanitizeLogValue(toEmail, 128),
                    InputSecurityHelper.SanitizeLogValue(subject, 160));
                return new EmailSendResult(true, "Smtp");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "SMTP email delivery failed via {Host}:{Port} (From={From}); falling back to secure log.",
                    InputSecurityHelper.SanitizeLogValue(cfg.SmtpHost, 128),
                    cfg.SmtpPort,
                    InputSecurityHelper.SanitizeLogValue(cfg.FromAddress, 128));
            }
        }

        // Safe LogFallback when external SMTP/Resend keys are not yet configured or delivery failed
        _logger.LogInformation(
            "[SECURITY_EMAIL_FALLBACK] To={To} Subject={Subject} (Configure RESEND_API_KEY or SMTP_HOST/SMTP_USER/SMTP_PASSWORD for live delivery)",
            InputSecurityHelper.SanitizeLogValue(toEmail, 128),
            InputSecurityHelper.SanitizeLogValue(subject, 160));

        string? devNote = _env.IsDevelopment() ? plainTextBody : null;
        return new EmailSendResult(false, "LogFallback", devNote);
    }

    private string? ResolveBrandLogoFilePath()
    {
        var candidates = new[]
        {
            Path.Combine(_env.ContentRootPath, "wwwroot", "media", "brand", "aloball-email-logo.png"),
            Path.Combine(_env.ContentRootPath, "wwwroot", "icon-192.png")
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path)) return path;
        }
        return null;
    }
}
