using System.Text;
using System.Text.RegularExpressions;

namespace AloBall.Web.Security;

public sealed record AloBallEmailMetaRow(string Label, string Value);

public sealed record AloBallEmailBrandContext(
    string EntityName = "Xball Việt Nam",
    string SupportEmail = "support@xball.vn",
    string PrivacyEmail = "privacy@xball.vn",
    string Hotline = "");

public sealed record AloBallEmailTemplateModel(
    string Subject,
    string Preheader,
    string CategoryBadge,
    string Heading,
    string? RecipientName,
    IReadOnlyList<string> Paragraphs,
    string BaseUrl,
    string? PrimaryActionLabel = null,
    string? PrimaryActionUrl = null,
    IReadOnlyList<AloBallEmailMetaRow>? MetaRows = null,
    string? SecurityNote = null,
    AloBallEmailBrandContext? Brand = null,
    string? HighlightCode = null);

public sealed record RenderedEmail(string Subject, string HtmlBody, string PlainTextBody);

/// <summary>
/// Centralized, reusable transactional email template builder for Xball.
/// Uses table-based inline-CSS layout for maximum compatibility across Gmail, Apple Mail, and Outlook
/// (both Light and Dark modes), embedding the official Xball shield logo cleanly.
/// </summary>
public static partial class AloBallEmailTemplateBuilder
{
    public const string BrandLogoCid = "aloball-logo";
    public const string BrandLogoRelativePath = "/media/brand/aloball-email-logo.png";

    public static AloBallEmailBrandContext FromEffectiveSettings(EffectiveSystemSettings? settings)
    {
        if (settings == null) return new AloBallEmailBrandContext();
        return new AloBallEmailBrandContext(
            EntityName: SanitizePublicBrandLabel(settings.EntityName, "Xball Việt Nam"),
            SupportEmail: string.IsNullOrWhiteSpace(settings.SupportEmail) ? "support@xball.vn" : settings.SupportEmail.Trim(),
            PrivacyEmail: string.IsNullOrWhiteSpace(settings.PrivacyEmail) ? "privacy@xball.vn" : settings.PrivacyEmail.Trim(),
            Hotline: SanitizePublicHotline(settings.Hotline));
    }

    public static RenderedEmail BuildPasswordResetEmail(
        string recipientEmail,
        string? recipientName,
        string resetUrl,
        string baseUrl,
        AloBallEmailBrandContext? brand = null)
    {
        var model = new AloBallEmailTemplateModel(
            Subject: "[Xball] Yêu cầu đặt lại mật khẩu tài khoản",
            Preheader: "Nhấn vào liên kết bảo mật bên trong để tạo mật khẩu mới cho tài khoản Xball của bạn.",
            CategoryBadge: "BẢO MẬT TÀI KHOẢN",
            Heading: "Đặt lại mật khẩu tài khoản",
            RecipientName: recipientName,
            Paragraphs:
            [
                "Chúng tôi vừa nhận được yêu cầu đặt lại mật khẩu cho tài khoản Xball của bạn.",
                "Vui lòng nhấn vào nút bên dưới để thiết lập mật khẩu mới. Sau khi đổi mật khẩu thành công, các phiên đăng nhập cũ trên thiết bị khác sẽ tự động được bảo vệ."
            ],
            BaseUrl: baseUrl,
            PrimaryActionLabel: "Đặt lại mật khẩu ngay",
            PrimaryActionUrl: resetUrl,
            MetaRows:
            [
                new("Tài khoản áp dụng", recipientEmail),
                new("Thời gian gửi", $"{DateTime.UtcNow.AddHours(7):HH:mm · dd/MM/yyyy} (GMT+7)"),
                new("Trạng thái bảo mật", "Liên kết dùng 1 lần · Tự động hết hạn")
            ],
            SecurityNote: "Nếu bạn không gửi yêu cầu này, hãy yên tâm bỏ qua email — mật khẩu hiện tại của bạn vẫn an toàn và chưa có thay đổi nào được thực hiện.",
            Brand: brand);

        return Build(model);
    }

