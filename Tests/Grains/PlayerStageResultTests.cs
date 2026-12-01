using Microsoft.Extensions.DependencyInjection;
using Orleans.Serialization;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Grains;

public class PlayerStageResultTests
{
    [Fact]
    public void Stages_OrleansRoundTripPreservesNestedArrayRewardsFlagsAndUtcTime()
    {
        DateTimeOffset nextBattleAt = new DateTimeOffset(2026, 11, 3, 1, 2, 3, TimeSpan.Zero).AddTicks(1234560);
        PlayerStageSnapshot[] stages =
        [
            new(1, "초원길", 2001, long.MaxValue, 2147483648L, true, true),
            new(2, "숲속길", 2002, 20, 10, true, false),
            new(3, "바위길", 2003, 30, 10, false, false)
        ];
        var expected = new PlayerStagesResult(ErrorCode.None, new(1, nextBattleAt, stages) { FieldHuntHighestClearedStageId = 10 });

        PlayerStagesResult actual = RoundTrip(expected);

        Assert.Equal(ErrorCode.None, actual.ErrorCode);
        PlayerStagesSnapshot snapshot = Assert.IsType<PlayerStagesSnapshot>(actual.Stages);
        Assert.Equal(1, snapshot.HighestClearedStageId);
        Assert.Equal(10, snapshot.FieldHuntHighestClearedStageId);
        Assert.Equal(nextBattleAt, snapshot.NextBattleAtUtc);
        Assert.Equal(TimeSpan.Zero, snapshot.NextBattleAtUtc.Offset);
        Assert.Equal(stages, snapshot.Stages);
    }

    [Theory]
    [InlineData(BattleOutcome.Victory, true, long.MaxValue, 2147483648L)]
    [InlineData(BattleOutcome.Defeat, false, 0L, 0L)]
    [InlineData(BattleOutcome.RoundLimit, false, 0L, 0L)]
    public void Battle_OrleansRoundTripPreservesAllResultFields(BattleOutcome outcome, bool firstClear, long gold, long elif)
    {
        DateTimeOffset createdAt = new DateTimeOffset(2026, 11, 3, 1, 2, 3, TimeSpan.Zero).AddTicks(1234560);
        var expected = new PlayerStageBattleResult(ErrorCode.None,
            new(Guid.NewGuid(), 2, 2002, outcome, 17, long.MaxValue, 2147483648L,
                firstClear, gold, elif, 2, createdAt, createdAt.AddSeconds(3)));

        PlayerStageBattleResult actual = RoundTrip(expected);

        Assert.Equal(expected, actual);
        PlayerStageBattleSnapshot battle = Assert.IsType<PlayerStageBattleSnapshot>(actual.Battle);
        Assert.Equal(TimeSpan.Zero, battle.CreatedAtUtc.Offset);
        Assert.Equal(TimeSpan.Zero, battle.NextBattleAtUtc.Offset);
    }

    [Fact]
    public void Errors_OrleansRoundTripPreservesMissingData()
    {
        var stages = new PlayerStagesResult(ErrorCode.NotAuthenticated, null);
        var battle = new PlayerStageBattleResult(ErrorCode.StageBattleCooldown, null);
        Assert.Equal(stages, RoundTrip(stages));
        Assert.Equal(battle, RoundTrip(battle));
    }

    [Theory]
    [InlineData(FieldHuntStatus.Active, 0L, null)]
    [InlineData(FieldHuntStatus.Active, 2147483648L, 3)]
    [InlineData(FieldHuntStatus.Defeated, 2147483649L, 19)]
    public void FieldHunt_OrleansRoundTripPreservesAttackSequenceAndAttacker(FieldHuntStatus status, long sequence, int? slot)
    {
        var expected = new PlayerFieldHuntResult(ErrorCode.None,
            new(Guid.NewGuid(), 2, 1, "1-1", status, 0, 333, 1000, 10, false, null, null, 0)
            {
                MonsterAttackSequence = sequence, LastAttackerSlot = slot
            });

        var actual = RoundTrip(expected);
        var hunt = Assert.IsType<PlayerFieldHuntSnapshot>(actual.Hunt);
        Assert.Equal((sequence, slot), (hunt.MonsterAttackSequence, hunt.LastAttackerSlot));
        Assert.Equal(expected.Hunt!.HuntId, hunt.HuntId);
        Assert.Equal(status, hunt.Status);
    }

    [Fact]
    public void FieldHunt_OrleansRoundTripPreservesMonsterHealthAndLatestHitWithoutNarrowingLongValues()
    {
        var expected = new PlayerFieldHuntResult(ErrorCode.None,
            new(Guid.NewGuid(), 1, 1, "1-1", FieldHuntStatus.Active, 333, 333, 1000, 2, false, 1, 2001, 2147483648L)
            {
                AliveMonsters = [new(1, 2001, 2000) { Hp = 2147483648L, MaxHp = long.MaxValue }, new(2, 2001, 3000)],
                LastMonsterHit = new(2147483648L, 2, long.MaxValue),
                LastMonsterHits = [new(2147483647L, 1, 30), new(2147483648L, 2, long.MaxValue)]
            });

        var actual = RoundTrip(expected);
        var hunt = Assert.IsType<PlayerFieldHuntSnapshot>(actual.Hunt);
        Assert.Equal(expected.Hunt!.AliveMonsters, hunt.AliveMonsters);
        Assert.Equal(expected.Hunt.LastMonsterHit, hunt.LastMonsterHit);
        Assert.Equal(expected.Hunt.LastMonsterHits, hunt.LastMonsterHits);
        Assert.Equal(hunt.LastMonsterHits[^1], hunt.LastMonsterHit);
        Assert.Null(hunt.AliveMonsters[1].Hp);
        Assert.Null(hunt.AliveMonsters[1].MaxHp);
    }

    private static T RoundTrip<T>(T expected)
    {
        var services = new ServiceCollection();
        services.AddSerializer(builder => builder.AddAssembly(typeof(PlayerStageBattleResult).Assembly));
        using ServiceProvider provider = services.BuildServiceProvider();
        Serializer serializer = provider.GetRequiredService<Serializer>();
        return serializer.Deserialize<T>(serializer.SerializeToArray(expected));
    }
}
