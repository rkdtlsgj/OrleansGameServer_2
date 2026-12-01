using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class FormationRulesTests
{
    // 서브별로 나누면 19와 19의 보너스가 3이 아니라 2가 되는 오류를 잡는다.
    [Theory]
    [InlineData(300L, 180L, 150L, 333L)]
    [InlineData(30L, 50L, 0L, 35L)]
    [InlineData(0L, 0L, 60L, 6L)]
    [InlineData(20L, 8L, 5L, 21L)]
    [InlineData(10L, 8L, 15L, 12L)]
    [InlineData(300L, 19L, 19L, 303L)]
    [InlineData(300L, 0L, 0L, 300L)]
    [InlineData(300L, 180L, 0L, 318L)]
    [InlineData(300L, 0L, 150L, 315L)]
    [InlineData(0L, 0L, 0L, 0L)]
    [InlineData(100L, 4L, 5L, 100L)]
    [InlineData(long.MaxValue, 0L, 0L, long.MaxValue)]
    [InlineData(3000000000L, 2000000000L, 1000000000L, 3300000000L)]
    [InlineData(0L, long.MaxValue, 0L, 922337203685477580L)]
    public void CalculateStat_AddsTenPercentAfterSummingSupports(
        long mainValue, long sub1Value, long sub2Value, long expected)
    {
        Assert.Equal(expected,
            FormationRules.CalculateStat(mainValue, sub1Value, sub2Value));
    }

    [Fact]
    public void CalculateStat_IsIndependentOfSupportOrder()
    {
        Assert.Equal(334L, FormationRules.CalculateStat(300, 198, 150));
        Assert.Equal(334L, FormationRules.CalculateStat(300, 150, 198));
    }

    [Fact]
    public void CalculateStat_UsesStarGrowthBeforeSupportBonus()
    {
        long mainHp = CharacterGrowthRules.CalculateStat(300, 1, 1);
        long sub1Hp = CharacterGrowthRules.CalculateStat(180, 2, 3);
        long sub2Hp = CharacterGrowthRules.CalculateStat(150, 3, 3);

        Assert.Equal(339L, FormationRules.CalculateStat(mainHp, sub1Hp, sub2Hp));
    }

    [Theory]
    [InlineData(-1L, 0L, 0L, "mainValue")]
    [InlineData(0L, -1L, 0L, "sub1Value")]
    [InlineData(0L, 0L, -1L, "sub2Value")]
    public void CalculateStat_RejectsNegativeValues(
        long mainValue, long sub1Value, long sub2Value, string parameterName)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            FormationRules.CalculateStat(mainValue, sub1Value, sub2Value));

        Assert.Equal(parameterName, exception.ParamName);
    }

    [Theory]
    [InlineData(0L, long.MaxValue, 1L)]
    [InlineData(long.MaxValue, 10L, 0L)]
    public void CalculateStat_RejectsOverflow(
        long mainValue, long sub1Value, long sub2Value)
    {
        Assert.Throws<OverflowException>(() =>
            FormationRules.CalculateStat(mainValue, sub1Value, sub2Value));
    }
}
