using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

public partial class AccountController
{
    // =========================================================================
    // TASK #6: ĐỔI MẬT KHẨU & ĐĂNG XUẤT TOÀN BỘ THIẾT BỊ (UpdateSecurityStamp)
    // =========================================================================

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!ModelState.IsValid)
        {
            TempData["Error"] = ModelState.Values.SelectMany(v => v.Errors).FirstOrDefault()?.ErrorMessage
                ?? "Thông tin đổi mật khẩu không hợp lệ.";
            return RedirectToAction(nameof(Profile));
        }

        var result = await _userManager.ChangePasswordAsync(user, model.CurrentPassword, model.NewPassword);
        if (!result.Succeeded)
        {
            TempData["Error"] = string.Join(" ", result.Errors.Select(e => e.Description));
            return RedirectToAction(nameof(Profile));
        }

        // Vô hiệu hóa toàn bộ cookie đăng nhập trên các thiết bị khác
        await _userManager.UpdateSecurityStampAsync(user);
        await _signInManager.RefreshSignInAsync(user);

        _audit?.LogEvent(SecurityEventType.PasswordChanged, HttpContext, user.Id, "Password changed and SecurityStamp rotated to invalidate other sessions.");
        TempData["Success"] = "Đã đổi mật khẩu thành công và vô hiệu hóa phiên đăng nhập trên các thiết bị khác!";
        return RedirectToAction(nameof(Profile));
    }

    // Đặt mật khẩu lần đầu cho tài khoản tạo nhanh bằng Gmail OTP / Google
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> SetPassword(SetPasswordViewModel model)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (await _userManager.HasPasswordAsync(user))
        {
            TempData["Error"] = "Tài khoản này đã có mật khẩu. Vui lòng dùng mục Đổi mật khẩu.";
            return RedirectToAction(nameof(Profile));
        }

        if (!ModelState.IsValid)
        {
            TempData["Error"] = ModelState.Values.SelectMany(v => v.Errors).FirstOrDefault()?.ErrorMessage
                ?? "Mật khẩu thiết lập không hợp lệ.";
            return RedirectToAction(nameof(Profile));
        }

        var result = await _userManager.AddPasswordAsync(user, model.NewPassword);
        if (!result.Succeeded)
        {
            TempData["Error"] = string.Join(" ", result.Errors.Select(e => e.Description));
            return RedirectToAction(nameof(Profile));
        }

        await _userManager.UpdateSecurityStampAsync(user);
        await _signInManager.RefreshSignInAsync(user);

        _audit?.LogEvent(SecurityEventType.PasswordChanged, HttpContext, user.Id, "Password attached to Gmail OTP / external account.");
        TempData["Success"] = "Đã thiết lập mật khẩu thành công! Từ giờ bạn có thể đăng nhập bằng cả mật khẩu lẫn mã OTP Gmail.";
        return RedirectToAction(nameof(Profile));
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> SignOutAllDevices()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        await _userManager.UpdateSecurityStampAsync(user);
        await _signInManager.SignOutAsync();

        _audit?.LogEvent(SecurityEventType.PasswordChanged, HttpContext, user.Id, "User triggered SignOutAllDevices via SecurityStamp rotation.");
        TempData["Success"] = "Đã đăng xuất khỏi toàn bộ thiết bị. Vui lòng đăng nhập lại.";
        return RedirectToAction(nameof(Login));
    }

    // =========================================================================
    // TASK #7: QUYỀN CHỦ THỂ DỮ LIỆU THEO LUẬT 91/2025/QH15 (XUẤT JSON & XÓA/KHỬ NHẬN DẠNG)
    // =========================================================================

    [HttpGet]
    [Authorize]
    [EnableRateLimiting(SecurityPolicyNames.SensitiveWrite)]
    public async Task<IActionResult> ExportPersonalData()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var memberships = await _db.TeamMembers
            .AsNoTracking()
            .Include(m => m.Team)
            .Where(m => m.UserId == user.Id)
            .Select(m => new
            {
                teamId = m.TeamId,
                teamName = m.Team.Name,
                role = m.Role.ToString(),
                joinedAtUtc = m.JoinedAt
            })
            .ToListAsync();

        var players = await _db.Players
            .AsNoTracking()
            .Where(p => p.LinkedUserId == user.Id)
            .Select(p => new
            {
                playerId = p.Id,
                teamId = p.TeamId,
                fullName = p.FullName,
                kitNumber = p.KitNumber,
                position = p.Position,
                preferredFoot = p.PreferredFoot,
                experience = p.Experience,
                region = p.Region,
                playStyles = p.PlayStyles,
                isPublicProfile = p.IsPublicProfile,
                publicPhoto = p.PublicPhoto
            })
            .ToListAsync();

        var consents = await _db.UserPolicyConsents
            .AsNoTracking()
            .Where(c => c.UserId == user.Id)
            .OrderByDescending(c => c.AcceptedAtUtc)
            .Select(c => new
            {
                c.PolicyVersion,
                c.ConsentScope,
                c.AcceptedAtUtc,
                c.ClientIpHash
            })
            .ToListAsync();

        var reportsSubmitted = await _db.ContentViolationReports
            .AsNoTracking()
            .Where(r => r.ReporterUserId == user.Id)
            .Select(r => new
            {
                r.Id,
                r.TargetType,
                r.TargetId,
                r.ReasonCategory,
                status = r.Status.ToString(),
                r.CreatedAtUtc
            })
            .ToListAsync();

        var payload = new
        {
            exportedAtUtc = DateTime.UtcNow,
            legalBasis = "Luật Bảo vệ dữ liệu cá nhân số 91/2025/QH15 & Nghị định 13/2023/NĐ-CP",
            account = new
            {
                user.Id,
                user.FullName,
                user.Email,
                user.EmailConfirmed,
                user.PhoneNumber,
                user.PhoneNumberConfirmed,
                user.PreferredFoot,
                user.PrimaryPosition,
                user.Experience,
                user.Region,
                user.PlayStyles,
                user.HasCompletedOnboarding,
                user.OnboardingCompletedAt,
                hasAvatar = !string.IsNullOrEmpty(user.AvatarUrl),
                user.CreatedAt
            },
            teamMemberships = memberships,
            linkedPlayers = players,
            policyConsents = consents,
            contentReportsSubmitted = reportsSubmitted
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        Response.Headers["Cache-Control"] = "no-store, private";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        var fileName = $"AloBall_PersonalData_{DateTime.UtcNow:yyyyMMddHHmmss}.json";

        _audit?.LogEvent(SecurityEventType.PolicyConsentRecorded, HttpContext, user.Id, "User exported personal data JSON bundle (PDP Law 91/2025/QH15).");
        return File(Encoding.UTF8.GetBytes(json), "application/json; charset=utf-8", fileName);
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> DeleteAccount(string? confirmPassword)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        bool hasPassword = await _userManager.HasPasswordAsync(user);
        if (hasPassword && (string.IsNullOrEmpty(confirmPassword) || !await _userManager.CheckPasswordAsync(user, confirmPassword)))
        {
            TempData["Error"] = "Mật khẩu xác nhận không chính xác. Không thể xóa tài khoản.";
            return RedirectToAction(nameof(Profile));
        }

        // Khử nhận dạng (De-identification / Anonymization) theo Luật 91/2025/QH15 mà không làm gãy lịch sử tỉ số của CLB
        string anonToken = Guid.NewGuid().ToString("N")[..12];
        string anonEmail = $"deleted-{anonToken}@anonymized.aloball.local";

        user.FullName = "Người dùng đã xóa";
        user.Email = anonEmail;
        user.NormalizedEmail = anonEmail.ToUpperInvariant();
        user.UserName = anonEmail;
        user.NormalizedUserName = anonEmail.ToUpperInvariant();
        user.PhoneNumber = null;
        user.PhoneNumberConfirmed = false;
        user.EmailConfirmed = false;
        user.AvatarUrl = null;
        user.Region = null;
        user.PreferredFoot = null;
        user.Experience = null;
        user.PrimaryPosition = null;
        user.PlayStyles = null;
        user.PasswordHash = null;
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.MaxValue;

        var linkedPlayers = await _db.Players.Where(p => p.LinkedUserId == user.Id).ToListAsync();
        foreach (var p in linkedPlayers)
        {
            p.LinkedUserId = null;
            p.IsClaimed = false;
            p.IsPublicProfile = false;
            p.PublicPhoto = false;
            p.PhotoUrl = null;
        }

        var pendingOtps = await _db.PhoneOtpChallenges.Where(c => c.UserId == user.Id).ToListAsync();
        _db.PhoneOtpChallenges.RemoveRange(pendingOtps);

        await _userManager.UpdateSecurityStampAsync(user);
        await _userManager.UpdateAsync(user);
        await _db.SaveChangesAsync();

        _audit?.LogEvent(SecurityEventType.PolicyConsentRecorded, HttpContext, user.Id, "User completed self-service account erasure & de-identification (PDP Law 91/2025/QH15).");
        await _signInManager.SignOutAsync();

        TempData["Success"] = "Tài khoản và dữ liệu cá nhân định danh của bạn đã được xóa/khử nhận dạng thành công.";
        return RedirectToAction("Index", "Home");
    }

    // =========================================================================
    // TASK #8: XÁC THỰC EMAIL & QUÊN / ĐẶT LẠI MẬT KHẨU AN TOÀN
    // =========================================================================

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> ConfirmEmail(string? userId, string? code)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(code))
        {
            TempData["Error"] = "Liên kết xác thực email không hợp lệ.";
            return RedirectToAction(nameof(Login));
        }

        var user = await _userManager.FindByIdAsync(userId);
        if (user == null)
        {
            TempData["Error"] = "Không thể xác thực tài khoản từ liên kết này.";
            return RedirectToAction(nameof(Login));
        }

        try
        {
            var decodedToken = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
            var result = await _userManager.ConfirmEmailAsync(user, decodedToken);
            if (result.Succeeded)
            {
                TempData["Success"] = "Xác thực địa chỉ Email thành công! Bạn có thể đăng nhập ngay.";
                return RedirectToAction(nameof(Login));
            }
        }
        catch
        {
            // Malformed Base64Url token
        }

        TempData["Error"] = "Liên kết xác thực đã hết hạn hoặc không hợp lệ.";
        return RedirectToAction(nameof(Login));
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> ResendConfirmationEmail()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (user.EmailConfirmed)
        {
            TempData["Success"] = "Email của bạn đã được xác thực trước đó.";
            return RedirectToAction(nameof(Profile));
        }

        var sent = await SendEmailConfirmationInternalAsync(user);
        TempData["Success"] = sent.DevPreviewNote != null
            ? $"Đã tạo liên kết xác thực Email. [Dev Preview]: {sent.DevPreviewNote}"
            : "Đã gửi lại email xác thực tới hộp thư của bạn.";
        return RedirectToAction(nameof(Profile));
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult ForgotPassword()
    {
        return View(new ForgotPasswordViewModel());
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model)
    {
        if (!ModelState.IsValid) return View(model);

        var normalizedEmail = model.Email.Trim();
        var user = await _userManager.FindByEmailAsync(normalizedEmail);

        string? devPreview = null;
        if (user != null && user.LockoutEnd != DateTimeOffset.MaxValue)
        {
            var token = await _userManager.GeneratePasswordResetTokenAsync(user);
            var encodedCode = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
            var resetUrl = Url?.Action(
                nameof(ResetPassword),
                "Account",
                new { email = normalizedEmail, code = encodedCode },
                protocol: Request?.Scheme ?? "https") ?? $"/Account/ResetPassword?email={Uri.EscapeDataString(normalizedEmail)}&code={encodedCode}";

            if (_emailSender != null)
            {
                var baseUrl = ResolvePublicBaseUrl();
                var brand = await ResolveEmailBrandContextAsync();
                var rendered = AloBallEmailTemplateBuilder.BuildPasswordResetEmail(
                    normalizedEmail,
                    user.FullName,
                    resetUrl,
                    baseUrl,
                    brand);
                var sendRes = await _emailSender.SendEmailAsync(
                    normalizedEmail,
                    rendered.Subject,
                    rendered.HtmlBody,
                    rendered.PlainTextBody);
                devPreview = sendRes.DevPreviewNote;
            }
        }

        // SECURITY (Anti Email Enumeration): Luôn trả thông báo giống nhau bất kể email có tồn tại hay không
        TempData["Success"] = devPreview != null
            ? $"Nếu địa chỉ email tồn tại trong hệ thống, liên kết đặt lại mật khẩu đã được gửi. [Dev Preview]: {devPreview}"
            : "Nếu địa chỉ email tồn tại trong hệ thống, chúng tôi đã gửi hướng dẫn đặt lại mật khẩu tới hộp thư của bạn.";

        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult ResetPassword(string? email, string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            TempData["Error"] = "Liên kết đặt lại mật khẩu không hợp lệ.";
            return RedirectToAction(nameof(Login));
        }

        return View(new ResetPasswordViewModel { Email = email ?? string.Empty, Code = code });
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> ResetPassword(ResetPasswordViewModel model)
    {
        if (!ModelState.IsValid) return View(model);

        var user = await _userManager.FindByEmailAsync(model.Email.Trim());
        if (user == null || user.LockoutEnd == DateTimeOffset.MaxValue)
        {
            // Chống lộ danh sách email
            TempData["Success"] = "Nếu thông tin hợp lệ, mật khẩu của bạn đã được cập nhật.";
            return RedirectToAction(nameof(Login));
        }

        try
        {
            var decodedToken = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(model.Code));
            var result = await _userManager.ResetPasswordAsync(user, decodedToken, model.NewPassword);
            if (result.Succeeded)
            {
                await _userManager.UpdateSecurityStampAsync(user);
                _audit?.LogEvent(SecurityEventType.PasswordChanged, HttpContext, user.Id, "Password reset completed via verified token.");
                TempData["Success"] = "Đã đặt lại mật khẩu thành công! Vui lòng đăng nhập bằng mật khẩu mới.";
                return RedirectToAction(nameof(Login));
            }

            foreach (var err in result.Errors)
                ModelState.AddModelError(string.Empty, err.Description);
        }
        catch
        {
            ModelState.AddModelError(string.Empty, "Mã đặt lại mật khẩu không hợp lệ hoặc đã hết hạn.");
        }

        return View(model);
    }

    // =========================================================================
    // TASK #9: XÁC THỰC SỐ ĐIỆN THOẠI VIỆT NAM QUA OTP/ZNS (NĐ 147/2024/NĐ-CP)
    // =========================================================================

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> RequestPhoneOtp(string phoneNumber)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (_phoneOtp == null)
        {
            TempData["Error"] = "Dịch vụ xác thực OTP hiện chưa được kích hoạt.";
            return RedirectToAction(nameof(Profile));
        }

        var result = await _phoneOtp.RequestOtpAsync(user.Id, phoneNumber);
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction(nameof(Profile));
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> VerifyPhoneOtp(string phoneNumber, string otpCode)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (_phoneOtp == null)
        {
            TempData["Error"] = "Dịch vụ xác thực OTP hiện chưa được kích hoạt.";
            return RedirectToAction(nameof(Profile));
        }

        var result = await _phoneOtp.VerifyOtpAsync(user.Id, phoneNumber, otpCode);
        if (result.Success)
        {
            _audit?.LogEvent(SecurityEventType.PolicyConsentRecorded, HttpContext, user.Id, "Vietnam mobile phone verified via OTP (Decree 147/2024/ND-CP).");
        }
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction(nameof(Profile));
    }

    private async Task<EmailSendResult> SendEmailConfirmationInternalAsync(ApplicationUser user)
    {
        var token = await _userManager.GenerateEmailConfirmationTokenAsync(user);
        var encoded = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        var confirmUrl = Url?.Action(
            nameof(ConfirmEmail),
            "Account",
            new { userId = user.Id, code = encoded },
            protocol: Request?.Scheme ?? "https") ?? $"/Account/ConfirmEmail?userId={Uri.EscapeDataString(user.Id)}&code={encoded}";

        if (_emailSender == null || string.IsNullOrWhiteSpace(user.Email))
        {
            return new EmailSendResult(false, "None", confirmUrl);
        }

        var baseUrl = ResolvePublicBaseUrl();
        var brand = await ResolveEmailBrandContextAsync();
        var rendered = AloBallEmailTemplateBuilder.BuildEmailConfirmationEmail(
            user.Email,
            user.FullName,
            confirmUrl,
            baseUrl,
            brand);

        return await _emailSender.SendEmailAsync(
            user.Email,
            rendered.Subject,
            rendered.HtmlBody,
            rendered.PlainTextBody);
    }

    private string ResolvePublicBaseUrl()
    {
        if (Request != null && Request.Host.HasValue)
        {
            var scheme = string.IsNullOrWhiteSpace(Request.Scheme) ? "https" : Request.Scheme;
            return $"{scheme}://{Request.Host.Value}";
        }
        return "https://xball.vn";
    }

    private async Task<AloBallEmailBrandContext> ResolveEmailBrandContextAsync()
    {
        var settingsSvc = HttpContext?.RequestServices?.GetService<ISystemSettingsService>();
        if (settingsSvc == null) return new AloBallEmailBrandContext();
        var effective = await settingsSvc.GetEffectiveSettingsAsync();
        return AloBallEmailTemplateBuilder.FromEffectiveSettings(effective);
    }
}

