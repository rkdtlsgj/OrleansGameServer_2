using System.Text.Json;
using System.Text.Json.Nodes;
using OrleansGameServer.Data;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class DungeonRulesTests
{
    [Theory]
    [InlineData(1, 2001, 10L, 0L, 10L, 0L)]
    [InlineData(2, 2002, 0L, 1L, 0L, 10L)]
    [InlineData(3, 2003, 10L, 0L, 10L, 0L)]
    [InlineData(4, 2003, 0L, 1L, 0L, 10L)]
    public void PackagedDungeon_ExactEntryCostAndOneVictoryReward(int id, int monsterId, long candy, long tickets, long gold, long elif)
    {
        DungeonDefinition dungeon = Assert.IsType<DungeonDefinition>(DungeonCatalog.Find(id));
        Assert.Equal(4, DungeonCatalog.Count);
        Assert.Null(DungeonCatalog.Find(5));
        Assert.Equal(monsterId, dungeon.MonsterId);
        Assert.Equal(3, dungeon.MonsterCount);
        Assert.Equal((id, candy, tickets, gold, elif), (dungeon.Id, dungeon.StarCandyCost, dungeon.TicketCost, dungeon.GoldReward, dungeon.ElifReward));

        PlayerWallet wallet = Wallet(candy, tickets);
        Guid runId = Guid.NewGuid();
        Guid connectionId = Guid.NewGuid();
        Assert.Equal(DungeonEntryStatus.Entered, DungeonRules.Enter(wallet, dungeon, runId, connectionId, null, out DungeonRun? entered));
        DungeonRun run = Assert.IsType<DungeonRun>(entered);
        Assert.Equal((runId, wallet.AccountId, connectionId, id), (run.RunId, run.AccountId, run.ConnectionId, run.DungeonId));
        Assert.Equal((candy, tickets, gold, elif), (run.StarCandyPaid, run.TicketsPaid, run.GoldOnClear, run.ElifOnClear));
        Assert.Equal(DungeonRunStatus.InProgress, run.Status);
        Assert.Equal((0L, 0L, 31L, 47L), Balances(wallet));

        Assert.True(DungeonRules.Finish(wallet, run, connectionId, DungeonEndReason.Victory));
        Assert.False(DungeonRules.Finish(wallet, run, connectionId, DungeonEndReason.Victory));
        Assert.False(DungeonRules.Finish(wallet, run, connectionId, DungeonEndReason.Disconnected));
        Assert.Equal(DungeonRunStatus.Cleared, run.Status);
        Assert.Equal((0L, 0L, 31L + gold, 47L + elif), Balances(wallet));
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("free")]
    [InlineData("twoCosts")]
    [InlineData("negative")]
    [InlineData("missing")]
    [InlineData("missingMonster")]
    [InlineData("unknownMonster")]
    [InlineData("missingCount")]
    [InlineData("tooFewMonsters")]
    [InlineData("tooManyMonsters")]
    public void LoadFromFile_RejectsInvalidPriceOrSchema(string error)
    {
        var first = new DungeonDefinition(1, "던전 1", 2001, 3, 10, 0, 10, 0);
        var json = new JsonArray(JsonSerializer.SerializeToNode(first));
        JsonObject row = json[0]!.AsObject();
        switch (error)
        {
            case "duplicate": json.Add(row.DeepClone()); break;
            case "free": row["StarCandyCost"] = 0; break;
            case "twoCosts": row["TicketCost"] = 1; break;
            case "negative": row["ElifReward"] = -1; break;
            case "missing": row.Remove("GoldReward"); break;
            case "missingMonster": row.Remove("MonsterId"); break;
            case "unknownMonster": row["MonsterId"] = 9999; break;
            case "missingCount": row.Remove("MonsterCount"); break;
            case "tooFewMonsters": row["MonsterCount"] = 1; break;
            case "tooManyMonsters": row["MonsterCount"] = 21; break;
        }

        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json.ToJsonString());

            if (error is "missing" or "missingMonster" or "missingCount")
                Assert.Throws<JsonException>(() => DungeonCatalog.LoadFromFile(path));
            else
                Assert.Throws<InvalidDataException>(() => DungeonCatalog.LoadFromFile(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(1, 9L, 3L)]
    [InlineData(2, 20L, 0L)]
    public void Enter_InsufficientCurrencyLeavesWalletUnchanged(int id, long candy, long tickets)
    {
        PlayerWallet wallet = Wallet(candy, tickets);
        var expected = id == 1 ? DungeonEntryStatus.NotEnoughStarCandy : DungeonEntryStatus.NotEnoughDungeonTicket;
        Assert.Equal(expected, DungeonRules.Enter(wallet, DungeonCatalog.Find(id)!, Guid.NewGuid(), Guid.NewGuid(), null, out DungeonRun? entered));
        Assert.Null(entered);
        Assert.Equal((candy, tickets, 31L, 47L), Balances(wallet));
    }

    [Fact]
    public void Enter_PreventsSecondActiveRunAcrossConnectionsWithoutCharging()
    {
        PlayerWallet wallet = Wallet(20, 2);
        DungeonRun current = Enter(wallet, DungeonCatalog.Find(1)!);
        Assert.Equal(DungeonEntryStatus.AlreadyInDungeon,
            DungeonRules.Enter(wallet, DungeonCatalog.Find(2)!, Guid.NewGuid(), Guid.NewGuid(), current, out DungeonRun? second));
        Assert.Null(second);
        Assert.Equal(DungeonRunStatus.InProgress, current.Status);
        Assert.Equal((10L, 2L, 31L, 47L), Balances(wallet));
    }

    [Fact]
    public void Finish_RejectsAnotherWalletAndLateDisconnectFromAnotherConnection()
    {
        PlayerWallet wallet = Wallet(20, 3);
        PlayerWallet other = Wallet(20, 3);
        DungeonRun run = Enter(wallet, DungeonCatalog.Find(1)!);
        Assert.False(DungeonRules.Finish(other, run, run.ConnectionId, DungeonEndReason.Victory));
        Assert.False(DungeonRules.Finish(wallet, run, Guid.NewGuid(), DungeonEndReason.Disconnected));
        Assert.Equal((20L, 3L, 31L, 47L), Balances(other));
        Assert.Equal((10L, 3L, 31L, 47L), Balances(wallet));
        Assert.Equal(DungeonRunStatus.InProgress, run.Status);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void Finish_RefundsFullCostOnceAfterRecharge(int id, bool disconnected)
    {
        var beforeMidnight = new DateTimeOffset(2026, 11, 4, 14, 59, 0, TimeSpan.Zero);
        PlayerWallet wallet = Wallet(200, 3);
        DungeonRun run = Enter(wallet, DungeonCatalog.Find(id)!);
        // 차감 후 별사탕 충전 및 한국 자정 입장권 보충이 먼저 일어난 경우다.
        wallet.StarCandy = WalletRecharge.CalculateStarCandy(wallet.StarCandy, beforeMidnight, beforeMidnight.AddMinutes(100), out _);
        wallet.DungeonTicket = WalletRecharge.CalculateDungeonTicket(wallet.DungeonTicket, beforeMidnight, beforeMidnight.AddMinutes(100), out _);
        Assert.Equal((200L, 3L), (wallet.StarCandy, wallet.DungeonTicket));

        var reason = disconnected ? DungeonEndReason.Disconnected : DungeonEndReason.Defeat;
        Assert.True(DungeonRules.Finish(wallet, run, run.ConnectionId, reason));
        Assert.False(DungeonRules.Finish(wallet, run, run.ConnectionId, DungeonEndReason.Defeat));
        Assert.False(DungeonRules.Finish(wallet, run, run.ConnectionId, DungeonEndReason.Victory));
        Assert.Equal(DungeonRunStatus.Refunded, run.Status);
        Assert.Equal((id == 1 ? 210L : 200L, id == 2 ? 4L : 3L, 31L, 47L), Balances(wallet));
    }

    [Fact]
    public void Finish_RewardOverflowDoesNotPartiallyGrantGoldOrCloseRun()
    {
        PlayerWallet wallet = Wallet(10, 1);
        wallet.Elif = long.MaxValue;
        DungeonRun run = Enter(wallet, new DungeonDefinition(9, "검증용", 2001, 3, 10, 0, 5, 1));
        Assert.Throws<OverflowException>(() => DungeonRules.Finish(wallet, run, run.ConnectionId, DungeonEndReason.Victory));
        Assert.Equal((0L, 1L, 31L, long.MaxValue), Balances(wallet));
        Assert.Equal(DungeonRunStatus.InProgress, run.Status);
    }

    [Fact]
    public void Finish_RefundOverflowKeepsPaidReceiptOpen()
    {
        PlayerWallet wallet = Wallet(10, 1);
        DungeonRun run = Enter(wallet, DungeonCatalog.Find(1)!);
        wallet.StarCandy = long.MaxValue;
        Assert.Throws<OverflowException>(() => DungeonRules.Finish(wallet, run, run.ConnectionId, DungeonEndReason.Disconnected));
        Assert.Equal((long.MaxValue, 1L, 31L, 47L), Balances(wallet));
        Assert.Equal(DungeonRunStatus.InProgress, run.Status);
    }

    private static PlayerWallet Wallet(long candy, long tickets) => new() { AccountId = Guid.NewGuid(), StarCandy = candy, DungeonTicket = tickets, Gold = 31, Elif = 47 };

    private static (long Candy, long Tickets, long Gold, long Elif) Balances(PlayerWallet wallet) => (wallet.StarCandy, wallet.DungeonTicket, wallet.Gold, wallet.Elif);

    private static DungeonRun Enter(PlayerWallet wallet, DungeonDefinition dungeon)
    {
        Assert.Equal(DungeonEntryStatus.Entered, DungeonRules.Enter(wallet, dungeon, Guid.NewGuid(), Guid.NewGuid(), null, out DungeonRun? run));
        return Assert.IsType<DungeonRun>(run);
    }
}
