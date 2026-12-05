using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Grains;

namespace OrleansGameServer.Services;

// 서로 겹치는 세 층의 발판을 한 층씩 오르내리는 시험 사냥터다.
internal sealed class HuntMovement
{
    internal static readonly PlayerHuntPlatformSnapshot[] Platforms =
    [
        new(1, 0, 16000, 0),
        new(2, 2000, 14000, 1800),
        new(3, 4000, 12000, 3600)
    ];
    private readonly int _speedMmPerMs;
    private readonly List<Segment> _segments = [];
    private readonly int _finalX;
    private readonly int _finalY;
    internal long DurationMs { get; private set; }

    private sealed record Segment(int FromX, int FromY, int ToX, int ToY, long StartsAtMs, int DurationMs);

    internal HuntMovement(int fromX, int fromY, PlayerHuntMonsterSnapshot target, int speedMmPerMs = 2, int attackRangeMm = 1000,
        int jumpDurationMs = 1000, int dropDurationMs = 600)
    {
        if (speedMmPerMs <= 0 || attackRangeMm < 0)
            throw new ArgumentOutOfRangeException(nameof(speedMmPerMs));

        if (jumpDurationMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(jumpDurationMs));

        if (dropDurationMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(dropDurationMs));

        _speedMmPerMs = speedMmPerMs;
        int layer = Array.FindIndex(Platforms, platform => platform.HeightMm == fromY);
        int targetLayer = Array.FindIndex(Platforms, platform => platform.HeightMm == target.HeightMm);

        if (layer < 0 || targetLayer < 0)
            throw new InvalidDataException("이동 시작점과 표적이 발판 위에 있어야 합니다.");

        if (fromX < Platforms[layer].LeftMm || fromX > Platforms[layer].RightMm ||
            target.PositionMm < Platforms[targetLayer].LeftMm || target.PositionMm > Platforms[targetLayer].RightMm)
            throw new InvalidDataException("이동 시작점과 표적의 가로 위치가 발판을 벗어났습니다.");

        int x = fromX;
        while (layer != targetLayer)
        {
            int nextLayer = layer + Math.Sign(targetLayer - layer);
            PlayerHuntPlatformSnapshot current = Platforms[layer];
            PlayerHuntPlatformSnapshot next = Platforms[nextLayer];
            int takeoffX = Math.Clamp(x, Math.Max(current.LeftMm, next.LeftMm), Math.Min(current.RightMm, next.RightMm));
            Walk(x, takeoffX, current.HeightMm);
            Add(takeoffX, current.HeightMm, takeoffX, next.HeightMm, nextLayer > layer ? jumpDurationMs : dropDurationMs);
            x = takeoffX;
            layer = nextLayer;
        }

        int distance = target.PositionMm - x;
        int standX = Math.Abs(distance) <= attackRangeMm ? x : target.PositionMm - Math.Sign(distance) * attackRangeMm;
        _finalX = Math.Clamp(standX, Platforms[layer].LeftMm, Platforms[layer].RightMm);
        _finalY = Platforms[layer].HeightMm;
        Walk(x, _finalX, _finalY);
    }

    internal (int X, int Y, bool Airborne) PositionAt(long elapsedMs)
    {
        foreach (Segment segment in _segments)
        {
            if (elapsedMs >= segment.StartsAtMs + segment.DurationMs)
                continue;

            double progress = Math.Clamp((double)(elapsedMs - segment.StartsAtMs) / segment.DurationMs, 0, 1);
            int x = segment.FromX + (int)Math.Round((segment.ToX - segment.FromX) * progress);
            int height = segment.ToY - segment.FromY;
            double y = segment.FromY;

            if (height > 0)
                y += height * progress + 3600 * progress * (1 - progress);
            else if (height < 0)
                y += height * progress * progress;

            return (x, (int)Math.Round(y), height != 0);
        }

        return (_finalX, _finalY, false);
    }

