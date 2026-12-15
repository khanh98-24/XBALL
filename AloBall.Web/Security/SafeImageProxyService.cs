using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace AloBall.Web.Security;

public sealed record SafeImageFetchResult(
    bool Success,
    int StatusCode,
    byte[]? Bytes = null,
    string? ContentType = null,
    string? Error = null,
    bool IsSecurityBlock = false);

public interface ISafeImageProxyService
{
    Task<SafeImageFetchResult> FetchExternalRasterImageAsync(string rawUrl, CancellationToken ct = default);
}

/// <summary>
/// Enterprise-grade SSRF-hardened external raster image fetcher:
/// - Pins TCP connections to DNS-validated public IP addresses via SocketsHttpHandler.ConnectCallback (zero DNS rebinding TOCTOU).
/// - Disables automatic redirects and manually re-validates every redirect hop (blocks 302 -> 169.254.169.254).
/// - Restricts ports strictly to 80 and 443.
/// - Blocks SVG/HTML/XML completely (neutralizes same-origin XSS via image proxy).
/// - Enforces strict magic-byte signature verification and bounded streaming read (prevents chunked OOM DoS).
/// </summary>
public sealed class SafeImageProxyService : ISafeImageProxyService
{
    public const string NamedClientName = "AloBallSafeImageProxy";

    private static readonly HashSet<string> AllowedRasterContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/jpg",
        "image/webp",
        "image/gif"
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SecurityOptions _options;

