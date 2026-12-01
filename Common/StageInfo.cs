namespace OrleansGameServer.Common.Protocol;

// 목록에서 표시할 기본 보상과 이 계정의 입장·클리어 상태다.
public record StageInfo(int Id, string Name, int MonsterId, long GoldReward, long FirstClearElifReward, bool IsUnlocked, bool IsCleared);

public record StagesInfo(int HighestClearedStageId, DateTimeOffset NextBattleAtUtc, StageInfo[] Stages)
{
    // 이전 서버의 응답에는 이 필드가 없다. 지금 서버는 미클리어 계정에 0을 보낸다.
    public int? FieldHuntHighestClearedStageId { get; init; }
}

// 재조회도 저장 당시 결과를 반환한다. 현재 잔액은 GetPlayer로 다시 조회한다.
public record StageBattleInfo(Guid OperationId, int StageId, int MonsterId, BattleOutcome Outcome, int Rounds, long PlayerHp, long EnemyHp, bool IsFirstClear, RewardItem[] Rewards, int HighestClearedStageId, DateTimeOffset CreatedAtUtc, DateTimeOffset NextBattleAtUtc);
