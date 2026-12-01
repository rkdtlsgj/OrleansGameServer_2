using Orleans;
using OrleansGameServer.Common.Protocol;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Grains;

[GenerateSerializer]
public sealed record PlayerHuntControl([property: Id(0)] long Sequence, [property: Id(1)] int Horizontal,
    [property: Id(2)] bool Jump, [property: Id(3)] bool DropThrough, [property: Id(4)] bool AutoHunt)
{
    [Id(5)] public bool UseSkill { get; init; }
    internal HuntControlInfo ToInfo() => new(Sequence, Horizontal, Jump, DropThrough, AutoHunt) { UseSkill = UseSkill };
}

[GenerateSerializer]
public sealed record PlayerHuntMonsterSnapshot([property: Id(0)] int Slot, [property: Id(1)] int MonsterId, [property: Id(2)] int PositionMm)
{
    [Id(3)] public int HeightMm { get; init; }
    [Id(4)] public long? Hp { get; init; }
    [Id(5)] public long? MaxHp { get; init; }
}

[GenerateSerializer]
public sealed record PlayerHuntMonsterHitSnapshot([property: Id(0)] long Sequence, [property: Id(1)] int Slot, [property: Id(2)] long Damage)
{
    [Id(3)] public long OccurredAtMs { get; init; }
}

[GenerateSerializer]
public sealed record PlayerHuntPlatformSnapshot([property: Id(0)] int Id, [property: Id(1)] int LeftMm,
    [property: Id(2)] int RightMm, [property: Id(3)] int HeightMm);

[GenerateSerializer]
public sealed record PlayerFieldHuntSnapshot(
    [property: Id(0)] Guid HuntId,
    [property: Id(1)] int AttemptNumber,
    [property: Id(2)] int StageId,
    [property: Id(3)] string StageName,
    [property: Id(4)] FieldHuntStatus Status,
    [property: Id(5)] long PlayerHp,
    [property: Id(6)] long PlayerMaxHp,
    [property: Id(7)] int PlayerPositionMm,
    [property: Id(8)] int RemainingFieldMonsters,
    [property: Id(9)] bool BossActive,
    [property: Id(10)] int? TargetSlot,
    [property: Id(11)] int? MonsterId,
    [property: Id(12)] long TargetHp)
{
    [Id(13)] public int HighestClearedStageId { get; init; }
    [Id(14)] public PlayerFieldHuntClear? LastClear { get; init; }
    [Id(15)] public PlayerHuntMonsterSnapshot[] AliveMonsters { get; init; } = [];
    [Id(16)] public int PlayerHeightMm { get; init; }
    [Id(17)] public bool IsAirborne { get; init; }
    [Id(18)] public PlayerHuntPlatformSnapshot[] Platforms { get; init; } = [];
    [Id(19)] public bool AutoHunt { get; init; } = true;
    [Id(20)] public long MonsterAttackSequence { get; init; }
    [Id(21)] public int? LastAttackerSlot { get; init; }
    [Id(22)] public PlayerHuntMonsterHitSnapshot? LastMonsterHit { get; init; }
    [Id(23)] public PlayerHuntMonsterHitSnapshot[] LastMonsterHits { get; init; } = [];
    [Id(24)] public PlayerHuntMonsterHitSnapshot[] RecentMonsterHits { get; init; } = [];
    [Id(25)] public long SkillCooldownRemainingMs { get; init; }
}

[GenerateSerializer]
public sealed record PlayerFieldHuntClear(
    [property: Id(0)] Guid HuntId, [property: Id(1)] int AttemptNumber, [property: Id(2)] int StageId,
    [property: Id(3)] bool IsFirstClear, [property: Id(4)] long GoldGranted, [property: Id(5)] long ElifGranted);

[GenerateSerializer]
public sealed record PlayerFieldHuntResult([property: Id(0)] ErrorCode ErrorCode, [property: Id(1)] PlayerFieldHuntSnapshot? Hunt);
