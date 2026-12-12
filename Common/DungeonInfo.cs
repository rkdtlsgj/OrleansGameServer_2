using System.Text.Json.Serialization;

namespace OrleansGameServer.Common.Protocol;

[JsonConverter(typeof(JsonStringEnumConverter<DungeonStatus>))]
public enum DungeonStatus
{
    InProgress = 1,
    Cleared = 2,
    Refunded = 3,
    Canceled = 4
}


// 입장 당시 비용과 예정 보상이다. 실제 지급 내역은 정산 응답으로 확인한다.
public record DungeonAdmissionInfo(Guid RunId, int DungeonId, DungeonStatus Status, long StarCandyPaid, long TicketsPaid, long GoldOnClear, long ElifOnClear)
{
    public int? EquipmentDefinitionId { get; init; }
    public string? EquipmentName { get; init; }
}

// 위치는 mm 단위다. 위치와 체력은 해당 판을 소유한 서버가 계산한다.
public sealed record DungeonCombatInfo(int MainCharacterId, int MonsterId, int PlayerPositionMm, int MonsterPositionMm,
    long PlayerHp, long PlayerMaxHp, long MonsterHp, long MonsterMaxHp)
{
    public int? TargetSlot { get; init; }
    public HuntMonsterInfo[] AliveMonsters { get; init; } = [];
    public int PlayerHeightMm { get; init; }
    public int MonsterHeightMm { get; init; }
    public bool IsAirborne { get; init; }
    public HuntPlatformInfo[] Platforms { get; init; } = [];
    public bool AutoHunt { get; init; } = true;
    public long MonsterAttackSequence { get; init; }
    public int? LastAttackerSlot { get; init; }
    public HuntMonsterHitInfo? LastMonsterHit { get; init; }
    public HuntMonsterHitInfo[] LastMonsterHits { get; init; } = [];
    public HuntMonsterHitInfo[] RecentMonsterHits { get; init; } = [];
    public long SkillCooldownRemainingMs { get; init; }
}

public record DungeonSettlementInfo(Guid RunId, int DungeonId, DungeonStatus Status, RewardItem[] Rewards, RewardItem[] Refunds)
{
    // 진행 중에는 필수다. 저장된 종료 영수증을 재조회할 때는 전투 장면이 없을 수 있다.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DungeonCombatInfo? Combat { get; init; }
}
