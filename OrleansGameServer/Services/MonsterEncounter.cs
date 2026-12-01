using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;

namespace OrleansGameServer.Services;

// 한 몬스터의 이동과 체력이다. 발견한 플레이어는 같은 판이 끝날 때까지 추적한다.
internal sealed class MonsterEncounter
{
    private static readonly (int X, int Height)[] SpawnPositions =
    [
        (3000, 0), (5000, 1800), (1000, 0), (7000, 1800), (9000, 3600),
        (11000, 1800), (13000, 0), (15000, 0), (13000, 1800), (11000, 0),
        (9000, 1800), (11000, 3600), (12000, 1800), (9000, 0), (7000, 0),
        (3000, 1800), (5000, 0), (4000, 1800), (5000, 3600), (6000, 1800),
        (7000, 3600)
    ];
    private HuntMovement? _path;
    private long _pathStartedAtMs;
    private int _goalX;
    private int _goalHeight;
    private int _patrolDirection;
    private int? _observedPlayerHeight;
    private long _changeLayerAtMs;
    private readonly long _receivedDamage;

    internal int Slot { get; }
    internal int MonsterId { get; }
    internal int X { get; private set; }
    internal int Height { get; private set; }
    internal bool Airborne { get; private set; }
    internal bool Chasing { get; private set; }
    internal long MaxHp { get; }
    internal long Hp { get; private set; }
    internal long ContactDamage { get; }
    internal PlayerHuntMonsterSnapshot Snapshot => new(Slot, MonsterId, X) { HeightMm = Height, Hp = Hp, MaxHp = MaxHp };

    internal static PlayerHuntMonsterSnapshot[] SpawnMonsters(int monsterId, int firstSlot, int count)
        => Enumerable.Range(firstSlot, count).Select(slot =>
        {
            var position = SpawnPositions[slot - 1];
            return new PlayerHuntMonsterSnapshot(slot, monsterId, position.X) { HeightMm = position.Height };
        }).ToArray();

    internal MonsterEncounter(Battle player, PlayerHuntMonsterSnapshot spawn)
    {
        MonsterDefinition monster = MonsterCatalog.Find(spawn.MonsterId) ?? throw new InvalidDataException("사냥 몬스터가 등록되지 않았습니다.");
        Slot = spawn.Slot;
        MonsterId = monster.Id;
        X = spawn.PositionMm;
        Height = spawn.HeightMm;
        MaxHp = Hp = monster.MaxHp;
        _patrolDirection = Slot % 2 == 0 ? 1 : -1;
        Battle enemy = Battle.FromMonster(monster);
        _receivedDamage = BattleSimulator.CalculateDamage(player, enemy);
        ContactDamage = BattleSimulator.CalculateDamage(enemy, player);
    }

    internal void TakeHit(bool skill = false) => Hp -= Math.Min(Hp, skill ? Math.Max(1, _receivedDamage / 5) : _receivedDamage);

    internal void Advance(long nowMs)
    {
        if (_path is null)
            return;

        (X, Height, Airborne) = _path.PositionAt(nowMs - _pathStartedAtMs);

        if (nowMs - _pathStartedAtMs >= _path.DurationMs)
            _path = null;
    }

    internal PlayerHuntMonsterSnapshot NavigationTarget(long nowMs)
    {
        var position = _path is not null && Airborne ? _path.NavigationPositionAt(nowMs - _pathStartedAtMs) : (X, Height);
        return new(Slot, MonsterId, position.Item1) { HeightMm = position.Item2 };
    }

    internal void Plan(int playerX, int playerHeight, bool playerAirborne, long nowMs)
    {
        Chasing |= Math.Abs(X - playerX) <= 5000;

        // 실제 착지한 층을 잠시 확인한다. 좌우 이동만으로 대기를 다시 시작하지 않는다.
        if (playerAirborne)
            _observedPlayerHeight = null;
        else if (_observedPlayerHeight != playerHeight)
        {
            _observedPlayerHeight = playerHeight;
            _changeLayerAtMs = nowMs + 400 + (Slot - 1) % 4 * 150;
        }

        if (Airborne)
            return;

        int goalX = playerX, goalHeight = playerHeight;
        var platform = HuntMovement.Platforms.First(platform => platform.HeightMm == Height);

        if (!Chasing)
        {
            if (X <= platform.LeftMm)
                _patrolDirection = 1;
            else if (X >= platform.RightMm)
                _patrolDirection = -1;

            goalX = _patrolDirection > 0 ? platform.RightMm : platform.LeftMm;
            goalHeight = Height;
        }
        else if (playerAirborne || nowMs < _changeLayerAtMs)
        {
            goalX = Math.Clamp(playerX, platform.LeftMm, platform.RightMm);
            goalHeight = Height;
        }

        // 한 층에 착지한 뒤 플레이어 위치를 다시 판단한다. 여러 점프를 한 경로에 예약하지 않는다.
        if (goalHeight != Height)
        {
            int layer = Array.FindIndex(HuntMovement.Platforms, platform => platform.HeightMm == Height);
            var next = HuntMovement.Platforms[layer + Math.Sign(goalHeight - Height)];
            goalX = Math.Clamp(goalX, next.LeftMm, next.RightMm);
            goalHeight = next.HeightMm;
        }

        if (_path is not null && goalX == _goalX && goalHeight == _goalHeight)
            return;

        if (X == goalX && Height == goalHeight)
        {
            _path = null;
            return;
        }

        _goalX = goalX;
        _goalHeight = goalHeight;
        _path = new HuntMovement(X, Height, new(Slot, MonsterId, goalX) { HeightMm = goalHeight }, speedMmPerMs: 1, attackRangeMm: 0);
        _pathStartedAtMs = nowMs;
        (X, Height, Airborne) = _path.PositionAt(0);
    }
}

