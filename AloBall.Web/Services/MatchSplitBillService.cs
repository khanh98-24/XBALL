using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Services;

public record BankOption(string Code, string Name);

public interface IMatchSplitBillService
{
    Task<MatchSplitBillPanelViewModel?> BuildMatchSplitBillPanelAsync(MatchGame match, Guid teamId, string baseMatchUrl, AttendanceSession? attendanceSession = null);
    Task<(bool Success, string Message, MatchExpense? Expense)> SaveMatchSplitBillAsync(MatchSplitBillInput input, string managerUserId);
    Task<(bool Success, string Message, ExpenseSharePaymentStatus? NewStatus, DateTime? PaidAt)> ToggleSharePaymentAsync(Guid matchId, Guid shareId, string managerUserId);
    Task<(bool Success, string Message)> SaveClubBankInfoAsync(Guid teamId, string? bankCode, string? accountNumber, string? accountHolderName, string managerUserId);
}

public class MatchSplitBillService : IMatchSplitBillService
{
    public static readonly IReadOnlyList<BankOption> SupportedBanks = new List<BankOption>
    {
        new("VCB", "Vietcombank (VCB)"),
        new("TCB", "Techcombank (TCB)"),
        new("MBBank", "MB Bank (MBBank)"),
        new("BIDV", "BIDV"),
        new("ACB", "ACB"),
        new("TPBank", "TPBank"),
        new("VPBank", "VPBank"),
        new("VietinBank", "VietinBank"),
        new("Sacombank", "Sacombank"),
        new("VIB", "VIB"),
        new("MSB", "MSB"),
        new("HDBank", "HDBank"),
        new("OCB", "OCB")
    };

    private readonly ApplicationDbContext _db;
    private readonly ITeamAuthorizationService _auth;

    public MatchSplitBillService(ApplicationDbContext db, ITeamAuthorizationService auth)
    {
        _db = db;
        _auth = auth;
    }

    public static decimal GetTeamShareMultiplier(string? splitRatio) => splitRatio?.Trim() switch
    {
        "50-50" => 0.50m,
        "60-40" => 0.60m,
        "40-60" => 0.40m,
        "70-30" => 0.70m,
        "30-70" => 0.30m,
        _ => 1.00m
    };

    public static string NormalizeSplitRatio(string? splitRatio) => splitRatio?.Trim() switch
    {
        "50-50" or "60-40" or "40-60" or "70-30" or "30-70" => splitRatio.Trim(),
        _ => "100"
    };

    public static string GetSplitRatioLabel(string? splitRatio) => splitRatio?.Trim() switch
    {
        "50-50" => "Chia đôi 50-50 (Đội trả 50%)",
        "60-40" => "Kèo 60-40 (Đội trả 60%)",
        "40-60" => "Kèo 60-40 (Đội trả 40%)",
        "70-30" => "Kèo 70-30 (Đội trả 70%)",
        "30-70" => "Kèo 70-30 (Đội trả 30%)",
        _ => "100% đội chịu"
    };

    public static decimal RoundToNearest1000(decimal amount)
    {
        if (amount <= 0m) return 0m;
        return Math.Round(amount / 1000m, 0, MidpointRounding.AwayFromZero) * 1000m;
    }

    /// <summary>
    /// Chia tổng tiền chính xác cho danh sách cầu thủ sao cho Tổng phân bổ == Tổng chi (AB-02).
    /// Nếu chia hết ở đơn vị đồng (VD: 101.000đ / 2 = 50.500đ), mỗi người nhận đúng số chia;
    /// nếu còn số dư lẻ 1đ (VD: 1.000đ / 3), phân bổ +1đ cho các suất đầu tiên để tổng khớp 100%.
    /// </summary>
    public static Dictionary<Guid, decimal> DistributeExact(decimal totalAmount, IReadOnlyList<Guid> playerIds)
    {
        var result = new Dictionary<Guid, decimal>();
        if (playerIds.Count == 0 || totalAmount <= 0m)
        {
            foreach (var id in playerIds) result[id] = 0m;
            return result;
        }

        long totalInt = (long)Math.Round(totalAmount, 0, MidpointRounding.AwayFromZero);
        long baseShare = totalInt / playerIds.Count;
        long remainder = totalInt - (baseShare * playerIds.Count);

        for (int i = 0; i < playerIds.Count; i++)
        {
            result[playerIds[i]] = baseShare + (i < remainder ? 1m : 0m);
        }

        return result;
    }

