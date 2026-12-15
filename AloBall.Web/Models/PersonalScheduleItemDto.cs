namespace AloBall.Web.Models;

/// <summary>
/// Unified personal schedule row merging all upcoming team sessions, matches,
/// and accepted pickup ("đá ké") listings across multiple clubs, with automatic
/// time-overlap conflict detection for multi-team players.
/// </summary>
public sealed class PersonalScheduleItemDto
{
    public DateTime StartAt { get; set; }
    public string SourceType { get; set; } = "CLB"; // "Điểm danh CLB" | "Trận đấu CLB" | "Kèo đá ké"
    public string BadgeTone { get; set; } = "success"; // success | primary | warning
    public string TeamName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public string TargetUrl { get; set; } = "#";
    public bool HasConflict { get; set; }
    public string? ConflictNote { get; set; }

    public static int DetectConflicts(IList<PersonalScheduleItemDto> orderedItems, int overlapWindowMinutes = 120)
    {
        int conflictCount = 0;
        for (int i = 0; i < orderedItems.Count; i++)
        {
            for (int j = i + 1; j < orderedItems.Count; j++)
            {
                var diffMinutes = Math.Abs((orderedItems[j].StartAt - orderedItems[i].StartAt).TotalMinutes);
                if (diffMinutes >= overlapWindowMinutes) continue;

                // Flag conflict when two events from different teams or sources overlap within 2 hours
                if (!string.Equals(orderedItems[i].TeamName, orderedItems[j].TeamName, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(orderedItems[i].SourceType, orderedItems[j].SourceType, StringComparison.OrdinalIgnoreCase))
                {
                    if (!orderedItems[i].HasConflict)
                    {
                        orderedItems[i].HasConflict = true;
                        orderedItems[i].ConflictNote = $"Trùng khung giờ với {orderedItems[j].TeamName} ({orderedItems[j].StartAt:HH:mm})";
                        conflictCount++;
                    }
                    if (!orderedItems[j].HasConflict)
                    {
                        orderedItems[j].HasConflict = true;
                        orderedItems[j].ConflictNote = $"Trùng khung giờ với {orderedItems[i].TeamName} ({orderedItems[i].StartAt:HH:mm})";
                        conflictCount++;
                    }
                }
            }
        }
        return conflictCount;
    }

    public static DateTime CombineDateAndTimeSlot(DateTime playDate, string? timeSlot)
    {
        var baseDate = playDate.Date;
        if (!string.IsNullOrWhiteSpace(timeSlot))
        {
            var token = timeSlot.Split(['-', '–', ' '], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(token) && TimeSpan.TryParse(token, out var ts))
            {
                return baseDate.Add(ts);
            }
        }
        return baseDate.AddHours(19);
    }

    public static string BuildZaloSummary(IEnumerable<PersonalScheduleItemDto> items)
    {
        var list = items.ToList();
        if (list.Count == 0) return "⚽ Chưa có lịch ra sân nào trên Xball.";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("⚽ [XBALL] LỊCH RA SÂN TUẦN NÀY CỦA TÔI");
        foreach (var item in list)
        {
            var conflict = item.HasConflict ? " ⚠️ TRÙNG GIỜ" : "";
            sb.AppendLine($"• {item.StartAt:dd/MM · HH:mm} | [{item.SourceType}] {item.TeamName} — {item.Title} @ {item.Location}{conflict}");
        }
        sb.Append("👉 Xem chi tiết & điểm danh tại: https://xball.vn/Teams");
        return sb.ToString();
    }

    public static string BuildIcsCalendar(IEnumerable<PersonalScheduleItemDto> items)
    {
        static string Esc(string? s) => (s ?? string.Empty)
            .Replace("\\", "\\\\")
            .Replace(";", "\\;")
            .Replace(",", "\\,")
            .Replace("\r\n", "\\n")
            .Replace("\n", "\\n");

        var sb = new System.Text.StringBuilder();
        sb.Append("BEGIN:VCALENDAR\r\n");
        sb.Append("VERSION:2.0\r\n");
        sb.Append("PRODID:-//Xball//Personal Football Calendar//VI\r\n");
        sb.Append("CALSCALE:GREGORIAN\r\n");
        sb.Append("METHOD:PUBLISH\r\n");
        sb.Append("X-WR-CALNAME:Lịch Đá Bóng Xball\r\n");
        sb.Append("X-WR-TIMEZONE:Asia/Ho_Chi_Minh\r\n");

        var stampUtc = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'");
        int idx = 0;
        foreach (var item in items)
        {
            // Convert Vietnam local time (UTC+7) to UTC for universal Google/Apple Calendar import
            var startUtc = item.StartAt.AddHours(-7);
            var endUtc = startUtc.AddMinutes(90);
            var uid = $"aloball-{startUtc:yyyyMMddHHmm}-{++idx}@xball.vn";
            sb.Append("BEGIN:VEVENT\r\n");
            sb.Append($"UID:{uid}\r\n");
            sb.Append($"DTSTAMP:{stampUtc}\r\n");
            sb.Append($"DTSTART:{startUtc:yyyyMMdd'T'HHmmss'Z'}\r\n");
            sb.Append($"DTEND:{endUtc:yyyyMMdd'T'HHmmss'Z'}\r\n");
            sb.Append($"SUMMARY:{Esc($"[{item.SourceType}] {item.TeamName} · {item.Title}")}\r\n");
            sb.Append($"LOCATION:{Esc(item.Location)}\r\n");
            var desc = item.HasConflict && !string.IsNullOrWhiteSpace(item.ConflictNote)
                ? $"Cảnh báo: {item.ConflictNote}\\nQuản lý lịch tại https://xball.vn/Teams"
                : "Lịch ra sân tự động đồng bộ từ Xball (https://xball.vn/Teams)";
            sb.Append($"DESCRIPTION:{Esc(desc)}\r\n");
            sb.Append("BEGIN:VALARM\r\n");
            sb.Append("ACTION:DISPLAY\r\n");
            sb.Append("DESCRIPTION:Chuẩn bị ra sân bóng sau 60 phút!\r\n");
            sb.Append("TRIGGER:-PT60M\r\n");
            sb.Append("END:VALARM\r\n");
            sb.Append("END:VEVENT\r\n");
        }

        sb.Append("END:VCALENDAR\r\n");
        return sb.ToString();
    }
}
