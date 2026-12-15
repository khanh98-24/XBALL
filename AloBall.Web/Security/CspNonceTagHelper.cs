using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace AloBall.Web.Security;

/// <summary>
/// Automatically attaches the per-request cryptographic CSP nonce to every executable
/// &lt;script&gt; tag rendered by Razor views so 'unsafe-inline' is removed from script-src.
/// </summary>
[HtmlTargetElement("script")]
public sealed class CspNonceTagHelper : TagHelper
{
    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext? ViewContext { get; set; }

    public override int Order => 1000;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (output.Attributes.ContainsName("nonce"))
        {
            return;
        }

        // Skip non-executable JSON/LD+JSON metadata blocks
        if (output.Attributes.TryGetAttribute("type", out var typeAttr))
        {
            var typeValue = typeAttr.Value?.ToString()?.Trim();
            if (string.Equals(typeValue, "application/ld+json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(typeValue, "application/json", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        var httpContext = ViewContext?.HttpContext;
        if (httpContext == null)
        {
            return;
        }

        var nonce = SecurityHeadersMiddleware.GetOrCreateCspNonce(httpContext);
        output.Attributes.SetAttribute("nonce", nonce);
    }
}
