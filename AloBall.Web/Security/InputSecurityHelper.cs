using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AloBall.Web.Security;

/// <summary>
/// Cryptographic comparison, path confinement, image magic-byte validation,
/// slug sanitization, and log-injection prevention utilities.
/// </summary>
public static partial class InputSecurityHelper
{
    private static readonly Regex SafeSlugRegex = SafeSlugPattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9\\-]{0,119}$", RegexOptions.Compiled)]
    private static partial Regex SafeSlugPattern();

    /// <summary>
    /// Constant-time token comparison to prevent timing side-channel leaks on invite/RSVP tokens.
    /// </summary>
    public static bool FixedTimeTokenEquals(string? expected, string? provided, bool ignoreCase = true)
    {
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(provided))
            return false;

        var left = expected.Trim();
        var right = provided.Trim();

        if (ignoreCase)
        {
            left = left.ToLowerInvariant();
            right = right.ToLowerInvariant();
        }

        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);

        if (leftBytes.Length != rightBytes.Length)
        {
            // Perform a dummy fixed-time comparison against self to avoid leaking length early
            CryptographicOperations.FixedTimeEquals(leftBytes, leftBytes);
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    /// <summary>
    /// Validates that a team slug only contains URL-safe lowercase alphanumerics and hyphens
    /// (blocks Open Redirect, path traversal, and CRLF header injection).
    /// </summary>
    public static bool IsSafeSlug(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return false;
        return SafeSlugRegex.IsMatch(slug.Trim());
    }

    /// <summary>
    /// Strips CR/LF and control characters from strings before writing to logs (blocks CWE-117 Log Injection).
    /// </summary>
    public static string SanitizeLogValue(string? value, int maxLength = 256)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var sb = new StringBuilder(Math.Min(value.Length, maxLength));
        bool lastWasSpace = false;
        foreach (char c in value)
        {
            if (sb.Length >= maxLength) break;
            if (c == '\r' || c == '\n' || c == '\t')
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
            }
            else if (!char.IsControl(c))
            {
                sb.Append(c);
                lastWasSpace = (c == ' ');
            }
        }
        return sb.ToString().Trim();
    }

    /// <summary>
    /// Verifies that a resolved path strictly resides within the allowed base directory
    /// (prevents sibling-prefix bypasses such as /uploads/teams vs /uploads/teams_evil).
    /// </summary>
    public static bool IsPathWithinDirectory(string candidatePath, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(baseDirectory))
            return false;

        var fullBase = Path.GetFullPath(baseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullCandidate = Path.GetFullPath(candidatePath);

        return fullCandidate.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that image magic bytes strictly match the declared file extension and MIME type
    /// (prevents polyglot uploads and disguised SVG/HTML files).
    /// </summary>
    public static bool MatchesDeclaredImageSignature(ReadOnlySpan<byte> header, string extension, string? contentType = null)
    {
        if (header.Length < 4 || string.IsNullOrWhiteSpace(extension))
            return false;

        var ext = extension.Trim().ToLowerInvariant();
        var mime = contentType?.Trim().ToLowerInvariant();

        bool isJpeg = header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
        bool isPng = header.Length >= 8
                     && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
                     && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A;
        bool isWebp = header.Length >= 12
                      && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46
                      && header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50;
        bool isGif = header.Length >= 6
                     && header[0] == 0x47 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x38
                     && (header[4] == 0x37 || header[4] == 0x39) && header[5] == 0x61;

        return ext switch
        {
            ".jpg" or ".jpeg" => isJpeg && (mime == null || mime == "image/jpeg"),
            ".png" => isPng && (mime == null || mime == "image/png"),
            ".webp" => isWebp && (mime == null || mime == "image/webp"),
            ".gif" => isGif && (mime == null || mime == "image/gif"),
            _ => false
        };
    }

    /// <summary>
    /// Detects safe raster image MIME type strictly from magic bytes (never trusts remote Content-Type alone,
    /// and strictly rejects SVG/HTML/XML/script content).
    /// </summary>
    public static string? DetectSafeRasterImageMime(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12) return null;

        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            return "image/png";

        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "image/jpeg";

        if (bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46
            && bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
            return "image/webp";

        if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38
            && (bytes[4] == 0x37 || bytes[4] == 0x39) && bytes[5] == 0x61)
            return "image/gif";

        return null;
    }

    /// <summary>
    /// Extracts client IP safely from HttpContext (post-ForwardedHeaders middleware).
    /// </summary>
    public static string GetClientIp(HttpContext? httpContext)
    {
        var ip = httpContext?.Connection?.RemoteIpAddress?.ToString();
        return string.IsNullOrWhiteSpace(ip) ? "unknown" : SanitizeLogValue(ip, 64);
    }
}