public class ChangePasswordViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập mật khẩu hiện tại")]
    [DataType(DataType.Password)]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập mật khẩu mới")]
    [StringLength(100, ErrorMessage = "Mật khẩu mới phải từ {2} ký tự trở lên.", MinimumLength = 8)]
    [DataType(DataType.Password)]
    public string NewPassword { get; set; } = string.Empty;

    [DataType(DataType.Password)]
    [Compare("NewPassword", ErrorMessage = "Mật khẩu xác nhận không khớp.")]
    public string ConfirmNewPassword { get; set; } = string.Empty;
}

public class ForgotPasswordViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập Email tài khoản")]
    [EmailAddress(ErrorMessage = "Địa chỉ Email không hợp lệ")]
    public string Email { get; set; } = string.Empty;
}

public class ResetPasswordViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập Email")]
    [EmailAddress(ErrorMessage = "Email không hợp lệ")]
    public string Email { get; set; } = string.Empty;

    [Required]
    public string Code { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập mật khẩu mới")]
    [StringLength(100, ErrorMessage = "Mật khẩu mới phải từ {2} ký tự trở lên.", MinimumLength = 8)]
    [DataType(DataType.Password)]
    public string NewPassword { get; set; } = string.Empty;

    [DataType(DataType.Password)]
    [Compare("NewPassword", ErrorMessage = "Mật khẩu xác nhận không khớp.")]
    public string ConfirmNewPassword { get; set; } = string.Empty;
}

public class SetPasswordViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập mật khẩu mới")]
    [StringLength(100, ErrorMessage = "Mật khẩu mới phải từ {2} ký tự trở lên.", MinimumLength = 8)]
    [DataType(DataType.Password)]
    public string NewPassword { get; set; } = string.Empty;

    [DataType(DataType.Password)]
    [Compare("NewPassword", ErrorMessage = "Mật khẩu xác nhận không khớp.")]
    public string ConfirmNewPassword { get; set; } = string.Empty;
}
