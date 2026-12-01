using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;

namespace OrleansGameServer.Services;

internal sealed record StageReward(int HighestClearedStageId, bool IsFirstClear, long GoldGranted, long ElifGranted);

internal static class StageRules
{
    internal static readonly TimeSpan BattleInterval = TimeSpan.FromSeconds(3);

    // 승리 여부와 기존 진행도로 이번 지급량을 계산한다. DB 상태는 바꾸지 않는다.
    internal static StageReward CalculateReward(StageDefinition stage, int highestClearedStageId, BattleOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(stage);

        if (highestClearedStageId < 0)
            throw new ArgumentOutOfRangeException(nameof(highestClearedStageId));

        if (stage.Id <= 0 || stage.Id > (long)highestClearedStageId + 1)
            throw new ArgumentOutOfRangeException(nameof(stage), "아직 입장할 수 없는 스테이지입니다.");

        if (outcome is not (BattleOutcome.Victory or BattleOutcome.Defeat or BattleOutcome.RoundLimit))
            throw new ArgumentOutOfRangeException(nameof(outcome));

        if (outcome != BattleOutcome.Victory)
            return new StageReward(highestClearedStageId, false, 0, 0);

        bool isFirstClear = stage.Id > highestClearedStageId;
        return new StageReward(Math.Max(highestClearedStageId, stage.Id), isFirstClear, stage.GoldReward, isFirstClear ? stage.FirstClearElifReward : 0);
    }
}