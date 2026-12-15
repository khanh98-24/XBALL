namespace AloBall.Web.Security;

/// <summary>
/// Centralized security configuration for the Xball Core Security Module.
/// Bound from configuration section "Xball:Security" with defense-in-depth defaults.
/// </summary>
public sealed class SecurityOptions
{
    public const string SectionName = "Xball:Security";

    /// <summary>
    /// Current legal policy version shown during registration and legal center pages.
    /// </summary>
    public string CurrentPolicyVersion { get; set; } = "2026-12-01";

    /// <summary>
    /// Require explicit Terms of Service & Personal Data Protection consent on new registrations
    /// (Vietnam Law on Personal Data Protection 91/2025/QH15 & Decree 13/2023/ND-CP).
    /// </summary>
    public bool RequireTermsAcceptanceOnRegister { get; set; } = true;

    /// <summary>
    /// Enable strict HTTP security headers (CSP, X-Frame-Options, nosniff, Referrer-Policy, COOP/CORP).
    /// </summary>
    public bool EnableSecurityHeaders { get; set; } = true;

    /// <summary>
    /// Emit per-request cryptographic CSP nonce on script-src (and allow 'strict-dynamic' when inline handlers are migrated).
    /// </summary>
    public bool EnableStrictCspNonce { get; set; } = true;

    /// <summary>
    /// Enable ASP.NET Core Rate Limiting middleware. Disabled automatically in "Testing" unless overridden.
    /// </summary>
    public bool EnableRateLimiting { get; set; } = true;

    /// <summary>
    /// Semicolon-separated list of permitted Host headers in Production when AllowedHosts is not explicitly tightened.
    /// Overridable via ALLOWED_HOSTS environment variable.
    /// </summary>
    public string ProductionAllowedHosts { get; set; } = "xball.vn;www.xball.vn";

    /// <summary>
    /// When true (typically when real SMTP/Resend credentials are configured), newly registered users start with
    /// EmailConfirmed = false and must verify their email address before signing in.
    /// Default false so Dev/Staging without SMTP keys remains immediately usable.
    /// </summary>
    public bool RequireConfirmedEmailOnLogin { get; set; } = false;

    /// <summary>
    /// Decree 147/2024/ND-CP compliance toggle: when true, requires verified Vietnam phone number (PhoneNumberConfirmed)
    /// before creating public Matchmaking posts, Loan Market listings, or public match reviews.
    /// Default false in Dev/Fallback mode until SMS/ZNS provider keys are configured.
    /// </summary>
    public bool RequireVerifiedPhoneForPublicPosts { get; set; } = false;

    /// <summary>
    /// Maximum upload size in bytes for Excel (.xlsx) imports. Default: 5 MB.
    /// </summary>
    public long MaxExcelUploadBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>
    /// Maximum total uncompressed size allowed across all entries in an uploaded .xlsx ZIP container
    /// to prevent XML/ZIP bomb OOM DoS (CWE-409). Default: 25 MB.
    /// </summary>
    public long MaxExcelUncompressedBytes { get; set; } = 25 * 1024 * 1024;

    /// <summary>
    /// Maximum number of entries allowed in an uploaded .xlsx archive. Default: 200.
    /// </summary>
    public int MaxExcelArchiveEntries { get; set; } = 200;

    /// <summary>
    /// Maximum compression ratio (uncompressed / compressed) allowed for an uploaded .xlsx archive.
    /// </summary>
    public double MaxExcelCompressionRatio { get; set; } = 100.0;

    /// <summary>
    /// Maximum data rows processed from an imported Excel worksheet. Default: 1,000 rows.
    /// </summary>
    public int MaxExcelImportRows { get; set; } = 1000;

    /// <summary>
    /// Maximum image bytes streamed by the SSRF-hardened image proxy. Default: 5 MB.
    /// </summary>
    public int MaxProxyImageBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>
    /// Maximum manual HTTP redirects followed by the safe image proxy. Default: 3.
    /// </summary>
    public int MaxProxyRedirects { get; set; } = 3;

    /// <summary>
    /// Rate limit settings (requests per minute per partition key).
    /// </summary>
    public RateLimitSettings RateLimits { get; set; } = new();

    public sealed class RateLimitSettings
    {
        public int AuthPerMinute { get; set; } = 10;
        public int SensitiveWritePerMinute { get; set; } = 30;
        public int ImageProxyPerMinute { get; set; } = 30;
        public int GlobalPerMinute { get; set; } = 240;
    }
}