    internal long? LandingAfter(long elapsedMs)
    {
        foreach (Segment segment in _segments)
        {
            if (elapsedMs < segment.StartsAtMs + segment.DurationMs)
                return segment.FromY != segment.ToY ? segment.StartsAtMs + segment.DurationMs : null;
        }

        return null;
    }

    internal (int X, int Height) NavigationPositionAt(long elapsedMs)
    {
        foreach (Segment segment in _segments)
        {
            if (elapsedMs >= segment.StartsAtMs + segment.DurationMs)
                continue;

            if (segment.FromY != segment.ToY)
                return (segment.ToX, segment.ToY);

            double progress = Math.Clamp((double)(elapsedMs - segment.StartsAtMs) / segment.DurationMs, 0, 1);
            int x = segment.FromX + (int)Math.Round((segment.ToX - segment.FromX) * progress);
            return (x, segment.FromY);
        }

        return (_finalX, _finalY);
    }

    private void Walk(int fromX, int toX, int height)
    {
        int distance = Math.Abs(toX - fromX);

        if (distance == 0)
            return;

        Add(fromX, height, toX, height, (distance + _speedMmPerMs - 1) / _speedMmPerMs);
    }

    private void Add(int fromX, int fromY, int toX, int toY, int durationMs)
    {
        _segments.Add(new(fromX, fromY, toX, toY, DurationMs, durationMs));
        DurationMs += durationMs;
    }
}

// 입력은 서버 시각에 적용한다. 좌우 키가 끊기면 멈추고, 이미 시작한 점프는 착지까지 이어 간다.
internal sealed class HuntMovementState
{
    private const int SpeedMmPerMs = 2;
    private const int InputLifetimeMs = 750;
    private const int JumpDurationMs = 700;
    private const int DropDurationMs = 400;
    // 발판 끝 낙하도 아래 점프처럼 한 층(1,800mm)을 400ms에 내려온다.
    private const double GravityMmPerMsSquared = 2.0 * 1800 / (DropDurationMs * DropDurationMs);
    private HuntMovement? _automatic;
    private long _automaticStartedAtMs;
    private long? _automaticLandingAtMs;
    private Flight? _flight;
    private Fall? _fall;
    private PlayerHuntMonsterSnapshot _target = new(1, 0, 3000);
    private bool _hasTarget;
    private long _sequence;
    private int _horizontal;
    private int _manualOriginX;
    private long _manualStartedAtMs;
    private long _inputExpiresAtMs;
    private long _nowMs;

    private sealed record Flight(int FromY, int ToY, long StartedAtMs, int DurationMs, int LeftMm, int RightMm);
    private sealed record Fall(int FromY, long StartedAtMs);

    internal int X { get; private set; }
    internal int Y { get; private set; }
    internal bool Airborne { get; private set; }
    internal bool AutoHunt { get; private set; } = true;

    internal void SetTarget(PlayerHuntMonsterSnapshot target, long nowMs)
    {
        bool changed = !_hasTarget || target.PositionMm != _target.PositionMm || target.HeightMm != _target.HeightMm;
        _target = target;
        _hasTarget = true;
        _nowMs = nowMs;

        if (!AutoHunt || !changed)
            return;

        if (Airborne)
        {
            if (_automatic?.LandingAfter(nowMs - _automaticStartedAtMs) is long landing)
                _automaticLandingAtMs = _automaticStartedAtMs + landing;

            return;
        }

        StartAutomatic(nowMs);
    }

    // 조회 간격과 관계없이 이탈·착지·입력 만료 경계를 차례대로 통과한다.
    internal void AdvanceTo(long nowMs)
    {
        while (_nowMs < nowMs)
        {
            long nextMs = Math.Min(nowMs, NextBoundary(_target.PositionMm, _target.HeightMm, 1000));

            if (nextMs <= _nowMs)
                throw new InvalidDataException("이동 시각이 앞으로 진행되지 않습니다.");

            Advance(nextMs);
        }
    }

