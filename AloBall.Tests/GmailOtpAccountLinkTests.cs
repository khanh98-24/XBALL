using System.Net;
using System.Text.RegularExpressions;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AloBall.Tests;

public class GmailOtpAccountLinkTests
{
    private static async Task<string> GetTokenAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        var match = Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""");
        Assert.True(match.Success, $"Antiforgery token not found at {url}");
        return match.Groups[1].Value;
    }

    private static string ExtractDevOtp(string html)
    {
        var match = Regex.Match(html, @"id=""devOtpCodeVal""[^>]*>(\d{6})<");
        Assert.True(match.Success, "Dev OTP preview not found on OtpLogin page");
        return match.Groups[1].Value;
    }

    [Fact]
    public async Task GmailOtpAccount_LinksToRealPasswordData_ReportsDuplicateOnRegister_AllowsRepeatOtpLogins_AndHasSmartAutofill()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();

        const string testEmail = "smart.gmail.user@gmail.com";
        using var guest = app.Client(null);

        // 1. Tạo tài khoản nhanh lần 1 bằng OTP Gmail
        var reqToken1 = await GetTokenAsync(guest, "/Account/OtpLogin");
        var reqResp1 = await guest.PostAsync("/Account/RequestEmailOtp", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = reqToken1,
            ["email"] = testEmail,
            ["fullName"] = "Nguyễn Văn Gmail"
        }));
        Assert.Equal(HttpStatusCode.Redirect, reqResp1.StatusCode);

        var otpPage1 = WebUtility.HtmlDecode(await guest.GetStringAsync($"/Account/OtpLogin?email={Uri.EscapeDataString(testEmail)}"));
        Assert.Contains("autocomplete=\"one-time-code\"", otpPage1);
        Assert.Contains("inputmode=\"numeric\"", otpPage1);
        Assert.Contains("pattern=\"[0-9]*\"", otpPage1);
        Assert.Contains("ab-smart-otp-slots", otpPage1);
        Assert.Contains("fillSmartOtp", otpPage1);

        var code1 = ExtractDevOtp(otpPage1);
        var verifyToken1 = Regex.Match(otpPage1, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;

        var verifyResp1 = await guest.PostAsync("/Account/VerifyEmailOtp", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = verifyToken1,
            ["email"] = testEmail,
            ["code"] = code1,
            ["fullName"] = "Nguyễn Văn Gmail",
            ["acceptTerms"] = "true"
        }));
        Assert.Equal(HttpStatusCode.Redirect, verifyResp1.StatusCode);

        // Xác nhận tài khoản thật đã được tạo trong AspNetUsers
        string createdUserId = "";
        await app.WithDb(async db =>
        {
            var user = db.Users.SingleOrDefault(u => u.Email == testEmail);
            Assert.NotNull(user);
            createdUserId = user!.Id;
            Assert.True(user.EmailConfirmed);
            Assert.Null(user.PasswordHash);
        });

        // 2. Đăng ký mới lại bằng chính email đó -> phải báo trùng tài khoản rõ ràng
        var regToken = await GetTokenAsync(guest, "/Account/Register");
        var regResp = await guest.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = regToken,
            ["FullName"] = "Người Trùng Email",
            ["Email"] = testEmail,
            ["Password"] = "StrongPass123!",
            ["ConfirmPassword"] = "StrongPass123!",
            ["AcceptTerms"] = "true"
        }));
        Assert.Equal(HttpStatusCode.OK, regResp.StatusCode);
        var regHtml = WebUtility.HtmlDecode(await regResp.Content.ReadAsStringAsync());
        Assert.Contains("Tài khoản đã tồn tại trên Xball", regHtml);
        Assert.Contains(testEmail, regHtml);

        // 3. Gắn mật khẩu thật cho tài khoản Gmail OTP qua /Account/SetPassword -> dùng chung đúng 1 ApplicationUser
        using var authedUserClient = app.Client(createdUserId);
        var profileHtmlBefore = WebUtility.HtmlDecode(await authedUserClient.GetStringAsync("/Account/Profile"));
        Assert.Contains("Thiết lập mật khẩu", profileHtmlBefore);
        Assert.Contains("SetPassword", profileHtmlBefore);

        var setPwToken = Regex.Match(profileHtmlBefore, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;
        var setPwResp = await authedUserClient.PostAsync("/Account/SetPassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = setPwToken,
            ["NewPassword"] = "MyRealPass@2026",
            ["ConfirmNewPassword"] = "MyRealPass@2026"
        }));
        Assert.Equal(HttpStatusCode.Redirect, setPwResp.StatusCode);

        using (var scope = app.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(testEmail);
            Assert.NotNull(user);
            Assert.Equal(createdUserId, user!.Id);
            Assert.True(await userManager.HasPasswordAsync(user));
            Assert.True(await userManager.CheckPasswordAsync(user, "MyRealPass@2026"));
        }

        // 4. Đăng nhập lại bằng OTP Gmail nhiều lần (lần 2 & lần 3) sau khi đã có mật khẩu -> đều thành công, không cần tích điều khoản lại
        for (int attempt = 2; attempt <= 3; attempt++)
        {
            var reqTok = await GetTokenAsync(guest, "/Account/OtpLogin");
            var reqR = await guest.PostAsync("/Account/RequestEmailOtp", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = reqTok,
                ["email"] = testEmail
            }));
            Assert.Equal(HttpStatusCode.Redirect, reqR.StatusCode);

            var otpPage = WebUtility.HtmlDecode(await guest.GetStringAsync($"/Account/OtpLogin?email={Uri.EscapeDataString(testEmail)}"));
            Assert.Contains("otpExistingAccountNotice", otpPage);
            Assert.DoesNotContain("id=\"otpAcceptTerms\"", otpPage);

            var otpCode = ExtractDevOtp(otpPage);
            var verifyTok = Regex.Match(otpPage, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""").Groups[1].Value;

            var verifyR = await guest.PostAsync("/Account/VerifyEmailOtp", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = verifyTok,
                ["email"] = testEmail,
                ["code"] = otpCode
            }));
            Assert.Equal(HttpStatusCode.Redirect, verifyR.StatusCode);
        }

        // 5. Kiểm tra tiêu đề email OTP chuẩn tự điền iPhone (mã 6 số ở đầu tiêu đề)
        var rendered = AloBallEmailTemplateBuilder.BuildEmailOtpLoginEmail(
            recipientEmail: testEmail,
            recipientName: "Nguyễn Văn Gmail",
            otpCode: "654321",
            ttlMinutes: 10,
            baseUrl: "http://localhost:5055");
        Assert.StartsWith("654321", rendered.Subject);
        Assert.Contains("654321", rendered.PlainTextBody);
    }
}
