using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Services;

internal sealed record DungeonBattleUpdate(ErrorCode ErrorCode, DungeonCombat? Combat, DungeonSettlement? Settlement);

// PlayerGrain 하나가 자기 계정의 진행 중인 던전 한 판을 보관한다.
internal sealed class DungeonCombatSession
{
    internal DungeonCombat? Current { get; set; }

    internal void Clear(Guid runId)
    {
        if (Current?.RunId == runId)
            Current = null;
    }
}

internal sealed class DungeonCombat
{
    private readonly TimeProvider _clock;
    private readonly long _startedAt;
    private readonly Battle _player;
    private readonly MonsterDefinition _monster;
    private readonly HuntCombat _combat;
    private readonly HuntSkillState _skillState;
    internal Guid AccountId { get; }
    internal Guid ConnectionId { get; }
    internal Guid RunId { get; }
    internal int DungeonId { get; }
    internal int MonsterId => _monster.Id;
    internal int MainCharacterId { get; }
    internal long PlayerMaxHp => _player.MaxHp;
    internal PlayerHuntMonsterSnapshot[] AliveMonsters => _combat.AliveMonsters;
    internal int? TargetSlot => _combat.TargetSlot;
    internal int PlayerPositionMm => _combat.PlayerPositionMm;
    internal int PlayerHeightMm => _combat.PlayerHeightMm;
    internal bool IsAirborne => _combat.IsAirborne;
    internal bool AutoHunt => _combat.AutoHunt;
    internal PlayerHuntPlatformSnapshot[] Platforms => HuntMovement.Platforms;
    internal int MonsterPositionMm => _combat.Target.X;
    internal int MonsterHeightMm => _combat.Target.Height;
    internal long PlayerHp => _combat.PlayerHp;
    internal long MonsterAttackSequence => _combat.MonsterAttackSequence;
    internal int? LastAttackerSlot => _combat.LastAttackerSlot;
    internal PlayerHuntMonsterHitSnapshot? LastMonsterHit => _combat.LastMonsterHit;
    internal PlayerHuntMonsterHitSnapshot[] LastMonsterHits => _combat.LastMonsterHits;
    internal PlayerHuntMonsterHitSnapshot[] RecentMonsterHits => _combat.RecentMonsterHits;
    internal long SkillCooldownRemainingMs => _skillState.RemainingMs(_skillState.AtTimestamp(_clock.GetTimestamp()));
    internal long MonsterHp => _combat.Target.Hp;
    internal long MonsterMaxHp => _combat.Target.MaxHp;

    internal DungeonCombat(DungeonRun run, PlayerFormationSnapshot formation, DungeonDefinition dungeon, TimeProvider clock, HuntSkillState? skillState = null)
    {
        AccountId = run.AccountId;
        ConnectionId = run.ConnectionId;
        RunId = run.RunId;
        DungeonId = run.DungeonId;
        MainCharacterId = formation.MainCharacterId;
        _player = Battle.FromFormation(formation);
        BattleSimulator.ValidateFighter(_player, nameof(formation));
        _monster = MonsterCatalog.Find(dungeon.MonsterId) ?? throw new InvalidDataException("던전 몬스터가 없습니다.");
        _clock = clock;
        _skillState = skillState ?? new HuntSkillState(clock);
        _startedAt = clock.GetTimestamp();
        _combat = new HuntCombat(_player, MonsterEncounter.SpawnMonsters(MonsterId, 1, dungeon.MonsterCount), skillState: _skillState,
            startedAtMs: _skillState.AtTimestamp(_startedAt));
    }

    internal void Update() => _combat.Update(_clock.GetElapsedTime(_startedAt).Ticks / TimeSpan.TicksPerMillisecond);

    internal void ApplyControl(HuntControlInfo control)
    {
        long nowMs = _clock.GetElapsedTime(_startedAt).Ticks / TimeSpan.TicksPerMillisecond;
        _combat.ApplyControl(control, nowMs);
    }
}
