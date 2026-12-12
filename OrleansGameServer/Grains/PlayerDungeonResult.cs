using Orleans;
using OrleansGameServer.Common.Protocol;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Grains;

[GenerateSerializer]
public sealed record PlayerDungeonAdmissionSnapshot(
    [property: Id(0)] Guid RunId,
    [property: Id(1)] int DungeonId,
    [property: Id(2)] DungeonStatus Status,
    [property: Id(3)] long StarCandyPaid,
    [property: Id(4)] long TicketsPaid,
    [property: Id(5)] long GoldOnClear,
    [property: Id(6)] long ElifOnClear)
{
    [Id(7)] public int? EquipmentDefinitionId { get; init; }
    [Id(8)] public string? EquipmentName { get; init; }
}

[GenerateSerializer]
public sealed record PlayerDungeonAdmissionResult(
    [property: Id(0)] ErrorCode ErrorCode,
    [property: Id(1)] PlayerDungeonAdmissionSnapshot? Run);

[GenerateSerializer]
public sealed record PlayerDungeonSettlementSnapshot(
    [property: Id(0)] Guid RunId,
    [property: Id(1)] int DungeonId,
    [property: Id(2)] DungeonStatus Status,
    [property: Id(3)] long GoldGranted,
    [property: Id(4)] long ElifGranted,
    [property: Id(5)] long StarCandyRefunded,
    [property: Id(6)] long TicketsRefunded)
{
    [Id(7)] public PlayerDungeonCombatSnapshot? Combat { get; init; }
    [Id(8)] public int? EquipmentDefinitionId { get; init; }
    [Id(9)] public Guid? EquipmentId { get; init; }
}

[GenerateSerializer]
public sealed record PlayerDungeonCombatSnapshot(
    [property: Id(0)] int MainCharacterId,
    [property: Id(1)] int MonsterId,
    [property: Id(2)] int PlayerPositionMm,
    [property: Id(3)] int MonsterPositionMm,
    [property: Id(4)] long PlayerHp,
    [property: Id(5)] long PlayerMaxHp,
    [property: Id(6)] long MonsterHp,
    [property: Id(7)] long MonsterMaxHp)
{
    [Id(8)] public int? TargetSlot { get; init; }
    [Id(9)] public PlayerHuntMonsterSnapshot[] AliveMonsters { get; init; } = [];
    [Id(10)] public int PlayerHeightMm { get; init; }
    [Id(11)] public int MonsterHeightMm { get; init; }
    [Id(12)] public bool IsAirborne { get; init; }
    [Id(13)] public PlayerHuntPlatformSnapshot[] Platforms { get; init; } = [];
    [Id(14)] public bool AutoHunt { get; init; } = true;
    [Id(15)] public long MonsterAttackSequence { get; init; }
    [Id(16)] public int? LastAttackerSlot { get; init; }
    [Id(17)] public PlayerHuntMonsterHitSnapshot? LastMonsterHit { get; init; }
    [Id(18)] public PlayerHuntMonsterHitSnapshot[] LastMonsterHits { get; init; } = [];
    [Id(19)] public PlayerHuntMonsterHitSnapshot[] RecentMonsterHits { get; init; } = [];
    [Id(20)] public long SkillCooldownRemainingMs { get; init; }
}

[GenerateSerializer]
public sealed record PlayerDungeonSettlementResult(
    [property: Id(0)] ErrorCode ErrorCode,
    [property: Id(1)] PlayerDungeonSettlementSnapshot? Settlement);
