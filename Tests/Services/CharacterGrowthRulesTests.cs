using OrleansGameServer.Common;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class CharacterGrowthRulesTests
{
    // 태생 등급 기준 가산, 마지막 정수 나눗셈, int 범위 초과를 확인한다.
    [Theory]
    [InlineData(100, 3, 3, 100L)]
    [InlineData(100, 3, 5, 170L)]
    [InlineData(100, 1, 5, 240L)]
    [InlineData(8, 1, 3, 13L)]
    [InlineData(0, 1, 5, 0L)]
    [InlineData(int.MaxValue, 1, 5, 5153960752L)]
    public void CalculateStat_UsesBaseStarAndTruncatesOnce(
        int baseValue, int baseStar, int currentStar, long expected)
    {
        Assert.Equal(expected,
            CharacterGrowthRules.CalculateStat(baseValue, baseStar, currentStar));
    }

    [Theory]
    [InlineData(1, 10L, 10L)]
    [InlineData(2, 20L, 20L)]
    [InlineData(3, 40L, 30L)]
    [InlineData(4, 80L, 40L)]
    public void GetUpgradeCost_ReturnsAgreedCosts(
        int currentStar, long expectedShardCost, long expectedGoldCost)
    {
        Assert.Equal((expectedShardCost, expectedGoldCost),
            CharacterUpgradeCosts.ForCurrentStar(currentStar));
    }

    [Theory]
    [InlineData(-1, 1, 1)]
    [InlineData(100, 0, 1)]
    [InlineData(100, 4, 4)]
    [InlineData(100, 3, 2)]
    [InlineData(100, 1, 6)]
    public void CalculateStat_RejectsInvalidValues(
        int baseValue, int baseStar, int currentStar)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CharacterGrowthRules.CalculateStat(baseValue, baseStar, currentStar));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void GetUpgradeCost_RejectsInvalidStar(int currentStar)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CharacterUpgradeCosts.ForCurrentStar(currentStar));
    }
}
