using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Orleans.Serialization;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Grains;

public class PlayerDungeonResultTests
{
    [Theory]
    [InlineData(DungeonStatus.InProgress, 1, "\"InProgress\"")]
    [InlineData(DungeonStatus.Cleared, 2, "\"Cleared\"")]
    [InlineData(DungeonStatus.Refunded, 3, "\"Refunded\"")]
    [InlineData(DungeonStatus.Canceled, 4, "\"Canceled\"")]
    public void Status_PreservesDatabaseNumbersAndJsonNames(DungeonStatus status, int number, string json)
    {
        Assert.Equal(number, (int)status);
        Assert.Equal(number, (int)Enum.Parse<DungeonRunStatus>(status.ToString()));
        Assert.Equal(json, JsonSerializer.Serialize(status));
        Assert.Equal(status, JsonSerializer.Deserialize<DungeonStatus>(json));
    }

    [Theory]
    [InlineData(DungeonStatus.InProgress)]
    [InlineData(DungeonStatus.Cleared)]
    [InlineData(DungeonStatus.Refunded)]
    public void Admission_OrleansRoundTripPreservesEveryField(DungeonStatus status)
    {
        var expected = new PlayerDungeonAdmissionResult(ErrorCode.None,
            new(Guid.NewGuid(), 4, status, long.MaxValue, 2147483648L, 17, 29));
        Assert.Equal(expected, RoundTrip(expected));
    }

    [Theory]
    [InlineData(DungeonStatus.Cleared, long.MaxValue, 2147483648L, 0L, 0L)]
    [InlineData(DungeonStatus.Refunded, 0L, 0L, long.MaxValue, 2147483648L)]
    [InlineData(DungeonStatus.Canceled, 0L, 0L, 0L, 0L)]
    public void Settlement_OrleansRoundTripPreservesEveryField(DungeonStatus status, long gold, long elif, long candy, long tickets)
    {
        var expected = new PlayerDungeonSettlementResult(ErrorCode.None,
            new(Guid.NewGuid(), 2, status, gold, elif, candy, tickets));
        Assert.Equal(expected, RoundTrip(expected));
    }

    [Fact]
    public void InProgressCombat_OrleansRoundTripPreservesTargetPositionAndHealth()
    {
        var expected = new PlayerDungeonSettlementResult(ErrorCode.None,
            new(Guid.NewGuid(), 3, DungeonStatus.InProgress, 0, 0, 0, 0)
            {
                Combat = new(1002, 2003, 1000, 3000, 2147483648L, long.MaxValue, 500, 500)
                {
                    TargetSlot = 1, AliveMonsters = [new(1, 2003, 3000) { HeightMm = 1800, Hp = 2147483648L, MaxHp = long.MaxValue }, new(2, 2003, 4000)],
                    PlayerHeightMm = 1200, MonsterHeightMm = 1800, IsAirborne = true,
                    MonsterAttackSequence = 2147483648L, LastAttackerSlot = 2,
                    LastMonsterHit = new(2147483648L, 2, long.MaxValue),
                    LastMonsterHits = [new(2147483647L, 1, 30), new(2147483648L, 2, long.MaxValue)],
                    Platforms = [new(1, 0, 16000, 0), new(2, 2000, 14000, 1800)]
                }
            });

        var actual = RoundTrip(expected);
        var combat = Assert.IsType<PlayerDungeonCombatSnapshot>(actual.Settlement?.Combat);
        var original = expected.Settlement!.Combat!;
        Assert.Equal(original.AliveMonsters, combat.AliveMonsters);
        Assert.Equal(original.Platforms, combat.Platforms);
        Assert.Equal(original.LastMonsterHits, combat.LastMonsterHits);
        Assert.Equal(combat.LastMonsterHits[^1], combat.LastMonsterHit);
        Assert.Equal(original with { AliveMonsters = combat.AliveMonsters, Platforms = combat.Platforms, LastMonsterHits = combat.LastMonsterHits }, combat);
        Assert.Equal(expected with { Settlement = expected.Settlement with { Combat = combat } }, actual);
    }

    [Fact]
    public void Errors_OrleansRoundTripPreservesMissingReceipts()
    {
        var admission = new PlayerDungeonAdmissionResult(ErrorCode.DungeonAlreadyInProgress, null);
        var settlement = new PlayerDungeonSettlementResult(ErrorCode.DungeonConnectionMismatch, null);
        Assert.Equal(admission, RoundTrip(admission));
        Assert.Equal(settlement, RoundTrip(settlement));
    }

    [Theory]
    [InlineData((int)DungeonRunStatus.Cleared, 13L, 19L, 0L, 0L)]
    [InlineData((int)DungeonRunStatus.Refunded, 0L, 0L, long.MaxValue, 2147483648L)]
    [InlineData((int)DungeonRunStatus.Canceled, 0L, 0L, 0L, 0L)]
    public void SettlementMapping_PreservesSavedAmounts(int status, long gold, long elif, long candy, long tickets)
    {
        var receipt = new DungeonSettlement(Guid.NewGuid(), 99, (DungeonRunStatus)status, gold, elif, candy, tickets);
        PlayerDungeonSettlementResult actual = MapSettlement(new(ErrorCode.None, receipt));
        var expected = new PlayerDungeonSettlementResult(ErrorCode.None,
            new(receipt.RunId, 99, (DungeonStatus)status, gold, elif, candy, tickets));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SettlementMapping_PreservesErrorWithoutReceipt()
    {
        var expected = new PlayerDungeonSettlementResult(ErrorCode.DungeonConnectionMismatch, null);
        Assert.Equal(expected, MapSettlement(new(ErrorCode.DungeonConnectionMismatch, null)));
    }

    [Fact]
    public void SettlementMapping_RejectsMissingSuccessfulReceipt()
    {
        TargetInvocationException exception = Assert.Throws<TargetInvocationException>(() => MapSettlement(new(ErrorCode.None, null)));
        Assert.IsType<InvalidDataException>(exception.InnerException);
    }

    [Theory]
    [InlineData((int)DungeonRunStatus.InProgress)]
    [InlineData(99)]
    public void SettlementMapping_RejectsNonTerminalStatus(int status)
    {
        var receipt = new DungeonSettlement(Guid.NewGuid(), 1, (DungeonRunStatus)status, 0, 0, 0, 0);
        TargetInvocationException exception = Assert.Throws<TargetInvocationException>(() => MapSettlement(new(ErrorCode.None, receipt)));
        Assert.IsType<InvalidDataException>(exception.InnerException);
    }

    // 실제 DB 없이 변환 시의 금액 보존과 잘못된 성공 결과 거부를 확인한다.
    private static PlayerDungeonSettlementResult MapSettlement(DungeonSettlementResult result)
    {
        MethodInfo method = typeof(PlayerGrain).GetMethod("ToDungeonSettlementResult", BindingFlags.Static | BindingFlags.NonPublic)!;
        return (PlayerDungeonSettlementResult)method.Invoke(null, [result])!;
    }

    private static T RoundTrip<T>(T expected)
    {
        var services = new ServiceCollection();
        services.AddSerializer(builder => builder.AddAssembly(typeof(PlayerDungeonAdmissionResult).Assembly));
        using ServiceProvider provider = services.BuildServiceProvider();
        Serializer serializer = provider.GetRequiredService<Serializer>();
        return serializer.Deserialize<T>(serializer.SerializeToArray(expected));
    }
}
