using System.Text;
using AloBall.Web.Models;
using AloBall.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

public partial class AdminController
{
    [HttpGet]
    public async Task<IActionResult> AuditLogs(string tab = "admin", string? actionFilter = null, string? actorFilter = null)
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanViewAuditLogs(role))
            return Forbid();

        var cleanAction = string.IsNullOrWhiteSpace(actionFilter) ? null : actionFilter.Trim();
        var cleanActor = string.IsNullOrWhiteSpace(actorFilter) ? null : actorFilter.Trim();

        var logsQuery = _db.AdminAuditLogs.AsNoTracking().AsQueryable();
        if (cleanAction != null)
            logsQuery = logsQuery.Where(l => l.Action.ToLower().Contains(cleanAction.ToLower()));
        if (cleanActor != null)
            logsQuery = logsQuery.Where(l => l.ActorEmail.ToLower().Contains(cleanActor.ToLower()));

        var logs = await logsQuery
            .OrderByDescending(l => l.CreatedAtUtc)
            .Take(200)
            .ToListAsync();

        var consents = await _db.UserPolicyConsents
            .AsNoTracking()
            .Include(c => c.User)
            .OrderByDescending(c => c.AcceptedAtUtc)
            .Take(200)
            .Select(c => new AdminConsentAuditRowDto
            {
                Id = c.Id,
                UserEmail = c.User != null ? (c.User.Email ?? c.User.UserName ?? c.UserId) : c.UserId,
                PolicyVersion = c.PolicyVersion,
                ConsentScope = c.ConsentScope,
                AcceptedAtUtc = c.AcceptedAtUtc,
                ClientIpHash = c.ClientIpHash
            })
            .ToListAsync();

        return View(new AdminAuditLogsViewModel
        {
            ActiveTab = string.Equals(tab, "consents", StringComparison.OrdinalIgnoreCase) ? "consents" : "admin",
            ActionFilter = cleanAction,
            ActorFilter = cleanActor,
            Logs = logs,
            Consents = consents
        });
    }

    [HttpGet]
    public async Task<IActionResult> ExportAuditCsv()
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanViewAuditLogs(role))
            return Forbid();

        var logs = await _db.AdminAuditLogs
            .AsNoTracking()
            .OrderByDescending(l => l.CreatedAtUtc)
            .Take(2000)
            .ToListAsync();

        var sb = new StringBuilder();
        sb.AppendLine("TimestampUtc,ActorEmail,ActorRole,Action,TargetType,TargetId,TargetDisplay,Reason,ClientIpHash");
        foreach (var l in logs)
        {
            sb.AppendLine(string.Join(",",
                CsvCell(l.CreatedAtUtc.ToString("O")),
                CsvCell(l.ActorEmail),
                CsvCell(l.ActorRole),
                CsvCell(l.Action),
                CsvCell(l.TargetType),
                CsvCell(l.TargetId),
                CsvCell(l.TargetDisplay),
                CsvCell(l.Reason),
                CsvCell(l.ClientIpHash)));
        }

        Response.Headers["Cache-Control"] = "no-store, private";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"AloBall_AdminAuditLogs_{DateTime.UtcNow:yyyyMMddHHmm}.csv");
    }

    [HttpGet]
    public async Task<IActionResult> ExportConsentsCsv()
    {
        var (actor, role) = await ResolveAdminActorAsync();
        if (actor == null || !AdminRoles.CanViewAuditLogs(role))
            return Forbid();

        var consents = await _db.UserPolicyConsents
            .AsNoTracking()
            .Include(c => c.User)
            .OrderByDescending(c => c.AcceptedAtUtc)
            .Take(5000)
            .ToListAsync();

        var sb = new StringBuilder();
        sb.AppendLine("AcceptedAtUtc,UserEmail,PolicyVersion,ConsentScope,ClientIpHash");
        foreach (var c in consents)
        {
            sb.AppendLine(string.Join(",",
                CsvCell(c.AcceptedAtUtc.ToString("O")),
                CsvCell(c.User?.Email ?? c.UserId),
                CsvCell(c.PolicyVersion),
                CsvCell(c.ConsentScope),
                CsvCell(c.ClientIpHash)));
        }

        Response.Headers["Cache-Control"] = "no-store, private";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"AloBall_PolicyConsents_{DateTime.UtcNow:yyyyMMddHHmm}.csv");
    }

    private static string CsvCell(string? raw)
    {
        // Formula injection neutralization (CWE-1236) + RFC 4180 CSV escaping
        var safe = SpreadsheetSecurityGuard.SanitizeCellText(raw ?? string.Empty);
        return $"\"{safe.Replace("\"", "\"\"")}\"";
    }
}
