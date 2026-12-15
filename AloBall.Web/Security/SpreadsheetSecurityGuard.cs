using System.IO.Compression;

namespace AloBall.Web.Security;

/// <summary>
/// Defends spreadsheet imports and exports against:
/// 1) Excel / CSV Formula Injection (DDE / =HYPERLINK / =CMD attacks)
/// 2) XLSX Zip Bomb / XML Expansion Denial-of-Service (CWE-409)
/// 3) Invalid or oversized spreadsheet uploads
/// </summary>
public static class SpreadsheetSecurityGuard
{
    private static readonly char[] FormulaTriggerChars = ['=', '+', '-', '@', '\t', '\r', '\n'];

    /// <summary>
    /// Neutralizes spreadsheet formula triggers by prepending a single quote when a cell string starts
    /// with '=', '+', '-', '@', or control characters (allowing legitimate negative numbers separately if numeric).
    /// </summary>
    public static string SanitizeCellText(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var trimmedStart = value.TrimStart();
        if (trimmedStart.Length > 0 && Array.IndexOf(FormulaTriggerChars, trimmedStart[0]) >= 0)
        {
            return "'" + value;
        }

        if (Array.IndexOf(FormulaTriggerChars, value[0]) >= 0)
        {
            return "'" + value;
        }

        return value;
    }

    /// <summary>
    /// Formats a CSV cell safely with formula-injection neutralization and RFC 4180 quote escaping.
    /// </summary>
    public static string FormatCsvCell(string? value)
    {
        var safe = SanitizeCellText(value).Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ");
        var escaped = safe.Replace("\"", "\"\"");
        return $"\"{escaped}\"";
    }

    /// <summary>
    /// Validates an uploaded .xlsx file stream BEFORE handing it to ClosedXML:
    /// checks extension, byte size, ZIP magic bytes, entry count, total uncompressed size,
    /// and compression ratio to block ZIP bombs.
    /// </summary>
    public static (bool IsValid, string? Error) ValidateExcelUpload(
        IFormFile? file,
        SecurityOptions? options = null)
    {
        options ??= new SecurityOptions();

        if (file == null || file.Length == 0)
            return (false, "Vui lòng chọn file Excel (.xlsx) hợp lệ.");

        if (file.Length > options.MaxExcelUploadBytes)
            return (false, $"Dung lượng file vượt quá giới hạn cho phép ({options.MaxExcelUploadBytes / (1024 * 1024)} MB).");

        var ext = Path.GetExtension(file.FileName);
        if (!string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase))
            return (false, "Chỉ hỗ trợ định dạng bảng tính .xlsx an toàn.");

        try
        {
            using var stream = file.OpenReadStream();
            return ValidateXlsxStream(stream, file.Length, options);
        }
        catch
        {
            return (false, "Không thể đọc hoặc xác thực tệp Excel tải lên.");
        }
    }

    /// <summary>
    /// Inspects raw stream for ZIP magic header and ZIP-bomb bounds without decompressing entries into memory.
    /// </summary>
    public static (bool IsValid, string? Error) ValidateXlsxStream(
        Stream stream,
        long compressedSizeBytes,
        SecurityOptions? options = null)
    {
        options ??= new SecurityOptions();

        if (stream == null || !stream.CanRead)
            return (false, "Dữ liệu tệp Excel không hợp lệ.");

        if (compressedSizeBytes <= 0 || compressedSizeBytes > options.MaxExcelUploadBytes)
            return (false, $"Dung lượng file vượt quá giới hạn ({options.MaxExcelUploadBytes / (1024 * 1024)} MB).");

        Span<byte> header = stackalloc byte[4];
        int read = stream.Read(header);
        if (read < 4 || header[0] != 0x50 || header[1] != 0x4B || header[2] != 0x03 || header[3] != 0x04)
            return (false, "Nội dung tệp không phải là định dạng .xlsx hợp lệ.");

        if (stream.CanSeek)
            stream.Position = 0;
        else
            return (true, null);

        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

            if (archive.Entries.Count == 0 || archive.Entries.Count > options.MaxExcelArchiveEntries)
                return (false, "Cấu trúc tệp Excel bất thường hoặc vượt quá giới hạn thành phần cho phép.");

            long totalUncompressed = 0;
            bool hasWorkbookXml = false;

            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.Contains("..", StringComparison.Ordinal))
                    return (false, "Phát hiện đường dẫn không hợp lệ bên trong tệp Excel.");

                if (entry.FullName.Equals("xl/workbook.xml", StringComparison.OrdinalIgnoreCase) ||
                    entry.FullName.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
                {
                    hasWorkbookXml = true;
                }

                if (entry.Length < 0 || entry.Length > options.MaxExcelUncompressedBytes)
                    return (false, "Kích thước giải nén của tệp Excel vượt quá giới hạn an toàn.");

                totalUncompressed += entry.Length;
                if (totalUncompressed > options.MaxExcelUncompressedBytes)
                    return (false, "Tổng kích thước giải nén của tệp Excel vượt quá giới hạn an toàn (nghi ngờ Zip Bomb).");
            }

            if (!hasWorkbookXml)
                return (false, "Tệp tải lên không chứa cấu trúc bảng tính Excel hợp lệ.");

            double ratio = compressedSizeBytes > 0 ? (double)totalUncompressed / compressedSizeBytes : 0;
            if (ratio > options.MaxExcelCompressionRatio)
                return (false, "Tỷ lệ nén tệp bất thường (nghi ngờ Zip Bomb). Tệp bị từ chối vì lý do bảo mật.");

            stream.Position = 0;
            return (true, null);
        }
        catch (InvalidDataException)
        {
            return (false, "Tệp Excel bị hỏng hoặc không đúng định dạng nén chuẩn.");
        }
    }
}
