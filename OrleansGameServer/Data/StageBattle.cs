using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Data;

// 처리한 전투 결과를 보관한다. 재시도 때 이 기록을 반환하고 보상을 다시 지급하지 않는다.
internal class StageBattle
{
    public Guid AccountId { get; set; }
    public Guid OperationId { get; set; }
    public int StageId { get; set; }
    public int MonsterId { get; set; }
    public BattleOutcome Outcome { get; set; }
    public int Rounds { get; set; }
    public long PlayerHp { get; set; }
    public long EnemyHp { get; set; }
    public bool IsFirstClear { get; set; }
    public long GoldGranted { get; set; }
    public long ElifGranted { get; set; }
    public int HighestClearedStageId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset NextBattleAtUtc { get; set; }
}