    public static RenderedEmail BuildEmailConfirmationEmail(
        string recipientEmail,
        string? recipientName,
        string confirmUrl,
        string baseUrl,
        AloBallEmailBrandContext? brand = null)
    {
        var model = new AloBallEmailTemplateModel(
            Subject: "[Xball] Xác thực địa chỉ Email tài khoản của bạn",
            Preheader: "Hoàn tất xác thực Email để kích hoạt đầy đủ tính năng câu lạc bộ, cáp kèo và bảo mật tài khoản trên Xball.",
            CategoryBadge: "XÁC THỰC EMAIL",
            Heading: "Chào mừng bạn gia nhập Xball",
            RecipientName: recipientName,
            Paragraphs:
            [
                "Cảm ơn bạn đã đăng ký tài khoản tại Xball — nền tảng kết nối đội bóng, điểm danh, chia quỹ VietQR và cáp kèo sân cỏ phong trào.",
                "Chỉ còn một bước cuối cùng: nhấn vào nút bên dưới để xác nhận đây là địa chỉ email chính chủ của bạn."
            ],
            BaseUrl: baseUrl,
            PrimaryActionLabel: "Xác thực Email ngay",
            PrimaryActionUrl: confirmUrl,
            MetaRows:
            [
                new("Email đăng ký", recipientEmail),
                new("Nền tảng", "Xball · The Football Clubhouse")
            ],
            SecurityNote: "Nếu bạn không tạo tài khoản này, vui lòng bỏ qua email này. Tài khoản sẽ không được kích hoạt nếu chưa xác thực.",
            Brand: brand);

        return Build(model);
    }

    public static RenderedEmail BuildEmailOtpLoginEmail(
        string recipientEmail,
        string? recipientName,
        string otpCode,
        int ttlMinutes,
        string baseUrl,
        AloBallEmailBrandContext? brand = null)
    {
        var model = new AloBallEmailTemplateModel(
            Subject: $"{otpCode} là mã xác nhận đăng nhập Xball",
            Preheader: $"Mã xác nhận Xball của bạn là: {otpCode} (hiệu lực {ttlMinutes} phút). Dùng để tự điền nhanh trên điện thoại.",
            CategoryBadge: "ĐĂNG NHẬP 10 GIÂY",
            Heading: "Mã xác thực đăng nhập Xball",
            RecipientName: recipientName,
            Paragraphs:
            [
                $"Mã xác nhận Xball của bạn là: {otpCode}",
                "Nhập hoặc chọn tự điền mã 6 chữ số bên dưới trên màn hình Xball để đăng nhập ngay (hỗ trợ đăng nhập lại nhiều lần và liên kết trực tiếp với tài khoản của bạn)."
            ],
            BaseUrl: baseUrl,
            MetaRows:
            [
                new("Email áp dụng", recipientEmail),
                new("Thời hạn mã", $"{ttlMinutes} phút · Dùng 1 lần"),
                new("Thời gian gửi", $"{DateTime.UtcNow.AddHours(7):HH:mm · dd/MM/yyyy} (GMT+7)")
            ],
            SecurityNote: "Tuyệt đối không chia sẻ mã OTP này với bất kỳ ai. Nếu bạn không yêu cầu đăng nhập Xball, hãy bỏ qua email này.",
            Brand: brand,
            HighlightCode: otpCode);

        return Build(model);
    }

    /// <summary>
    /// Universal reusable email template ("mail thông dụng") for Xball announcements,
    /// booking confirmations, referee dispatch, team invitations, and general communications.
    /// </summary>
    public static RenderedEmail BuildGeneralEmail(
        string subject,
        string heading,
        string? recipientName,
        IReadOnlyList<string> paragraphs,
        string baseUrl,
        string categoryBadge = "THÔNG BÁO XBALL",
        string? ctaLabel = null,
        string? ctaUrl = null,
        IReadOnlyList<AloBallEmailMetaRow>? metaRows = null,
        string? note = null,
        AloBallEmailBrandContext? brand = null,
        string? preheader = null)
    {
        var model = new AloBallEmailTemplateModel(
            Subject: subject,
            Preheader: string.IsNullOrWhiteSpace(preheader)
                ? (paragraphs.FirstOrDefault() ?? heading)
                : preheader,
            CategoryBadge: string.IsNullOrWhiteSpace(categoryBadge) ? "THÔNG BÁO XBALL" : categoryBadge.Trim(),
            Heading: heading,
            RecipientName: recipientName,
            Paragraphs: paragraphs,
            BaseUrl: baseUrl,
            PrimaryActionLabel: ctaLabel,
            PrimaryActionUrl: ctaUrl,
            MetaRows: metaRows,
            SecurityNote: note,
            Brand: brand);

        return Build(model);
    }

    public static RenderedEmail Build(AloBallEmailTemplateModel model)
    {
        var safeBaseUrl = NormalizeBaseUrl(model.BaseUrl);
        var logoUrl = $"{safeBaseUrl}{BrandLogoRelativePath}";
        var brand = model.Brand ?? new AloBallEmailBrandContext();
        var displayGreetingName = string.IsNullOrWhiteSpace(model.RecipientName)
            ? "bạn"
            : model.RecipientName.Trim();

        var html = BuildHtml(model, safeBaseUrl, logoUrl, displayGreetingName, brand);
        var plain = BuildPlainText(model, safeBaseUrl, displayGreetingName, brand);

        return new RenderedEmail(model.Subject, html, plain);
    }

