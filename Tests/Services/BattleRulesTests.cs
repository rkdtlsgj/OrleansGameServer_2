using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class BattleRulesTests
{
    // 방어력 차감, 최소 피해와 long 범위의 값 보존을 확인한다.
    [Theory]
    [InlineData(35L, 8L, 27L)]
    [InlineData(35L, 35L, 1L)]
    [InlineData(35L, 50L, 1L)]
    [InlineData(0L, 0L, 1L)]
    [InlineData(0L, 50L, 1L)]
    [InlineData(35L, 0L, 35L)]
    [InlineData(long.MaxValue, 0L, long.MaxValue)]
    [InlineData(0L, long.MaxValue, 1L)]
    [InlineData(long.MaxValue, long.MaxValue, 1L)]
    [InlineData(3000000000L, 1L, 2999999999L)]
    public void CalculateDamage_SubtractsDefenseWithMinimumOne(long attack, long defense, long expected)
    {
        Assert.Equal(expected, BattleRules.CalculateDamage(attack, defense));
    }

    [Theory]
    [InlineData(-1L, 0L, "attack")]
    [InlineData(long.MinValue, 0L, "attack")]
    [InlineData(0L, -1L, "defense")]
    [InlineData(0L, long.MinValue, "defense")]
    public void CalculateDamage_RejectsNegativeStats(long attack, long defense, string parameterName)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => BattleRules.CalculateDamage(attack, defense));

        Assert.Equal(parameterName, exception.ParamName);
    }
}
