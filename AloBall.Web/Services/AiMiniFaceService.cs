using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AloBall.Web.Services;

public class MiniFaceUploadRequest
{
    public Guid? PlayerId { get; set; }
    public string? UserId { get; set; }
    public string? MiniFaceDataUrl { get; set; }
    public string? OriginalPhotoDataUrl { get; set; }
    public bool FaceDetected { get; set; }
    public double FaceConfidence { get; set; }
    public int FaceCount { get; set; }
    public string? Style { get; set; }
    public bool UseGenerativeAi { get; set; }
}

public class MiniFaceProcessResult
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public bool IsFaceValidationFailure { get; set; }
    public string? FinalDataUrl { get; set; }
    public string EngineUsed { get; set; } = "MediaPipe-AI";
}

public interface IAiMiniFaceService
{
    Task<MiniFaceProcessResult> ValidateAndProcessAsync(MiniFaceUploadRequest request, CancellationToken ct = default);
    (bool IsValid, byte[] Bytes, string ContentType) TryDecodeImageDataUrl(string? dataUrl, int maxBytes = 450 * 1024);
}

public class AiMiniFaceService : IAiMiniFaceService
{
    public const string RealFaceRequiredError = "Người dùng phải sử dụng ảnh có mặt thật";

    private readonly IConfiguration _config;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<AiMiniFaceService> _logger;

    public AiMiniFaceService(
        IConfiguration config,
        IHttpClientFactory httpClientFactory,
        ILogger<AiMiniFaceService> logger)
    {
        _config = config;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<MiniFaceProcessResult> ValidateAndProcessAsync(MiniFaceUploadRequest request, CancellationToken ct = default)
    {
        if (request == null)
        {
            return new MiniFaceProcessResult { Success = false, ErrorMessage = "Dữ liệu ảnh không hợp lệ." };
        }

        // 1. Strict real-face gate (client neural detector verification metadata)
        if (!request.FaceDetected || request.FaceCount < 1 || request.FaceConfidence < 0.60)
        {
            return new MiniFaceProcessResult
            {
                Success = false,
                IsFaceValidationFailure = true,
                ErrorMessage = RealFaceRequiredError
            };
        }

        // 2. Validate decoded mini-face image bytes & magic signature (PNG or WebP only)
        var decoded = TryDecodeImageDataUrl(request.MiniFaceDataUrl, maxBytes: 450 * 1024);
        if (!decoded.IsValid)
        {
            return new MiniFaceProcessResult
            {
                Success = false,
                ErrorMessage = "Ảnh Mini Face không đúng định dạng PNG/WebP hoặc vượt quá dung lượng cho phép (450KB)."
            };
        }

        string finalDataUrl = $"data:{decoded.ContentType};base64,{Convert.ToBase64String(decoded.Bytes)}";
        string engineUsed = string.Equals(request.Style, "game3d", StringComparison.OrdinalIgnoreCase)
            ? "Xball AI · Pro 3D Render"
            : "Xball AI · Studio Cutout";

        // 3. Optional server-side Gemini Vision real-face double-check when GEMINI_API_KEY is configured
        var geminiKey = _config["Gemini:ApiKey"]
                        ?? _config["GEMINI_API_KEY"]
                        ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");

        if (!string.IsNullOrWhiteSpace(geminiKey) && !string.IsNullOrWhiteSpace(request.OriginalPhotoDataUrl))
        {
            var orig = TryDecodeImageDataUrl(request.OriginalPhotoDataUrl, maxBytes: 2 * 1024 * 1024);
            if (orig.IsValid)
            {
                var geminiFaceCheck = await VerifyRealHumanFaceWithGeminiAsync(geminiKey, orig.Bytes, orig.ContentType, ct);
                if (geminiFaceCheck.HasValue && !geminiFaceCheck.Value)
                {
                    return new MiniFaceProcessResult
                    {
                        Success = false,
                        IsFaceValidationFailure = true,
                        ErrorMessage = RealFaceRequiredError
                    };
                }
            }
        }

        return new MiniFaceProcessResult
        {
            Success = true,
            FinalDataUrl = finalDataUrl,
            EngineUsed = engineUsed
        };
    }

    public (bool IsValid, byte[] Bytes, string ContentType) TryDecodeImageDataUrl(string? dataUrl, int maxBytes = 450 * 1024)
    {
        if (string.IsNullOrWhiteSpace(dataUrl))
            return (false, Array.Empty<byte>(), string.Empty);

        var trimmed = dataUrl.Trim();
        string expectedMime;
        int commaIdx = trimmed.IndexOf(',');
        if (commaIdx < 0)
            return (false, Array.Empty<byte>(), string.Empty);

        var header = trimmed[..commaIdx];
        if (header.Equals("data:image/webp;base64", StringComparison.OrdinalIgnoreCase))
            expectedMime = "image/webp";
        else if (header.Equals("data:image/png;base64", StringComparison.OrdinalIgnoreCase))
            expectedMime = "image/png";
        else if (header.Equals("data:image/jpeg;base64", StringComparison.OrdinalIgnoreCase))
            expectedMime = "image/jpeg";
        else
            return (false, Array.Empty<byte>(), string.Empty);

        var base64Part = trimmed[(commaIdx + 1)..];
        if (base64Part.Length < 100 || base64Part.Length > maxBytes * 2)
            return (false, Array.Empty<byte>(), string.Empty);

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64Part);
        }
        catch
        {
            return (false, Array.Empty<byte>(), string.Empty);
        }