// 필드와 던전이 같은 50ms 시계로 전투한다. 조회는 시계를 진행할 뿐 새 공격을 만들지 않는다.
internal sealed class HuntCombat
{
    private const int TickMs = 50;
    private readonly Battle _player;
    private readonly HuntMovementState _movement = new();
    private readonly List<MonsterEncounter> _monsters = [];
    private readonly Func<int, PlayerHuntMonsterSnapshot[]?>? _onDefeated;
    private readonly HuntSkillState _skillState;
    private readonly long _startedAtMs;
    private readonly Queue<PlayerHuntMonsterHitSnapshot> _recentHits = new();
    private MonsterEncounter[]? _skillTargets;
    private int _skillHitsRemaining;
    private long _nextSkillHitMs;
    private long _controlSequence;
    private bool _manualSkillRequested;
    private MonsterEncounter _lastMonster;
    private long _nowMs;
    private long _nextTickMs;
    private long _nextAttackMs;
    private long _protectedUntilMs;

    internal long PlayerHp { get; private set; }
    internal long MonsterAttackSequence { get; private set; }
    internal int? LastAttackerSlot { get; private set; }
    internal PlayerHuntMonsterHitSnapshot? LastMonsterHit { get; private set; }
    internal PlayerHuntMonsterHitSnapshot[] LastMonsterHits { get; private set; } = [];
    internal PlayerHuntMonsterHitSnapshot[] RecentMonsterHits { get; private set; } = [];
    internal int PlayerPositionMm => _movement.X;
    internal int PlayerHeightMm => _movement.Y;
    internal bool IsAirborne => _movement.Airborne;
    internal bool AutoHunt => _movement.AutoHunt;
    internal MonsterEncounter Target => _monsters.Count > 0 ? _monsters[0] : _lastMonster;
    internal int? TargetSlot => _monsters.Count > 0 ? _monsters[0].Slot : null;
    internal PlayerHuntMonsterSnapshot[] AliveMonsters => _monsters.Select(monster => monster.Snapshot).ToArray();
    private bool Active => PlayerHp > 0 && _monsters.Count > 0;

    internal HuntCombat(Battle player, PlayerHuntMonsterSnapshot[] monsters, Func<int, PlayerHuntMonsterSnapshot[]?>? onDefeated = null,
        HuntSkillState? skillState = null, long startedAtMs = 0)
    {
        BattleSimulator.ValidateFighter(player, nameof(player));

        if (monsters.Length == 0)
            throw new ArgumentException("사냥할 몬스터가 없습니다.", nameof(monsters));

        _player = player;
        PlayerHp = player.MaxHp;
        _onDefeated = onDefeated;
        _skillState = skillState ?? new HuntSkillState(TimeProvider.System);
        _startedAtMs = startedAtMs;
        _monsters.AddRange(monsters.Select(spawn => new MonsterEncounter(player, spawn)));
        _lastMonster = _monsters[0];
        _movement.SetTarget(Target.Snapshot, 0);
    }

    internal void ApplyControl(HuntControlInfo control, long nowMs)
    {
        bool firstTickPending = _nextTickMs == 0 && _controlSequence == 0;

        // 첫 입력의 모드는 생성 직후의 네트워크 지연과 관계없이 첫 틱부터 적용한다.
        if (firstTickPending)
            _movement.ApplyControl(control, 0);

        if (!firstTickPending || nowMs != 0)
            Update(nowMs);

        if (!Active)
            return;

        if (!firstTickPending)
            _movement.ApplyControl(control, nowMs);

        if (control.Sequence <= _controlSequence)
            return;

        _controlSequence = control.Sequence;
        // 틱 사이의 이동 입력은 유효한 Q를 지우지 않는다. 사용할 수 없는 Q는 예약하지 않는다.
        _manualSkillRequested = !AutoHunt && (_manualSkillRequested || control.UseSkill && CanStartSkill(nowMs));
    }

