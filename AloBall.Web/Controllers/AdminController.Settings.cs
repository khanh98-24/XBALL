using AloBall.Web.Models;
using AloBall.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace AloBall.Web.Controllers;

public partial class AdminController
{
    [HttpGet]
    public async Task<IActionResult> Settings(string tab = "ops")
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanViewSettings(role))
            return Forbid();

        var effective = SettingsSvc != null
            ? await SettingsSvc.GetEffectiveSettingsAsync()
            : new EffectiveSystemSettings();

        var emailOpts = HttpContext?.RequestServices?.GetService<IOptions<EmailDeliveryOptions>>()?.Value;
        var otpOpts = HttpContext?.RequestServices?.GetService<IOptions<PhoneOtpOptions>>()?.Value;
        var secOpts = HttpContext?.RequestServices?.GetService<IOptions<SecurityOptions>>()?.Value;

        var vm = new AdminSettingsViewModel
        {
            ActiveTab = tab is "ops" or "legal" or "rules" or "integrations" ? tab : "ops",
            CanEdit = AdminRoles.CanEditSettings(role),
            Settings = effective,
            EmailProviderConfigured = emailOpts?.Provider ?? "LogFallback",
            PhoneOtpProviderConfigured = otpOpts?.Provider ?? "LogFallback",
            HasDataProtectionCert = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DATA_PROTECTION_CERT_BASE64")),
            ConfiguredAllowedHosts = Environment.GetEnvironmentVariable("ALLOWED_HOSTS") ?? secOpts?.ProductionAllowedHosts ?? "xball.vn"
        };

        return View(vm);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> SaveOpsSettings(
        bool requireConfirmedEmailOnLogin,
        bool requireVerifiedPhoneForPublicPosts,
        bool maintenanceMode,
        string? maintenanceMessage,
        bool bannerEnabled,
        string? bannerText,
        string? bannerType)
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanEditSettings(role))
            return Forbid();

        if (SettingsSvc == null)
        {
            TempData["Error"] = "Dịch vụ cấu hình động chưa sẵn sàng.";
            return RedirectToAction(nameof(Settings), new { tab = "ops" });
        }

        var safeType = bannerType is "info" or "success" or "warning" ? bannerType : "info";
        var safeMaintMsg = string.IsNullOrWhiteSpace(maintenanceMessage)
            ? "Hệ thống Xball đang bảo trì nâng cấp ngắn hạn. Vui lòng quay lại sau ít phút!"
            : maintenanceMessage.Trim();

        await SettingsSvc.UpsertSettingsAsync(new Dictionary<string, (string, string)>
        {
            [SystemSettingKeys.RequireConfirmedEmailOnLogin] = (requireConfirmedEmailOnLogin.ToString(), "Security"),
            [SystemSettingKeys.RequireVerifiedPhoneForPublicPosts] = (requireVerifiedPhoneForPublicPosts.ToString(), "Security"),
            [SystemSettingKeys.MaintenanceMode] = (maintenanceMode.ToString(), "Ops"),
            [SystemSettingKeys.MaintenanceMessage] = (safeMaintMsg, "Ops"),
            [SystemSettingKeys.BannerEnabled] = (bannerEnabled.ToString(), "Ops"),
            [SystemSettingKeys.BannerText] = ((bannerText ?? string.Empty).Trim(), "Ops"),
            [SystemSettingKeys.BannerType] = (safeType, "Ops")
        }, actor.Id);

        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, role!, "SETTINGS.UPDATE_OPS", "SystemSettings", "Ops", "Feature Flags & Bảo trì",
                $"EmailConfirm={requireConfirmedEmailOnLogin}, PhoneOtp={requireVerifiedPhoneForPublicPosts}, Maintenance={maintenanceMode}, Banner={bannerEnabled}",
                HttpContext);
        }

        TempData["Success"] = "Đã lưu Cài đặt Vận hành & Bảo mật — có hiệu lực ngay lập tức trên toàn hệ thống!";
        return RedirectToAction(nameof(Settings), new { tab = "ops" });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> QuickToggleSetting(string key, bool value, string? returnAction = null)
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanEditSettings(role))
            return Forbid();

        var allowedToggleKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            SystemSettingKeys.RequireConfirmedEmailOnLogin,
            SystemSettingKeys.RequireVerifiedPhoneForPublicPosts,
            SystemSettingKeys.MaintenanceMode,
            SystemSettingKeys.BannerEnabled
        };

        if (!allowedToggleKeys.Contains(key) || SettingsSvc == null)
        {
            TempData["Error"] = "Khóa cấu hình không hợp lệ.";
            return RedirectToAction(nameof(Dashboard));
        }

        await SettingsSvc.UpsertSettingsAsync(new Dictionary<string, (string, string)>
        {
            [key] = (value.ToString(), "Ops")
        }, actor.Id);

        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, role!, "SETTINGS.QUICK_TOGGLE", "SystemSettings", key, key,
                $"Đặt {key} = {value}", HttpContext);
        }

        TempData["Success"] = $"Đã chuyển {key} sang {(value ? "BẬT" : "TẮT")}.";
        return RedirectToAction(string.Equals(returnAction, nameof(Settings), StringComparison.OrdinalIgnoreCase) ? nameof(Settings) : nameof(Dashboard));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> SaveLegalSettings(
        string entityName,
        string taxCode,
        string address,
        string legalRepresentative,
        string supportEmail,
        string privacyEmail,
        string legalEmail,
        string securityEmail,
        string hotline,
        string currentPolicyVersion)
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanEditSettings(role))
            return Forbid();

        if (SettingsSvc == null)
            return RedirectToAction(nameof(Settings), new { tab = "legal" });

        await SettingsSvc.UpsertSettingsAsync(new Dictionary<string, (string, string)>
        {
            [SystemSettingKeys.EntityName] = ((entityName ?? string.Empty).Trim(), "Legal"),
            [SystemSettingKeys.TaxCode] = ((taxCode ?? string.Empty).Trim(), "Legal"),
            [SystemSettingKeys.Address] = ((address ?? string.Empty).Trim(), "Legal"),
            [SystemSettingKeys.LegalRepresentative] = ((legalRepresentative ?? string.Empty).Trim(), "Legal"),
            [SystemSettingKeys.SupportEmail] = ((supportEmail ?? string.Empty).Trim(), "Legal"),
            [SystemSettingKeys.PrivacyEmail] = ((privacyEmail ?? string.Empty).Trim(), "Legal"),
            [SystemSettingKeys.LegalEmail] = ((legalEmail ?? string.Empty).Trim(), "Legal"),
            [SystemSettingKeys.SecurityEmail] = ((securityEmail ?? string.Empty).Trim(), "Legal"),
            [SystemSettingKeys.Hotline] = ((hotline ?? string.Empty).Trim(), "Legal"),
            [SystemSettingKeys.CurrentPolicyVersion] = (string.IsNullOrWhiteSpace(currentPolicyVersion) ? "2026-12-01" : currentPolicyVersion.Trim(), "Legal")
        }, actor.Id);

        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, role!, "SETTINGS.UPDATE_LEGAL", "SystemSettings", "Legal", entityName,
                $"MST={taxCode}, Policy={currentPolicyVersion}, DPO={privacyEmail}", HttpContext);
        }

        TempData["Success"] = "Đã cập nhật Thông tin Pháp nhân & DPO — đồng bộ tự động tới Footer và 3 trang Pháp lý!";
        return RedirectToAction(nameof(Settings), new { tab = "legal" });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> SaveRuleSettings(int loanDepositCoins, int maxDailyMatchmakingPosts)
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanEditSettings(role))
            return Forbid();

        if (SettingsSvc == null)
            return RedirectToAction(nameof(Settings), new { tab = "rules" });

        int safeDeposit = Math.Clamp(loanDepositCoins, 0, 200);
        int safePosts = Math.Clamp(maxDailyMatchmakingPosts, 1, 50);

        await SettingsSvc.UpsertSettingsAsync(new Dictionary<string, (string, string)>
        {
            [SystemSettingKeys.LoanDepositCoins] = (safeDeposit.ToString(), "Rules"),
            [SystemSettingKeys.MaxDailyMatchmakingPosts] = (safePosts.ToString(), "Rules")
        }, actor.Id);

        if (AdminAuditSvc != null)
        {
            await AdminAuditSvc.RecordAsync(
                actor, role!, "SETTINGS.UPDATE_RULES", "SystemSettings", "Rules", "Thông số sân chơi",
                $"LoanDepositCoins={safeDeposit}, MaxDailyPosts={safePosts}", HttpContext);
        }

        TempData["Success"] = "Đã lưu thông số kinh tế & hạn mức sân chơi.";
        return RedirectToAction(nameof(Settings), new { tab = "rules" });
    }
}