    private static string BuildHtml(
        AloBallEmailTemplateModel model,
        string baseUrl,
        string logoUrl,
        string greetingName,
        AloBallEmailBrandContext brand)
    {
        static string E(string? s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;")
                .Replace("'", "&#39;");
        }

        var sb = new StringBuilder(4096);
        sb.Append("""
<!DOCTYPE html>
<html lang="vi">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <meta name="color-scheme" content="light" />
  <meta name="supported-color-schemes" content="light" />
""");
        sb.Append($"  <title>{E(model.Subject)}</title>\n</head>\n");
        sb.Append("""
<body style="margin:0;padding:0;background-color:#EEF3F1;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,'Helvetica Neue',Arial,sans-serif;-webkit-font-smoothing:antialiased;color:#1E293B;">
""");
        // Hidden inbox preheader snippet
        sb.Append($"  <div style=\"display:none;font-size:1px;line-height:1px;max-height:0;max-width:0;opacity:0;overflow:hidden;mso-hide:all;\">{E(model.Preheader)}&nbsp;&#847;&nbsp;&#847;&nbsp;&#847;</div>\n");

        sb.Append("""
  <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" style="background-color:#EEF3F1;width:100%;">
    <tr>
      <td align="center" style="padding:32px 16px;">
        <table role="presentation" width="600" cellspacing="0" cellpadding="0" border="0" style="width:100%;max-width:600px;background-color:#FFFFFF;border-radius:16px;overflow:hidden;border:1px solid #D9E5E0;box-shadow:0 8px 24px rgba(6,78,59,0.08);">
          <!-- Top Emerald Brand Accent Bar -->
          <tr>
            <td style="height:4px;background-color:#10B981;font-size:0;line-height:0;">&nbsp;</td>
          </tr>
          <!-- Official Xball Header -->
          <tr>
            <td style="background-color:#063B2C;padding:22px 32px;">
              <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0">
                <tr>
                  <td valign="middle" style="width:54px;">
""");
        sb.Append($"                    <a href=\"{E(baseUrl)}\" style=\"text-decoration:none;display:inline-block;\"><img src=\"{E(logoUrl)}\" width=\"44\" height=\"44\" alt=\"AloBall\" style=\"display:block;width:44px;height:44px;border-radius:11px;border:0;outline:none;\" /></a>\n");
        sb.Append("""
                  </td>
                  <td valign="middle" style="padding-left:6px;">
                    <div style="font-size:20px;font-weight:800;letter-spacing:0.06em;color:#FFFFFF;line-height:1.1;">X<span style="color:#6EE7B7;">BALL</span><span style="font-size:11px;vertical-align:super;color:#A7F3D0;">®</span></div>
                    <div style="font-size:10px;font-weight:600;letter-spacing:0.16em;color:#A7F3D0;text-transform:uppercase;margin-top:3px;">THE FOOTBALL CLUBHOUSE</div>
                  </td>
                  <td valign="middle" align="right">
""");
        sb.Append($"                    <span style=\"display:inline-block;padding:5px 11px;background-color:rgba(16,185,129,0.18);border:1px solid rgba(110,231,183,0.35);border-radius:999px;font-size:10px;font-weight:700;letter-spacing:0.08em;color:#D1FAE5;text-transform:uppercase;\">{E(model.CategoryBadge)}</span>\n");
        sb.Append("""
                  </td>
                </tr>
              </table>
            </td>
          </tr>

          <!-- Main Body -->
          <tr>
            <td style="padding:32px 32px 24px 32px;">
""");
        sb.Append($"              <h1 style=\"margin:0 0 18px 0;font-size:22px;font-weight:800;line-height:1.3;color:#0F172A;\">{E(model.Heading)}</h1>\n");
        sb.Append($"              <p style=\"margin:0 0 14px 0;font-size:15px;line-height:1.65;color:#1E293B;\">Xin chào <strong>{E(greetingName)}</strong>,</p>\n");

        foreach (var paragraph in model.Paragraphs)
        {
            if (string.IsNullOrWhiteSpace(paragraph)) continue;
            sb.Append($"              <p style=\"margin:0 0 14px 0;font-size:15px;line-height:1.65;color:#334155;\">{E(paragraph)}</p>\n");
        }

        // High-visibility OTP / Verification Code Card
        if (!string.IsNullOrWhiteSpace(model.HighlightCode))
        {
            sb.Append($"""
              <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" style="margin:20px 0;background-color:#063B2C;border:1px solid #10B981;border-radius:14px;">
                <tr>
                  <td align="center" style="padding:22px 16px;">
                    <div style="font-size:11px;font-weight:700;letter-spacing:0.16em;color:#A7F3D0;text-transform:uppercase;margin-bottom:8px;">MÃ XÁC THỰC 6 CHỮ SỐ</div>
                    <div style="font-family:'SFMono-Regular',Consolas,'Liberation Mono',Menlo,monospace;font-size:36px;font-weight:800;letter-spacing:0.28em;color:#FFFFFF;line-height:1.2;">{E(model.HighlightCode)}</div>
                  </td>
                </tr>
              </table>
""");
        }

        // Structured Metadata Box
        if (model.MetaRows is { Count: > 0 })
        {
            sb.Append("""
              <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" style="margin:20px 0;background-color:#F8FAFC;border:1px solid #E2E8F0;border-radius:12px;">
                <tr>
                  <td style="padding:14px 18px;">
                    <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0">
""");
            for (int i = 0; i < model.MetaRows.Count; i++)
            {
                var row = model.MetaRows[i];
                var borderBottom = i < model.MetaRows.Count - 1 ? "border-bottom:1px solid #E2E8F0;" : string.Empty;
                sb.Append($"""
                      <tr>
                        <td style="padding:7px 8px 7px 0;font-size:13px;color:#64748B;{borderBottom}width:38%;">{E(row.Label)}</td>
                        <td style="padding:7px 0;font-size:13px;font-weight:600;color:#0F172A;{borderBottom}text-align:right;word-break:break-word;">{E(row.Value)}</td>
                      </tr>
""");
            }
            sb.Append("""
                    </table>
                  </td>
                </tr>
              </table>
""");
        }

        // Bulletproof Primary CTA Button + Fallback Link
        if (!string.IsNullOrWhiteSpace(model.PrimaryActionLabel) && !string.IsNullOrWhiteSpace(model.PrimaryActionUrl))
        {
            var safeActionUrl = E(model.PrimaryActionUrl);
            sb.Append($"""
              <table role="presentation" cellspacing="0" cellpadding="0" border="0" style="margin:24px 0 22px 0;">
                <tr>
                  <td align="center" style="border-radius:10px;background-color:#059669;">
                    <a href="{safeActionUrl}" target="_blank" style="display:inline-block;padding:14px 28px;font-size:15px;font-weight:700;color:#FFFFFF;text-decoration:none;border-radius:10px;letter-spacing:0.01em;">{E(model.PrimaryActionLabel)}</a>
                  </td>
                </tr>
              </table>

              <div style="margin:0 0 20px 0;padding:12px 14px;background-color:#F8FAFC;border:1px dashed #CBD5E1;border-radius:10px;">
                <div style="font-size:12px;color:#64748B;margin-bottom:5px;">Nếu nút bấm không mở được, hãy sao chép và dán liên kết sau vào trình duyệt:</div>
                <div style="font-size:12px;line-height:1.5;word-break:break-all;color:#047857;"><a href="{safeActionUrl}" style="color:#047857;text-decoration:underline;">{safeActionUrl}</a></div>
              </div>
""");
        }

        // Security / Advisory Callout
        if (!string.IsNullOrWhiteSpace(model.SecurityNote))
        {
            sb.Append($"""
              <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" style="margin:18px 0 22px 0;background-color:#F0FDF4;border-left:4px solid #10B981;border-radius:0 10px 10px 0;">
                <tr>
                  <td style="padding:12px 16px;font-size:13px;line-height:1.6;color:#14532D;">{E(model.SecurityNote)}</td>
                </tr>
              </table>
""");
        }

        // Sign-off
        sb.Append("""
              <p style="margin:20px 0 4px 0;font-size:14px;line-height:1.6;color:#475569;">Trân trọng,</p>
              <p style="margin:0;font-size:14px;font-weight:700;color:#064E3B;">Đội ngũ Xball Việt Nam</p>
            </td>
          </tr>

          <!-- Professional Footer -->
          <tr>
            <td style="background-color:#F8FAFC;border-top:1px solid #E2E8F0;padding:20px 32px;">
              <div style="margin:0 0 10px 0;font-size:12px;line-height:1.6;color:#475569;">
""");
        sb.Append($"                <a href=\"{E(baseUrl)}\" style=\"color:#065F46;text-decoration:none;font-weight:600;\">Trang chủ</a> &nbsp;·&nbsp; ");
        sb.Append($"<a href=\"{E(baseUrl)}/kham-pha\" style=\"color:#065F46;text-decoration:none;font-weight:600;\">Khám phá sân chơi</a> &nbsp;·&nbsp; ");
        sb.Append($"<a href=\"{E(baseUrl)}/Home/Terms\" style=\"color:#475569;text-decoration:none;\">Điều khoản</a> &nbsp;·&nbsp; ");
        sb.Append($"<a href=\"{E(baseUrl)}/Home/Privacy\" style=\"color:#475569;text-decoration:none;\">Bảo mật</a>\n");
        sb.Append("              </div>\n");

        var contactParts = new List<string> { $"Hỗ trợ: <a href=\"mailto:{E(brand.SupportEmail)}\" style=\"color:#047857;text-decoration:none;\">{E(brand.SupportEmail)}</a>" };
        if (!string.IsNullOrWhiteSpace(brand.Hotline))
        {
            contactParts.Add($"Hotline: {E(brand.Hotline)}");
        }

        sb.Append($"              <div style=\"margin:0 0 6px 0;font-size:12px;line-height:1.5;color:#64748B;\">{string.Join(" &nbsp;·&nbsp; ", contactParts)}</div>\n");
        sb.Append("              <div style=\"margin:0 0 6px 0;font-size:11px;line-height:1.5;color:#94A3B8;\">Email này được gửi tự động từ hệ thống Xball. Vui lòng không chia sẻ mã xác thực hoặc liên kết bảo mật cho người khác.</div>\n");
        sb.Append($"              <div style=\"margin:0;font-size:11px;color:#94A3B8;\">© {DateTime.UtcNow.Year} {E(brand.EntityName)}. Đam mê trên sân. Kết nối ngoài sân.</div>\n");
        sb.Append("""
            </td>
          </tr>
        </table>
      </td>
    </tr>
  </table>
</body>
</html>
""");

        return sb.ToString();
    }

