using System.Text.RegularExpressions;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Controllers;

[Authorize]
public class FinanceController : Controller
{
    private readonly ApplicationDbContext _db;
    private readonly IFinanceService _finance;
    private readonly ITeamAuthorizationService _auth;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IWebHostEnvironment? _env;

    public FinanceController(
        ApplicationDbContext db,
        IFinanceService finance,
        ITeamAuthorizationService auth,
        UserManager<ApplicationUser> userManager,
        IWebHostEnvironment? env = null)
    {
        _db = db;
        _finance = finance;
        _auth = auth;
        _userManager = userManager;
        _env = env;
    }

    // =========================================================================
    // 1. DỰ BÁO CHI PHÍ TRẬN ĐẤU (MATCH COST FORECAST)
    // =========================================================================

    [HttpGet]
    public async Task<IActionResult> MatchFinance(Guid matchId, Guid? teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var match = await _db.Matches.FindAsync(matchId);
        if (match == null) return NotFound("Trận đấu không tồn tại.");

        Guid selectedTeamId = teamId ?? match.TeamAId;
        if (match.TeamAId != selectedTeamId && match.TeamBId != selectedTeamId)
            return BadRequest("Đội bóng không tham gia trận đấu này.");

        if (!await _auth.HasMemberAccessAsync(selectedTeamId, user.Id))
            return Forbid();

        var model = await _finance.GetMatchCostForecastAsync(matchId, selectedTeamId, user.Id);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddEstimatedExpense(AddEstimatedExpenseInput input)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Dữ liệu nhập không hợp lệ. Vui lòng kiểm tra lại.";
            return RedirectToAction(nameof(MatchFinance), new { matchId = input.MatchId, teamId = input.TeamId });
        }

        var result = await _finance.AddEstimatedExpenseAsync(input.MatchId, input.TeamId, input.Description, input.Amount, user.Id);
        if (result.Success) TempData["Success"] = result.Message;
        else TempData["Error"] = result.Message;