    internal void Update(long nowMs)
    {
        if (!Active)
            return;

        if (nowMs < _nowMs)
            throw new InvalidOperationException("사냥 시각은 뒤로 돌아갈 수 없습니다.");

        while (_nextTickMs <= nowMs)
        {
            AdvancePositions(_nextTickMs);
            Tick(_nextTickMs);
            _nextTickMs += TickMs;

            if (!Active)
                return;
        }

        AdvancePositions(nowMs);
    }

    private void AdvancePositions(long nowMs)
    {
        _movement.AdvanceTo(nowMs);

        foreach (var monster in _monsters)
            monster.Advance(nowMs);

        _nowMs = nowMs;
    }

    private void Tick(long nowMs)
    {
        var target = _monsters[0];

        if (_skillTargets is null && (AutoHunt || _manualSkillRequested))
            StartSkill(nowMs);

        _manualSkillRequested = false;
        bool casting = _skillTargets is not null;

        if (casting)
        {
            if (nowMs >= _nextSkillHitMs)
            {
                Hit(_skillTargets!.Where(monster => monster.Hp > 0 && InRange(monster)).ToArray(), nowMs, skill: true);
                _skillHitsRemaining--;
                _nextSkillHitMs += 100;

                if (_skillHitsRemaining == 0 || _skillTargets!.All(monster => monster.Hp == 0))
                    _skillTargets = null;
            }
        }
        else if (nowMs >= _nextAttackMs && !_movement.Airborne && !target.Airborne &&
            _movement.Y == target.Height && Math.Abs(_movement.X - target.X) <= 1000)
        {
            // 대상을 먼저 고정해 처치 콜백에서 등장한 보스가 같은 공격에 맞지 않게 한다.
            var targets = _monsters.Where(InRange).OrderBy(monster => monster.Slot).ToArray();
            _nextAttackMs = nowMs + 1000;
            Hit(targets, nowMs, skill: false);
        }

        // 먼저 죽은 몬스터를 뺀 뒤 슬롯 순으로 한 번만 맞는다. 보호 시간은 표적이 바뀌어도 유지한다.
        if (nowMs >= _protectedUntilMs)
        {
            foreach (var monster in _monsters)
            {
                if (Math.Abs(_movement.X - monster.X) > 500 || Math.Abs(_movement.Y - monster.Height) > 700)
                    continue;

                PlayerHp -= Math.Min(PlayerHp, monster.ContactDamage);
                MonsterAttackSequence++;
                LastAttackerSlot = monster.Slot;
                _protectedUntilMs = nowMs + 1000;
                break;
            }
        }

        if (!Active)
            return;

        foreach (var monster in _monsters)
            monster.Plan(_movement.X, _movement.Y, _movement.Airborne, nowMs);

        _movement.SetTarget(Target.NavigationTarget(nowMs), nowMs);
    }

    private bool InRange(MonsterEncounter monster) => !_movement.Airborne && !monster.Airborne &&
        monster.Height == _movement.Y && Math.Abs(monster.X - _movement.X) <= 1000;

    private bool CanStartSkill(long nowMs) => _skillTargets is null &&
        _skillState.RemainingMs(_startedAtMs + nowMs) == 0 && _monsters.Any(InRange);

    private void StartSkill(long nowMs)
    {
        if (!CanStartSkill(nowMs))
            return;

        MonsterEncounter[] targets = _monsters.Where(InRange).OrderBy(monster => monster.Slot).ToArray();

        if (!_skillState.TryStart(_startedAtMs + nowMs))
            return;

        _skillTargets = targets;
        _skillHitsRemaining = 6;
        _nextSkillHitMs = nowMs;
        _nextAttackMs = Math.Max(_nextAttackMs, nowMs + 1000);
    }

    private void Hit(MonsterEncounter[] targets, long nowMs, bool skill)
    {
        if (targets.Length == 0)
            return;

        var hits = new PlayerHuntMonsterHitSnapshot[targets.Length];
        long sequence = LastMonsterHit?.Sequence ?? 0;

        for (int index = 0; index < targets.Length; index++)
        {
            MonsterEncounter monster = targets[index];
            long previousHp = monster.Hp;
            monster.TakeHit(skill);
            hits[index] = new(++sequence, monster.Slot, previousHp - monster.Hp) { OccurredAtMs = nowMs };
            _recentHits.Enqueue(hits[index]);

            if (_recentHits.Count > 256)
                _recentHits.Dequeue();

            if (monster.Hp != 0)
                continue;

            _lastMonster = monster;
            _monsters.Remove(monster);
            PlayerHuntMonsterSnapshot[]? spawned = _onDefeated?.Invoke(monster.Slot);

            if (spawned is not null)
                _monsters.AddRange(spawned.Select(spawn => new MonsterEncounter(_player, spawn)));
        }

        LastMonsterHits = hits;
        LastMonsterHit = hits[^1];
        RecentMonsterHits = _recentHits.ToArray();
    }
}
