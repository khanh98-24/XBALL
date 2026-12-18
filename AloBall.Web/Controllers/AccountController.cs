using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using System.ComponentModel.DataAnnotations;
using System.Text;

namespace AloBall.Web.Controllers;

public partial class AccountController : Controller
{
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ApplicationDbContext _db;
    private readonly ITeamAuthorizationService _auth;
    private readonly ISecurityAuditLogger? _audit;
    private readonly IOptions<SecurityOptions>? _securityOptions;
    private readonly ISecurityEmailSender? _emailSender;
    private readonly IPhoneOtpService? _phoneOtp;
    private readonly IPolicyConsentService? _consentService;

    public AccountController(
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager,
        ApplicationDbContext db,
        ITeamAuthorizationService auth,
        ISecurityAuditLogger? audit = null,
        IOptions<SecurityOptions>? securityOptions = null,
        ISecurityEmailSender? emailSender = null,
        IPhoneOtpService? phoneOtp = null,
        IPolicyConsentService? consentService = null)
    {
        _signInManager = signInManager;
        _userManager = userManager;
        _db = db;
        _auth = auth;
        _audit = audit;
        _securityOptions = securityOptions;
        _emailSender = emailSender;
        _phoneOtp = phoneOtp;
        _consentService = consentService;
    }

