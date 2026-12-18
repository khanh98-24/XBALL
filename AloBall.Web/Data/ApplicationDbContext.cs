using AloBall.Web.Data.Entities;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace AloBall.Web.Data;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>, IDataProtectionKeyContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<Team> Teams => Set<Team>();
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();
    public DbSet<Player> Players => Set<Player>();
    public DbSet<TeamRegulation> TeamRegulations => Set<TeamRegulation>();
    public DbSet<AttendanceSession> AttendanceSessions => Set<AttendanceSession>();
    public DbSet<AttendanceRecord> AttendanceRecords => Set<AttendanceRecord>();
    public DbSet<MonthlyAttendanceClosing> MonthlyAttendanceClosings => Set<MonthlyAttendanceClosing>();
    public DbSet<MonthlyPlayerSummary> MonthlyPlayerSummaries => Set<MonthlyPlayerSummary>();
    public DbSet<MatchGame> Matches => Set<MatchGame>();
    public DbSet<MatchPlayerLineup> MatchPlayerLineups => Set<MatchPlayerLineup>();
    public DbSet<MatchPositionException> MatchPositionExceptions => Set<MatchPositionException>();
    public DbSet<MatchGoalEvent> MatchGoalEvents => Set<MatchGoalEvent>();
    public DbSet<CompetitionAchievement> CompetitionAchievements => Set<CompetitionAchievement>();
    public DbSet<MatchmakingPost> MatchmakingPosts => Set<MatchmakingPost>();
    public DbSet<MatchmakingProposal> MatchmakingProposals => Set<MatchmakingProposal>();
    public DbSet<TeamMatchReview> TeamMatchReviews => Set<TeamMatchReview>();
    public DbSet<ReviewDisputeAppeal> ReviewDisputeAppeals => Set<ReviewDisputeAppeal>();
    public DbSet<KitOrderBatch> KitOrderBatches => Set<KitOrderBatch>();
    public DbSet<KitOrderItem> KitOrderItems => Set<KitOrderItem>();
    public DbSet<TeamMessage> TeamMessages => Set<TeamMessage>();
    public DbSet<Referee> Referees => Set<Referee>();
    public DbSet<RefereeRequest> RefereeRequests => Set<RefereeRequest>();
    public DbSet<RefereeProposal> RefereeProposals => Set<RefereeProposal>();
    public DbSet<RefereeAssignment> RefereeAssignments => Set<RefereeAssignment>();
    public DbSet<PitchVenue> PitchVenues => Set<PitchVenue>();
    public DbSet<PitchBookingRequest> PitchBookingRequests => Set<PitchBookingRequest>();
    public DbSet<PitchBookingOffer> PitchBookingOffers => Set<PitchBookingOffer>();

    // Module Smart Match Finance & Split-Bill VietQR (Phase 1B)
    public DbSet<MatchExpenseEstimate> MatchExpenseEstimates => Set<MatchExpenseEstimate>();
    public DbSet<MatchSettlement> MatchSettlements => Set<MatchSettlement>();
    public DbSet<MatchSettlementItem> MatchSettlementItems => Set<MatchSettlementItem>();
    public DbSet<MatchSettlementMemberAllocation> MatchSettlementMemberAllocations => Set<MatchSettlementMemberAllocation>();
    public DbSet<MatchSettlementPayment> MatchSettlementPayments => Set<MatchSettlementPayment>();
    public DbSet<MatchSettlementAdjustmentAudit> MatchSettlementAdjustmentAudits => Set<MatchSettlementAdjustmentAudit>();
    public DbSet<MatchExpense> MatchExpenses => Set<MatchExpense>();
    public DbSet<MatchExpenseShare> MatchExpenseShares => Set<MatchExpenseShare>();

    // Module Giữ Lửa
    public DbSet<TeamFireRegulation> TeamFireRegulations => Set<TeamFireRegulation>();
    public DbSet<FireCompetitionPeriod> FireCompetitionPeriods => Set<FireCompetitionPeriod>();
    public DbSet<PlayerAbJournalEntry> PlayerAbJournalEntries => Set<PlayerAbJournalEntry>();
    public DbSet<MonthlyFireAward> MonthlyFireAwards => Set<MonthlyFireAward>();

    // Phase 3A: Player Loan & Mercenary Market
    public DbSet<PlayerLoanListing> PlayerLoanListings => Set<PlayerLoanListing>();
    public DbSet<PlayerLoanApplication> PlayerLoanApplications => Set<PlayerLoanApplication>();

    // Phase 3B: Club Plus/Pro, Auto-Pairing & Concierge
    public DbSet<TeamRecurringSchedule> TeamRecurringSchedules => Set<TeamRecurringSchedule>();
    public DbSet<MatchConciergeOrder> MatchConciergeOrders => Set<MatchConciergeOrder>();

    // Phase 4A: Grassroots Mini-Tournament Generator
    public DbSet<Tournament> Tournaments => Set<Tournament>();
    public DbSet<TournamentTeam> TournamentTeams => Set<TournamentTeam>();
    public DbSet<TournamentStanding> TournamentStandings => Set<TournamentStanding>();
    public DbSet<MatchCardEvent> MatchCardEvents => Set<MatchCardEvent>();

    // Phase 4B: B2B Partner Portal & Last-Minute Pitch Flash Deals
    public DbSet<PitchFlashDeal> PitchFlashDeals => Set<PitchFlashDeal>();

    // Core Security & Legal Compliance (Law 91/2025/QH15 & Decree 147/2024/ND-CP)
    public DbSet<UserPolicyConsent> UserPolicyConsents => Set<UserPolicyConsent>();
    public DbSet<PhoneOtpChallenge> PhoneOtpChallenges => Set<PhoneOtpChallenge>();
    public DbSet<EmailOtpChallenge> EmailOtpChallenges => Set<EmailOtpChallenge>();
    public DbSet<ContentViolationReport> ContentViolationReports => Set<ContentViolationReport>();

    // Xball Command Studio (No-Code Settings, Dynamic Moderation & Immutable Admin Audit)
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<DynamicBannedKeyword> DynamicBannedKeywords => Set<DynamicBannedKeyword>();
    public DbSet<AdminAuditLog> AdminAuditLogs => Set<AdminAuditLog>();

    // Pro Team Management: Team Polls & Match MOTM Votes
    public DbSet<TeamPoll> TeamPolls => Set<TeamPoll>();
    public DbSet<TeamPollOption> TeamPollOptions => Set<TeamPollOption>();
    public DbSet<TeamPollVote> TeamPollVotes => Set<TeamPollVote>();
    public DbSet<MatchMotmVote> MatchMotmVotes => Set<MatchMotmVote>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Unique constraint: Team slug
        builder.Entity<Team>()
            .HasIndex(t => t.Slug)
            .IsUnique();

        // Unique constraint: TeamMember (1 user chỉ thuộc 1 team 1 lần)
        builder.Entity<TeamMember>()
            .HasIndex(tm => new { tm.TeamId, tm.UserId })
            .IsUnique();

        // Unique constraint: 1 buổi + 1 cầu thủ chỉ có duy nhất 1 bản ghi điểm danh
        builder.Entity<AttendanceRecord>()
            .HasIndex(ar => new { ar.SessionId, ar.PlayerId })
            .IsUnique();

        // Unique constraint: 1 cầu thủ trong 1 trận chỉ có 1 vị trí trong danh sách
        builder.Entity<MatchPlayerLineup>()
            .HasIndex(l => new { l.MatchId, l.PlayerId })
            .IsUnique();

        // Unique constraint: Mỗi ngoại lệ vị trí trận là duy nhất theo MatchId, PlayerId và AllowedSlotCode
        builder.Entity<MatchPositionException>()
            .HasIndex(e => new { e.MatchId, e.PlayerId, e.AllowedSlotCode })
            .IsUnique();

        // Unique constraint: 1 đội chỉ đánh giá 1 lần cho mỗi trận
        builder.Entity<TeamMatchReview>()
            .HasIndex(r => new { r.MatchId, r.ReviewerTeamId })
            .IsUnique();

        // Unique constraint: 1 trận chỉ có 1 quyết toán cho mỗi đội (chống quyết toán trùng)
        builder.Entity<MatchSettlement>()
            .HasIndex(s => new { s.MatchId, s.TeamId })
            .IsUnique();

        // Unique constraint: 1 cầu thủ chỉ có 1 bản phân bổ trong 1 quyết toán
        builder.Entity<MatchSettlementMemberAllocation>()
            .HasIndex(a => new { a.SettlementId, a.PlayerId })
            .IsUnique();

        // Phase 1B: MatchExpense & MatchExpenseShare (1 trận / 1 đội = 1 bảng chia tiền)
        builder.Entity<MatchExpense>(entity =>
        {
            entity.HasIndex(e => new { e.MatchId, e.TeamId }).IsUnique();
            entity.HasOne(e => e.Match).WithMany().HasForeignKey(e => e.MatchId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Team).WithMany().HasForeignKey(e => e.TeamId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<MatchExpenseShare>(entity =>
        {
            entity.HasIndex(s => new { s.MatchExpenseId, s.PlayerId }).IsUnique();
            entity.HasOne(s => s.MatchExpense).WithMany(e => e.Shares).HasForeignKey(s => s.MatchExpenseId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(s => s.Player).WithMany().HasForeignKey(s => s.PlayerId).OnDelete(DeleteBehavior.Restrict);
        });

        // Giữ Lửa Constraints:
        // 1. Quy chế giữ lửa: duy nhất theo TeamId và Version
        builder.Entity<TeamFireRegulation>()
            .HasIndex(r => new { r.TeamId, r.Version })
            .IsUnique();

        // 2. Kỳ thi đua: duy nhất theo TeamId và Kỳ "yyyy-MM"
        builder.Entity<FireCompetitionPeriod>()
            .HasIndex(p => new { p.TeamId, p.StatisticalPeriod })
            .IsUnique();

        // 3. Sổ AB: Chống trùng xử lý (Idempotency) theo OperationKey
        builder.Entity<PlayerAbJournalEntry>()
            .HasIndex(j => j.OperationKey)
            .IsUnique();

        // 4. Bút toán đảo: 1 phát sinh gốc chỉ được đảo duy nhất 1 lần (filtered unique index)
        builder.Entity<PlayerAbJournalEntry>()
            .HasIndex(j => j.ReversedEntryId)
            .IsUnique()
            .HasFilter("\"ReversedEntryId\" IS NOT NULL");

        // 5. Cúp tháng: duy nhất theo PeriodId, PlayerId và PeriodRevision
        builder.Entity<MonthlyFireAward>()
            .HasIndex(a => new { a.PeriodId, a.PlayerId, a.PeriodRevision })
            .IsUnique();

        // Relationships configuration
        builder.Entity<AttendanceRecord>()
            .HasOne(ar => ar.Session)
            .WithMany(s => s.Records)
            .HasForeignKey(ar => ar.SessionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<AttendanceRecord>()
            .HasOne(ar => ar.Player)
            .WithMany(p => p.AttendanceRecords)
            .HasForeignKey(ar => ar.PlayerId)
            .OnDelete(DeleteBehavior.Restrict); // Không xóa dây chuyền lịch sử thi đấu khi xóa/ngừng hoạt động cầu thủ

        builder.Entity<MatchGame>()
            .HasOne(m => m.TeamA)
            .WithMany()
            .HasForeignKey(m => m.TeamAId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<MatchGame>()
            .HasOne(m => m.TeamB)
            .WithMany()
            .HasForeignKey(m => m.TeamBId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<MatchPlayerLineup>()
            .HasOne(l => l.Match)
            .WithMany(m => m.Lineups)
            .HasForeignKey(l => l.MatchId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<MatchPlayerLineup>()
            .HasOne(l => l.Player)
            .WithMany(p => p.MatchLineups)
            .HasForeignKey(l => l.PlayerId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<MatchmakingPost>()
            .HasOne(p => p.Team)
            .WithMany(t => t.MatchmakingPosts)
            .HasForeignKey(p => p.TeamId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<MatchmakingPost>()
            .HasOne(p => p.TargetTeam)
            .WithMany()
            .HasForeignKey(p => p.TargetTeamId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<MatchmakingProposal>()
            .HasOne(p => p.Post)
            .WithMany(post => post.Proposals)
            .HasForeignKey(p => p.PostId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<MatchmakingProposal>()
            .HasOne(p => p.ChallengingTeam)
            .WithMany()
            .HasForeignKey(p => p.ChallengingTeamId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<TeamMatchReview>()
            .HasOne(r => r.ReviewerTeam)
            .WithMany()
            .HasForeignKey(r => r.ReviewerTeamId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<TeamMatchReview>()
            .HasOne(r => r.TargetTeam)
            .WithMany()
            .HasForeignKey(r => r.TargetTeamId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<MatchGoalEvent>()
            .HasOne(g => g.Match)
            .WithMany(m => m.GoalEvents)
            .HasForeignKey(g => g.MatchId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Entity<MatchGoalEvent>()
            .HasOne(g => g.Team)
            .WithMany()
            .HasForeignKey(g => g.TeamId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<MatchGoalEvent>()
            .HasOne(g => g.Scorer)
            .WithMany()
            .HasForeignKey(g => g.ScorerPlayerId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Entity<MatchGoalEvent>()
            .HasOne(g => g.Assist)
            .WithMany()
            .HasForeignKey(g => g.AssistPlayerId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        // Internal Messaging: TeamMessage
        builder.Entity<TeamMessage>(entity =>
        {
            entity.HasOne(m => m.Team)
                .WithMany(t => t.Messages)
                .HasForeignKey(m => m.TeamId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(m => m.SenderUser)
                .WithMany()
                .HasForeignKey(m => m.SenderUserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(m => m.RecipientUser)
                .WithMany()
                .HasForeignKey(m => m.RecipientUserId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(m => new { m.TeamId, m.ConversationId });
            entity.HasIndex(m => new { m.RecipientUserId, m.IsRead });
            entity.HasIndex(m => new { m.TeamId, m.SenderUserId, m.CreatedAt });
        });

        // Referee Request & Coordination
        builder.Entity<RefereeRequest>(entity =>
        {
            entity.HasOne(r => r.Team)
                .WithMany()
                .HasForeignKey(r => r.TeamId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(r => r.Match)
                .WithMany()
                .HasForeignKey(r => r.MatchId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(r => r.TeamId);
            entity.HasIndex(r => r.Status);
        });

        builder.Entity<RefereeProposal>(entity =>
        {
            entity.HasOne(p => p.Request)
                .WithMany(r => r.Proposals)
                .HasForeignKey(p => p.RequestId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(p => p.RequestId);
            entity.HasIndex(p => p.Status);
        });

        builder.Entity<RefereeAssignment>(entity =>
        {
            entity.HasOne(a => a.Proposal)
                .WithMany(p => p.Assignments)
                .HasForeignKey(a => a.ProposalId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(a => a.Referee)
                .WithMany()
                .HasForeignKey(a => a.RefereeId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(a => new { a.ProposalId, a.RefereeId }).IsUnique();
        });

        // Pitch Discovery & Booking MVP
        builder.Entity<PitchBookingRequest>(entity =>
        {
            entity.HasOne(r => r.Team)
                .WithMany()
                .HasForeignKey(r => r.TeamId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(r => r.PitchVenue)
                .WithMany(v => v.BookingRequests)
                .HasForeignKey(r => r.PitchVenueId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(r => r.Match)
                .WithMany()
                .HasForeignKey(r => r.MatchId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(r => r.TeamId);
            entity.HasIndex(r => r.PitchVenueId);
            entity.HasIndex(r => r.Status);
        });

        builder.Entity<PitchBookingOffer>(entity =>
        {
            entity.HasOne(o => o.Request)
                .WithMany(r => r.Offers)
                .HasForeignKey(o => o.RequestId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(o => o.RequestId);
            entity.HasIndex(o => o.Status);
        });

        builder.Entity<PitchVenue>(entity =>
        {
            entity.HasIndex(v => v.City);
            entity.HasIndex(v => v.District);
            entity.HasIndex(v => v.IsActive);
        });

        // Phase 3A: Player Loan & Mercenary Market
        builder.Entity<PlayerLoanListing>(entity =>
        {
            entity.HasOne(l => l.User)
                .WithMany()
                .HasForeignKey(l => l.UserId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(l => l.Player)
                .WithMany()
                .HasForeignKey(l => l.PlayerId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(l => l.Team)
                .WithMany()
                .HasForeignKey(l => l.TeamId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(l => l.Match)
                .WithMany()
                .HasForeignKey(l => l.MatchId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(l => new { l.ListingType, l.Status, l.PlayDate });
            entity.HasIndex(l => l.Region);
        });

        builder.Entity<PlayerLoanApplication>(entity =>
        {
            entity.HasOne(a => a.Listing)
                .WithMany(l => l.Applications)
                .HasForeignKey(a => a.ListingId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(a => a.ApplicantUser)
                .WithMany()
                .HasForeignKey(a => a.ApplicantUserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(a => a.ApplicantPlayer)
                .WithMany()
                .HasForeignKey(a => a.ApplicantPlayerId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(a => a.ApplicantTeam)
                .WithMany()
                .HasForeignKey(a => a.ApplicantTeamId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(a => a.TargetMatch)
                .WithMany()
                .HasForeignKey(a => a.TargetMatchId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasIndex(a => new { a.ListingId, a.Status });
            entity.HasIndex(a => new { a.ListingId, a.ApplicantUserId });
        });

        // Phase 3B: Recurring schedule (1 per team) & Concierge orders
        builder.Entity<TeamRecurringSchedule>(entity =>
        {
            entity.HasIndex(s => s.TeamId).IsUnique();
            entity.HasOne(s => s.Team).WithMany().HasForeignKey(s => s.TeamId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<MatchConciergeOrder>(entity =>
        {
            entity.HasOne(o => o.Team).WithMany().HasForeignKey(o => o.TeamId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(o => o.MatchedOpponentTeam).WithMany().HasForeignKey(o => o.MatchedOpponentTeamId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(o => new { o.TeamId, o.Status });
        });

        // Phase 4A: Grassroots Mini-Tournament Generator & Match Card Events
        builder.Entity<Tournament>(entity =>
        {
            entity.HasIndex(t => t.InviteCode).IsUnique();
            entity.HasIndex(t => t.Status);
            entity.HasOne(t => t.OrganizerUser).WithMany().HasForeignKey(t => t.OrganizerUserId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<TournamentTeam>(entity =>
        {
            entity.HasIndex(tt => new { tt.TournamentId, tt.TeamId }).IsUnique();
            entity.HasOne(tt => tt.Tournament).WithMany(t => t.Teams).HasForeignKey(tt => tt.TournamentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(tt => tt.Team).WithMany().HasForeignKey(tt => tt.TeamId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<TournamentStanding>(entity =>
        {
            entity.HasIndex(ts => new { ts.TournamentId, ts.TeamId }).IsUnique();
            entity.HasOne(ts => ts.Tournament).WithMany(t => t.Standings).HasForeignKey(ts => ts.TournamentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(ts => ts.Team).WithMany().HasForeignKey(ts => ts.TeamId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<MatchGame>()
            .HasOne(m => m.Tournament)
            .WithMany(t => t.Matches)
            .HasForeignKey(m => m.TournamentId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.SetNull);

        builder.Entity<MatchGame>()
            .HasIndex(m => new { m.TournamentId, m.RoundLabel });

        builder.Entity<MatchCardEvent>(entity =>
        {
            entity.HasOne(c => c.Match).WithMany(m => m.CardEvents).HasForeignKey(c => c.MatchId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(c => c.Team).WithMany().HasForeignKey(c => c.TeamId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.Player).WithMany().HasForeignKey(c => c.PlayerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(c => c.MatchId);
        });

        // Phase 4B: PitchFlashDeal & Partner links
        builder.Entity<PitchVenue>().HasIndex(v => v.OwnerUserId);
        builder.Entity<Referee>().HasIndex(r => r.UserId);

        builder.Entity<PitchFlashDeal>(entity =>
        {
            entity.HasOne(d => d.Pitch).WithMany(v => v.FlashDeals).HasForeignKey(d => d.PitchId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(d => d.ClaimedByTeam).WithMany().HasForeignKey(d => d.ClaimedByTeamId).IsRequired(false).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(d => d.ClaimedMatch).WithMany().HasForeignKey(d => d.ClaimedMatchId).IsRequired(false).OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(d => new { d.Status, d.Region, d.KickoffAt });
            entity.HasIndex(d => d.PitchId);
        });

        // Core Security & Compliance tables
        builder.Entity<UserPolicyConsent>(entity =>
        {
            entity.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(c => new { c.UserId, c.AcceptedAtUtc });
        });

        builder.Entity<PhoneOtpChallenge>(entity =>
        {
            entity.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(c => new { c.UserId, c.CreatedAtUtc });
            entity.HasIndex(c => new { c.NormalizedPhone, c.CreatedAtUtc });
        });

        builder.Entity<EmailOtpChallenge>(entity =>
        {
            entity.HasIndex(c => new { c.NormalizedEmail, c.CreatedAtUtc });
            entity.HasIndex(c => new { c.ClientIpHash, c.CreatedAtUtc });
        });

        builder.Entity<ContentViolationReport>(entity =>
        {
            entity.HasOne(r => r.ReporterUser).WithMany().HasForeignKey(r => r.ReporterUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(r => new { r.Status, r.CreatedAtUtc });
            entity.HasIndex(r => new { r.TargetType, r.TargetId });
        });

        // Xball Command Studio tables
        builder.Entity<SystemSetting>(entity =>
        {
            entity.HasKey(s => s.Key);
            entity.HasIndex(s => s.Group);
        });

        builder.Entity<DynamicBannedKeyword>(entity =>
        {
            entity.HasIndex(k => k.NormalizedKeyword).IsUnique();
            entity.HasIndex(k => k.IsActive);
        });

        builder.Entity<AdminAuditLog>(entity =>
        {
            entity.HasIndex(a => a.CreatedAtUtc);
            entity.HasIndex(a => a.ActorUserId);
            entity.HasIndex(a => a.Action);
            entity.HasIndex(a => new { a.TargetType, a.TargetId });
        });

        builder.Entity<TeamPoll>(entity =>
        {
            entity.HasOne(p => p.Team).WithMany().HasForeignKey(p => p.TeamId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(p => new { p.TeamId, p.CreatedAt });
        });

        builder.Entity<TeamPollOption>(entity =>
        {
            entity.HasOne(o => o.Poll).WithMany(p => p.Options).HasForeignKey(o => o.PollId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<TeamPollVote>(entity =>
        {
            entity.HasOne(v => v.Poll).WithMany(p => p.Votes).HasForeignKey(v => v.PollId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(v => v.Option).WithMany().HasForeignKey(v => v.OptionId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(v => new { v.PollId, v.OptionId, v.VoterUserId }).IsUnique();
        });

        builder.Entity<MatchMotmVote>(entity =>
        {
            entity.HasOne(v => v.Match).WithMany().HasForeignKey(v => v.MatchId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(v => v.NomineePlayer).WithMany().HasForeignKey(v => v.NomineePlayerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(v => new { v.MatchId, v.VoterUserId }).IsUnique();
        });
    }
}
