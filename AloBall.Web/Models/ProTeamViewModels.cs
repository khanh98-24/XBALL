namespace AloBall.Web.Models;

public sealed class MatchMotmLeaderItemDto
{
    public Guid PlayerId { get; set; }
    public string PlayerName { get; set; } = string.Empty;
    public int? KitNumber { get; set; }
    public int Votes { get; set; }
    public int Percentage { get; set; }
}

public sealed class SeasonLeaderItemDto
{
    public Guid PlayerId { get; set; }
    public string PlayerName { get; set; } = string.Empty;
    public int? KitNumber { get; set; }
    public int Count { get; set; }
}

public sealed class ClubSeasonStatsDto
{
    public List<SeasonLeaderItemDto> TopScorers { get; set; } = new();
    public List<SeasonLeaderItemDto> TopAssists { get; set; } = new();
    public List<SeasonLeaderItemDto> TopMotm { get; set; } = new();
    public List<SeasonLeaderItemDto> TopAttendance { get; set; } = new();
}

public sealed class PersonalConsolidatedDebtDto
{
    public decimal MatchSharesDebt { get; set; }
    public decimal SettlementDebt { get; set; }
    public decimal AttendanceFinesDebt { get; set; }
    public decimal TotalDebt => MatchSharesDebt + SettlementDebt + AttendanceFinesDebt;
    public bool HasBankSetup { get; set; }
    public string? BankCode { get; set; }
    public string? AccountNumber { get; set; }
    public string? AccountHolderName { get; set; }
    public string? VietQrUrl { get; set; }
    public string TransferNote { get; set; } = string.Empty;
}

public sealed class TransparentExpenseItemDto
{
    public Guid MatchExpenseId { get; set; }
    public Guid MatchId { get; set; }
    public DateTime MatchDateTime { get; set; }
    public string MatchTitle { get; set; } = string.Empty;
    public decimal PitchFee { get; set; }
    public decimal WaterFee { get; set; }
    public decimal RefereeFee { get; set; }
    public decimal Tang2Fee { get; set; }
    public decimal TotalDue { get; set; }
    public string? ReceiptImageUrl { get; set; }
}
