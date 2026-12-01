using System.Text.Json.Serialization;

namespace OrleansGameServer.Common.Protocol;

[JsonConverter(typeof(JsonStringEnumConverter<FieldHuntAction>))]
public enum FieldHuntAction { Start = 1, Poll = 2, Next = 3, Stop = 4 }

[JsonConverter(typeof(JsonStringEnumConverter<FieldHuntStatus>))]
public enum FieldHuntStatus { Active = 1, Defeated = 2, Cleared = 3, Stopped = 4 }

// 슬롯은 같은 판 안에서 개체를 식별한다. 같은 종류의 몬스터도 서로 다른 슬롯을 사용한다.
public sealed record HuntMonsterInfo(int Slot, int MonsterId, int PositionMm)
{
    public int HeightMm { get; init; }
    public long? Hp { get; init; }
    public long? MaxHp { get; init; }
}

// 한 판 안에서 실제로 감소한 체력이다. 마지막 일격도 사라진 몬스터의 슬롯으로 전달한다.
public sealed record HuntMonsterHitInfo(long Sequence, int Slot, long Damage)
{
    // 해당 판의 서버 시계 기준이다. 한 응답에 들어온 연타도 시간 간격을 유지해 표시한다.
    public long OccurredAtMs { get; init; }
}

// 발판의 좌우 끝과 윗면 높이도 서버 좌표(mm)를 사용한다.
public sealed record HuntPlatformInfo(int Id, int LeftMm, int RightMm, int HeightMm);

// 좌표나 피해량 대신 입력만 보낸다. 같은 판의 Sequence는 증가시키며 점프는 한 번만 적용한다.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HuntControlInfo([property: JsonRequired] long Sequence, [property: JsonRequired] int Horizontal,
    [property: JsonRequired] bool Jump, [property: JsonRequired] bool DropThrough, [property: JsonRequired] bool AutoHunt)
{
    public bool UseSkill { get; init; }
}

// 같은 자동 사냥 안에서 AttemptNumber가 바뀌면 새 판이다. 위치의 단위는 mm다.
public sealed record FieldHuntInfo(Guid HuntId, int AttemptNumber, int StageId, string StageName, FieldHuntStatus Status,
    long PlayerHp, long PlayerMaxHp, int PlayerPositionMm, int RemainingFieldMonsters, bool BossActive, int? TargetSlot, int? MonsterId, long TargetHp)
{
    public int HighestClearedStageId { get; init; }
    public FieldHuntClearInfo? LastClear { get; init; }
    public HuntMonsterInfo[] AliveMonsters { get; init; } = [];
    public int PlayerHeightMm { get; init; }
    public bool IsAirborne { get; init; }
    public HuntPlatformInfo[] Platforms { get; init; } = [];
    public bool AutoHunt { get; init; } = true;
    // 한 판 안에서 실제로 피해를 준 마지막 몬스터와 증가하는 공격 순번이다.
    public long MonsterAttackSequence { get; init; }
    public int? LastAttackerSlot { get; init; }
    public HuntMonsterHitInfo? LastMonsterHit { get; init; }
    // 마지막 공격 한 번에 피해를 받은 모든 개체다. 단일 결과는 이전 클라이언트 호환용으로 유지한다.
    public HuntMonsterHitInfo[] LastMonsterHits { get; init; } = [];
    public HuntMonsterHitInfo[] RecentMonsterHits { get; init; } = [];
    public long SkillCooldownRemainingMs { get; init; }
}

// 실제 지급한 판의 영수증이다. 다음 판이나 중지 응답에서도 같은 식별자로 전달한다.
public sealed record FieldHuntClearInfo(Guid HuntId, int AttemptNumber, int StageId, bool IsFirstClear, RewardItem[] Rewards);
