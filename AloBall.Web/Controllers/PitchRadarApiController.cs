using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;

namespace AloBall.Web.Controllers;

/// <summary>
/// Server-side nationwide Vietnam football pitch discovery & geocoding proxy.
/// Eliminates browser CORS/406 errors against Overpass &amp; Nominatim while caching
/// per-grid results in IMemoryCache for instant nationwide Vietnam coverage (all 63 provinces).
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/pitches")]
public sealed class PitchRadarApiController : ControllerBase
{
    private const double VnMinLat = 8.1;
    private const double VnMaxLat = 23.6;
    private const double VnMinLng = 102.0;
    private const double VnMaxLng = 109.7;

    private static readonly string[] OverpassMirrors =
    [
        "https://maps.mail.ru/osm/tools/overpass/api/interpreter",
        "https://overpass.private.coffee/api/interpreter",
        "https://overpass.kumi.systems/api/interpreter",
        "https://overpass-api.de/api/interpreter"
    ];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;
    private readonly ILogger<PitchRadarApiController> _logger;

    public PitchRadarApiController(
        IHttpClientFactory httpClientFactory,
        IMemoryCache cache,
        ILogger<PitchRadarApiController> logger)
    {
        _httpClientFactory = httpClientFactory;
        _cache = cache;
        _logger = logger;
    }

    public sealed record LivePitchMarkerDto(
        string Id,
        string Name,
        string Address,
        string Surface,
        string Formats,
        double Lat,
        double Lng,
        string Source);

    public sealed record GeocodeHitDto(
        string Title,
        string Subtitle,
        double Lat,
        double Lng);

    [HttpGet("nearby")]
    public async Task<IActionResult> Nearby(
        [FromQuery] double lat,
        [FromQuery] double lng,
        [FromQuery] int radiusKm = 15,
        CancellationToken ct = default)
    {
        if (double.IsNaN(lat) || double.IsNaN(lng) ||
            lat < VnMinLat || lat > VnMaxLat ||
            lng < VnMinLng || lng > VnMaxLng)
        {
            return Ok(new { source = "out-of-vietnam", count = 0, items = Array.Empty<LivePitchMarkerDto>() });
        }

        int clampedRadiusKm = Math.Clamp(radiusKm, 2, 35);
        int radiusMeters = clampedRadiusKm * 1000;

        // Round to ~4.5km grid cell so nearby users share warm cache cleanly
        double gridLat = Math.Round(lat * 20.0) / 20.0;
        double gridLng = Math.Round(lng * 20.0) / 20.0;
        string cacheKey = $"vn-osm-pitches:{gridLat.ToString("F2", CultureInfo.InvariantCulture)}:{gridLng.ToString("F2", CultureInfo.InvariantCulture)}:{clampedRadiusKm}";

        if (_cache.TryGetValue(cacheKey, out List<LivePitchMarkerDto>? cached) && cached != null)
        {
            return Ok(new { source = "osm-cache", count = cached.Count, items = cached });
        }

        var latStr = lat.ToString("F5", CultureInfo.InvariantCulture);
        var lngStr = lng.ToString("F5", CultureInfo.InvariantCulture);
        var overpassQuery =
            $"[out:json][timeout:10];(" +
            $"node[\"sport\"=\"soccer\"](around:{radiusMeters},{latStr},{lngStr});" +
            $"way[\"sport\"=\"soccer\"](around:{radiusMeters},{latStr},{lngStr});" +
            $"way[\"leisure\"=\"stadium\"][\"name\"](around:{radiusMeters},{latStr},{lngStr});" +
            $");out center 250;";

        var results = new List<LivePitchMarkerDto>();
        bool fetchedLive = false;

        foreach (var mirror in OverpassMirrors)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(6.5));

