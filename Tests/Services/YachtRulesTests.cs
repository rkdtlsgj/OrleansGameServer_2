using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class YachtRulesTests
{
    [Theory]
    [InlineData((int)YachtCategory.Aces, new[] { 1, 2, 1, 6, 1 }, 3)]
    [InlineData((int)YachtCategory.Deuces, new[] { 2, 2, 3, 4, 6 }, 4)]
    [InlineData((int)YachtCategory.Threes, new[] { 3, 1, 3, 3, 6 }, 9)]
    [InlineData((int)YachtCategory.Fours, new[] { 4, 4, 4, 4, 1 }, 16)]
    [InlineData((int)YachtCategory.Fives, new[] { 5, 5, 5, 5, 5 }, 25)]
    [InlineData((int)YachtCategory.Sixes, new[] { 6, 6, 1, 2, 3 }, 12)]
    [InlineData((int)YachtCategory.Aces, new[] { 2, 3, 4, 5, 6 }, 0)]
    [InlineData((int)YachtCategory.Choice, new[] { 6, 5, 4, 3, 2 }, 20)]
    [InlineData((int)YachtCategory.FourOfAKind, new[] { 3, 3, 2, 3, 3 }, 14)]
    [InlineData((int)YachtCategory.FourOfAKind, new[] { 6, 6, 6, 6, 6 }, 30)]
    [InlineData((int)YachtCategory.FourOfAKind, new[] { 3, 3, 2, 2, 3 }, 0)]
    [InlineData((int)YachtCategory.FullHouse, new[] { 6, 5, 6, 5, 6 }, 28)]
    [InlineData((int)YachtCategory.FullHouse, new[] { 1, 1, 2, 2, 2 }, 8)]
    [InlineData((int)YachtCategory.FullHouse, new[] { 5, 5, 5, 5, 5 }, 0)]
    [InlineData((int)YachtCategory.FullHouse, new[] { 2, 2, 2, 2, 4 }, 0)]
    [InlineData((int)YachtCategory.SmallStraight, new[] { 4, 1, 3, 2, 4 }, 15)]
    [InlineData((int)YachtCategory.SmallStraight, new[] { 2, 3, 4, 5, 2 }, 15)]
    [InlineData((int)YachtCategory.SmallStraight, new[] { 6, 3, 5, 4, 6 }, 15)]
    [InlineData((int)YachtCategory.SmallStraight, new[] { 1, 2, 3, 4, 5 }, 15)]
    [InlineData((int)YachtCategory.SmallStraight, new[] { 1, 2, 3, 5, 6 }, 0)]
    [InlineData((int)YachtCategory.SmallStraight, new[] { 1, 1, 2, 3, 3 }, 0)]
    [InlineData((int)YachtCategory.LargeStraight, new[] { 5, 2, 1, 4, 3 }, 30)]
    [InlineData((int)YachtCategory.LargeStraight, new[] { 6, 5, 4, 3, 2 }, 30)]
    [InlineData((int)YachtCategory.LargeStraight, new[] { 1, 2, 3, 4, 4 }, 0)]
    [InlineData((int)YachtCategory.LargeStraight, new[] { 1, 2, 3, 5, 6 }, 0)]
    [InlineData((int)YachtCategory.Yacht, new[] { 1, 1, 1, 1, 1 }, 70)]
    [InlineData((int)YachtCategory.Yacht, new[] { 1, 1, 1, 1, 2 }, 0)]
    [InlineData((int)YachtCategory.Yacht, new[] { 6, 6, 6, 6, 6 }, 50)]
    [InlineData((int)YachtCategory.Yacht, new[] { 6, 6, 6, 6, 5 }, 0)]
    public void CalculateScore_UsesTheProjectScoreTable(int category, int[] dice, int expected)
    {
        int[] original = (int[])dice.Clone();
        Assert.Equal(expected, YachtRules.CalculateScore((YachtCategory)category, dice));
        Assert.Equal(original, dice);
    }

    [Theory]
    [InlineData(new int[0])]
    [InlineData(new[] { 1, 2, 3, 4 })]
    [InlineData(new[] { 1, 2, 3, 4, 5, 6 })]
    public void CalculateScore_RejectsWrongDiceCount(int[] dice)
    {
        Assert.Throws<ArgumentException>(() => YachtRules.CalculateScore(YachtCategory.Choice, dice));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(7)]
    [InlineData(int.MaxValue)]
    public void CalculateScore_RejectsInvalidDie(int die)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => YachtRules.CalculateScore(YachtCategory.Choice, [1, 2, die, 4, 5]));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(12)]
    public void CalculateScore_RejectsInvalidCategory(int category)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => YachtRules.CalculateScore((YachtCategory)category, [1, 2, 3, 4, 5]));
    }

    [Theory]
    [InlineData(3, 53)]
    [InlineData(4, 54)]
    [InlineData(5, 95)]
    public void CalculateTotal_AddsOneUpperBonusAtFiftyFive(int aces, int expected)
    {
        int?[] scores = [aces, 2, 3, 12, 15, 18, null, null, null, null, null, null];
        int?[] original = (int?[])scores.Clone();
        Assert.Equal(expected, YachtRules.CalculateTotal(scores));
        Assert.Equal(expected, YachtRules.CalculateTotal(scores));
        Assert.Equal(original, scores);
    }

    [Fact]
    public void CalculateTotal_KeepsUnfilledAndZeroSlotsAndExcludesLowerScoresFromBonus()
    {
        Assert.Equal(0, YachtRules.CalculateTotal(new int?[12]));
        Assert.Equal(0, YachtRules.CalculateTotal(new int?[12].Select(_ => (int?)0).ToArray()));
        Assert.Equal(80, YachtRules.CalculateTotal([null, null, null, null, null, null, 30, null, null, null, null, 50]));
        Assert.Equal(70, YachtRules.CalculateTotal([null, null, null, null, null, null, null, null, null, null, null, 70]));
        Assert.Equal(348, YachtRules.CalculateTotal([5, 10, 15, 20, 25, 30, 30, 30, 28, 15, 30, 70]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(13)]
    public void CalculateTotal_RejectsWrongScoreCount(int count)
    {
        Assert.Throws<ArgumentException>(() => YachtRules.CalculateTotal(new int?[count]));
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(1, 10)]
    [InlineData(2, 15)]
    [InlineData(3, 20)]
    [InlineData(4, 25)]
    [InlineData(5, 30)]
    [InlineData(6, 30)]
    [InlineData(7, 30)]
    [InlineData(8, 28)]
    [InlineData(9, 15)]
    [InlineData(10, 30)]
    [InlineData(11, 70)]
    public void CalculateTotal_RejectsNegativeAndOutOfRangeStoredScores(int category, int maximum)
    {
        var scores = new int?[12];
        scores[category] = maximum + 1;
        Assert.Throws<ArgumentOutOfRangeException>(() => YachtRules.CalculateTotal(scores));
        scores[category] = -1;
        Assert.Throws<ArgumentOutOfRangeException>(() => YachtRules.CalculateTotal(scores));
    }
}