    [HttpGet]
    public async Task<IActionResult> Login(string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl)) ? returnUrl : null;
        var schemes = await _signInManager.GetExternalAuthenticationSchemesAsync();
        ViewBag.GoogleAuthEnabled = schemes.Any(s => string.Equals(s.Name, "Google", StringComparison.OrdinalIgnoreCase));
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl)) ? returnUrl : null;
        if (!ModelState.IsValid) return View(model);

        var normalizedEmail = model.Email.Trim();

        // Task #8 + No-Code Setting: Kiểm tra cấu hình động bắt buộc xác thực email khi đăng nhập
        var liveSettings = HttpContext?.RequestServices?.GetService<ISystemSettingsService>();
        bool requireConfirmedEmail = liveSettings != null
            ? (await liveSettings.GetEffectiveSettingsAsync()).RequireConfirmedEmailOnLogin
            : (_securityOptions?.Value.RequireConfirmedEmailOnLogin == true);

        var checkUser = await _userManager.FindByEmailAsync(normalizedEmail);
        if (requireConfirmedEmail && checkUser != null && !checkUser.EmailConfirmed)
        {
            ModelState.AddModelError(string.Empty, "Tài khoản chưa xác thực địa chỉ Email. Vui lòng kiểm tra hộp thư hoặc yêu cầu gửi lại liên kết xác thực.");
            return View(model);
        }

        if (checkUser != null && !await _userManager.HasPasswordAsync(checkUser))
        {
            ModelState.AddModelError(string.Empty, "Email này được tạo nhanh bằng mã OTP Gmail và chưa đặt mật khẩu. Hãy đăng nhập bằng mã OTP Gmail, sau đó bạn có thể đặt thêm mật khẩu trong mục Hồ sơ.");
            return View(model);
        }

        var result = await _signInManager.PasswordSignInAsync(
            normalizedEmail,
            model.Password,
            isPersistent: model.RememberMe,
            lockoutOnFailure: true);

        if (result.Succeeded)
        {
            var signedUser = await _userManager.FindByEmailAsync(normalizedEmail);
            _audit?.LogEvent(SecurityEventType.LoginSucceeded, HttpContext, signedUser?.Id ?? normalizedEmail, "User signed in successfully.");
            if (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);
            if (signedUser != null)
            {
                var acctRole = await _auth.GetAccountRoleAsync(signedUser.Id);
                if (acctRole == AdminRoles.Admin) return RedirectToAction("Dashboard", "Admin");

                var userTeamIds = await _db.TeamMembers.AsNoTracking()
                    .Where(m => m.UserId == signedUser.Id)
                    .Select(m => m.TeamId)
                    .Distinct()
                    .Take(2)
                    .ToListAsync();

                if (userTeamIds.Count == 1)
                    return RedirectToAction("Dashboard", "Teams", new { id = userTeamIds[0], tab = "manage" });
                if (userTeamIds.Count > 1)
                    return RedirectToAction("Index", "Teams");
                if (acctRole == AdminRoles.Player)
                    return RedirectToAction("Index", "LoanMarket");
            }
            return RedirectToAction("Index", "Teams");
        }

        if (result.IsLockedOut)
        {
            _audit?.LogEvent(SecurityEventType.AccountLockedOut, HttpContext, normalizedEmail, "Account temporarily locked due to repeated failed login attempts.");
            ModelState.AddModelError(string.Empty, "Tài khoản tạm thời bị khóa 15 phút do đăng nhập sai nhiều lần liên tiếp. Vui lòng thử lại sau.");
            return View(model);
        }

        _audit?.LogEvent(SecurityEventType.LoginFailed, HttpContext, normalizedEmail, "Invalid credentials submitted.");
        ModelState.AddModelError(string.Empty, "Email hoặc mật khẩu không chính xác.");
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await _signInManager.SignOutAsync();
        return RedirectToAction("Index", "Home");
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult AccessDenied(string? returnUrl = null)
    {
        if (User?.Identity?.IsAuthenticated != true)
        {
            var safeReturn = !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
                ? returnUrl
                : null;
            return RedirectToAction(nameof(Login), new { returnUrl = safeReturn });
        }

        Response.StatusCode = StatusCodes.Status403Forbidden;
        var safeUrl = !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? returnUrl
            : null;
        ViewData["ReturnUrl"] = safeUrl;
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> Register(string? returnUrl = null, string? intent = null)
    {
        ViewData["ReturnUrl"] = (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl)) ? returnUrl : null;
        bool isCaptain = string.Equals(intent, "captain", StringComparison.OrdinalIgnoreCase)
            || string.Equals(intent, "create-team", StringComparison.OrdinalIgnoreCase)
            || string.Equals(intent, AdminRoles.TeamLeader, StringComparison.OrdinalIgnoreCase);
        ViewData["Intent"] = isCaptain ? "captain" : "player";
        var schemes = await _signInManager.GetExternalAuthenticationSchemesAsync();
        ViewBag.GoogleAuthEnabled = schemes.Any(s => string.Equals(s.Name, "Google", StringComparison.OrdinalIgnoreCase));
        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> ExternalLogin(string provider, string? returnUrl = null, string? intent = null)
    {
        var schemes = await _signInManager.GetExternalAuthenticationSchemesAsync();
        if (!schemes.Any(s => string.Equals(s.Name, provider, StringComparison.OrdinalIgnoreCase)))
        {
            TempData["Error"] = "Phương thức đăng nhập nhanh này chưa được cấu hình.";
            return RedirectToAction(nameof(Login), new { returnUrl });
        }

        var safeReturn = (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl)) ? returnUrl : null;
        var redirectUrl = Url?.Action(nameof(ExternalLoginCallback), "Account", new { returnUrl = safeReturn, intent });
        var properties = _signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl);
        return Challenge(properties, provider);
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> ExternalLoginCallback(string? returnUrl = null, string? remoteError = null, string? intent = null)
    {
        var safeReturn = (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl)) ? returnUrl : null;
        if (!string.IsNullOrEmpty(remoteError))
        {
            TempData["Error"] = "Đăng nhập Google bị hủy hoặc gặp lỗi từ nhà cung cấp.";
            return RedirectToAction(nameof(Login), new { returnUrl = safeReturn });
        }

        var info = await _signInManager.GetExternalLoginInfoAsync();
        if (info == null)
        {
            TempData["Error"] = "Không thể xác thực thông tin đăng nhập Google. Vui lòng thử lại.";
            return RedirectToAction(nameof(Login), new { returnUrl = safeReturn });
        }

        var signInResult = await _signInManager.ExternalLoginSignInAsync(
            info.LoginProvider, info.ProviderKey, isPersistent: true, bypassTwoFactor: true);
        if (signInResult.Succeeded)
        {
            var existingLinked = await _userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
            _audit?.LogEvent(SecurityEventType.LoginSucceeded, HttpContext, existingLinked?.Id ?? info.ProviderKey, "User signed in via Google OAuth.");
            return !string.IsNullOrEmpty(safeReturn) ? Redirect(safeReturn) : RedirectToAction("Index", "Teams");
        }

        if (signInResult.IsLockedOut)
        {
            TempData["Error"] = "Tài khoản đang tạm khóa do bảo mật. Vui lòng thử lại sau.";
            return RedirectToAction(nameof(Login));
        }

        var email = info.Principal.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value?.Trim();
        var fullName = info.Principal.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(email))
        {
            TempData["Error"] = "Tài khoản Google không cung cấp địa chỉ Email hợp lệ.";
            return RedirectToAction(nameof(Login));
        }

        var user = await _userManager.FindByEmailAsync(email);
        bool isBrandNew = false;
        if (user == null)
        {
            isBrandNew = true;
            user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                FullName = string.IsNullOrWhiteSpace(fullName) ? email.Split('@')[0] : fullName,
                EmailConfirmed = true
            };
            var createResult = await _userManager.CreateAsync(user);
            if (!createResult.Succeeded)
            {
                TempData["Error"] = "Không thể khởi tạo tài khoản từ Google. Vui lòng thử lại.";
                return RedirectToAction(nameof(Login));
            }
            await AssignAccountRoleOnRegistrationAsync(user, intent);
            if (_consentService != null)
            {
                await _consentService.RecordConsentAsync(user.Id, HttpContext);
            }
            _audit?.LogEvent(SecurityEventType.RegistrationCompleted, HttpContext, user.Id, "New user registered via Google OAuth.");
        }

        await _userManager.AddLoginAsync(user, info);
        await _signInManager.SignInAsync(user, isPersistent: true);
        _audit?.LogEvent(SecurityEventType.LoginSucceeded, HttpContext, user.Id, "User signed in via Google OAuth.");

        if (!string.IsNullOrEmpty(safeReturn))
            return Redirect(safeReturn);
        return isBrandNew ? RedirectToAction(nameof(Onboarding)) : RedirectToAction("Index", "Teams");
    }

    // =========================================================================
    // PASSWORDLESS 6-DIGIT EMAIL OTP LOGIN & INSTANT SIGN-UP (10-SECOND FLOW)
    // =========================================================================

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> OtpLogin(string? email = null, string? returnUrl = null, string? intent = null)
    {
        ViewData["ReturnUrl"] = (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl)) ? returnUrl : null;
        ViewData["Intent"] = string.Equals(intent, "player", StringComparison.OrdinalIgnoreCase) ? "player" : "captain";
        var normalized = EmailLoginOtpService.NormalizeEmail(email);
        ViewData["Email"] = normalized ?? email?.Trim();
        bool isExistingAccount = false;
        bool hasPassword = false;
        if (!string.IsNullOrEmpty(normalized))
        {
            var existing = await _userManager.FindByEmailAsync(normalized);
            if (existing != null)
            {
                isExistingAccount = true;
                hasPassword = await _userManager.HasPasswordAsync(existing);
            }
        }
        ViewData["IsExistingAccount"] = isExistingAccount;
        ViewData["HasPassword"] = hasPassword;
        return View();
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> RequestEmailOtp(string email, string? fullName = null, string? returnUrl = null, string? intent = null)
    {
        var safeReturn = (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl)) ? returnUrl : null;
        var cleanIntent = string.Equals(intent, "player", StringComparison.OrdinalIgnoreCase) ? "player" : "captain";

        var otpService = HttpContext?.RequestServices?.GetService<IEmailLoginOtpService>();
        if (otpService == null)
        {
            TempData["Error"] = "Dịch vụ mã OTP Email chưa được kích hoạt.";
            return RedirectToAction(nameof(Login), new { returnUrl = safeReturn });
        }

        var scheme = Request?.Scheme ?? "https";
        var host = Request?.Host.Value;
        var baseUrl = string.IsNullOrWhiteSpace(host) ? "https://xball.vn" : $"{scheme}://{host}";
        var clientIp = HttpContext?.Connection?.RemoteIpAddress?.ToString();

        var result = await otpService.RequestOtpAsync(email, fullName, baseUrl, clientIp, HttpContext?.RequestAborted ?? default);
        if (!result.Success)
        {
            TempData["Error"] = result.Message;
            return RedirectToAction(nameof(OtpLogin), new { email = email?.Trim(), returnUrl = safeReturn, intent = cleanIntent });
        }

        TempData["Success"] = result.Message;
        if (!string.IsNullOrWhiteSpace(result.DevOtpPreview))
        {
            TempData["DevOtpPreview"] = result.DevOtpPreview;
        }
        return RedirectToAction(nameof(OtpLogin), new { email = EmailLoginOtpService.NormalizeEmail(email) ?? email?.Trim(), returnUrl = safeReturn, intent = cleanIntent });
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> VerifyEmailOtp(
        string email,
        string code,
        string? fullName = null,
        bool acceptTerms = false,
        string? returnUrl = null,
        string? intent = null)
    {
        var safeReturn = (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl)) ? returnUrl : null;
        var cleanIntent = string.Equals(intent, "player", StringComparison.OrdinalIgnoreCase) ? "player" : "captain";
        var normalizedEmail = EmailLoginOtpService.NormalizeEmail(email);

        var otpService = HttpContext?.RequestServices?.GetService<IEmailLoginOtpService>();
        if (otpService == null || normalizedEmail == null)
        {
            TempData["Error"] = "Email không hợp lệ hoặc dịch vụ OTP chưa sẵn sàng.";
            return RedirectToAction(nameof(OtpLogin), new { email = email?.Trim(), returnUrl = safeReturn, intent = cleanIntent });
        }

        // Check existing user BEFORE consuming OTP if brand-new user hasn't accepted terms
        var existingUser = await _userManager.FindByEmailAsync(normalizedEmail);
        if (existingUser == null && !acceptTerms)
        {
            TempData["Error"] = "Với tài khoản mới, vui lòng tích đồng ý Điều khoản sử dụng & xác nhận từ đủ 16 tuổi trước khi bấm Xác nhận.";
            return RedirectToAction(nameof(OtpLogin), new { email = normalizedEmail, returnUrl = safeReturn, intent = cleanIntent });
        }

        var verify = await otpService.VerifyOtpAsync(normalizedEmail, code, HttpContext?.RequestAborted ?? default);
        if (!verify.Success || string.IsNullOrEmpty(verify.NormalizedEmail))
        {
            _audit?.LogEvent(SecurityEventType.LoginFailed, HttpContext, normalizedEmail, "Email OTP verification failed.");
            TempData["Error"] = verify.Message;
            return RedirectToAction(nameof(OtpLogin), new { email = normalizedEmail, returnUrl = safeReturn, intent = cleanIntent });
        }

        var user = existingUser ?? await _userManager.FindByEmailAsync(verify.NormalizedEmail);
        bool isBrandNew = false;

        if (user != null)
        {
            if (await _userManager.IsLockedOutAsync(user))
            {
                _audit?.LogEvent(SecurityEventType.AccountLockedOut, HttpContext, user.Id, "Locked-out account attempted Email OTP login.");
                TempData["Error"] = "Tài khoản đang tạm khóa do bảo mật. Vui lòng thử lại sau 15 phút.";
                return RedirectToAction(nameof(Login));
            }

            if (!user.EmailConfirmed)
            {
                user.EmailConfirmed = true;
                await _userManager.UpdateAsync(user);
            }
        }
        else
        {
            isBrandNew = true;
            var resolvedName = !string.IsNullOrWhiteSpace(fullName)
                ? fullName.Trim()
                : (!string.IsNullOrWhiteSpace(verify.RequestedFullName)
                    ? verify.RequestedFullName.Trim()
                    : verify.NormalizedEmail.Split('@')[0]);

            user = new ApplicationUser
            {
                UserName = verify.NormalizedEmail,
                Email = verify.NormalizedEmail,
                FullName = resolvedName[..Math.Min(100, resolvedName.Length)],
                EmailConfirmed = true
            };

            var createResult = await _userManager.CreateAsync(user);
            if (!createResult.Succeeded)
            {
                TempData["Error"] = "Không thể khởi tạo tài khoản nhanh. Vui lòng thử lại.";
                return RedirectToAction(nameof(OtpLogin), new { email = verify.NormalizedEmail, returnUrl = safeReturn, intent = cleanIntent });
            }
            await AssignAccountRoleOnRegistrationAsync(user, cleanIntent);

            if (_consentService != null)
            {
                await _consentService.RecordConsentAsync(user.Id, HttpContext);
            }
            _audit?.LogEvent(SecurityEventType.RegistrationCompleted, HttpContext, user.Id, "New user registered via passwordless Email OTP.");
        }

        await _signInManager.SignInAsync(user, isPersistent: true);
        _audit?.LogEvent(SecurityEventType.LoginSucceeded, HttpContext, user.Id, "User signed in via passwordless Email OTP.");

        TempData["Success"] = isBrandNew
            ? "Chào mừng bạn vào sân Xball! Tài khoản đã được tạo nhanh trong 1 chạm."
            : "Đăng nhập nhanh bằng mã OTP thành công!";

        if (!string.IsNullOrEmpty(safeReturn))
            return Redirect(safeReturn);
        if (cleanIntent == "player")
            return RedirectToAction("Index", "LoanMarket");
        return isBrandNew ? RedirectToAction(nameof(Onboarding)) : RedirectToAction("Index", "Teams");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(SecurityPolicyNames.AuthStrict)]
    public async Task<IActionResult> Register(RegisterViewModel model, string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl)) ? returnUrl : null;
        if (!model.AcceptTerms)
        {
            ModelState.AddModelError(nameof(model.AcceptTerms), "Bạn cần đồng ý Điều khoản sử dụng và Chính sách bảo vệ dữ liệu cá nhân để đăng ký.");
        }
        if (!ModelState.IsValid) return View(model);

        var normalizedEmail = EmailLoginOtpService.NormalizeEmail(model.Email) ?? model.Email.Trim().ToLowerInvariant();
        var existingUser = await _userManager.FindByEmailAsync(normalizedEmail);
        if (existingUser != null)
        {
            bool hasPassword = await _userManager.HasPasswordAsync(existingUser);
            ViewData["DuplicateAccountEmail"] = normalizedEmail;
            ViewData["DuplicateAccountHasPassword"] = hasPassword;
            ModelState.AddModelError(
                nameof(model.Email),
                hasPassword
                    ? $"Email {normalizedEmail} đã được đăng ký tài khoản trên Xball. Vui lòng đăng nhập bằng mật khẩu hoặc mã OTP Gmail."
                    : $"Email {normalizedEmail} đã tồn tại trên Xball (tạo nhanh bằng OTP Gmail). Hãy đăng nhập bằng mã OTP Gmail, rồi vào Hồ sơ để đặt mật khẩu nếu cần.");
            return View(model);
        }

        var liveSettingsSvc = HttpContext?.RequestServices?.GetService<ISystemSettingsService>();
        bool requireEmailConfirm = liveSettingsSvc != null
            ? (await liveSettingsSvc.GetEffectiveSettingsAsync()).RequireConfirmedEmailOnLogin
            : (_securityOptions?.Value.RequireConfirmedEmailOnLogin == true);

        var user = new ApplicationUser
        {
            UserName = normalizedEmail,
            Email = normalizedEmail,
            FullName = model.FullName.Trim(),
            EmailConfirmed = !requireEmailConfirm
        };

        var result = await _userManager.CreateAsync(user, model.Password);
        if (result.Succeeded)
        {
            await AssignAccountRoleOnRegistrationAsync(user, model.AccountType);
            // Task #10: Lưu bằng chứng đồng ý Policy vào bảng UserPolicyConsents (Luật 91/2025/QH15)
            if (_consentService != null)
            {
                await _consentService.RecordConsentAsync(user.Id, HttpContext);
            }
            else
            {
                _db.UserPolicyConsents.Add(new UserPolicyConsent
                {
                    UserId = user.Id,
                    PolicyVersion = _securityOptions?.Value.CurrentPolicyVersion ?? "2026-12-01",
                    ConsentScope = "Terms,Privacy,Disclaimer",
                    AcceptedAtUtc = DateTime.UtcNow,
                    ClientIpHash = PolicyConsentService.HashClientIp(InputSecurityHelper.GetClientIp(HttpContext)),
                    UserAgent = InputSecurityHelper.SanitizeLogValue(HttpContext?.Request?.Headers.UserAgent.ToString(), 250)
                });
                await _db.SaveChangesAsync();
            }

            _audit?.LogEvent(SecurityEventType.RegistrationCompleted, HttpContext, user.Id, "New user registered with explicit legal policy consent.");
            _audit?.LogEvent(SecurityEventType.PolicyConsentRecorded, HttpContext, user.Id, $"Explicit consent persisted for policy v{_securityOptions?.Value.CurrentPolicyVersion ?? "2026-12-01"}.");

            // Task #8: Gửi email xác thực tài khoản nếu chế độ yêu cầu xác thực được bật
            if (requireEmailConfirm)
            {
                var confirmResult = await SendEmailConfirmationInternalAsync(user);
                TempData["Success"] = confirmResult.DevPreviewNote != null
                    ? $"Đăng ký thành công! Vui lòng xác thực email trước khi đăng nhập. [Dev Preview]: {confirmResult.DevPreviewNote}"
                    : "Đăng ký thành công! Vui lòng kiểm tra hộp thư Email để bấm liên kết xác thực tài khoản trước khi đăng nhập.";
                return RedirectToAction(nameof(Login));
            }

            await _signInManager.SignInAsync(user, isPersistent: false);
            if (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl))
                return Redirect(returnUrl);
            return RedirectToAction(nameof(Onboarding));
        }

        foreach (var error in result.Errors)
        {
            ModelState.AddModelError(string.Empty, error.Description);
        }
        return View(model);
    }

    [HttpGet, Authorize]
    public async Task<IActionResult> Onboarding(string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = returnUrl;
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var model = new OnboardingViewModel
        {
            FullName = user.FullName,
            PreferredFoot = user.PreferredFoot ?? "",
            Experience = user.Experience ?? "",
            Region = user.Region ?? "",
            PrimaryPosition = user.PrimaryPosition
        };
        return View(model);
    }

    [HttpPost, Authorize, ValidateAntiForgeryToken]
    public async Task<IActionResult> Onboarding(OnboardingViewModel model, string? returnUrl = null)
    {
        ViewData["ReturnUrl"] = returnUrl;
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (string.IsNullOrWhiteSpace(model.FullName))
            ModelState.AddModelError(nameof(model.FullName), "Vui lòng nhập Họ và tên.");

        if (string.IsNullOrWhiteSpace(model.PreferredFoot))
            ModelState.AddModelError(nameof(model.PreferredFoot), "Vui lòng chọn chân thuận.");

        if (string.IsNullOrWhiteSpace(model.Experience))
            ModelState.AddModelError(nameof(model.Experience), "Vui lòng chọn hoặc nhập kinh nghiệm.");

        if (string.IsNullOrWhiteSpace(model.Region))
            ModelState.AddModelError(nameof(model.Region), "Vui lòng nhập khu vực hoạt động.");

        if (!ModelState.IsValid)
            return View(model);

        user.FullName = model.FullName.Trim();
        user.PreferredFoot = model.PreferredFoot.Trim();
        user.Experience = model.Experience.Trim();
        user.Region = model.Region.Trim();
        user.PrimaryPosition = model.PrimaryPosition?.Trim();
        user.HasCompletedOnboarding = true;
        user.OnboardingCompletedAt = DateTime.UtcNow;

        var updateResult = await _userManager.UpdateAsync(user);
        if (!updateResult.Succeeded)
        {
            foreach (var err in updateResult.Errors)
                ModelState.AddModelError(string.Empty, err.Description);
            return View(model);
        }

        // Đồng bộ hồ sơ sang Player liên kết nếu có
        var linkedPlayers = await _db.Players.Where(p => p.LinkedUserId == user.Id).ToListAsync();
        foreach (var lp in linkedPlayers)
        {
            lp.FullName = user.FullName;
            lp.PreferredFoot = user.PreferredFoot;
            lp.Experience = user.Experience;
            lp.Region = user.Region;
            // Không ghi đè vị trí đội bóng đã được lãnh đội phân công
            if (IsUnassignedPosition(lp.Position) && !string.IsNullOrWhiteSpace(user.PrimaryPosition))
            {
                lp.Position = user.PrimaryPosition.Trim();
            }
        }
        await _db.SaveChangesAsync();

        if (TempData != null) TempData["Success"] = "Chào mừng bạn gia nhập Xball! Hồ sơ cầu thủ đã sẵn sàng.";
        if (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);
        return RedirectToAction("Index", "Teams");
    }

    [HttpGet, Authorize]
    public async Task<IActionResult> Profile(string? userId = null)
    {
        var currentUser = await _userManager.GetUserAsync(User);
        if (currentUser == null) return Challenge();

        ApplicationUser targetUser = currentUser;
        if (!string.IsNullOrEmpty(userId) && userId != currentUser.Id)
        {
            if (!await _auth.IsPlatformAdminAsync(currentUser.Id))
                return Forbid();

            var found = await _userManager.FindByIdAsync(userId);
            if (found == null) return NotFound("Không tìm thấy người dùng.");
            targetUser = found;
        }

        var consents = _consentService != null
            ? await _consentService.GetUserConsentsAsync(targetUser.Id)
            : await _db.UserPolicyConsents.AsNoTracking().Where(c => c.UserId == targetUser.Id).OrderByDescending(c => c.AcceptedAtUtc).ToListAsync();

        var model = new UserProfileViewModel
        {
            UserId = targetUser.Id,
            FullName = targetUser.FullName,
            Email = targetUser.Email ?? "",
            EmailConfirmed = targetUser.EmailConfirmed,
            PreferredFoot = targetUser.PreferredFoot,
            Experience = targetUser.Experience,
            Region = targetUser.Region,
            PrimaryPosition = targetUser.PrimaryPosition,
            PhoneNumber = targetUser.PhoneNumber,
            PhoneNumberConfirmed = targetUser.PhoneNumberConfirmed,
            AvatarUrl = targetUser.AvatarUrl,
            HasCompletedOnboarding = targetUser.HasCompletedOnboarding,
            OnboardingCompletedAt = targetUser.OnboardingCompletedAt,
            IsSelf = (targetUser.Id == currentUser.Id),
            HasPassword = await _userManager.HasPasswordAsync(targetUser),
            PolicyConsents = consents
        };
        return View(model);
    }

    [HttpPost, Authorize, ValidateAntiForgeryToken]
    public async Task<IActionResult> Profile(UserProfileViewModel model)
    {
        var currentUser = await _userManager.GetUserAsync(User);
        if (currentUser == null) return Challenge();

        ApplicationUser targetUser = currentUser;
        if (!string.IsNullOrEmpty(model.UserId) && model.UserId != currentUser.Id)
        {
            if (!await _auth.IsPlatformAdminAsync(currentUser.Id))
                return Forbid();

            var found = await _userManager.FindByIdAsync(model.UserId);
            if (found == null) return NotFound("Không tìm thấy người dùng.");
            targetUser = found;
        }

        if (string.IsNullOrWhiteSpace(model.FullName))
            ModelState.AddModelError(nameof(model.FullName), "Vui lòng nhập Họ và tên.");

        if (!ModelState.IsValid)
        {
            model.Email = targetUser.Email ?? "";
            model.IsSelf = (targetUser.Id == currentUser.Id);
            return View(model);
        }

        targetUser.FullName = model.FullName.Trim();
        targetUser.PreferredFoot = model.PreferredFoot?.Trim();
        targetUser.Experience = model.Experience?.Trim();
        targetUser.Region = model.Region?.Trim();
        targetUser.PrimaryPosition = model.PrimaryPosition?.Trim();
        targetUser.PhoneNumber = model.PhoneNumber?.Trim();

        var result = await _userManager.UpdateAsync(targetUser);
        if (!result.Succeeded)
        {
            foreach (var err in result.Errors)
                ModelState.AddModelError(string.Empty, err.Description);
            model.Email = targetUser.Email ?? "";
            model.IsSelf = (targetUser.Id == currentUser.Id);
            return View(model);
        }

        // Đồng bộ hồ sơ sang Player liên kết nếu có
        var linkedPlayers = await _db.Players.Where(p => p.LinkedUserId == targetUser.Id).ToListAsync();
        foreach (var lp in linkedPlayers)
        {
            lp.FullName = targetUser.FullName;
            if (!string.IsNullOrEmpty(targetUser.PreferredFoot)) lp.PreferredFoot = targetUser.PreferredFoot;
            if (!string.IsNullOrEmpty(targetUser.Experience)) lp.Experience = targetUser.Experience;
            if (!string.IsNullOrEmpty(targetUser.Region)) lp.Region = targetUser.Region;
            // Không ghi đè vị trí đội bóng đã được lãnh đội phân công
            if (IsUnassignedPosition(lp.Position) && !string.IsNullOrWhiteSpace(targetUser.PrimaryPosition))
            {
                lp.Position = targetUser.PrimaryPosition.Trim();
            }
        }
        await _db.SaveChangesAsync();

        if (TempData != null) TempData["Success"] = "Đã lưu cập nhật hồ sơ thành công!";
        return RedirectToAction(nameof(Profile), new { userId = (targetUser.Id == currentUser.Id ? null : targetUser.Id) });
    }

    private async Task AssignAccountRoleOnRegistrationAsync(ApplicationUser user, string? requestedRoleOrIntent)
    {
        bool isTeamLeader = string.Equals(requestedRoleOrIntent, AdminRoles.TeamLeader, StringComparison.OrdinalIgnoreCase)
            || string.Equals(requestedRoleOrIntent, "captain", StringComparison.OrdinalIgnoreCase)
            || string.Equals(requestedRoleOrIntent, "create-team", StringComparison.OrdinalIgnoreCase);

        string targetRole = isTeamLeader ? AdminRoles.TeamLeader : AdminRoles.Player;

        var roleManager = HttpContext?.RequestServices?.GetService<RoleManager<IdentityRole>>();
        if (roleManager != null && !await roleManager.RoleExistsAsync(targetRole))
        {
            await roleManager.CreateAsync(new IdentityRole(targetRole));
        }

        if (!await _userManager.IsInRoleAsync(user, targetRole))
        {
            await _userManager.AddToRoleAsync(user, targetRole);
        }
    }

    private static bool IsUnassignedPosition(string? position)
    {
        if (string.IsNullOrWhiteSpace(position))
            return true;

        var trimmed = position.Trim();
        return string.Equals(trimmed, "Chưa chọn", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Chưa xác định", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "UNASSIGNED", StringComparison.OrdinalIgnoreCase);
    }
}

