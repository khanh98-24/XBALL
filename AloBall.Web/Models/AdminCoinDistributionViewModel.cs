using AloBall.Web.Data.Entities;

namespace AloBall.Web.Models;

public class AdminCaptainCoinRowDto
{
    public Guid TeamId { get; set; }
    public string TeamName { get; set; } = string.Empty;
    public string TeamSlug { get; set; } = string.Empty;
    public string? ActivityArea { get; set; }
    public string CaptainUserId { get; set; } = string.Empty;
    public string CaptainName { get; set; } = string.Empty;
    public string CaptainEmail { get; set; } = string.Empty;
    public TeamRole Role { get; set; }
    public Guid? LinkedPlayerId { get; set; }
    public int CurrentAbCoinBalance { get; set; }
    public int AdminGrantedTotal { get; set; }
}

public class AdminCoinHistoryRowDto
{
    public Guid EntryId { get; set; }
    public DateTime CreatedAt { get; set; }
    public string TeamName { get; set; } = string.Empty;
    public string CaptainName { get; set; } = string.Empty;
    public string? CaptainEmail { get; set; }
    public int Points { get; set; }
    public string SourceRole { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public class AdminCoinDistributionViewModel
{
    public string? SearchQuery { get; set; }
    public int TotalTeams { get; set; }
    public int TotalCaptains { get; set; }
    public int TotalDistributedCoins { get; set; }
    public int TotalTransactions { get; set; }
    public List<AdminCaptainCoinRowDto> Captains { get; set; } = new();
    public List<AdminCoinHistoryRowDto> RecentTransactions { get; set; } = new();
}
