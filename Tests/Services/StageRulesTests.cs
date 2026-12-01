using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class StageRulesTests
{
    [Theory]
    [InlineData(1, 0, BattleOutcome.Victory, 1, true, 20, 7)]
    [InlineData(2, 1, BattleOutcome.Victory, 2, true, 20, 7)]
    [InlineData(1, 1, BattleOutcome.Victory, 1, false, 20, 0)]
    [InlineData(1, 3, BattleOutcome.Victory, 3, false, 20, 0)]
    [InlineData(2, 1, BattleOutcome.Defeat, 1, false, 0, 0)]
    [InlineData(2, 1, BattleOutcome.RoundLimit, 1, false, 0, 0)]
    [InlineData(1, 3, BattleOutcome.Defeat, 3, false, 0, 0)]
    public void CalculateReward_AdvancesOnlyOnFirstVictory(
        int stageId, int highest, BattleOutcome outcome, int expectedHighest,
        bool expectedFirstClear, long expectedGold, long expectedElif)
    {
        var stage = new StageDefinition(stageId, "보상 검산용", 2001, 2002, 20, 7);

        StageReward result = StageRules.CalculateReward(stage, highest, outcome);

        Assert.Equal(new StageReward(expectedHighest, expectedFirstClear, expectedGold, expectedElif), result);
    }

    [Fact]
    public void CalculateReward_FinalStageCanBeClearedAgainWithoutAnotherFirstClearReward()
    {
        int lastId = StageCatalog.Count;
        StageDefinition last = Assert.IsType<StageDefinition>(StageCatalog.Find(lastId));
        StageReward first = StageRules.CalculateReward(last, lastId - 1, BattleOutcome.Victory);
        StageReward repeat = StageRules.CalculateReward(last, first.HighestClearedStageId, BattleOutcome.Victory);

        Assert.Equal(new StageReward(lastId, true, last.GoldReward, last.FirstClearElifReward), first);
        Assert.Equal(new StageReward(lastId, false, last.GoldReward, 0), repeat);
    }

    [Fact]
    public void CalculateReward_PreservesLongRewardsAndZeroRewardProgress()
    {
        var stage = new StageDefinition(1, "보상 검산용", 2001, 2002, long.MaxValue, long.MaxValue);
        Assert.Equal(new StageReward(1, true, long.MaxValue, long.MaxValue),
            StageRules.CalculateReward(stage, 0, BattleOutcome.Victory));

        Assert.Equal(new StageReward(1, true, 0, 0),
            StageRules.CalculateReward(stage with { GoldReward = 0, FirstClearElifReward = 0 },
                0, BattleOutcome.Victory));
    }

    [Fact]
    public void CalculateReward_MaximumProgressDoesNotOverflowUnlockCheck()
    {
        var stage = new StageDefinition(int.MaxValue, "진행도 경계값", 2001, 2002, 20, 7);
        Assert.Equal(new StageReward(int.MaxValue, false, 20, 0),
            StageRules.CalculateReward(stage, int.MaxValue, BattleOutcome.Victory));
    }

    [Theory]
    [InlineData(0, 0, BattleOutcome.Victory)]
    [InlineData(-1, 0, BattleOutcome.Victory)]
    [InlineData(1, -1, BattleOutcome.Victory)]
    [InlineData(2, 0, BattleOutcome.Victory)]
    [InlineData(3, 1, BattleOutcome.Defeat)]
    [InlineData(1, 0, (BattleOutcome)0)]
    [InlineData(1, 0, (BattleOutcome)99)]
    public void CalculateReward_RejectsInvalidProgressOrOutcome(int stageId, int highest, BattleOutcome outcome)
    {
        var stage = new StageDefinition(stageId, "보상 검산용", 2001, 2002, 20, 7);
        Assert.Throws<ArgumentOutOfRangeException>(() => StageRules.CalculateReward(stage, highest, outcome));
    }

    [Fact]
    public void CalculateReward_RejectsMissingStage()
    {
        Assert.Throws<ArgumentNullException>(() => StageRules.CalculateReward(null!, 0, BattleOutcome.Victory));
    }
}