    private static string BuildPlainText(
        AloBallEmailTemplateModel model,
        string baseUrl,
        string greetingName,
        AloBallEmailBrandContext brand)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"XBALL · {model.CategoryBadge}");
        sb.AppendLine(new string('=', 48));
        sb.AppendLine(model.Heading);
        sb.AppendLine();
        sb.AppendLine($"Xin chào {greetingName},");
        sb.AppendLine();

        foreach (var p in model.Paragraphs)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            sb.AppendLine(p);
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(model.HighlightCode))
        {
            sb.AppendLine($"MÃ XÁC THỰC (OTP): {model.HighlightCode}");
            sb.AppendLine();
        }

        if (model.MetaRows is { Count: > 0 })
        {
            foreach (var row in model.MetaRows)
            {
                sb.AppendLine($"- {row.Label}: {row.Value}");
            }
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(model.PrimaryActionLabel) && !string.IsNullOrWhiteSpace(model.PrimaryActionUrl))
        {
            sb.AppendLine($"{model.PrimaryActionLabel}:");
            sb.AppendLine(model.PrimaryActionUrl);
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(model.SecurityNote))
        {
            sb.AppendLine($"Lưu ý: {model.SecurityNote}");
            sb.AppendLine();
        }

        sb.AppendLine("Trân trọng,");
        sb.AppendLine("Đội ngũ Xball Việt Nam");
        sb.AppendLine($"Trang chủ: {baseUrl}");
        sb.AppendLine($"Hỗ trợ: {brand.SupportEmail}" + (string.IsNullOrWhiteSpace(brand.Hotline) ? string.Empty : $" | Hotline: {brand.Hotline}"));
        return sb.ToString().TrimEnd();
    }

    private static string NormalizeBaseUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return "https://xball.vn";
        var trimmed = baseUrl.Trim().TrimEnd('/');
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return "https://xball.vn";
        }
        return trimmed;
    }

    private static string SanitizePublicBrandLabel(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        // Strip internal deployment placeholder hints like "(Cập nhật tên Công ty/HKD qua biến môi trường ...)"
        var cleaned = EnvHintRegex().Replace(value, string.Empty).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }

    private static string SanitizePublicHotline(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var trimmed = value.Trim();
        if (trimmed.Contains("Đang cập nhật", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("ALOBALL_", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }
        return trimmed;
    }

    [GeneratedRegex(@"\s*\([^)]*(?:biến môi trường|ALOBALL_|Đang cập nhật)[^)]*\)", RegexOptions.IgnoreCase)]
    private static partial Regex EnvHintRegex();
}