    internal void ApplyControl(HuntControlInfo control, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(control);

        if (!HuntControlValidation.IsValid(control))
            throw new ArgumentException("사냥 입력 번호와 방향을 확인하세요.", nameof(control));

        if (control.Sequence <= _sequence)
            return;

        _sequence = control.Sequence;
        bool changed = AutoHunt != control.AutoHunt;
        AutoHunt = control.AutoHunt;
        _horizontal = AutoHunt ? 0 : control.Horizontal;
        _inputExpiresAtMs = nowMs + InputLifetimeMs;
        ResetManualOrigin(nowMs);

        if (changed && !AutoHunt && _automatic is not null)
        {
            long? landing = _automatic.LandingAfter(nowMs - _automaticStartedAtMs);
            _automaticLandingAtMs = landing is long end ? _automaticStartedAtMs + end : null;

            if (landing is null)
                _automatic = null;
        }

        if (changed && AutoHunt && !Airborne)
            StartAutomatic(nowMs);

        if (!AutoHunt && !Airborne && (control.Jump || control.DropThrough))
            StartFlight(control.DropThrough, nowMs);
    }

    // 이동이나 사거리 판정이 바뀌는 시각만 반환하므로 오래 뒤 조회해도 ms마다 반복하지 않는다.
    internal long NextBoundary(int targetX, int targetY, int range)
    {
        if (_automatic is not null)
            return _automaticLandingAtMs ?? _automaticStartedAtMs + _automatic.DurationMs;

        long boundary = _flight is not null ? _flight.StartedAtMs + _flight.DurationMs : long.MaxValue;

        if (_fall is not null)
            boundary = NextFallBoundary();

        if (_horizontal == 0 || _nowMs >= _inputExpiresAtMs)
            return boundary;

        boundary = Math.Min(boundary, _inputExpiresAtMs);

        if (Airborne)
            return boundary;

        var platform = PlatformAt(Y);

        if (Y > 0)
        {
            int distanceToEdge = _horizontal > 0 ? platform.RightMm - X : X - platform.LeftMm;
            boundary = Math.Min(boundary, _nowMs + distanceToEdge / SpeedMmPerMs + 1);
        }

        if (Y != targetY)
            return boundary;

        int left = targetX - range, right = targetX + range;
        long distance = -1;

        if (X < left && _horizontal > 0 && platform.RightMm >= left)
            distance = (left - X + SpeedMmPerMs - 1) / SpeedMmPerMs;
        else if (X > right && _horizontal < 0 && platform.LeftMm <= right)
            distance = (X - right + SpeedMmPerMs - 1) / SpeedMmPerMs;
        else if (X >= left && X <= right && _horizontal > 0 && platform.RightMm > right)
            distance = (right - X) / SpeedMmPerMs + 1;
        else if (X >= left && X <= right && _horizontal < 0 && platform.LeftMm < left)
            distance = (X - left) / SpeedMmPerMs + 1;

        return distance > 0 ? Math.Min(boundary, _nowMs + distance) : boundary;
    }

    internal void Advance(long nowMs)
    {
        _nowMs = nowMs;

        if (_automatic is not null)
        {
            (X, Y, Airborne) = _automatic.PositionAt(nowMs - _automaticStartedAtMs);
            long endsAtMs = _automaticLandingAtMs ?? _automaticStartedAtMs + _automatic.DurationMs;

            if (nowMs < endsAtMs)
                return;

            bool interrupted = _automaticLandingAtMs.HasValue;
            _automatic = null;
            _automaticLandingAtMs = null;
            Airborne = false;
            ResetManualOrigin(nowMs);

            if (interrupted && AutoHunt)
                StartAutomatic(nowMs);

            return;
        }

        var ground = HuntMovement.Platforms[0];
        int left = _flight?.LeftMm ?? ground.LeftMm;
        int right = _flight?.RightMm ?? ground.RightMm;
        long movingMs = Math.Max(0, Math.Min(nowMs, _inputExpiresAtMs) - _manualStartedAtMs);
        X = (int)Math.Clamp(_manualOriginX + _horizontal * SpeedMmPerMs * movingMs, left, right);

        if (_fall is not null)
        {
            AdvanceFall(nowMs);
            return;
        }

        if (_flight is null)
        {
            var platform = PlatformAt(Y);

            if (X < platform.LeftMm || X > platform.RightMm)
            {
                _fall = new(Y, nowMs);
                Airborne = true;
            }

            return;
        }

        double progress = Math.Clamp((double)(nowMs - _flight.StartedAtMs) / _flight.DurationMs, 0, 1);
        int height = _flight.ToY - _flight.FromY;
        double offset = height < 0 ? height * progress * progress : height * progress + 3600 * progress * (1 - progress);
        Y = _flight.FromY + (int)Math.Round(offset);
        Airborne = progress < 1;

        if (Airborne)
            return;

        Y = _flight.ToY;
        _flight = null;
        ResetManualOrigin(nowMs);

        if (AutoHunt)
            StartAutomatic(nowMs);
    }

