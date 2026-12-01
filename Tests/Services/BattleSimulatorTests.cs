using OrleansGameServer.Common;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

using OrleansGameServer.Common.Protocol;

public class BattleSimulatorTests
{
    [Fact]
    public void Simulate_UsesMagicAttackAndPhysicalCounterattack()
    {
        Battle player = new(AttackType.Magic, 20, 999, 9, 2, 999);
        Battle enemy = new(AttackType.Physical, 17, 8, 999, 999, 3);

        // 양쪽 피해는 6이다. 3번째 플레이어 공격으로 끝나 반격은 두 번만 받는다.
        Assert.Equal(new BattleResult(BattleOutcome.Victory, 3, 8, 0), BattleSimulator.Simulate(player, enemy));
    }

    [Fact]
    public void Simulate_UsesPhysicalAttackAndMagicCounterattack()
    {
        Battle player = new(AttackType.Physical, 30, 12, 1000, 1000, 3);
        Battle enemy = new(AttackType.Magic, 15, 1000, 8, 5, 1000);

        Assert.Equal(new BattleResult(BattleOutcome.Victory, 3, 20, 0), BattleSimulator.Simulate(player, enemy));
    }

    [Fact]
    public void Simulate_KillingBlowClampsHpAndPreventsCounterattack()
    {
        Battle player = new(AttackType.Physical, 1, long.MaxValue, 0, 0, 0);
        Battle enemy = new(AttackType.Physical, 5, long.MaxValue, 0, 0, 0);

        Assert.Equal(new BattleResult(BattleOutcome.Victory, 1, 1, 0), BattleSimulator.Simulate(player, enemy));
    }

    [Fact]
    public void Simulate_EnemyCounterattackCanDefeatPlayer()
    {
        Battle player = new(AttackType.Physical, 10, 4, 0, 1, 0);
        Battle enemy = new(AttackType.Physical, 20, 6, 0, 1, 0);

        Assert.Equal(new BattleResult(BattleOutcome.Defeat, 2, 0, 14), BattleSimulator.Simulate(player, enemy));
    }

    [Fact]
    public void Simulate_RoundLimitIncludesBothAttacksInLastRound()
    {
        Battle fighter = new(AttackType.Physical, 101, 0, 0, 999, 999);

        Assert.Equal(new BattleResult(BattleOutcome.RoundLimit, 100, 1, 1), BattleSimulator.Simulate(fighter, fighter));
    }

    [Fact]
    public void Simulate_VictoryInLastRoundTakesPriorityOverRoundLimit()
    {
        Battle fighter = new(AttackType.Physical, 100, 0, 0, 999, 999);

        Assert.Equal(new BattleResult(BattleOutcome.Victory, 100, 1, 0), BattleSimulator.Simulate(fighter, fighter));
    }

    [Fact]
    public void Simulate_DefeatInLastRoundTakesPriorityOverRoundLimit()
    {
        Battle player = new(AttackType.Physical, 100, 0, 0, 999, 999);
        Battle enemy = player with { MaxHp = 101 };

        Assert.Equal(new BattleResult(BattleOutcome.Defeat, 100, 0, 1), BattleSimulator.Simulate(player, enemy));
    }

    [Fact]
    public void Simulate_PreservesLongHpThroughoutBattle()
    {
        Battle fighter = new(AttackType.Physical, long.MaxValue, 0, 0, 999, 999);

        Assert.Equal(new BattleResult(BattleOutcome.RoundLimit, 100, 9223372036854775707L, 9223372036854775707L), BattleSimulator.Simulate(fighter, fighter));
    }

    [Fact]
    public void Simulate_RepeatedCallsPreserveInputsAndResult()
    {
        Battle player = new(AttackType.Magic, 20, 999, 9, 2, 999);
        Battle enemy = new(AttackType.Physical, 17, 8, 999, 999, 3);
        Battle originalPlayer = player with { };
        Battle originalEnemy = enemy with { };

        BattleResult first = BattleSimulator.Simulate(player, enemy);
        BattleResult second = BattleSimulator.Simulate(player, enemy);

        Assert.Equal(new BattleResult(BattleOutcome.Victory, 3, 8, 0), first);
        Assert.Equal(first, second);
        Assert.Equal(originalPlayer, player);
        Assert.Equal(originalEnemy, enemy);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Simulate_RejectsNullFighter(bool nullPlayer)
    {
        Battle fighter = new(AttackType.Physical, 10, 4, 2, 1, 1);

        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => BattleSimulator.Simulate(nullPlayer ? null! : fighter, nullPlayer ? fighter : null!));

        Assert.Equal(nullPlayer ? "player" : "enemy", exception.ParamName);
    }

    [Theory]
    [InlineData("AttackType", 0L)]
    [InlineData("AttackType", 3L)]
    [InlineData("MaxHp", 0L)]
    [InlineData("MaxHp", -1L)]
    [InlineData("MaxHp", long.MinValue)]
    [InlineData("PhysicalAttack", -1L)]
    [InlineData("MagicAttack", -1L)]
    [InlineData("PhysicalDefense", -1L)]
    [InlineData("MagicDefense", -1L)]
    public void Simulate_RejectsInvalidStatsOnEitherFighter(string field, long value)
    {
        Battle valid = new(AttackType.Physical, 10, 4, 2, 1, 1);
        Battle invalid = field switch
        {
            "AttackType" => valid with { AttackType = (AttackType)value },
            "MaxHp" => valid with { MaxHp = value },
            "PhysicalAttack" => valid with { PhysicalAttack = value },
            "MagicAttack" => valid with { MagicAttack = value },
            "PhysicalDefense" => valid with { PhysicalDefense = value },
            "MagicDefense" => valid with { MagicDefense = value },
            _ => throw new ArgumentException("알 수 없는 테스트 필드입니다.", nameof(field))
        };

        Assert.Equal("player", Assert.Throws<ArgumentOutOfRangeException>(() => BattleSimulator.Simulate(invalid, valid)).ParamName);
        Assert.Equal("enemy", Assert.Throws<ArgumentOutOfRangeException>(() => BattleSimulator.Simulate(valid, invalid)).ParamName);
    }
}
