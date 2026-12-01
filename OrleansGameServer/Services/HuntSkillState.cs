namespace OrleansGameServer.Services;

// 계정의 필드·던전이 같은 단조 시계와 재사용 대기시간을 공유한다.
internal sealed class HuntSkillState
{
    internal const int CooldownMs = 10_000;
    private readonly TimeProvider _clock;
    private readonly long _origin;
    private long _readyAtMs;

    internal HuntSkillState(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _origin = clock.GetTimestamp();
    }

    internal long AtTimestamp(long timestamp) => _clock.GetElapsedTime(_origin, timestamp).Ticks / TimeSpan.TicksPerMillisecond;

    internal long RemainingMs(long absoluteMs) => Math.Clamp(_readyAtMs - absoluteMs, 0, CooldownMs);

    internal bool TryStart(long absoluteMs)
    {
        if (absoluteMs < _readyAtMs)
            return false;

        _readyAtMs = checked(absoluteMs + CooldownMs);
        return true;
    }
}