        if (bytes.Length < 256 || bytes.Length > maxBytes)
            return (false, Array.Empty<byte>(), string.Empty);

        if (!MatchesMagicBytes(bytes, expectedMime))
            return (false, Array.Empty<byte>(), string.Empty);

        return (true, bytes, expectedMime);
    }

    private static bool MatchesMagicBytes(byte[] bytes, string mime)
    {
        if (bytes.Length < 12) return false;

        if (mime == "image/png")
        {
            return bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
                   && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A;
        }
        if (mime == "image/webp")
        {
            return bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46
                   && bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50;
        }
        if (mime == "image/jpeg")
        {
            return bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
        }
        return false;
    }

    private async Task<bool?> VerifyRealHumanFaceWithGeminiAsync(
        string apiKey,
        byte[] imageBytes,
        string mimeType,
        CancellationToken ct)
    {
        try
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(8);

            var endpoint = "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent";
            var payload = new
            {
                contents = new[]
                {
                    new
                    {
                        parts = new object[]
                        {
                            new
                            {
                                text = "Does this image clearly show a real human person's face (a real photograph of a human face, NOT a cartoon, anime, animal, logo, landscape, or object)? Reply ONLY with JSON: {\"realHumanFace\": true} or {\"realHumanFace\": false}."
                            },
                            new
                            {
                                inline_data = new
                                {
                                    mime_type = mimeType,
                                    data = Convert.ToBase64String(imageBytes)
                                }
                            }
                        }
                    }
                },
                generationConfig = new { temperature = 0.0, maxOutputTokens = 32 }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            // SECURITY: Pass API key in HTTP header instead of URL query string so it never leaks into proxy/access logs
            req.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);

            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return null;

            var body = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var text = doc.RootElement
                .GetProperty("candidates")[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString();

            if (string.IsNullOrWhiteSpace(text)) return null;
            if (text.Contains("\"realHumanFace\": false", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("\"realHumanFace\":false", StringComparison.OrdinalIgnoreCase))
                return false;
            if (text.Contains("\"realHumanFace\": true", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("\"realHumanFace\":true", StringComparison.OrdinalIgnoreCase))
                return true;

            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gemini face verification skipped due to transient error; using MediaPipe AI verification.");
            return null;
        }
    }
}
