namespace OrleansGameServer.Data;

internal class PlayerStageProgress
{
    public Guid AccountId { get; set; }
    public int HighestClearedStageId { get; set; }
    public DateTimeOffset NextBattleAtUtc { get; set; } = DateTimeOffset.UnixEpoch;
}