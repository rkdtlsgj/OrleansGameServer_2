using Orleans;
using OrleansGameServer.Common.Protocol;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Grains;

[GenerateSerializer]
public sealed record PlayerBattleSnapshot(
    [property: Id(0)] int MonsterId,
    [property: Id(1)] BattleOutcome Outcome,
    [property: Id(2)] int Rounds,
    [property: Id(3)] long PlayerHp,
    [property: Id(4)] long EnemyHp);

// 패배도 계산 성공이다. 요청 처리 오류일 때만 Battle이 null이다.
[GenerateSerializer]
public sealed record PlayerBattleResult([property: Id(0)] ErrorCode ErrorCode, [property: Id(1)] PlayerBattleSnapshot? Battle);