        return RedirectToAction(nameof(MatchFinance), new { matchId = input.MatchId, teamId = input.TeamId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteEstimatedExpense(Guid estimateId, Guid matchId, Guid teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var result = await _finance.DeleteEstimatedExpenseAsync(estimateId, teamId, user.Id);
        if (result.Success) TempData["Success"] = result.Message;
        else TempData["Error"] = result.Message;

        return RedirectToAction(nameof(MatchFinance), new { matchId = matchId, teamId = teamId });
    }

    // =========================================================================
    // 2. SMART SETTLEMENT WIZARD & DETAIL
    // =========================================================================

    [HttpGet]
    public async Task<IActionResult> CreateSettlement(Guid matchId, Guid? teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var match = await _db.Matches.FindAsync(matchId);
        if (match == null) return NotFound("Trận đấu không tồn tại.");

        Guid selectedTeamId = teamId ?? match.TeamAId;
        if (!await _auth.HasFinanceAccessAsync(selectedTeamId, user.Id))
            return Forbid();

        var prep = await _finance.GetSettlementPreparationDataAsync(matchId, selectedTeamId, user.Id);
        if (!prep.Success)
        {
            TempData["Error"] = prep.Message;
            return RedirectToAction(nameof(SettlementDetail), new { matchId = matchId, teamId = selectedTeamId });
        }

        return View(prep.Model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateSettlement(CreateSettlementInput input)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var result = await _finance.CreateSettlementAsync(input, user.Id);
        if (result.Success)
        {
            TempData["Success"] = result.Message;
            return RedirectToAction(nameof(SettlementDetail), new { matchId = input.MatchId, teamId = input.TeamId });
        }

        TempData["Error"] = result.Message;
        return RedirectToAction(nameof(CreateSettlement), new { matchId = input.MatchId, teamId = input.TeamId });
    }

    [HttpGet]
    public async Task<IActionResult> SettlementDetail(Guid matchId, Guid? teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var match = await _db.Matches.FindAsync(matchId);
        if (match == null) return NotFound("Trận đấu không tồn tại.");

        Guid selectedTeamId = teamId ?? match.TeamAId;
        if (!await _auth.HasMemberAccessAsync(selectedTeamId, user.Id))
            return Forbid();

        var model = await _finance.GetSettlementDetailAsync(matchId, selectedTeamId, user.Id);
        if (model == null)
        {
            TempData["Error"] = "Trận đấu này chưa có bản quyết toán nào được xác nhận.";
            return RedirectToAction(nameof(MatchFinance), new { matchId = matchId, teamId = selectedTeamId });
        }

        return View(model);
    }

    // =========================================================================
    // 3. PAYMENT TRACKING, REVERSALS & REMINDERS
    // =========================================================================

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordPayment(RecordPaymentInput input, Guid matchId, Guid teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Số tiền hoặc dữ liệu thanh toán không hợp lệ.";
            return RedirectToAction(nameof(SettlementDetail), new { matchId = matchId, teamId = teamId });
        }

        var result = await _finance.RecordPaymentAsync(input, user.Id);
        if (result.Success) TempData["Success"] = result.Message;
        else TempData["Error"] = result.Message;

        return RedirectToAction(nameof(SettlementDetail), new { matchId = matchId, teamId = teamId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReversePayment(ReversePaymentInput input, Guid matchId, Guid teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var result = await _finance.ReversePaymentAsync(input.PaymentId, teamId, input.ReversalReason, user.Id);
        if (result.Success) TempData["Success"] = result.Message;
        else TempData["Error"] = result.Message;

        return RedirectToAction(nameof(SettlementDetail), new { matchId = matchId, teamId = teamId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AdjustAllocation(ManualAdjustmentInput input, Guid matchId, Guid teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var result = await _finance.AdjustAllocationAsync(input, user.Id);
        if (result.Success) TempData["Success"] = result.Message;
        else TempData["Error"] = result.Message;

        return RedirectToAction(nameof(SettlementDetail), new { matchId = matchId, teamId = teamId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendPaymentReminder(Guid allocationId, Guid matchId, Guid teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var result = await _finance.SendPaymentReminderAsync(allocationId, teamId, user.Id);
        if (result.Success) TempData["Success"] = result.Message;
        else TempData["Error"] = result.Message;

        return RedirectToAction(nameof(SettlementDetail), new { matchId = matchId, teamId = teamId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordPaymentsBulk(
        Guid matchId,
        Guid teamId,
        List<Guid>? allocationIds,
        PaymentMethod paymentMethod = PaymentMethod.BankTransfer,
        string? note = null)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasFinanceAccessAsync(teamId, user.Id))
            return Forbid();

        var ids = (allocationIds ?? new List<Guid>()).Distinct().ToList();
        if (ids.Count == 0)
        {
            TempData["Error"] = "Chưa có thành viên nào được chọn để xác nhận thu tiền.";
            return RedirectToAction(nameof(SettlementDetail), new { matchId, teamId });
        }

        var allocations = await _db.MatchSettlementMemberAllocations
            .AsNoTracking()
            .Where(a => ids.Contains(a.Id)
                        && a.Settlement.MatchId == matchId
                        && a.Settlement.TeamId == teamId)
            .Select(a => new { a.Id, Remaining = a.AdjustedAmount - a.AmountPaid })
            .ToListAsync();

        int succeeded = 0;
        int failed = 0;
        decimal totalCollected = 0m;
        var cleanNote = string.IsNullOrWhiteSpace(note) ? "Xác nhận thu tiền hàng loạt" : note.Trim();

        foreach (var item in allocations.Where(x => x.Remaining > 0))
        {
            var res = await _finance.RecordPaymentAsync(new RecordPaymentInput
            {
                AllocationId = item.Id,
                Amount = item.Remaining,
                PaymentMethod = paymentMethod,
                Note = cleanNote
            }, user.Id);

            if (res.Success)
            {
                succeeded++;
                totalCollected += item.Remaining;
            }
            else
            {
                failed++;
            }
        }

        if (succeeded > 0 && failed == 0)
            TempData["Success"] = $"Đã xác nhận thu đủ tiền cho {succeeded} thành viên (Tổng: {totalCollected:N0} đ).";
        else if (succeeded > 0)
            TempData["Error"] = $"Đã ghi nhận {succeeded} thành viên ({totalCollected:N0} đ), nhưng có {failed} thành viên chưa lưu được. Vui lòng kiểm tra lại danh sách và thử lại.";
        else
            TempData["Error"] = "Chưa ghi nhận được khoản thu nào (các thành viên có thể đã nộp đủ trước đó).";

        return RedirectToAction(nameof(SettlementDetail), new { matchId, teamId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendAllPaymentReminders(Guid matchId, Guid teamId)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasFinanceAccessAsync(teamId, user.Id))
            return Forbid();

        var unpaidIds = await _db.MatchSettlementMemberAllocations
            .AsNoTracking()
            .Where(a => a.Settlement.MatchId == matchId
                        && a.Settlement.TeamId == teamId
                        && a.PaymentStatus != PaymentStatus.Paid
                        && (a.AdjustedAmount - a.AmountPaid) > 0)
            .Select(a => a.Id)
            .ToListAsync();

        if (unpaidIds.Count == 0)
        {
            TempData["Success"] = "Tất cả thành viên đã hoàn tất đóng tiền cho trận này.";
            return RedirectToAction(nameof(SettlementDetail), new { matchId, teamId });
        }

        int sent = 0;
        foreach (var allocId in unpaidIds)
        {
            var res = await _finance.SendPaymentReminderAsync(allocId, teamId, user.Id);
            if (res.Success) sent++;
        }

        if (sent > 0)
            TempData["Success"] = $"Đã gửi thông báo nhắc đóng tiền tới {sent}/{unpaidIds.Count} thành viên chưa nộp.";
        else
            TempData["Error"] = "Chưa gửi được thông báo nhắc nợ nào (có thể các thành viên chưa liên kết tài khoản).";

        return RedirectToAction(nameof(SettlementDetail), new { matchId, teamId });
    }

    // =========================================================================
    // 4. TEAM FINANCE REPORT & CSV EXPORT
    // =========================================================================

    [HttpGet]
    public async Task<IActionResult> TeamReport(Guid teamId, string? month)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasMemberAccessAsync(teamId, user.Id))
            return Forbid();

        var report = await _finance.GetTeamFinanceReportAsync(teamId, month, user.Id);

        // Phase 3: Hóa đơn minh bạch (MatchExpenses + ReceiptImageUrl) & 1 mã VietQR gộp công nợ cá nhân
        var team = await _db.Teams.AsNoTracking().FirstOrDefaultAsync(t => t.Id == teamId);
        var expenses = await _db.MatchExpenses
            .AsNoTracking()
            .Include(e => e.Match).ThenInclude(m => m.TeamA)
            .Include(e => e.Match).ThenInclude(m => m.TeamB)
            .Where(e => e.TeamId == teamId)
            .OrderByDescending(e => e.Match.MatchDateTime)
            .Take(20)
            .ToListAsync();

        var transparentExpenses = expenses.Select(e => new TransparentExpenseItemDto
        {
            MatchExpenseId = e.Id,
            MatchId = e.MatchId,
            MatchDateTime = e.Match?.MatchDateTime ?? e.CreatedAt,
            MatchTitle = e.Match == null
                ? "Trận đấu CLB"
                : e.Match.Category == MatchCategory.Internal
                    ? $"Nội bộ · {e.Match.PitchName}"
                    : $"vs {e.Match.TeamB?.Name ?? e.Match.TeamBExternalName ?? "Đối thủ"}",
            PitchFee = e.PitchFee,
            WaterFee = e.WaterFee,
            RefereeFee = e.RefereeFee,
            Tang2Fee = e.Tang2Fee,
            TotalDue = e.MatchTotalPayable + e.Tang2Fee,
            ReceiptImageUrl = e.ReceiptImageUrl
        }).ToList();
        ViewBag.TransparentExpenses = transparentExpenses;

        // Tính tổng công nợ cá nhân gộp trên toàn CLB của user hiện tại
        var myPlayerIds = await _db.Players
            .AsNoTracking()
            .Where(p => p.TeamId == teamId && p.LinkedUserId == user.Id)
            .Select(p => p.Id)
            .ToListAsync();

        var matchShareAmounts = await _db.MatchExpenseShares
            .AsNoTracking()
            .Where(s => s.MatchExpense.TeamId == teamId
                        && s.PaymentStatus == ExpenseSharePaymentStatus.Unpaid
                        && s.TotalAmount > 0
                        && (s.LinkedUserId == user.Id || myPlayerIds.Contains(s.PlayerId)))
            .Select(s => s.TotalAmount)
            .ToListAsync();
        decimal matchSharesDebt = matchShareAmounts.Sum();

        var unpaidAllocations = await _db.MatchSettlementMemberAllocations
            .AsNoTracking()
            .Where(a => a.Settlement.TeamId == teamId
                        && a.PaymentStatus != PaymentStatus.Paid
                        && myPlayerIds.Contains(a.PlayerId))
            .Select(a => new { a.AdjustedAmount, a.AmountPaid })
            .ToListAsync();
        decimal settlementDebt = unpaidAllocations.Sum(a => Math.Max(0m, a.AdjustedAmount - a.AmountPaid));

        var fineAmounts = await _db.AttendanceRecords
            .AsNoTracking()
            .Where(r => r.Session.TeamId == teamId
                        && !r.IsPaid && !r.IsExempt && r.FineAmount > 0
                        && myPlayerIds.Contains(r.PlayerId))
            .Select(r => r.FineAmount)
            .ToListAsync();
        decimal finesDebt = fineAmounts.Sum();

        decimal totalPersonalDebt = matchSharesDebt + settlementDebt + finesDebt;
        string? qrUrl = null;
        string note = $"XBALL {(team?.Name ?? "CLB")} {(user.FullName ?? user.UserName ?? "TV")}".Trim();
        if (note.Length > 50) note = note[..50];

        bool hasBank = team != null && !string.IsNullOrWhiteSpace(team.BankCode) && !string.IsNullOrWhiteSpace(team.AccountNumber);
        if (hasBank && totalPersonalDebt > 0)
        {
            var cleanBank = team!.BankCode!.Trim();
            var cleanAcc = Regex.Replace(team.AccountNumber!.Trim(), @"\s+", "");
            var cleanHolder = (team.AccountHolderName ?? string.Empty).Trim();
            long amt = (long)Math.Round(totalPersonalDebt, 0);
            qrUrl = $"https://img.vietqr.io/image/{Uri.EscapeDataString(cleanBank)}-{Uri.EscapeDataString(cleanAcc)}-compact2.png" +
                    $"?amount={amt}&addInfo={Uri.EscapeDataString(note)}&accountName={Uri.EscapeDataString(cleanHolder)}";
        }

        ViewBag.PersonalDebtSummary = new PersonalConsolidatedDebtDto
        {
            MatchSharesDebt = matchSharesDebt,
            SettlementDebt = settlementDebt,
            AttendanceFinesDebt = finesDebt,
            HasBankSetup = hasBank,
            BankCode = team?.BankCode,
            AccountNumber = team?.AccountNumber,
            AccountHolderName = team?.AccountHolderName,
            VietQrUrl = qrUrl,
            TransferNote = note
        };

        return View(report);
    }

    // 4b. Đính ảnh hóa đơn sân/nước/tăng 2 cho khoản thu chi (Minh bạch toàn đội)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UploadExpenseReceipt(Guid matchExpenseId, IFormFile? receiptFile)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var expense = await _db.MatchExpenses.FirstOrDefaultAsync(e => e.Id == matchExpenseId);
        if (expense == null) return NotFound(new { success = false, message = "Không tìm thấy khoản chi." });

        if (!await _auth.HasFinanceAccessAsync(expense.TeamId, user.Id)) return Forbid();

        if (receiptFile == null || receiptFile.Length == 0)
            return BadRequest(new { success = false, message = "Vui lòng chọn file ảnh hóa đơn." });

        if (receiptFile.Length > 5 * 1024 * 1024)
            return BadRequest(new { success = false, message = "Dung lượng ảnh hóa đơn tối đa 5MB." });

        var ext = Path.GetExtension(receiptFile.FileName).ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp"))
            return BadRequest(new { success = false, message = "Chỉ hỗ trợ định dạng PNG, JPG, WEBP." });

        var webRoot = _env?.WebRootPath;
        if (string.IsNullOrEmpty(webRoot))
        {
            var hostEnv = HttpContext?.RequestServices?.GetService<IWebHostEnvironment>();
            webRoot = !string.IsNullOrEmpty(hostEnv?.WebRootPath)
                ? hostEnv.WebRootPath
                : Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        }

        var dir = Path.Combine(webRoot, "uploads", "receipts");
        Directory.CreateDirectory(dir);
        var fileName = $"receipt_{expense.Id:N}_{Guid.NewGuid().ToString("N")[..6]}{ext}";
        var fullPath = Path.Combine(dir, fileName);
        using (var fs = new FileStream(fullPath, FileMode.Create))
        {
            await receiptFile.CopyToAsync(fs);
        }

        expense.ReceiptImageUrl = $"/uploads/receipts/{fileName}";
        expense.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest" ||
            Request.Headers["Accept"].ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase))
        {
            return Json(new { success = true, receiptUrl = expense.ReceiptImageUrl, message = "Đã đính ảnh hóa đơn minh bạch!" });
        }

        TempData["Success"] = "Đã đính ảnh hóa đơn vào sổ quỹ minh bạch!";
        return RedirectToAction(nameof(TeamReport), new { teamId = expense.TeamId });
    }

    [HttpGet]
    public async Task<IActionResult> ExportCsv(Guid teamId, string? month)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        if (!await _auth.HasFinanceAccessAsync(teamId, user.Id))
            return Forbid();

        var csvBytes = await _finance.ExportTeamFinanceReportCsvAsync(teamId, month, user.Id);
        string filename = $"AloBall_QuyTran_{teamId:N}_{(string.IsNullOrEmpty(month) ? "All" : month)}.csv";

        return File(csvBytes, "text/csv; charset=utf-8", filename);
    }
}
