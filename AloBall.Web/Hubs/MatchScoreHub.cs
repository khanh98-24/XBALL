using Microsoft.AspNetCore.SignalR;

namespace AloBall.Web.Hubs;

public class MatchScoreHub : Hub
{
    public const string GlobalScoreboardGroup = "scoreboard:global";

    public static string MatchGroup(Guid matchId) => $"match:{matchId:D}";
    public static string AttendanceSessionGroup(Guid sessionId) => $"session:{sessionId:D}";
    public static string TeamGroup(Guid teamId) => $"team:{teamId:D}";

    public Task JoinMatch(string matchId)
    {
        if (Guid.TryParse(matchId, out var parsed))
        {
            return Groups.AddToGroupAsync(Context.ConnectionId, MatchGroup(parsed));
        }

        return Task.CompletedTask;
    }

    public Task LeaveMatch(string matchId)
    {
        if (Guid.TryParse(matchId, out var parsed))
        {
            return Groups.RemoveFromGroupAsync(Context.ConnectionId, MatchGroup(parsed));
        }

        return Task.CompletedTask;
    }

    public Task JoinAttendanceSession(string sessionId)
    {
        if (Guid.TryParse(sessionId, out var parsed))
        {
            return Groups.AddToGroupAsync(Context.ConnectionId, AttendanceSessionGroup(parsed));
        }

        return Task.CompletedTask;
    }

    public Task LeaveAttendanceSession(string sessionId)
    {
        if (Guid.TryParse(sessionId, out var parsed))
        {
            return Groups.RemoveFromGroupAsync(Context.ConnectionId, AttendanceSessionGroup(parsed));
        }

        return Task.CompletedTask;
    }

    public Task JoinGlobalScoreboard()
    {
        return Groups.AddToGroupAsync(Context.ConnectionId, GlobalScoreboardGroup);
    }

    public Task JoinTeam(string teamId)
    {
        if (Guid.TryParse(teamId, out var parsed))
        {
            return Groups.AddToGroupAsync(Context.ConnectionId, TeamGroup(parsed));
        }

        return Task.CompletedTask;
    }

    public Task LeaveTeam(string teamId)
    {
        if (Guid.TryParse(teamId, out var parsed))
        {
            return Groups.RemoveFromGroupAsync(Context.ConnectionId, TeamGroup(parsed));
        }

        return Task.CompletedTask;
    }
}

public sealed record AttendanceRecordBroadcastDto(
    Guid SessionId,
    Guid RecordId,
    string PlayerName,
    int ResponseStatus,
    int ActualStatus,
    int PresentCount,
    int AbsentCount,
    int CheckedCount,
    int TotalCount,
    int UnvotedCount,
    string UpdatedBy,
    bool IsSelfVote
);

public sealed record AttendanceNudgeBroadcastDto(
    Guid SessionId,
    string TeamName,
    string Title,
    string Message,
    string Url,
    string SentBy,
    string SentAtIso
);

public sealed record MatchScoreBroadcastDto(
    Guid MatchId,
    int ScoreA,
    int ScoreB,
    int Revision,
    string Status,
    bool ConfirmedByTeamA,
    bool ConfirmedByTeamB,
    bool HasTeamB,
    string UpdatedBy,
    string UpdatedAtIso,
    string Category,
    string? ClientRequestId
);

public sealed record MatchGoalEventItemDto(
    Guid Id,
    Guid TeamId,
    string TeamName,
    Guid ScorerPlayerId,
    string ScorerName,
    string? AssistName,
    int? Minute
);

public sealed record MatchGoalEventsBroadcastDto(
    Guid MatchId,
    List<MatchGoalEventItemDto> Goals,
    string UpdatedBy,
    string UpdatedAtIso
);