/// <summary>
/// Configurable Legal Entity & DPO disclosure information (Vietnam E-Commerce & PDP Law 91/2025/QH15).
/// Populated from "Xball:LegalEntity" or environment variables ALOBALL_LEGAL_*.
/// </summary>
public sealed class LegalEntityOptions
{
    public const string SectionName = "Xball:LegalEntity";

    public string EntityName { get; set; } = "Xball Việt Nam";
    public string TaxCode { get; set; } = "Đang cập nhật";
    public string Address { get; set; } = "Hà Nội, Việt Nam";
    public string LegalRepresentative { get; set; } = "Ban Quản trị Xball";
    public string SupportEmail { get; set; } = "support@xball.vn";
    public string PrivacyEmail { get; set; } = "privacy@xball.vn";
    public string LegalEmail { get; set; } = "legal@xball.vn";
    public string SecurityEmail { get; set; } = "security@xball.vn";
    public string Hotline { get; set; } = "Đang cập nhật";
    public string RegistrationNotice { get; set; } = "Tuân thủ Luật Bảo vệ DLCN 91/2025/QH15 & Nghị định 147/2024/NĐ-CP";

    public void ApplyEnvironmentOverrides()
    {
        static string? Env(string key) => Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrWhiteSpace(Env("ALOBALL_LEGAL_ENTITY_NAME"))) EntityName = Env("ALOBALL_LEGAL_ENTITY_NAME")!;
        if (!string.IsNullOrWhiteSpace(Env("ALOBALL_LEGAL_TAX_CODE"))) TaxCode = Env("ALOBALL_LEGAL_TAX_CODE")!;
        if (!string.IsNullOrWhiteSpace(Env("ALOBALL_LEGAL_ADDRESS"))) Address = Env("ALOBALL_LEGAL_ADDRESS")!;
        if (!string.IsNullOrWhiteSpace(Env("ALOBALL_LEGAL_REP"))) LegalRepresentative = Env("ALOBALL_LEGAL_REP")!;
        if (!string.IsNullOrWhiteSpace(Env("ALOBALL_SUPPORT_EMAIL"))) SupportEmail = Env("ALOBALL_SUPPORT_EMAIL")!;
        if (!string.IsNullOrWhiteSpace(Env("ALOBALL_PRIVACY_EMAIL"))) PrivacyEmail = Env("ALOBALL_PRIVACY_EMAIL")!;
        if (!string.IsNullOrWhiteSpace(Env("ALOBALL_LEGAL_EMAIL"))) LegalEmail = Env("ALOBALL_LEGAL_EMAIL")!;
        if (!string.IsNullOrWhiteSpace(Env("ALOBALL_SECURITY_EMAIL"))) SecurityEmail = Env("ALOBALL_SECURITY_EMAIL")!;
        if (!string.IsNullOrWhiteSpace(Env("ALOBALL_LEGAL_HOTLINE"))) Hotline = Env("ALOBALL_LEGAL_HOTLINE")!;
    }
}

public sealed class EmailDeliveryOptions
{
    public const string SectionName = "Xball:Email";

    /// <summary>
    /// Supported providers: "LogFallback" (default Dev/Staging), "Smtp", "Resend".
    /// </summary>
    public string Provider { get; set; } = "LogFallback";
    public string FromAddress { get; set; } = "no-reply@xball.vn";
    public string FromName { get; set; } = "Xball Security";
    public string? SmtpHost { get; set; }
    public int SmtpPort { get; set; } = 587;
    public string? SmtpUser { get; set; }
    public string? SmtpPassword { get; set; }
    public bool SmtpEnableSsl { get; set; } = true;
    public string? ResendApiKey { get; set; }
}

public sealed class PhoneOtpOptions
{
    public const string SectionName = "Xball:PhoneOtp";

    /// <summary>
    /// Supported providers: "LogFallback" (default Dev/Staging), "Webhook" (custom SMS/Zalo ZNS gateway).
    /// </summary>
    public string Provider { get; set; } = "LogFallback";
    public string? WebhookUrl { get; set; }
    public string? WebhookApiKey { get; set; }
    public int OtpTtlMinutes { get; set; } = 5;
    public int MaxRequestsPerHour { get; set; } = 3;
    public int MaxVerifyAttempts { get; set; } = 5;
}
