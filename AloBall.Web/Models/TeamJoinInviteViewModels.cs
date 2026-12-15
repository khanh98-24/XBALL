using System.ComponentModel.DataAnnotations;

namespace AloBall.Web.Models;

public class TeamJoinInviteViewModel
{
    public Guid TeamId { get; set; }
    public string TeamName { get; set; } = string.Empty;
    public string? TeamLogoUrl { get; set; }
    public string? ActivityArea { get; set; }
    public string? HomePitch { get; set; }
    public int ActivePlayerCount { get; set; }
    public string InviteCode { get; set; } = string.Empty;

    /// <summary>
    /// True khi tài khoản đã có đủ thông tin cá nhân hoặc đã là cầu thủ của đội khác -> cho phép bấm Chấp nhận 1 chạm.
    /// </summary>
    public bool HasCompleteProfile { get; set; }
    public int ExistingTeamsCount { get; set; }
    public List<int> TakenKitNumbers { get; set; } = new();

    public TeamJoinInviteInput Input { get; set; } = new();
}

public class TeamJoinInviteInput
{
    [Required]
    public string InviteCode { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? FullName { get; set; }

    [MaxLength(50)]
    public string? PrimaryPosition { get; set; }

    public int? KitNumber { get; set; }

    [MaxLength(50)]
    public string? ShirtName { get; set; }

    [MaxLength(10)]
    public string? ShirtSize { get; set; }

    [MaxLength(10)]
    public string? ShortsSize { get; set; }

    [MaxLength(20)]
    public string? PreferredFoot { get; set; }

    public double? HeightCm { get; set; }
    public double? WeightKg { get; set; }
}