    public static string StripVietnameseDiacritics(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var decomposed = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (c == 'đ') sb.Append('d');
            else if (c == 'Đ') sb.Append('D');
            else sb.Append(c);
        }
        var ascii = Regex.Replace(sb.ToString().Normalize(NormalizationForm.FormC), @"[^a-zA-Z0-9\s]", " ");
        return Regex.Replace(ascii, @"\s+", " ").Trim();
    }

    public static string BuildTransferNote(Guid matchId, string playerName)
    {
        var shortMatch = matchId.ToString("N")[..6].ToUpperInvariant();
        var cleanName = StripVietnameseDiacritics(playerName).ToUpperInvariant();
        var note = string.IsNullOrEmpty(cleanName) ? $"XBALL M{shortMatch}" : $"XBALL M{shortMatch} {cleanName}";
        return note.Length > 50 ? note[..50].Trim() : note;
    }

    public static string? BuildVietQrUrl(string? bankCode, string? accountNumber, string? accountHolderName, decimal amount, Guid matchId, string playerName)
    {
        if (string.IsNullOrWhiteSpace(bankCode) || string.IsNullOrWhiteSpace(accountNumber) || amount <= 0m)
            return null;

        var cleanBank = bankCode.Trim();
        var cleanAcc = Regex.Replace(accountNumber.Trim(), @"\s+", "");
        if (string.IsNullOrEmpty(cleanAcc)) return null;

        var cleanHolder = string.IsNullOrWhiteSpace(accountHolderName)
            ? string.Empty
            : StripVietnameseDiacritics(accountHolderName).ToUpperInvariant();
        var amountInt = (long)Math.Round(amount, 0, MidpointRounding.AwayFromZero);
        var note = BuildTransferNote(matchId, playerName);

        return $"https://img.vietqr.io/image/{Uri.EscapeDataString(cleanBank)}-{Uri.EscapeDataString(cleanAcc)}-compact2.png" +
               $"?amount={amountInt}&addInfo={Uri.EscapeDataString(note)}&accountName={Uri.EscapeDataString(cleanHolder)}";
    }

    public async Task<(bool Success, string Message)> SaveClubBankInfoAsync(
        Guid teamId, string? bankCode, string? accountNumber, string? accountHolderName, string managerUserId)
    {
        if (!await _auth.HasFinanceAccessAsync(teamId, managerUserId))
            return (false, "Chỉ Đội trưởng / Quản lý mới được cấu hình tài khoản ngân hàng của CLB.");

        var team = await _db.Teams.FindAsync(teamId);
        if (team == null) return (false, "Đội bóng không tồn tại.");

        var cleanBank = bankCode?.Trim();
        var cleanAcc = string.IsNullOrWhiteSpace(accountNumber) ? null : Regex.Replace(accountNumber.Trim(), @"\s+", "");
        var cleanHolder = string.IsNullOrWhiteSpace(accountHolderName) ? null : accountHolderName.Trim().ToUpperInvariant();

        if (string.IsNullOrWhiteSpace(cleanBank) || string.IsNullOrWhiteSpace(cleanAcc))
            return (false, "Vui lòng chọn ngân hàng và nhập số tài khoản hợp lệ.");

        if (!Regex.IsMatch(cleanAcc, @"^[a-zA-Z0-9]{4,35}$"))
            return (false, "Số tài khoản chỉ gồm chữ hoặc số (từ 4 đến 35 ký tự).");

        team.BankCode = cleanBank;
        team.AccountNumber = cleanAcc;
        team.AccountHolderName = cleanHolder;
        await _db.SaveChangesAsync();

        return (true, $"Đã lưu tài khoản nhận tiền ({cleanBank} - {cleanAcc}) cho {team.Name}.");
    }

    public async Task<(bool Success, string Message, MatchExpense? Expense)> SaveMatchSplitBillAsync(MatchSplitBillInput input, string managerUserId)
    {
        if (!await _auth.HasFinanceAccessAsync(input.TeamId, managerUserId))
            return (false, "Chỉ Đội trưởng / Thủ quỹ mới được phép lưu bảng chia tiền sân.", null);

        var match = await _db.Matches.FirstOrDefaultAsync(m => m.Id == input.MatchId);
        if (match == null)
            return (false, "Trận đấu không tồn tại.", null);

        if (match.TeamAId != input.TeamId && match.TeamBId != input.TeamId)
            return (false, "Đội bóng không thuộc trận đấu này.", null);

        if (input.PitchFee < 0 || input.WaterFee < 0 || input.RefereeFee < 0 || input.Tang2Fee < 0)
            return (false, "Các khoản chi phí không được mang giá trị âm.", null);

        var matchSet = input.MatchParticipantPlayerIds.Distinct().ToHashSet();
        var tang2Set = input.Tang2ParticipantPlayerIds.Distinct().ToHashSet();
        var allSelectedIds = matchSet.Union(tang2Set).ToHashSet();

        if (!allSelectedIds.Any())
            return (false, "Vui lòng chọn ít nhất 1 cầu thủ tham gia để chia tiền.", null);

        var teamPlayers = await _db.Players
            .Where(p => p.TeamId == input.TeamId && allSelectedIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id);

        if (teamPlayers.Count != allSelectedIds.Count)
            return (false, "Danh sách có cầu thủ không thuộc CLB.", null);

        var splitRatio = NormalizeSplitRatio(input.SplitRatio);
        var multiplier = GetTeamShareMultiplier(splitRatio);
        var stadiumBill = input.PitchFee + input.WaterFee + input.RefereeFee;
        var matchTotalPayable = Math.Round(stadiumBill * multiplier, 0, MidpointRounding.AwayFromZero);

        if (matchTotalPayable > 0 && matchSet.Count == 0)
            return (false, "Có chi phí sân/nước/trọng tài nên cần chọn ít nhất 1 người đá sân (Tăng 1).", null);

        if (input.Tang2Fee > 0 && tang2Set.Count == 0)
            return (false, "Đã nhập tiền Tăng 2, vui lòng chọn ít nhất 1 người tham gia Tăng 2.", null);

        var orderedMatchIds = matchSet.OrderBy(id => teamPlayers[id].KitNumber ?? 999).ThenBy(id => teamPlayers[id].FullName).ToList();
        var orderedTang2Ids = tang2Set.OrderBy(id => teamPlayers[id].KitNumber ?? 999).ThenBy(id => teamPlayers[id].FullName).ToList();

        var matchDistribution = DistributeExact(matchTotalPayable, orderedMatchIds);
        var tang2Distribution = DistributeExact(input.Tang2Fee, orderedTang2Ids);

        var matchPerPerson = orderedMatchIds.Count > 0 ? Math.Round(matchTotalPayable / orderedMatchIds.Count, 0, MidpointRounding.AwayFromZero) : 0m;
        var tang2PerPerson = (input.Tang2Fee > 0 && orderedTang2Ids.Count > 0) ? Math.Round(input.Tang2Fee / orderedTang2Ids.Count, 0, MidpointRounding.AwayFromZero) : 0m;

        var expense = await _db.MatchExpenses
            .Include(e => e.Shares)
            .FirstOrDefaultAsync(e => e.MatchId == input.MatchId && e.TeamId == input.TeamId);

        var previousSharesByPlayer = expense?.Shares.ToDictionary(s => s.PlayerId) ?? new Dictionary<Guid, MatchExpenseShare>();

        if (expense == null)
        {
            expense = new MatchExpense
            {
                MatchId = input.MatchId,
                TeamId = input.TeamId,
                CreatedByUserId = managerUserId,
                CreatedAt = DateTime.UtcNow
            };
            _db.MatchExpenses.Add(expense);
        }

        expense.PitchFee = input.PitchFee;
        expense.WaterFee = input.WaterFee;
        expense.RefereeFee = input.RefereeFee;
        expense.SplitRatio = splitRatio;
        expense.Tang2Fee = input.Tang2Fee;
        expense.MatchTotalPayable = matchTotalPayable;
        expense.MatchPerPersonShare = matchPerPerson;
        expense.Tang2PerPersonShare = tang2PerPerson;
        expense.Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        expense.UpdatedAt = DateTime.UtcNow;

        // Xóa share của những người bị bỏ tích hoàn toàn khỏi cả Tăng 1 và Tăng 2
        var toRemove = expense.Shares.Where(s => !allSelectedIds.Contains(s.PlayerId)).ToList();
        foreach (var rem in toRemove)
        {
            _db.MatchExpenseShares.Remove(rem);
        }

        foreach (var playerId in allSelectedIds)
        {
            var player = teamPlayers[playerId];
            bool inMatch = matchSet.Contains(playerId);
            bool inTang2 = tang2Set.Contains(playerId);
            decimal matchAmt = inMatch && matchDistribution.TryGetValue(playerId, out var ma) ? ma : 0m;
            decimal tang2Amt = inTang2 && tang2Distribution.TryGetValue(playerId, out var ta) ? ta : 0m;
            decimal totalAmt = matchAmt + tang2Amt;

            if (previousSharesByPlayer.TryGetValue(playerId, out var existing))
            {
                bool amountChanged = existing.TotalAmount != totalAmt;
                existing.LinkedUserId = player.LinkedUserId;
                existing.ParticipatesInMatch = inMatch;
                existing.ParticipatesInTang2 = inTang2;
                existing.MatchAmount = matchAmt;
                existing.Tang2Amount = tang2Amt;
                existing.TotalAmount = totalAmt;

                // Giữ nguyên trạng thái Đã thu nếu số tiền không thay đổi
                if (amountChanged)
                {
                    existing.PaymentStatus = ExpenseSharePaymentStatus.Unpaid;
                    existing.PaidAt = null;
                    existing.MarkedByUserId = null;
                }
            }
            else
            {
                var share = new MatchExpenseShare
                {
                    MatchExpenseId = expense.Id,
                    PlayerId = playerId,
                    LinkedUserId = player.LinkedUserId,
                    ParticipatesInMatch = inMatch,
                    ParticipatesInTang2 = inTang2,
                    MatchAmount = matchAmt,
                    Tang2Amount = tang2Amt,
                    TotalAmount = totalAmt,
                    PaymentStatus = ExpenseSharePaymentStatus.Unpaid
                };
                expense.Shares.Add(share);
                _db.MatchExpenseShares.Add(share);
            }
        }

        await _db.SaveChangesAsync();

        // Đồng bộ sổ thu thống nhất sang MatchSettlement (AB-01)
        await SyncExpenseToCanonicalSettlementAsync(match, expense, managerUserId);

        return (true, $"Đã chia tiền thành công ({matchPerPerson:N0}đ/người đá sân{(tang2PerPerson > 0 ? $", +{tang2PerPerson:N0}đ Tăng 2" : "")}).", expense);
    }

    private async Task SyncExpenseToCanonicalSettlementAsync(MatchGame match, MatchExpense expense, string managerUserId)
    {
        var settlement = await _db.MatchSettlements
            .Include(s => s.Items)
            .Include(s => s.Allocations)
                .ThenInclude(a => a.Payments)
            .FirstOrDefaultAsync(s => s.MatchId == match.Id && s.TeamId == expense.TeamId);

        var activeShares = expense.Shares.ToList();
        decimal grandTotal = activeShares.Sum(s => s.TotalAmount);
        int participantCount = activeShares.Count;

        if (settlement == null)
        {
            settlement = new MatchSettlement
            {
                MatchId = match.Id,
                TeamId = expense.TeamId,
                SettlementDate = match.MatchDateTime,
                Status = SettlementStatus.Confirmed,
                ConfirmedAt = DateTime.UtcNow,
                ConfirmedByUserId = managerUserId
            };
            _db.MatchSettlements.Add(settlement);
        }

        settlement.TotalPitchCost = expense.PitchFee;
        settlement.TotalRefereeCost = expense.RefereeFee;
        settlement.TotalOtherExpenses = expense.WaterFee + expense.Tang2Fee;
        settlement.TotalAmount = grandTotal;
        settlement.ParticipantCount = participantCount;
        settlement.PerPersonShare = participantCount > 0 ? Math.Round(grandTotal / participantCount, 0, MidpointRounding.AwayFromZero) : 0m;
        settlement.Notes = expense.Notes;

        // Cập nhật danh mục chi phí
        var oldItems = settlement.Items.ToList();
        if (oldItems.Count > 0) _db.MatchSettlementItems.RemoveRange(oldItems);
        if (expense.PitchFee > 0)
            _db.MatchSettlementItems.Add(new MatchSettlementItem { SettlementId = settlement.Id, Category = SettlementExpenseCategory.Pitch, Description = $"Tiền sân ({GetSplitRatioLabel(expense.SplitRatio)})", Amount = expense.MatchTotalPayable - expense.WaterFee - expense.RefereeFee > 0 ? expense.MatchTotalPayable - Math.Round((expense.WaterFee + expense.RefereeFee) * GetTeamShareMultiplier(expense.SplitRatio), 0) : expense.MatchTotalPayable });
        if (expense.WaterFee > 0)
            _db.MatchSettlementItems.Add(new MatchSettlementItem { SettlementId = settlement.Id, Category = SettlementExpenseCategory.Refreshment, Description = "Nước uống / Bóng / Phụ phí", Amount = Math.Round(expense.WaterFee * GetTeamShareMultiplier(expense.SplitRatio), 0) });
        if (expense.RefereeFee > 0)
            _db.MatchSettlementItems.Add(new MatchSettlementItem { SettlementId = settlement.Id, Category = SettlementExpenseCategory.Referee, Description = "Trọng tài", Amount = Math.Round(expense.RefereeFee * GetTeamShareMultiplier(expense.SplitRatio), 0) });
        if (expense.Tang2Fee > 0)
            _db.MatchSettlementItems.Add(new MatchSettlementItem { SettlementId = settlement.Id, Category = SettlementExpenseCategory.Other, Description = "Tăng 2 hậu trận", Amount = expense.Tang2Fee });

        var existingAllocByPlayer = settlement.Allocations.ToDictionary(a => a.PlayerId);
        var activePlayerIds = activeShares.Select(s => s.PlayerId).ToHashSet();

        foreach (var removed in settlement.Allocations.Where(a => !activePlayerIds.Contains(a.PlayerId)).ToList())
        {
            if (!removed.Payments.Any(p => !p.IsReversed))
            {
                _db.MatchSettlementMemberAllocations.Remove(removed);
            }
        }

        foreach (var share in activeShares)
        {
            if (existingAllocByPlayer.TryGetValue(share.PlayerId, out var alloc))
            {
                alloc.CalculatedAmount = share.TotalAmount;
                alloc.AdjustedAmount = share.TotalAmount;
                decimal paid = alloc.Payments.Where(p => !p.IsReversed).Sum(p => p.Amount);
                alloc.AmountPaid = paid;
                alloc.PaymentStatus = paid >= alloc.AdjustedAmount && alloc.AdjustedAmount > 0
                    ? PaymentStatus.Paid
                    : (paid > 0 ? PaymentStatus.PartiallyPaid : PaymentStatus.Unpaid);

                // Giữ đồng bộ trạng thái ngược lại về MatchExpenseShare
                share.PaymentStatus = alloc.PaymentStatus == PaymentStatus.Paid
                    ? ExpenseSharePaymentStatus.Paid
                    : ExpenseSharePaymentStatus.Unpaid;
            }
            else
            {
                var allocNew = new MatchSettlementMemberAllocation
                {
                    SettlementId = settlement.Id,
                    PlayerId = share.PlayerId,
                    CalculatedAmount = share.TotalAmount,
                    AdjustedAmount = share.TotalAmount,
                    AmountPaid = share.PaymentStatus == ExpenseSharePaymentStatus.Paid ? share.TotalAmount : 0m,
                    PaymentStatus = share.PaymentStatus == ExpenseSharePaymentStatus.Paid ? PaymentStatus.Paid : PaymentStatus.Unpaid
                };
                settlement.Allocations.Add(allocNew);
                _db.MatchSettlementMemberAllocations.Add(allocNew);
            }
        }

        await _db.SaveChangesAsync();
    }

    public async Task<(bool Success, string Message, ExpenseSharePaymentStatus? NewStatus, DateTime? PaidAt)> ToggleSharePaymentAsync(
        Guid matchId, Guid shareId, string managerUserId)
    {
        var share = await _db.MatchExpenseShares
            .Include(s => s.MatchExpense)
            .Include(s => s.Player)
            .FirstOrDefaultAsync(s => s.Id == shareId && s.MatchExpense.MatchId == matchId);

        if (share == null)
            return (false, "Không tìm thấy khoản chia tiền của cầu thủ.", null, null);

        if (!await _auth.HasFinanceAccessAsync(share.MatchExpense.TeamId, managerUserId))
            return (false, "Chỉ Đội trưởng / Quản lý mới được xác nhận Đã thu tiền.", null, null);

        var settlement = await _db.MatchSettlements
            .Include(s => s.Allocations)
                .ThenInclude(a => a.Payments)
            .FirstOrDefaultAsync(s => s.MatchId == matchId && s.TeamId == share.MatchExpense.TeamId);

        if (settlement == null)
        {
            var matchObj = await _db.Matches.FindAsync(matchId);
            var fullExpense = await _db.MatchExpenses.Include(e => e.Shares).FirstOrDefaultAsync(e => e.Id == share.MatchExpenseId);
            if (matchObj != null && fullExpense != null)
            {
                await SyncExpenseToCanonicalSettlementAsync(matchObj, fullExpense, managerUserId);
                settlement = await _db.MatchSettlements
                    .Include(s => s.Allocations)
                        .ThenInclude(a => a.Payments)
                    .FirstOrDefaultAsync(s => s.MatchId == matchId && s.TeamId == share.MatchExpense.TeamId);
            }
        }

        var alloc = settlement?.Allocations.FirstOrDefault(a => a.PlayerId == share.PlayerId);

        if (share.PaymentStatus == ExpenseSharePaymentStatus.Unpaid)
        {
            share.PaymentStatus = ExpenseSharePaymentStatus.Paid;
            share.PaidAt = DateTime.UtcNow;
            share.MarkedByUserId = managerUserId;

            if (alloc != null)
            {
                decimal currentPaid = alloc.Payments.Where(p => !p.IsReversed).Sum(p => p.Amount);
                decimal delta = alloc.AdjustedAmount - currentPaid;
                if (delta > 0m)
                {
                    _db.MatchSettlementPayments.Add(new MatchSettlementPayment
                    {
                        AllocationId = alloc.Id,
                        Amount = delta,
                        PaymentDate = DateTime.UtcNow,
                        PaymentMethod = PaymentMethod.BankTransfer,
                        Note = "Xác nhận thu tiền từ Matchday",
                        RecordedByUserId = managerUserId,
                        CreatedAt = DateTime.UtcNow
                    });
                }
                alloc.AmountPaid = alloc.AdjustedAmount;
                alloc.LastPaymentDate = DateTime.UtcNow;
                alloc.PaymentStatus = PaymentStatus.Paid;
            }
        }
        else
        {
            share.PaymentStatus = ExpenseSharePaymentStatus.Unpaid;
            share.PaidAt = null;
            share.MarkedByUserId = managerUserId;

            if (alloc != null)
            {
                foreach (var p in alloc.Payments.Where(p => !p.IsReversed))
                {
                    p.IsReversed = true;
                    p.ReversalReason = "Chuyển về Chưa đóng từ Matchday";
                    p.ReversedAt = DateTime.UtcNow;
                    p.ReversedByUserId = managerUserId;
                }
                alloc.AmountPaid = 0m;
                alloc.PaymentStatus = PaymentStatus.Unpaid;
            }
        }

        await _db.SaveChangesAsync();

        var msg = share.PaymentStatus == ExpenseSharePaymentStatus.Paid
            ? $"Đã xác nhận {share.Player.FullName} đóng {share.TotalAmount:N0}đ."
            : $"Đã chuyển {share.Player.FullName} về trạng thái Chưa đóng.";

        return (true, msg, share.PaymentStatus, share.PaidAt);
    }

    public async Task<MatchSplitBillPanelViewModel?> BuildMatchSplitBillPanelAsync(
        MatchGame match, Guid teamId, string baseMatchUrl, AttendanceSession? attendanceSession = null)
    {
        var team = await _db.Teams.FindAsync(teamId);
        if (team == null) return null;

        var expense = await _db.MatchExpenses
            .Include(e => e.Shares).ThenInclude(s => s.Player)
            .FirstOrDefaultAsync(e => e.MatchId == match.Id && e.TeamId == teamId);

        var players = await _db.Players
            .Where(p => p.TeamId == teamId && p.IsActive)
            .OrderBy(p => p.KitNumber ?? 999)
            .ThenBy(p => p.FullName)
            .ToListAsync();

        // Đảm bảo hiển thị đủ cả cầu thủ trong share cũ nếu đã bị đánh dấu inactive
        if (expense != null)
        {
            var activeIds = players.Select(p => p.Id).ToHashSet();
            foreach (var s in expense.Shares)
            {
                if (!activeIds.Contains(s.PlayerId) && s.Player != null)
                    players.Add(s.Player);
            }
        }

        var attByPlayer = attendanceSession?.Records.ToDictionary(r => r.PlayerId) ?? new Dictionary<Guid, AttendanceRecord>();
        var lineupIds = match.Lineups.Where(l => l.TeamId == teamId).Select(l => l.PlayerId).ToHashSet();
        var existingSharesByPlayer = expense?.Shares.ToDictionary(s => s.PlayerId) ?? new Dictionary<Guid, MatchExpenseShare>();

        // Gợi ý phí sân & trọng tài từ booking đã chốt nếu chưa tạo MatchExpense
        decimal defaultPitchFee = 0m;
        decimal defaultRefFee = 0m;
        if (expense == null)
        {
            var pitchOffer = await _db.PitchBookingOffers
                .Where(o => o.Request.MatchId == match.Id && o.Request.TeamId == teamId
                         && o.Request.Status == PitchBookingStatus.Confirmed && o.Status == PitchBookingOfferStatus.Accepted)
                .Select(o => (decimal?)o.TotalPriceVND)
                .FirstOrDefaultAsync();
            defaultPitchFee = pitchOffer ?? 0m;

            var refProposal = await _db.RefereeProposals
                .Where(p => p.Request.MatchId == match.Id && p.Request.TeamId == teamId
                         && p.Request.Status == RefereeRequestStatus.Confirmed && p.Status == RefereeProposalStatus.Accepted)
                .Select(p => (decimal?)p.TotalPriceVND)
                .FirstOrDefaultAsync();
            defaultRefFee = refProposal ?? 0m;
        }

        var candidates = new List<MatchSplitBillCandidateRow>();
        foreach (var p in players)
        {
            attByPlayer.TryGetValue(p.Id, out var att);
            bool inMatch;
            bool inTang2 = false;
            string hint = "Trong danh sách đội";

            if (existingSharesByPlayer.TryGetValue(p.Id, out var sh))
            {
                inMatch = sh.ParticipatesInMatch;
                inTang2 = sh.ParticipatesInTang2;
            }
            else
            {
                bool isPresent = att != null && att.Actual == ActualStatus.Present;
                bool isAttending = att != null && att.Response == ResponseStatus.Attending;
                bool inLineup = lineupIds.Contains(p.Id);
                inMatch = isPresent || isAttending || inLineup;
            }

            if (att != null && att.Actual == ActualStatus.Present) hint = "Đã check-in có mặt";
            else if (att != null && att.Response == ResponseStatus.Attending) hint = "Báo có mặt";
            else if (lineupIds.Contains(p.Id)) hint = "Trong đội hình";
            else if (att != null && att.Response == ResponseStatus.Excused) hint = "Xin nghỉ";

            candidates.Add(new MatchSplitBillCandidateRow
            {
                PlayerId = p.Id,
                FullName = p.FullName,
                KitNumber = p.KitNumber,
                Position = p.Position,
                IsClaimed = !string.IsNullOrEmpty(p.LinkedUserId),
                InMatch = inMatch,
                InTang2 = inTang2,
                AttendanceHint = hint
            });
        }

        // Đọc sổ thu thống nhất từ MatchSettlement nếu đã có (AB-01)
        var canonicalSettlement = await _db.MatchSettlements
            .Include(s => s.Allocations)
                .ThenInclude(a => a.Payments)
            .Include(s => s.Allocations)
                .ThenInclude(a => a.Player)
            .FirstOrDefaultAsync(s => s.MatchId == match.Id && s.TeamId == teamId);

        var canonicalByPlayer = canonicalSettlement?.Allocations.ToDictionary(a => a.PlayerId)
            ?? new Dictionary<Guid, MatchSettlementMemberAllocation>();

        var shareRows = new List<MatchSplitBillShareRow>();
        if (expense != null)
        {
            foreach (var s in expense.Shares.OrderBy(x => x.PaymentStatus).ThenBy(x => x.Player.KitNumber ?? 999).ThenBy(x => x.Player.FullName))
            {
                var pName = s.Player?.FullName ?? "Cầu thủ";
                bool hasCanonical = canonicalByPlayer.TryGetValue(s.PlayerId, out var canonicalAlloc);
                decimal canonicalDue = hasCanonical ? canonicalAlloc!.AdjustedAmount : s.TotalAmount;
                decimal canonicalPaid = hasCanonical
                    ? canonicalAlloc!.Payments.Where(p => !p.IsReversed).Sum(p => p.Amount)
                    : (s.PaymentStatus == ExpenseSharePaymentStatus.Paid ? s.TotalAmount : 0m);
                var effectiveStatus = hasCanonical
                    ? (canonicalPaid >= canonicalDue && canonicalDue > 0 ? ExpenseSharePaymentStatus.Paid : ExpenseSharePaymentStatus.Unpaid)
                    : s.PaymentStatus;

                shareRows.Add(new MatchSplitBillShareRow
                {
                    ShareId = s.Id,
                    PlayerId = s.PlayerId,
                    FullName = pName,
                    KitNumber = s.Player?.KitNumber,
                    Position = s.Player?.Position,
                    IsClaimed = !string.IsNullOrEmpty(s.Player?.LinkedUserId ?? s.LinkedUserId),
                    LinkedUserId = s.Player?.LinkedUserId ?? s.LinkedUserId,
                    ParticipatesInMatch = s.ParticipatesInMatch,
                    ParticipatesInTang2 = s.ParticipatesInTang2,
                    MatchAmount = s.MatchAmount,
                    Tang2Amount = s.Tang2Amount,
                    TotalAmount = canonicalDue,
                    AmountPaid = canonicalPaid,
                    HasCanonicalPaidAmount = true,
                    PaymentStatus = effectiveStatus,
                    PaidAt = hasCanonical ? canonicalAlloc!.LastPaymentDate : s.PaidAt,
                    VietQrUrl = BuildVietQrUrl(team.BankCode, team.AccountNumber, team.AccountHolderName, Math.Max(0m, canonicalDue - canonicalPaid) > 0 ? canonicalDue - canonicalPaid : canonicalDue, match.Id, pName),
                    TransferNote = BuildTransferNote(match.Id, pName)
                });
            }
        }
        else if (canonicalSettlement != null && canonicalSettlement.Allocations.Any())
        {
            foreach (var a in canonicalSettlement.Allocations.OrderBy(x => x.PaymentStatus).ThenBy(x => x.Player?.KitNumber ?? 999).ThenBy(x => x.Player?.FullName))
            {
                var pName = a.Player?.FullName ?? "Cầu thủ";
                decimal paid = a.Payments.Where(p => !p.IsReversed).Sum(p => p.Amount);
                var status = paid >= a.AdjustedAmount && a.AdjustedAmount > 0 ? ExpenseSharePaymentStatus.Paid : ExpenseSharePaymentStatus.Unpaid;
                shareRows.Add(new MatchSplitBillShareRow
                {
                    ShareId = a.Id,
                    PlayerId = a.PlayerId,
                    FullName = pName,
                    KitNumber = a.Player?.KitNumber,
                    Position = a.Player?.Position,
                    IsClaimed = !string.IsNullOrEmpty(a.Player?.LinkedUserId),
                    LinkedUserId = a.Player?.LinkedUserId,
                    ParticipatesInMatch = true,
                    ParticipatesInTang2 = false,
                    MatchAmount = a.AdjustedAmount,
                    Tang2Amount = 0m,
                    TotalAmount = a.AdjustedAmount,
                    AmountPaid = paid,
                    HasCanonicalPaidAmount = true,
                    PaymentStatus = status,
                    PaidAt = a.LastPaymentDate,
                    VietQrUrl = BuildVietQrUrl(team.BankCode, team.AccountNumber, team.AccountHolderName, Math.Max(0m, a.AdjustedAmount - paid) > 0 ? a.AdjustedAmount - paid : a.AdjustedAmount, match.Id, pName),
                    TransferNote = BuildTransferNote(match.Id, pName)
                });
            }
        }

        var vm = new MatchSplitBillPanelViewModel
        {
            MatchId = match.Id,
            TeamId = teamId,
            TeamName = team.Name,
            ExpenseId = expense?.Id ?? canonicalSettlement?.Id,
            PitchFee = expense?.PitchFee ?? canonicalSettlement?.TotalPitchCost ?? defaultPitchFee,
            WaterFee = expense?.WaterFee ?? 0m,
            RefereeFee = expense?.RefereeFee ?? canonicalSettlement?.TotalRefereeCost ?? defaultRefFee,
            SplitRatio = expense?.SplitRatio ?? "100",
            Tang2Fee = expense?.Tang2Fee ?? 0m,
            MatchTotalPayable = expense?.MatchTotalPayable ?? canonicalSettlement?.TotalAmount ?? 0m,
            MatchPerPersonShare = expense?.MatchPerPersonShare ?? canonicalSettlement?.PerPersonShare ?? 0m,
            Tang2PerPersonShare = expense?.Tang2PerPersonShare ?? 0m,
            Notes = expense?.Notes ?? canonicalSettlement?.Notes,
            BankCode = team.BankCode,
            AccountNumber = team.AccountNumber,
            AccountHolderName = team.AccountHolderName,
            Shares = shareRows,
            Candidates = candidates
        };

        if (expense != null)
        {
            vm.ZaloCollectionText = BuildZaloCollectionMessage(match, team, expense, shareRows, baseMatchUrl);
        }

        return vm;
    }

    public static string BuildZaloCollectionMessage(
        MatchGame match, Team team, MatchExpense expense, IReadOnlyList<MatchSplitBillShareRow> shares, string matchUrl)
    {
        var sb = new StringBuilder();
        var opponent = match.Category == MatchCategory.Internal
            ? "Nội bộ"
            : (!string.IsNullOrEmpty(match.TeamBExternalName) ? match.TeamBExternalName : match.TeamB?.Name ?? "Đối thủ");

        sb.AppendLine($"💸 CHIA TIỀN SÂN & VIETQR - {team.Name.ToUpperInvariant()}");
        sb.AppendLine($"⚽ Trận: {team.Name} vs {opponent} ({match.MatchDateTime:HH:mm · dd/MM/yyyy})");
        sb.AppendLine($"🏟 Sân: {match.PitchName}");
        sb.AppendLine($"📊 Tiền sân/nước/TT ({GetSplitRatioLabel(expense.SplitRatio)}): {expense.MatchPerPersonShare:N0}đ/người");
        if (expense.Tang2Fee > 0 && expense.Tang2PerPersonShare > 0)
        {
            sb.AppendLine($"🍻 Tăng 2 hậu trận (chỉ tính người tham gia): {expense.Tang2PerPersonShare:N0}đ/người");
        }

        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(team.BankCode) && !string.IsNullOrWhiteSpace(team.AccountNumber))
        {
            sb.AppendLine($"🏦 CK: {team.BankCode} - {team.AccountNumber}" + (!string.IsNullOrWhiteSpace(team.AccountHolderName) ? $" ({team.AccountHolderName})" : ""));
            sb.AppendLine($"📝 Nội dung CK: XBALL M{match.Id.ToString("N")[..6].ToUpperInvariant()} [Tên bạn]");
        }
        else
        {
            sb.AppendLine("🏦 CK: Đóng trực tiếp cho Đội trưởng / Thủ quỹ");
        }

        var paid = shares.Where(s => s.PaymentStatus == ExpenseSharePaymentStatus.Paid).ToList();
        var unpaid = shares.Where(s => s.PaymentStatus == ExpenseSharePaymentStatus.Unpaid).ToList();

        sb.AppendLine();
        sb.AppendLine($"✅ ĐÃ ĐÓNG ({paid.Count}):");
        if (paid.Any())
        {
            for (int i = 0; i < paid.Count; i++)
                sb.AppendLine($"{i + 1}. {paid[i].FullName} ({paid[i].TotalAmount:N0}đ)");
        }
        else sb.AppendLine("(Chưa có)");

        sb.AppendLine();
        sb.AppendLine($"⏳ CHƯA ĐÓNG ({unpaid.Count}):");
        if (unpaid.Any())
        {
            for (int i = 0; i < unpaid.Count; i++)
            {
                var u = unpaid[i];
                var tag = u.ParticipatesInTang2 ? (u.ParticipatesInMatch ? " [Sân + Tăng 2]" : " [Chỉ Tăng 2]") : "";
                sb.AppendLine($"{i + 1}. {u.FullName} - {u.TotalAmount:N0}đ{tag}");
            }
        }
        else sb.AppendLine("🎉 Tất cả đã đóng đủ!");

        sb.AppendLine();
        sb.AppendLine("👉 Bấm link để mở đúng mã QR VietQR số tiền của bạn:");
        sb.AppendLine(matchUrl);

        return sb.ToString();
    }

    public static MatchExpense BuildPreFilledExpense(
        Guid matchId,
        Guid teamId,
        decimal pitchFee,
        decimal refereeFee,
        string splitRatio,
        string notes,
        string createdByUserId,
        IEnumerable<Player> activePlayers)
    {
        var playersList = activePlayers.ToList();
        var normRatio = NormalizeSplitRatio(splitRatio);
        decimal teamShare = Math.Round((pitchFee + refereeFee) * GetTeamShareMultiplier(normRatio), 0, MidpointRounding.AwayFromZero);
        decimal perPerson = playersList.Count > 0 ? RoundToNearest1000(teamShare / playersList.Count) : teamShare;

        var expense = new MatchExpense
        {
            MatchId = matchId,
            TeamId = teamId,
            PitchFee = pitchFee,
            WaterFee = 0m,
            RefereeFee = refereeFee,
            SplitRatio = normRatio,
            MatchTotalPayable = teamShare,
            MatchPerPersonShare = perPerson,
            Tang2PerPersonShare = 0m,
            Notes = notes,
            CreatedByUserId = createdByUserId
        };

        foreach (var p in playersList)
        {
            expense.Shares.Add(new MatchExpenseShare
            {
                MatchExpenseId = expense.Id,
                PlayerId = p.Id,
                LinkedUserId = p.LinkedUserId,
                ParticipatesInMatch = true,
                MatchAmount = perPerson,
                TotalAmount = perPerson
            });
        }

        return expense;
    }
}