public class LoginViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập Email")]
    [EmailAddress(ErrorMessage = "Email không hợp lệ")]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập Mật khẩu")]
    [DataType(DataType.Password)]
    public string Password { get; set; } = string.Empty;

    public bool RememberMe { get; set; } = true;
}

public class RegisterViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập Họ và tên")]
    [MaxLength(100)]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập Email")]
    [EmailAddress(ErrorMessage = "Email không hợp lệ")]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập Mật khẩu")]
    [StringLength(100, ErrorMessage = "{0} phải có độ dài ít nhất {2} ký tự.", MinimumLength = 8)]
    [DataType(DataType.Password)]
    public string Password { get; set; } = string.Empty;

    [DataType(DataType.Password)]
    [Compare("Password", ErrorMessage = "Mật khẩu xác nhận không khớp.")]
    public string ConfirmPassword { get; set; } = string.Empty;

    public bool AcceptTerms { get; set; }

    [MaxLength(20)]
    public string? AccountType { get; set; }
}

public class UserProfileViewModel
{
    public string? UserId { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập Họ và tên")]
    [MaxLength(100)]
    public string FullName { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;
    public bool EmailConfirmed { get; set; }

    [MaxLength(20)]
    public string? PreferredFoot { get; set; }

    [MaxLength(50)]
    public string? Experience { get; set; }

    [MaxLength(100)]
    public string? Region { get; set; }

    [MaxLength(50)]
    public string? PrimaryPosition { get; set; }

    [Phone(ErrorMessage = "Số điện thoại không hợp lệ")]
    [MaxLength(20)]
    public string? PhoneNumber { get; set; }
    public bool PhoneNumberConfirmed { get; set; }
    public string? AvatarUrl { get; set; }

    public bool HasCompletedOnboarding { get; set; }
    public DateTime? OnboardingCompletedAt { get; set; }
    public bool IsSelf { get; set; } = true;
    public bool HasPassword { get; set; } = true;
    public List<UserPolicyConsent> PolicyConsents { get; set; } = new();
}

public class OnboardingViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập Họ và tên")]
    [MaxLength(100)]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng chọn chân thuận")]
    [MaxLength(20)]
    public string PreferredFoot { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng chọn hoặc nhập kinh nghiệm")]
    [MaxLength(50)]
    public string Experience { get; set; } = string.Empty;

    [Required(ErrorMessage = "Vui lòng nhập khu vực hoạt động")]
    [MaxLength(100)]
    public string Region { get; set; } = string.Empty;

    [MaxLength(50)]
    public string? PrimaryPosition { get; set; }
}
