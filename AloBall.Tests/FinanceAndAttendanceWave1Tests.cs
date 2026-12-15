using System.Text;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Models;
using AloBall.Web.Services;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AloBall.Tests;

public class FinanceAndAttendanceWave1Tests
{
    private static ApplicationDbContext CreateDb()
    {
        var opts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"Wave1_{Guid.NewGuid()}")
            .Options;
        return new ApplicationDbContext(opts);
    }

    private static async Task<(Team team, ApplicationUser captain, Player pA, Player pB, MatchGame match)> SeedMatchAsync(ApplicationDbContext db)
    {
        var captain = new ApplicationUser { Id = Guid.NewGuid().ToString(), UserName = "cap@qa.vn", Email = "cap@qa.vn", FullName = "Đội trưởng QA" };
        db.Users.Add(captain);

        var team = new Team { Id = Guid.NewGuid(), Name = "Đội bóng test QA", Slug = "doi-bong-test-qa" };
        db.Teams.Add(team);

        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = captain.Id, Role = TeamRole.Owner });

        var pA = new Player { Id = Guid.NewGuid(), TeamId = team.Id, FullName = "QA 1209 A", KitNumber = 10, IsActive = true };
        var pB = new Player { Id = Guid.NewGuid(), TeamId = team.Id, FullName = "QA 1209 B", KitNumber = 7, IsActive = true };
        db.Players.AddRange(pA, pB);

        var match = new MatchGame
        {
            Id = Guid.NewGuid(),
            TeamAId = team.Id,
            Category = MatchCategory.Internal,
            Status = MatchStatus.Scheduled,
            MatchDateTime = CompetitionRules.LocalNow,
            PitchName = "Sân QA 1209",
            PitchType = "5 người"
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync();

        return (team, captain, pA, pB, match);
    }

    [Fact]
    public async Task AB01_And_AB02_StandardCase_101kPitchSplit2_Plus25kTang2_OnePayment51k_ConsistentAcrossAll4Views()
    {
        using var db = CreateDb();
        var (team, captain, pA, pB, match) = await SeedMatchAsync(db);
        var auth = new TeamAuthorizationService(db);
        var splitSvc = new MatchSplitBillService(db, auth);
        var financeSvc = new FinanceService(db, auth);

        // Ca chuẩn C.2: 101.000đ tiền sân chia 2 + 25.000đ Tăng 2 chỉ cho A -> A: 75.500đ, B: 50.500đ, Tổng: 126.000đ
        var saveRes = await splitSvc.SaveMatchSplitBillAsync(new MatchSplitBillInput
        {
            MatchId = match.Id,
            TeamId = team.Id,
            PitchFee = 101000m,
            WaterFee = 0m,
            RefereeFee = 0m,
            SplitRatio = "100",
            Tang2Fee = 25000m,
            MatchParticipantPlayerIds = new List<Guid> { pA.Id, pB.Id },
            Tang2ParticipantPlayerIds = new List<Guid> { pA.Id }
        }, captain.Id);

        Assert.True(saveRes.Success, saveRes.Message);
        var shares = saveRes.Expense!.Shares.ToDictionary(s => s.PlayerId);
        Assert.Equal(75500m, shares[pA.Id].TotalAmount);
        Assert.Equal(50500m, shares[pB.Id].TotalAmount);
        Assert.Equal(126000m, saveRes.Expense.Shares.Sum(s => s.TotalAmount));

        // Ghi duy nhất 1 khoản giả lập 51.000đ vào sổ thu thống nhất (cho A)
        var settlement = await db.MatchSettlements
            .Include(s => s.Allocations)
            .FirstOrDefaultAsync(s => s.MatchId == match.Id && s.TeamId == team.Id);
        Assert.NotNull(settlement);

        var allocA = settlement!.Allocations.Single(a => a.PlayerId == pA.Id);
        var payRes = await financeSvc.RecordPaymentAsync(new RecordPaymentInput
        {
            AllocationId = allocA.Id,
            Amount = 51000m,
            PaymentDate = DateTime.UtcNow,
            PaymentMethod = PaymentMethod.BankTransfer,
            Note = "Khoản thu giả lập QA 51k"
        }, captain.Id);
        Assert.True(payRes.Success, payRes.Message);

        // Đối soát đồng nhất trên cả 4 nguồn: Matchday, Biên bản quyết toán, Báo cáo quỹ, CSV
        // 1. Matchday
        var matchdayPanel = await splitSvc.BuildMatchSplitBillPanelAsync(match, team.Id, "http://localhost/Matches/Detail");
        Assert.NotNull(matchdayPanel);
        Assert.Equal(126000m, matchdayPanel!.GrandTotalDue);
        Assert.Equal(51000m, matchdayPanel.GrandTotalCollected);
        Assert.Equal(75000m, matchdayPanel.GrandTotalDue - matchdayPanel.GrandTotalCollected);

        // 2. Biên bản quyết toán
        var detail = await financeSvc.GetSettlementDetailAsync(match.Id, team.Id, captain.Id);
        Assert.NotNull(detail);
        Assert.Equal(126000m, detail!.TotalAmount);
        Assert.Equal(51000m, detail.TotalPaid);
        Assert.Equal(75000m, detail.TotalAmount - detail.TotalPaid);

        // 3. Báo cáo quỹ
        var report = await financeSvc.GetTeamFinanceReportAsync(team.Id, null, captain.Id);
        Assert.Equal(126000m, report.TotalMemberContributionsDue);
        Assert.Equal(51000m, report.TotalCollected);
        Assert.Equal(75000m, report.TotalOutstanding);

        // 4. Xuất CSV
        var csvBytes = await financeSvc.ExportTeamFinanceReportCsvAsync(team.Id, null, captain.Id);
        var csvText = Encoding.UTF8.GetString(csvBytes);
        Assert.Contains("Tổng tiền thành viên phải nộp,126000", csvText);
        Assert.Contains("Tổng tiền đã thu thực tế,51000", csvText);
        Assert.Contains("Tổng tiền còn tồn đọng,75000", csvText);
    }

    [Fact]
    public async Task AB02_ExactConservation_850kDiv14_And_1kDiv3_And_RejectsNegativeOrZero()
    {
        var ids14 = Enumerable.Range(0, 14).Select(_ => Guid.NewGuid()).ToList();
        var dist850 = MatchSplitBillService.DistributeExact(850000m, ids14);
        Assert.Equal(850000m, dist850.Values.Sum());

        var ids3 = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        var dist1k = MatchSplitBillService.DistributeExact(1000m, ids3);
        Assert.Equal(1000m, dist1k.Values.Sum());
        Assert.Equal(334m, dist1k.Values.Max());
        Assert.Equal(333m, dist1k.Values.Min());

        var dist100001 = MatchSplitBillService.DistributeExact(100001m, ids3);
        Assert.Equal(100001m, dist100001.Values.Sum());
        Assert.Equal(33334m, dist100001.Values.Max());
        Assert.Equal(33333m, dist100001.Values.Min());

        using var db = CreateDb();
        var (team, captain, pA, _, match) = await SeedMatchAsync(db);
        var svc = new MatchSplitBillService(db, new TeamAuthorizationService(db));

        var negRes = await svc.SaveMatchSplitBillAsync(new MatchSplitBillInput
        {
            MatchId = match.Id,
            TeamId = team.Id,
            PitchFee = -50000m,
            MatchParticipantPlayerIds = new List<Guid> { pA.Id }
        }, captain.Id);
        Assert.False(negRes.Success);

        var zeroRes = await svc.SaveMatchSplitBillAsync(new MatchSplitBillInput
        {
            MatchId = match.Id,
            TeamId = team.Id,
            PitchFee = 500000m,
            MatchParticipantPlayerIds = new List<Guid>()
        }, captain.Id);
        Assert.False(zeroRes.Success);
    }

    [Fact]
    public async Task AB03_CreateSettlement_Accepts500VndIncrements_75500Plus50500()
    {
        using var db = CreateDb();
        var (team, captain, pA, pB, match) = await SeedMatchAsync(db);
        var financeSvc = new FinanceService(db, new TeamAuthorizationService(db));

        var res = await financeSvc.CreateSettlementAsync(new CreateSettlementInput
        {
            MatchId = match.Id,
            TeamId = team.Id,
            SelectedPlayerIds = new List<Guid> { pA.Id, pB.Id },
            Expenses = new List<SettlementExpenseInputItem>
            {
                new() { Category = SettlementExpenseCategory.Pitch, Description = "Tiền sân", Amount = 101000m },
                new() { Category = SettlementExpenseCategory.Other, Description = "Tăng 2", Amount = 25000m }
            },
            Allocations = new List<MemberAllocationPreviewItem>
            {
                new() { PlayerId = pA.Id, FullName = pA.FullName, CalculatedAmount = 63000m, AdjustedAmount = 75500m, AdjustmentReason = "Tham gia Tăng 2 (+25.000đ)" },
                new() { PlayerId = pB.Id, FullName = pB.FullName, CalculatedAmount = 63000m, AdjustedAmount = 50500m, AdjustmentReason = "Về sớm không tính Tăng 2" }
            }
        }, captain.Id);

        Assert.True(res.Success, res.Message);
        var detail = await financeSvc.GetSettlementDetailAsync(match.Id, team.Id, captain.Id);
        Assert.NotNull(detail);
        Assert.Equal(126000m, detail!.TotalAmount);
        Assert.Equal(75500m, detail.Allocations.Single(a => a.PlayerId == pA.Id).AdjustedAmount);
        Assert.Equal(50500m, detail.Allocations.Single(a => a.PlayerId == pB.Id).AdjustedAmount);
    }

    [Fact]
    public async Task AB15_And_AB02_QuickSplitModalAndContactPitchCard_DefaultZeroExtraFeeAndValidateInputs()
    {
        using var app = new RequirementsWebFactory();
        await app.Seed();
        using var client = app.Client();

        var contactHtml = await client.GetStringAsync("/Contact");
        Assert.Contains("abSplitRoundUp1000", contactHtml);
        Assert.Contains("abSplitPlayersErr", contactHtml);
        Assert.Contains("abSplitContextNote", contactHtml);
        // Mặc định phụ phí Nước/Bóng/Áo = 0 (không tự cộng 100.000đ)
        Assert.Contains("id=\"abSplitWaterFee\" type=\"number\" class=\"form-control form-control-sm\" value=\"0\"", contactHtml);

        var arenaJs = await client.GetStringAsync("/js/arena.js");
        Assert.Contains("copyBtn.disabled = !s.isValid", arenaJs);
        Assert.Contains("opts.waterFee != null ? opts.waterFee : 0", arenaJs);
    }

    [Fact]
    public async Task QD04_ExportAttendanceReport_ExcludesFutureAndUnfinalizedSessions_1BeforeAnd2AfterFinalize()
    {
        using var db = CreateDb();
        var (team, _, pA, _, _) = await SeedMatchAsync(db);
        var period = CompetitionRules.LocalNow.ToString("yyyy-MM");

        var s1FinalizedPast = new AttendanceSession
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            Title = "Buổi 1 đã chốt",
            SessionDateTime = CompetitionRules.LocalNow.AddDays(-2),
            ResponseDeadline = CompetitionRules.LocalNow.AddDays(-3),
            StatisticalPeriod = period,
            Status = SessionStatus.Finalized
        };
        var s2DraftPast = new AttendanceSession
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            Title = "Buổi 2 chưa chốt",
            SessionDateTime = CompetitionRules.LocalNow.AddHours(-4),
            ResponseDeadline = CompetitionRules.LocalNow.AddHours(-10),
            StatisticalPeriod = period,
            Status = SessionStatus.Draft
        };
        var s3Future = new AttendanceSession
        {
            Id = Guid.NewGuid(),
            TeamId = team.Id,
            Title = "Buổi 3 tương lai",
            SessionDateTime = CompetitionRules.LocalNow.AddDays(2),
            ResponseDeadline = CompetitionRules.LocalNow.AddDays(1),
            StatisticalPeriod = period,
            Status = SessionStatus.Finalized // Kể cả có bị đánh dấu Finalized sớm cũng không cộng buổi tương lai
        };

        db.AttendanceSessions.AddRange(s1FinalizedPast, s2DraftPast, s3Future);
        db.AttendanceRecords.AddRange(
            new AttendanceRecord { SessionId = s1FinalizedPast.Id, PlayerId = pA.Id, Response = ResponseStatus.Attending, Actual = ActualStatus.Present },
            new AttendanceRecord { SessionId = s2DraftPast.Id, PlayerId = pA.Id, Response = ResponseStatus.Attending, Actual = ActualStatus.Present },
            new AttendanceRecord { SessionId = s3Future.Id, PlayerId = pA.Id, Response = ResponseStatus.Attending, Actual = ActualStatus.Present }
        );
        await db.SaveChangesAsync();

        var sheetsSvc = new SheetsIntegrationService(db);

        int ReadAttendedCount(byte[] xlsxBytes)
        {
            using var ms = new MemoryStream(xlsxBytes);
            using var wb = new XLWorkbook(ms);
            var ws = wb.Worksheets.First();
            int countCol = 1;
            while (ws.Cell(4, countCol).GetString() != "Số trận tham gia" && countCol < 30) countCol++;
            Assert.Equal("Số trận tham gia", ws.Cell(4, countCol).GetString());

            for (int r = 5; r <= 20; r++)
            {
                if (ws.Cell(r, 3).GetString() == pA.FullName)
                {
                    return ws.Cell(r, countCol).GetValue<int>();
                }
            }
            throw new Exception("Player row not found");
        }

        // Trước khi chốt buổi 2 -> chỉ tính buổi 1 đã chốt (1 trận)
        var bytesBefore = await sheetsSvc.ExportAttendanceReportAsync(team.Id, period);
        Assert.Equal(1, ReadAttendedCount(bytesBefore));

        // Sau khi chốt buổi 2 -> tăng thành 2 trận (vẫn tách buổi 3 tương lai)
        s2DraftPast.Status = SessionStatus.Finalized;
        await db.SaveChangesAsync();

        var bytesAfter = await sheetsSvc.ExportAttendanceReportAsync(team.Id, period);
        Assert.Equal(2, ReadAttendedCount(bytesAfter));
    }
}
