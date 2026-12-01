using OrleansGameServer.Data;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class DungeonSettlementReceiptTests
{
    [Theory]
    [InlineData((int)DungeonRunStatus.Cleared, 0L, 0L, 13L, 19L)]
    [InlineData((int)DungeonRunStatus.Refunded, 7L, 3L, 0L, 0L)]
    [InlineData((int)DungeonRunStatus.Canceled, 0L, 0L, 0L, 0L)]
    public void FromRun_ReportsOnlyWhatWasGrantedOrRefunded(int status, long candy, long tickets, long gold, long elif)
    {
        // 취소 분기가 입장비나 예정 보상을 그대로 돌려주면 드러나도록 서로 다른 양수로 검사한다.
        var run = new DungeonRun
        {
            RunId = Guid.NewGuid(), DungeonId = 99, StarCandyPaid = 7, TicketsPaid = 3,
            GoldOnClear = 13, ElifOnClear = 19, Status = (DungeonRunStatus)status
        };

        var result = DungeonSettlement.FromRun(run);
        Assert.Equal((run.RunId, 99, run.Status), (result.RunId, result.DungeonId, result.Status));
        Assert.Equal((candy, tickets, gold, elif), (result.StarCandyRefunded, result.TicketsRefunded, result.GoldGranted, result.ElifGranted));
    }

    [Theory]
    [InlineData((int)DungeonRunStatus.InProgress)]
    [InlineData(99)]
    public void FromRun_RejectsNonTerminalStatus(int status)
    {
        var run = new DungeonRun { Status = (DungeonRunStatus)status };
        Assert.Throws<InvalidDataException>(() => DungeonSettlement.FromRun(run));
    }
}