                var client = _httpClientFactory.CreateClient();
                using var req = new HttpRequestMessage(HttpMethod.Post, mirror);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (AloBallVietnam/2.0; https://xball.vn)");
                req.Headers.TryAddWithoutValidation("Accept", "application/json, */*");
                req.Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("data", overpassQuery)]);

                using var resp = await client.SendAsync(req, timeoutCts.Token);
                if (!resp.IsSuccessStatusCode) continue;

                await using var stream = await resp.Content.ReadAsStreamAsync(timeoutCts.Token);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token);

                if (doc.RootElement.TryGetProperty("elements", out var elements) && elements.ValueKind == JsonValueKind.Array)
                {
                    var seenCells = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var el in elements.EnumerateArray())
                    {
                        double? pLat = null;
                        double? pLng = null;
                        if (el.TryGetProperty("lat", out var latEl) && el.TryGetProperty("lon", out var lonEl) &&
                            latEl.TryGetDouble(out var dLat) && lonEl.TryGetDouble(out var dLon))
                        {
                            pLat = dLat;
                            pLng = dLon;
                        }
                        else if (el.TryGetProperty("center", out var centerEl) &&
                                 centerEl.TryGetProperty("lat", out var cLat) && centerEl.TryGetProperty("lon", out var cLon) &&
                                 cLat.TryGetDouble(out var dcLat) && cLon.TryGetDouble(out var dcLon))
                        {
                            pLat = dcLat;
                            pLng = dcLon;
                        }

                        if (!pLat.HasValue || !pLng.HasValue) continue;
                        if (pLat.Value < VnMinLat || pLat.Value > VnMaxLat || pLng.Value < VnMinLng || pLng.Value > VnMaxLng) continue;

                        // Deduplicate pitches within ~120m
                        string dedupKey = $"{Math.Round(pLat.Value * 850)}:{Math.Round(pLng.Value * 850)}";
                        if (!seenCells.Add(dedupKey)) continue;

                        string? name = null;
                        string? street = null;
                        string? district = null;
                        string? city = null;
                        string? surface = null;
                        bool isStadium = false;

                        if (el.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Object)
                        {
                            name = TryReadTag(tags, "name:vi") ?? TryReadTag(tags, "name") ?? TryReadTag(tags, "operator");
                            street = TryReadTag(tags, "addr:street");
                            district = TryReadTag(tags, "addr:suburb") ?? TryReadTag(tags, "addr:district");
                            city = TryReadTag(tags, "addr:city") ?? TryReadTag(tags, "addr:province");
                            surface = TryReadTag(tags, "surface");
                            isStadium = string.Equals(TryReadTag(tags, "leisure"), "stadium", StringComparison.OrdinalIgnoreCase);
                        }

                        if (string.IsNullOrWhiteSpace(name))
                        {
                            name = isStadium ? "Sân vận động bóng đá" : "Sân bóng đá khu vực";
                        }

                        var addrParts = new[] { street, district, city }.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
                        string address = addrParts.Length > 0 ? string.Join(", ", addrParts) : "Sân bóng cộng đồng (OpenStreetMap)";
                        string surfaceVi = MapSurfaceVi(surface);
                        string formats = isStadium ? "7 người, 11 người" : "5 người, 7 người";
                        string elId = el.TryGetProperty("id", out var idEl) ? idEl.ToString() : dedupKey;

                        results.Add(new LivePitchMarkerDto(
                            Id: $"osm-{elId}",
                            Name: name.Trim(),
                            Address: address,
                            Surface: surfaceVi,
                            Formats: formats,
                            Lat: Math.Round(pLat.Value, 6),
                            Lng: Math.Round(pLng.Value, 6),
                            Source: "osm"));
                    }
                    fetchedLive = true;
                    break;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Overpass mirror {Mirror} unavailable, trying fallback.", mirror);
            }
        }

        if (fetchedLive)
        {
            _cache.Set(cacheKey, results, TimeSpan.FromHours(6));
            return Ok(new { source = "osm-live", count = results.Count, items = results });
        }

        // Cache empty briefly (5 min) so we don't hammer unreachable mirrors on rapid pan
        _cache.Set(cacheKey, results, TimeSpan.FromMinutes(5));
        return Ok(new { source = "osm-fallback", count = 0, items = results });
    }

    [HttpGet("geocode")]
    public async Task<IActionResult> Geocode([FromQuery] string? q, CancellationToken ct = default)
    {
        var clean = q?.Trim();
        if (string.IsNullOrWhiteSpace(clean) || clean.Length < 2)
            return Ok(Array.Empty<GeocodeHitDto>());
        if (clean.Length > 120)
            clean = clean[..120];

        var cacheKey = $"vn-geocode:{clean.ToLowerInvariant()}";
        if (_cache.TryGetValue(cacheKey, out List<GeocodeHitDto>? cached) && cached != null)
            return Ok(cached);

        var hits = new List<GeocodeHitDto>();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            var client = _httpClientFactory.CreateClient();

            var url = $"https://nominatim.openstreetmap.org/search?format=jsonv2&countrycodes=vn&accept-language=vi&limit=6&q={Uri.EscapeDataString(clean)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "AloBallVietnam/2.0 (https://xball.vn)");
            using var resp = await client.SendAsync(req, timeoutCts.Token);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(timeoutCts.Token);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        if (!el.TryGetProperty("lat", out var latEl) || !el.TryGetProperty("lon", out var lonEl)) continue;
                        if (!double.TryParse(latEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var dLat)) continue;
                        if (!double.TryParse(lonEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var dLon)) continue;

                        var display = el.TryGetProperty("display_name", out var dn) ? (dn.GetString() ?? clean) : clean;
                        var title = el.TryGetProperty("name", out var nm) && !string.IsNullOrWhiteSpace(nm.GetString())
                            ? nm.GetString()!
                            : display.Split(',')[0].Trim();
                        hits.Add(new GeocodeHitDto(title, display, Math.Round(dLat, 6), Math.Round(dLon, 6)));
                    }
                }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Vietnam geocode proxy fallback for query={Query}", clean);
        }

        _cache.Set(cacheKey, hits, TimeSpan.FromMinutes(30));
        return Ok(hits);
    }

    /// <summary>
    /// Same-origin CDN-cached map tile proxy with automatic Google Vietnam -> Carto -> OSM failover.
    /// Guarantees crisp map tiles even on strict university Wi-Fi or networks that throttle external tile hosts.
    /// Hardcoded upstream allowlist + strict zoom/coordinate bounds prevent any SSRF abuse.
    /// </summary>
    [HttpGet("tile/{style}/{z:int}/{x:int}/{y:int}.png")]
    public async Task<IActionResult> Tile(string style, int z, int x, int y, CancellationToken ct = default)
    {
        if (z < 4 || z > 20) return BadRequest();
        int maxIndex = (1 << z) - 1;
        if (x < 0 || x > maxIndex || y < 0 || y > maxIndex) return BadRequest();

        var cleanStyle = (style ?? "roadmap").Trim().ToLowerInvariant();
        int sub = Math.Abs(x + y) % 4;
        char cartoSub = (char)('a' + (Math.Abs(x + y) % 4));

        string[] upstreams = cleanStyle switch
        {
            "roadmap" => [
                $"https://mt{sub}.google.com/vt/lyrs=m&hl=vi&scale=2&x={x}&y={y}&z={z}",
                $"https://{cartoSub}.basemaps.cartocdn.com/rastertiles/voyager/{z}/{x}/{y}@2x.png",
                $"https://tile.openstreetmap.org/{z}/{x}/{y}.png"
            ],
            "hybrid" => [
                $"https://mt{sub}.google.com/vt/lyrs=y&hl=vi&scale=2&x={x}&y={y}&z={z}",
                $"https://mt{sub}.google.com/vt/lyrs=s&hl=vi&x={x}&y={y}&z={z}"
            ],
            "dark" => [
                $"https://{cartoSub}.basemaps.cartocdn.com/dark_all/{z}/{x}/{y}@2x.png",
                $"https://mt{sub}.google.com/vt/lyrs=m&hl=vi&x={x}&y={y}&z={z}"
            ],
            "osm" => [
                $"https://tile.openstreetmap.org/{z}/{x}/{y}.png",
                $"https://{cartoSub}.basemaps.cartocdn.com/rastertiles/voyager/{z}/{x}/{y}.png"
            ],
            _ => Array.Empty<string>()
        };

        if (upstreams.Length == 0) return BadRequest();

        foreach (var upstream in upstreams)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                var client = _httpClientFactory.CreateClient();
                using var req = new HttpRequestMessage(HttpMethod.Get, upstream);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (compatible; AloBallMap/2.0; +https://xball.vn)");
                req.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/png,image/*;q=0.8");

                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
                if (!resp.IsSuccessStatusCode) continue;

                var contentType = resp.Content.Headers.ContentType?.MediaType ?? "image/png";
                if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) continue;

                var bytes = await resp.Content.ReadAsByteArrayAsync(timeoutCts.Token);
                if (bytes.Length < 100) continue;

                Response.Headers["Cache-Control"] = "public, max-age=86400";
                Response.Headers["CDN-Cache-Control"] = "public, s-maxage=604800, stale-while-revalidate=86400";
                return File(bytes, contentType);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Fail over silently to next trusted tile upstream
            }
        }

        return StatusCode(StatusCodes.Status502BadGateway);
    }

    public sealed class PitchContributionInput
    {
        public string PitchName { get; set; } = string.Empty;
        public string? Province { get; set; }
        public int? StudentHourlyPriceVnd { get; set; }
        public string? ContactPhone { get; set; }
        public bool HasBrightLighting { get; set; }
        public bool HasWomenLockerRoom { get; set; }
        public string? Note { get; set; }
    }

    /// <summary>
    /// Allows local players &amp; high-school/university teams across all 63 provinces to submit
    /// indicative pitch prices, owner phone tips, lighting &amp; women's locker room info.
    /// </summary>
    [HttpPost("contribute")]
    public IActionResult ContributePitchInfo([FromBody] PitchContributionInput? input)
    {
        if (input == null || string.IsNullOrWhiteSpace(input.PitchName) || input.PitchName.Trim().Length < 2)
            return BadRequest(new { success = false, message = "Vui lòng chọn sân bóng cần đóng góp thông tin." });

        var cleanName = input.PitchName.Trim();
        if (cleanName.Length > 150) cleanName = cleanName[..150];

        var cleanProvince = (input.Province ?? string.Empty).Trim();
        if (cleanProvince.Length > 80) cleanProvince = cleanProvince[..80];

        if (input.StudentHourlyPriceVnd.HasValue && (input.StudentHourlyPriceVnd < 50_000 || input.StudentHourlyPriceVnd > 5_000_000))
            return BadRequest(new { success = false, message = "Giá tham khảo nên nằm trong khoảng 50.000đ – 5.000.000đ/giờ." });

        var cleanPhone = (input.ContactPhone ?? string.Empty).Trim();
        if (cleanPhone.Length > 24) cleanPhone = cleanPhone[..24];

        var cleanNote = (input.Note ?? string.Empty).Trim();
        if (cleanNote.Length > 240) cleanNote = cleanNote[..240];

        var tipKey = $"pitch-tip:{cleanName.ToLowerInvariant()}";
        var saved = new
        {
            pitchName = cleanName,
            province = cleanProvince,
            studentHourlyPriceVnd = input.StudentHourlyPriceVnd,
            contactPhone = cleanPhone,
            hasBrightLighting = input.HasBrightLighting,
            hasWomenLockerRoom = input.HasWomenLockerRoom,
            note = cleanNote,
            submittedAtUtc = DateTime.UtcNow
        };
        _cache.Set(tipKey, saved, TimeSpan.FromDays(7));
        _logger.LogInformation("Community pitch contribution received for {PitchName} ({Province}), price={Price}",
            cleanName, cleanProvince, input.StudentHourlyPriceVnd);

        return Ok(new
        {
            success = true,
            message = $"Cảm ơn bạn đã cập nhật thông tin cho {cleanName}! Dữ liệu đã được ghi nhận cho cộng đồng Xball.",
            tip = saved
        });
    }

    private static string? TryReadTag(JsonElement tags, string key)
    {
        if (tags.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String)
        {
            var s = val.GetString()?.Trim();
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
        return null;
    }

    private static string MapSurfaceVi(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Cỏ nhân tạo";
        var lower = raw.Trim().ToLowerInvariant();
        if (lower.Contains("grass") && !lower.Contains("artificial")) return "Cỏ tự nhiên";
        if (lower.Contains("artificial") || lower.Contains("turf")) return "Cỏ nhân tạo";
        if (lower.Contains("asphalt") || lower.Contains("concrete")) return "Sân Futsal / Bê tông";
        return "Cỏ nhân tạo";
    }
}
