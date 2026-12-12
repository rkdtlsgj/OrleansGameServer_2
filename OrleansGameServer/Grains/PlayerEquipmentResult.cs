using Orleans;
using OrleansGameServer.Common.Protocol;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Grains;

[GenerateSerializer]
public sealed record PlayerEquipmentSnapshot(
    [property: Id(0)] Guid EquipmentId,
    [property: Id(1)] int DefinitionId,
    [property: Id(2)] string Name,
    [property: Id(3)] EquipmentSlot Slot,
    [property: Id(4)] long MaxHp,
    [property: Id(5)] long PhysicalAttack,
    [property: Id(6)] long MagicAttack,
    [property: Id(7)] long PhysicalDefense,
    [property: Id(8)] long MagicDefense,
    [property: Id(9)] int? EquippedCharacterId)
{
    [Id(10)] public int EnhancementLevel { get; init; }
}

[GenerateSerializer]
public sealed record PlayerCharacterEquipmentSnapshot(
    [property: Id(0)] int CharacterId,
    [property: Id(1)] Guid? WeaponEquipmentId,
    [property: Id(2)] Guid? ArmorEquipmentId,
    [property: Id(3)] long Version);

[GenerateSerializer]
public sealed record PlayerDungeonEquipmentRewardSnapshot(
    [property: Id(0)] int DungeonId,
    [property: Id(1)] int DefinitionId,
    [property: Id(2)] string Name);

[GenerateSerializer]
public sealed record PlayerEquipmentInventorySnapshot(
    [property: Id(0)] PlayerEquipmentSnapshot[] Items,
    [property: Id(1)] PlayerCharacterEquipmentSnapshot[] Characters,
    [property: Id(2)] Guid? NextEquipmentId,
    [property: Id(3)] long TotalCount,
    [property: Id(4)] PlayerDungeonEquipmentRewardSnapshot[] DungeonRewards)
{
    [Id(5)] public long EnhancementStones { get; init; }
}

[GenerateSerializer]
public sealed record PlayerEquipmentActionSnapshot(
    [property: Id(0)] Guid OperationId,
    [property: Id(1)] EquipmentAction Action,
    [property: Id(2)] int ItemCount,
    [property: Id(3)] long GoldDelta,
    [property: Id(4)] long StoneDelta,
    [property: Id(5)] int? NewLevel);

[GenerateSerializer]
public sealed record PlayerEquipmentActionResult(
    [property: Id(0)] ErrorCode ErrorCode,
    [property: Id(1)] PlayerEquipmentActionSnapshot? Receipt);

[GenerateSerializer]
public sealed record PlayerEquipmentResult(
    [property: Id(0)] ErrorCode ErrorCode,
    [property: Id(1)] PlayerEquipmentInventorySnapshot? Inventory);

[GenerateSerializer]
public sealed record PlayerCharacterEquipmentResult(
    [property: Id(0)] ErrorCode ErrorCode,
    [property: Id(1)] PlayerCharacterEquipmentSnapshot? Equipment);
