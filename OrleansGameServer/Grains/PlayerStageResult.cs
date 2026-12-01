using Orleans;
using OrleansGameServer.Common.Protocol;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Grains;

// Grain 호출 경계를 넘어 전달할 스테이지 목록 항목이다.
[GenerateSerializer]
public sealed record PlayerStageSnapshot(
    [property: Id(0)] int Id,
    [property: Id(1)] string Name,
    [property: Id(2)] int MonsterId,
    [property: Id(3)] long GoldReward,
    [property: Id(4)] long FirstClearElifReward,
    [property: Id(5)] bool IsUnlocked,
    [property: Id(6)] bool IsCleared);

[GenerateSerializer]
public sealed record PlayerStagesSnapshot(
    [property: Id(0)] int HighestClearedStageId,
    [property: Id(1)] DateTimeOffset NextBattleAtUtc,
    [property: Id(2)] PlayerStageSnapshot[] Stages)
{
    [Id(3)] public int FieldHuntHighestClearedStageId { get; init; }
}

[GenerateSerializer]
public sealed record PlayerStagesResult([property: Id(0)] ErrorCode ErrorCode, [property: Id(1)] PlayerStagesSnapshot? Stages);

// 서비스가 확정한 전투 결과만 옮긴다. Grain에서 보상을 다시 계산하지 않는다.
[GenerateSerializer]
public sealed record PlayerStageBattleSnapshot(
    [property: Id(0)] Guid OperationId,
    [property: Id(1)] int StageId,
    [property: Id(2)] int MonsterId,
    [property: Id(3)] BattleOutcome Outcome,
    [property: Id(4)] int Rounds,
    [property: Id(5)] long PlayerHp,
    [property: Id(6)] long EnemyHp,
    [property: Id(7)] bool IsFirstClear,
    [property: Id(8)] long GoldGranted,
    [property: Id(9)] long ElifGranted,
    [property: Id(10)] int HighestClearedStageId,
    [property: Id(11)] DateTimeOffset CreatedAtUtc,
    [property: Id(12)] DateTimeOffset NextBattleAtUtc);

// 패배·라운드 제한도 정상 처리다. 요청 처리 오류일 때만 Battle이 null이다.
[GenerateSerializer]
public sealed record PlayerStageBattleResult([property: Id(0)] ErrorCode ErrorCode, [property: Id(1)] PlayerStageBattleSnapshot? Battle);
