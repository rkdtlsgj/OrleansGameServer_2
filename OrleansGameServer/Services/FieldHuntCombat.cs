using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;

namespace OrleansGameServer.Services;

// 한 판의 서버 경과 시간으로 이동 위치와 공격 결과를 계산한다.
internal sealed class FieldHuntCombat
{
    private readonly TimeProvider _clock;
    private readonly long _startedAt;
    private readonly Battle _player;
    private readonly HuntCombat _combat;
    private readonly HuntSkillState _skillState;

    internal FieldHuntAttempt Attempt { get; }
    internal PlayerHuntMonsterSnapshot[] AliveMonsters => _combat.AliveMonsters;
    internal long PlayerHp => _combat.PlayerHp;
    internal long MonsterAttackSequence => _combat.MonsterAttackSequence;
    internal int? LastAttackerSlot => _combat.LastAttackerSlot;
    internal PlayerHuntMonsterHitSnapshot? LastMonsterHit => _combat.LastMonsterHit;
    internal PlayerHuntMonsterHitSnapshot[] LastMonsterHits => _combat.LastMonsterHits;
    internal PlayerHuntMonsterHitSnapshot[] RecentMonsterHits => _combat.RecentMonsterHits;
    internal long SkillCooldownRemainingMs => _skillState.RemainingMs(_skillState.AtTimestamp(_clock.GetTimestamp()));
    internal long PlayerMaxHp => _player.MaxHp;
    internal int PlayerPositionMm => _combat.PlayerPositionMm;
    internal int PlayerHeightMm => _combat.PlayerHeightMm;
    internal bool IsAirborne => _combat.IsAirborne;
    internal bool AutoHunt => _combat.AutoHunt;
    internal PlayerHuntPlatformSnapshot[] Platforms => HuntMovement.Platforms;
    internal int? TargetSlot => Attempt.IsCleared || Attempt.IsFailed ? null : _combat.TargetSlot;
    internal long TargetHp => _combat.Target.Hp;

    internal FieldHuntCombat(FieldHuntStage stage, PlayerFormationSnapshot formation, TimeProvider timeProvider, HuntSkillState? skillState = null)
        : this(stage, Battle.FromFormation(formation), timeProvider, skillState) { }

    private FieldHuntCombat(FieldHuntStage stage, Battle player, TimeProvider timeProvider, HuntSkillState? skillState)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        Attempt = new FieldHuntAttempt(stage);
        BattleSimulator.ValidateFighter(player, nameof(player));
        _player = player;
        _clock = timeProvider;
        _skillState = skillState ?? new HuntSkillState(_clock);
        _startedAt = _clock.GetTimestamp();
        _combat = new HuntCombat(player, MonsterEncounter.SpawnMonsters(stage.FieldMonsterId, 1, stage.FieldMonsterCount), OnDefeated,
            _skillState, _skillState.AtTimestamp(_startedAt));
    }

    // 입력 전까지 지난 시간은 이전 입력으로 처리한다. 이미 끝난 판에는 입력을 적용하지 않는다.
    internal void ApplyControl(HuntControlInfo control)
    {
        long nowMs = _clock.GetElapsedTime(_startedAt).Ticks / TimeSpan.TicksPerMillisecond;

        if (Attempt.IsCleared || Attempt.IsFailed)
            return;

        _combat.ApplyControl(control, nowMs);

        if (PlayerHp == 0)
            Attempt.Fail();
    }

    // 같은 시각에 다시 조회해도 체력과 처치 결과가 달라지지 않는다.
    internal void Update() => Update(_clock.GetElapsedTime(_startedAt).Ticks / TimeSpan.TicksPerMillisecond);

    private void Update(long nowMs)
    {
        if (Attempt.IsCleared || Attempt.IsFailed)
            return;

        _combat.Update(nowMs);

        if (PlayerHp == 0)
            Attempt.Fail();
    }

    internal FieldHuntCombat Restart()
    {
        if (!Attempt.IsFailed)
            throw new InvalidOperationException("패배한 필드 사냥만 다시 시작할 수 있습니다.");

        return new FieldHuntCombat(Attempt.Stage, _player, _clock, _skillState);
    }

    private PlayerHuntMonsterSnapshot[]? OnDefeated(int slot)
    {
        if (!Attempt.ReportDefeat(slot))
            return null;

        return Attempt.BossActive ? MonsterEncounter.SpawnMonsters(Attempt.Stage.BossMonsterId!.Value, Attempt.Stage.FieldMonsterCount + 1, 1) : null;
    }
}