    private void StartAutomatic(long nowMs)
    {
        // 캐릭터만 공중 이동을 빠르게 한다. 몬스터는 기본 이동 시간을 유지한다.
        _automatic = new HuntMovement(X, Y, _target, jumpDurationMs: JumpDurationMs, dropDurationMs: DropDurationMs);
        _automaticStartedAtMs = nowMs;
        _automaticLandingAtMs = null;
        (X, Y, Airborne) = _automatic.PositionAt(0);

        if (_automatic.DurationMs == 0)
            _automatic = null;
    }

    private void StartFlight(bool dropThrough, long nowMs)
    {
        // shortcut: 버튼 점프는 겹치는 인접 발판을 잇는 궤적을 쓴다. 자유 점프를 도입할 때 공통 충돌 판정으로 바꾼다.
        var current = PlatformAt(Y);
        var destination = HuntMovement.Platforms.FirstOrDefault(platform => platform.HeightMm == Y + (dropThrough ? -1800 : 1800) && X >= platform.LeftMm && X <= platform.RightMm);

        if (dropThrough && destination is null)
            return;

        destination ??= current;
        _flight = new(Y, destination.HeightMm, nowMs, dropThrough ? DropDurationMs : JumpDurationMs,
            Math.Max(current.LeftMm, destination.LeftMm), Math.Min(current.RightMm, destination.RightMm));
        Airborne = true;
    }

    private long NextFallBoundary()
    {
        long next = long.MaxValue;

        foreach (var platform in HuntMovement.Platforms)
        {
            if (platform.HeightMm >= _fall!.FromY)
                continue;

            long crossing = FallCrossingAt(platform.HeightMm);

            if (crossing > _nowMs)
                next = Math.Min(next, crossing);
        }

        return next;
    }

    // 아래 발판 윗면을 지나는 순간의 X로 착지를 판단한다. 방향을 바꿔도 낙하 시작 시각은 유지한다.
    private void AdvanceFall(long nowMs)
    {
        long elapsedMs = nowMs - _fall!.StartedAtMs;
        Y = _fall.FromY - (int)Math.Round(GravityMmPerMsSquared * elapsedMs * elapsedMs / 2);

        foreach (var platform in HuntMovement.Platforms)
        {
            if (platform.HeightMm >= _fall.FromY || FallCrossingAt(platform.HeightMm) != nowMs || X < platform.LeftMm || X > platform.RightMm)
                continue;

            Y = platform.HeightMm;
            _fall = null;
            Airborne = false;
            ResetManualOrigin(nowMs);

            if (AutoHunt)
                StartAutomatic(nowMs);

            return;
        }
    }

    private long FallCrossingAt(int heightMm)
        => _fall!.StartedAtMs + (long)Math.Ceiling(Math.Sqrt(2 * (_fall.FromY - heightMm) / GravityMmPerMsSquared));

    private void ResetManualOrigin(long nowMs)
    {
        _manualOriginX = X;
        _manualStartedAtMs = nowMs;
    }

    private static PlayerHuntPlatformSnapshot PlatformAt(int height)
        => HuntMovement.Platforms.First(platform => platform.HeightMm == height);
}
