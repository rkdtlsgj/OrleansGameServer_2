using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Data;

// 같은 정의의 장비도 획득할 때마다 별개의 ID를 갖는다. 원본 던전 기록으로 중복 지급을 막는다.
internal sealed class PlayerEquipment
{
    public Guid AccountId { get; set; }
    public Guid EquipmentId { get; set; }
    public int DefinitionId { get; set; }
    public EquipmentSlot Slot { get; set; }
    public Guid SourceRunId { get; set; }
    public int? EquippedCharacterId { get; set; }
    public int EnhancementLevel { get; set; }

    // 처분한 장비도 과거 던전 정산에서 원래 지급 ID를 찾을 수 있어야 한다.
    public bool IsDisposed { get; set; }
}
