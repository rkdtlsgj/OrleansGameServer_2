using Orleans;
using Orleans.Runtime;
using OrleansGameServer.Services;

namespace OrleansGameServer.Grains;

// 방 하나의 입력과 타이머를 직렬 처리한다. 매칭 Grain으로 역호출하지 않는다.
public sealed class YachtRoomGrain(TimeProvider timeProvider) : Grain, IYachtRoomGrain
{
    private YachtConnection? _initialFirst;
    private YachtConnection? _initialSecond;
    private YachtGame? _game;
    private YachtSnapshot? _snapshot;
    private IGrainTimer? _timer;

    public Task<YachtRoomResult> InitializeAsync(YachtConnection first, YachtConnection second)
    {
        if (this.GetPrimaryKey() == Guid.Empty || !IsValid(first) || !IsValid(second) ||
            first.AccountId == second.AccountId || first.ConnectionId == second.ConnectionId)
            return Result(YachtError.InvalidMatchRequest);

        if (_game is not null)
            return _initialFirst == first && _initialSecond == second ? Result(YachtError.None, _snapshot) : Result(YachtError.RoomConflict);

        _initialFirst = first;
        _initialSecond = second;
        _game = new YachtGame(first, second, timeProvider);
        _snapshot = _game.GetSnapshot();
        _timer = this.RegisterGrainTimer(_ =>
        {
            RefreshSnapshot();
            return Task.CompletedTask;
        }, new GrainTimerCreationOptions
        {
            DueTime = TimeSpan.FromSeconds(1),
            Period = TimeSpan.FromSeconds(1),
            Interleave = false,
            KeepAlive = true
        });
        return Result(YachtError.None, _snapshot);
    }

    // 조회가 시간을 진행시키지 않아도 타이머가 만료 결과를 만들어 둔다.
    public Task<YachtRoomResult> GetAsync(Guid accountId)
    {
        if (_snapshot is null)
            return Result(YachtError.RoomNotFound);

        return IsParticipant(accountId) ? Result(YachtError.None, _snapshot) : Result(YachtError.NotParticipant);
    }

    public Task<YachtRoomResult> RollAsync(YachtConnection connection, long version, int heldDiceMask)
        => Apply(connection, () => _game!.Roll(connection, version, heldDiceMask));

    public Task<YachtRoomResult> SelectScoreAsync(YachtConnection connection, long version, YachtCategory category)
        => Apply(connection, () => _game!.SelectScore(connection, version, category));

    public Task<YachtRoomResult> ReconnectAsync(YachtConnection connection) => Apply(connection, () => _game!.Reconnect(connection));
    public Task<YachtRoomResult> DisconnectAsync(YachtConnection connection) => Apply(connection, () => _game!.Disconnect(connection));

    private Task<YachtRoomResult> Apply(YachtConnection connection, Func<YachtError> action)
    {
        if (_game is null)
            return Result(YachtError.RoomNotFound);

        if (!IsValid(connection))
            return Result(YachtError.InvalidMatchRequest);

        if (!IsParticipant(connection.AccountId))
            return Result(YachtError.NotParticipant);

        YachtError error = action();
        RefreshSnapshot();
        return Result(error, _snapshot);
    }

    private void RefreshSnapshot()
    {
        _snapshot = _game!.GetSnapshot();

        if (_snapshot.Status != YachtStatus.Completed || _timer is null)
            return;

        _timer.Dispose();
        _timer = null;
        DelayDeactivation(TimeSpan.FromMinutes(6));
    }

    private bool IsParticipant(Guid accountId) => _snapshot!.Players.Any(player => player.AccountId == accountId);
    private static bool IsValid(YachtConnection? connection) => connection is not null && connection.AccountId != Guid.Empty && connection.ConnectionId != Guid.Empty && connection.BindingVersion > 0;
    private static Task<YachtRoomResult> Result(YachtError error, YachtSnapshot? game = null) => Task.FromResult(new YachtRoomResult(error, game));
}
