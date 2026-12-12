namespace OrleansGameServer.Data;

internal enum DungeonRunStatus
{
    InProgress = 1,
    Cleared = 2,
    Refunded = 3,
    Canceled = 4 // 입장 전에 취소가 확정되어 재화를 차감하지 않은 상태
}

// 정산할 때는 입장 시 확정한 비용과 보상을 사용한다.
internal sealed class DungeonRun
{
    public Guid AccountId { get; init; }
    public Guid RunId { get; init; }
    public Guid ConnectionId { get; init; }
    public int DungeonId { get; init; }
    public long StarCandyPaid { get; init; }
    public long TicketsPaid { get; init; }
    public long GoldOnClear { get; init; }
    public long ElifOnClear { get; init; }
    // 이전 입장 기록은 null이다. 현재 보상표로 장비를 소급 지급하지 않는다.
    public int? EquipmentDefinitionId { get; init; }
    public DungeonRunStatus Status { get; set; } = DungeonRunStatus.InProgress;
}