    public SafeImageProxyService(
        IHttpClientFactory httpClientFactory,
        IOptions<SecurityOptions> options)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
    }

    public static SocketsHttpHandler CreateHardenedHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(4),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 8,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var host = context.DnsEndPoint.Host;
                var port = context.DnsEndPoint.Port;

                if (port != 80 && port != 443)
                {
                    throw new HttpRequestException("Blocked non-standard port.");
                }

                IPAddress[] addresses;
                if (IPAddress.TryParse(host, out var literalIp))
                {
                    addresses = [literalIp];
                }
                else
                {
                    addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
                }

                if (addresses.Length == 0)
                {
                    throw new HttpRequestException("DNS resolution returned no addresses.");
                }

                // Fail-closed: if ANY resolved record points to a private/loopback/metadata IP, reject the host entirely
                if (addresses.Any(IsBlockedIpAddress))
                {
                    throw new HttpRequestException("Resolved IP address is blocked by SSRF policy.");
                }

                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };

                try
                {
                    await socket.ConnectAsync(addresses, port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
    }

    public static async Task<(bool IsValid, Uri? Uri, string? Error)> ValidateExternalImageUriAsync(
        string? rawUrl,
        Func<string, Task<IPAddress[]>>? dnsResolver = null)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return (false, null, "URL required.");

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
            return (false, null, "Invalid URL format.");

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return (false, null, "Only HTTP and HTTPS protocols are permitted.");

        if (uri.Port != 80 && uri.Port != 443)
            return (false, null, "Only standard HTTP/HTTPS ports (80, 443) are permitted.");

        if (!string.IsNullOrEmpty(uri.UserInfo))
            return (false, null, "Credentials in URL are not permitted.");

        string host = uri.DnsSafeHost.Trim('[', ']').TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host))
            return (false, null, "Missing host.");

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".arpa", StringComparison.OrdinalIgnoreCase) ||
            ulong.TryParse(host, out _))
        {
            return (false, null, "Internal or localhost hosts are blocked.");
        }

        if (IPAddress.TryParse(host, out var literalIp))
        {
            if (IsBlockedIpAddress(literalIp))
                return (false, null, "Private, loopback, or link-local IP addresses are blocked.");
            return (true, uri, null);
        }

        try
        {
            var resolve = dnsResolver ?? (h => Dns.GetHostAddressesAsync(h));
            var addresses = await resolve(host);
            if (addresses == null || addresses.Length == 0)
                return (false, null, "Unable to resolve remote host.");

            if (addresses.Any(IsBlockedIpAddress))
                return (false, null, "Resolved IP belongs to a private, loopback, or restricted range.");

            return (true, uri, null);
        }
        catch
        {
            return (false, null, "DNS resolution failed.");
        }
    }

    public static bool IsBlockedIpAddress(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            return true;

        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 0) return true;                                  // 0.0.0.0/8
            if (b[0] == 10) return true;                                 // 10.0.0.0/8 (RFC1918)
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;   // 100.64.0.0/10 (CGNAT)
            if (b[0] == 127) return true;                                // 127.0.0.0/8 (Loopback)
            if (b[0] == 169 && b[1] == 254) return true;                 // 169.254.0.0/16 (Link-local / Cloud Metadata)
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;    // 172.16.0.0/12 (RFC1918)
            if (b[0] == 192 && b[1] == 0 && (b[2] == 0 || b[2] == 2)) return true; // 192.0.0.0/24, TEST-NET-1
            if (b[0] == 192 && b[1] == 88 && b[2] == 99) return true;    // 6to4 relay
            if (b[0] == 192 && b[1] == 168) return true;                 // 192.168.0.0/16 (RFC1918)
            if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return true;  // 198.18.0.0/15 (Benchmarking)
            if (b[0] == 198 && b[1] == 51 && b[2] == 100) return true;   // TEST-NET-2
            if (b[0] == 203 && b[1] == 0 && b[2] == 113) return true;    // TEST-NET-3
            if (b[0] >= 224) return true;                                // Multicast & Reserved
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6Teredo)
                return true;

            byte[] b = ip.GetAddressBytes();
            // ::1 loopback or :: unspecified
            if (b.Take(15).All(x => x == 0) && (b[15] == 0 || b[15] == 1)) return true;
            // fc00::/7 Unique Local IPv6 (fc00..fdff)
            if ((b[0] & 0xFE) == 0xFC) return true;
            // 2002::/16 6to4 tunneling (can embed private IPv4)
            if (b[0] == 0x20 && b[1] == 0x02) return true;
            // 64:ff9b::/96 NAT64 (can embed private IPv4)
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B) return true;
            // 100::/64 Discard-Only
            if (b[0] == 0x01 && b[1] == 0x00 && b[2] == 0x00 && b[3] == 0x00) return true;
        }

        return false;
    }

    public async Task<SafeImageFetchResult> FetchExternalRasterImageAsync(string rawUrl, CancellationToken ct = default)
    {
        var validation = await ValidateExternalImageUriAsync(rawUrl);
        if (!validation.IsValid || validation.Uri == null)
        {
            return new SafeImageFetchResult(false, StatusCodes.Status400BadRequest, Error: validation.Error ?? "Blocked or invalid image URL.", IsSecurityBlock: true);
        }

        var client = _httpClientFactory.CreateClient(NamedClientName);
        client.Timeout = TimeSpan.FromSeconds(6);

        var currentUri = validation.Uri;
        int maxRedirects = Math.Clamp(_options.MaxProxyRedirects, 0, 5);
        int maxBytes = Math.Clamp(_options.MaxProxyImageBytes, 64 * 1024, 10 * 1024 * 1024);

        try
        {
            for (int hop = 0; hop <= maxRedirects; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                request.Headers.Accept.ParseAdd("image/png,image/jpeg,image/webp,image/gif;q=0.9,*/*;q=0.1");

                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

                int status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    if (hop >= maxRedirects)
                        return new SafeImageFetchResult(false, StatusCodes.Status400BadRequest, Error: "Too many redirects.", IsSecurityBlock: true);

                    var location = response.Headers.Location;
                    if (location == null)
                        return new SafeImageFetchResult(false, StatusCodes.Status400BadRequest, Error: "Invalid redirect target.", IsSecurityBlock: true);

                    var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    var hopCheck = await ValidateExternalImageUriAsync(nextUri.AbsoluteUri);
                    if (!hopCheck.IsValid || hopCheck.Uri == null)
                    {
                        return new SafeImageFetchResult(false, StatusCodes.Status400BadRequest, Error: "Redirect to restricted host is not allowed.", IsSecurityBlock: true);
                    }

                    currentUri = hopCheck.Uri;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    return new SafeImageFetchResult(false, status, Error: "Upstream image could not be retrieved.");
                }

                var declaredMediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
                if (!AllowedRasterContentTypes.Contains(declaredMediaType))
                {
                    return new SafeImageFetchResult(false, StatusCodes.Status400BadRequest, Error: "Only raster images (PNG, JPEG, WEBP, GIF) are permitted.", IsSecurityBlock: true);
                }

                if (response.Content.Headers.ContentLength > maxBytes)
                {
                    return new SafeImageFetchResult(false, StatusCodes.Status400BadRequest, Error: "Image exceeds maximum allowed size.");
                }

                // Bounded streaming read (blocks chunked OOM DoS)
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var ms = new MemoryStream();
                var buffer = new byte[16 * 1024];
                int totalRead = 0;
                int bytesRead;

                while ((bytesRead = await stream.ReadAsync(buffer, ct)) > 0)
                {
                    totalRead += bytesRead;
                    if (totalRead > maxBytes)
                    {
                        return new SafeImageFetchResult(false, StatusCodes.Status400BadRequest, Error: "Image exceeds maximum allowed size.");
                    }
                    ms.Write(buffer, 0, bytesRead);
                }

                var data = ms.ToArray();
                var verifiedMime = InputSecurityHelper.DetectSafeRasterImageMime(data);
                if (verifiedMime == null)
                {
                    return new SafeImageFetchResult(false, StatusCodes.Status400BadRequest, Error: "Downloaded file failed raster image signature validation.", IsSecurityBlock: true);
                }

                return new SafeImageFetchResult(true, StatusCodes.Status200OK, Bytes: data, ContentType: verifiedMime);
            }

            return new SafeImageFetchResult(false, StatusCodes.Status400BadRequest, Error: "Too many redirects.", IsSecurityBlock: true);
        }
        catch (HttpRequestException)
        {
            return new SafeImageFetchResult(false, StatusCodes.Status400BadRequest, Error: "Upstream request blocked by security policy.", IsSecurityBlock: true);
        }
        catch (TaskCanceledException)
        {
            return new SafeImageFetchResult(false, StatusCodes.Status504GatewayTimeout, Error: "Upstream image request timed out.");
        }
        catch
        {
            return new SafeImageFetchResult(false, StatusCodes.Status502BadGateway, Error: "Unable to proxy upstream image.");
        }
    }
}
