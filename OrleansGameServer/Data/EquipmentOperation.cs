using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Data;

// 같은 작업을 다시 받아도 당시 변경량을 돌려주며 현재 잔액을 다시 변경하지 않는다.
internal sealed class EquipmentOperation
{
    public Guid AccountId { get; set; }
    public Guid OperationId { get; set; }
    public EquipmentAction Action { get; set; }
    public required Guid[] EquipmentIds { get; set; }
    public required int[] ExpectedLevels { get; set; }
    public long GoldDelta { get; set; }
    public long StoneDelta { get; set; }
    public int? NewLevel { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}
