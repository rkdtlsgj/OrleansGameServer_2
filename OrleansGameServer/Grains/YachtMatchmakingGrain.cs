using Orleans;
using Orleans.Runtime;
using Microsoft.Extensions.Logging;
using OrleansGameServer.Services;

namespace OrleansGameServer.Grains;

// 대기열과 방 소속은 이 Grain에서만 바꾼다. 게임방은 매처를 역으로 호출하지 않는다.
public sealed class YachtMatchmakingGrain(TimeProvider timeProvider, ILogger<YachtMatchmakingGrain> logger) : Grain, IYachtMatchmakingGrain
{
    private static readonly TimeSpan ResultRetention = TimeSpan.FromMinutes(5);
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly List<Entry> _waiting = [];
    private IGrainTimer? _timer;

    private sealed class Entry(YachtConnection connection)
    {
        internal YachtConnection Connection = connection;
        internal readonly Guid TicketId = Guid.NewGuid();
        internal Match? Match;
    }

    private sealed class Match(YachtConnection first, YachtConnection second)
    {
        internal readonly Guid RoomId = Guid.NewGuid();
        internal readonly YachtConnection First = first;
        internal readonly YachtConnection Second = second;
        internal bool Initialized;
        internal YachtRoomResult? Final;
        internal long? FinishedAt;
        internal readonly Dictionary<Guid, YachtConnection> PendingDisconnects = [];
    }

    public override Task OnActivateAsync(CancellationToken cancellationToken)
    {
        if (this.GetPrimaryKeyLong() != 0)
            throw new InvalidOperationException("야추 매칭은 Grain 키 0을 사용합니다.");

        return base.OnActivateAsync(cancellationToken);
    }

    public Task<bool> IsBusyAsync(Guid accountId) => Task.FromResult(_entries.ContainsKey(accountId));

    public async Task<YachtMatchResult> JoinAsync(YachtConnection connection)
    {
        YachtError error = FindCurrent(connection, out Entry? entry);

        if (error != YachtError.None)
            return Empty(error);

        if (entry is not null)
            return await DescribeAsync(entry);

        if (ConnectionInUse(connection))
            return Empty(YachtError.ConnectionInUse);

        entry = new Entry(connection);
        _entries.Add(connection.AccountId, entry);
        _waiting.Add(entry);
        EnsureTimer();

        if (_waiting.Count == 2)
        {
            Entry first = _waiting[0], second = _waiting[1];
            var match = new Match(first.Connection, second.Connection);
            first.Match = second.Match = match;
            _waiting.Clear();
        }

        // await 전에 양쪽 소속과 방 ID를 보관하여 응답 유실 때도 같은 방을 재확인한다.
        return await DescribeAsync(entry);
    }

    public async Task<YachtMatchResult> GetAsync(YachtConnection connection)
    {
        YachtError error = FindCurrent(connection, out Entry? entry);

        if (error != YachtError.None)
            return Empty(error);

        return entry is null ? Empty() : await DescribeAsync(entry);
    }

    public async Task<YachtMatchResult> CancelAsync(YachtConnection connection, Guid ticketId)
    {
        YachtError error = FindCurrent(connection, out Entry? entry);

        if (error != YachtError.None)
            return Empty(error);

        if (ticketId == Guid.Empty)
            return Empty(YachtError.InvalidMatchRequest);

        if (entry is null)
            return Empty(YachtError.MatchNotFound);

        if (entry.TicketId != ticketId)
            return Empty(YachtError.TicketMismatch);

        if (entry.Match is not null)
            return (await DescribeAsync(entry)) with { Error = YachtError.MatchAlreadyStarted };

        Remove(entry);
        return Empty();
    }

    public async Task<YachtMatchResult> LeaveAsync(YachtConnection connection, Guid roomId)
    {
        YachtError error = FindCurrent(connection, out Entry? entry);

        if (error != YachtError.None)
            return Empty(error);

        if (entry?.Match is null || entry.Match.RoomId != roomId)
            return Empty(YachtError.RoomNotFound);

        YachtRoomResult result = await ReadMatchAsync(entry.Match);

        if (entry.Match.Final is null)
            return ToResult(entry, result) with { Error = YachtError.MatchAlreadyStarted };

        Remove(entry);
        return Empty();
    }

    public async Task<YachtMatchResult> DisconnectAsync(YachtConnection connection)
    {
        if (!IsValid(connection))
            return Empty(YachtError.InvalidMatchRequest);

        if (!_entries.TryGetValue(connection.AccountId, out Entry? entry))
            return Empty();

        if (connection.BindingVersion < entry.Connection.BindingVersion ||
            (connection.BindingVersion == entry.Connection.BindingVersion && connection != entry.Connection))
            return Empty(YachtError.StaleConnection);

        if (ConnectionInUse(connection))
            return Empty(YachtError.ConnectionInUse);

        // 새 연결의 종료를 기록한 뒤에는 옛 종료가 보류 중인 알림을 덮어쓸 수 없다.
        entry.Connection = connection;

        if (entry.Match is null)
        {
            Remove(entry);
            return Empty();
        }

        // 초기화나 전달이 실패해도 다음 조회·타이머가 같은 연결의 종료를 다시 보낸다.
        entry.Match.PendingDisconnects[connection.AccountId] = connection;
        YachtRoomResult result = await ReadMatchAsync(entry.Match);
        return ToResult(entry, result);
    }

    public async Task<YachtMatchResult> ReconnectAsync(YachtConnection connection)
    {
        if (!IsValid(connection))
            return Empty(YachtError.InvalidMatchRequest);

        if (!_entries.TryGetValue(connection.AccountId, out Entry? entry))
            return Empty();

        if (connection.BindingVersion < entry.Connection.BindingVersion ||
            (connection.BindingVersion == entry.Connection.BindingVersion && connection != entry.Connection))
            return Empty(YachtError.StaleConnection);

        if (ConnectionInUse(connection))
            return Empty(YachtError.ConnectionInUse);

        if (entry.Match is null)
        {
            entry.Connection = connection;
            return ToResult(entry);
        }

        await ReadMatchAsync(entry.Match);

        if (entry.Match.Final is not null)
        {
            entry.Connection = connection;
            return ToResult(entry);
        }

        YachtRoomResult result = await Room(entry.Match).ReconnectAsync(connection);

        if (result.Error == YachtError.None || result.Game?.Status == YachtStatus.Completed)
        {
            entry.Connection = connection;
            entry.Match.PendingDisconnects.Remove(connection.AccountId);
        }

        Observe(entry.Match, result);
        return ToResult(entry, result);
    }

    private async Task<YachtMatchResult> DescribeAsync(Entry entry)
    {
        if (entry.Match is null)
            return ToResult(entry);

        YachtRoomResult result = await ReadMatchAsync(entry.Match);
        return ToResult(entry, result);
    }

    private async Task<YachtRoomResult> ReadMatchAsync(Match match)
    {
        if (match.Final is not null)
        {
            match.PendingDisconnects.Clear();
            return match.Final;
        }

        YachtRoomResult result;

        if (!match.Initialized)
        {
            result = await Room(match).InitializeAsync(match.First, match.Second);
            match.Initialized = result.Error == YachtError.None;
        }
        else
        {
            result = await Room(match).GetAsync(match.First.AccountId);
        }

        Observe(match, result);

        if (match.Final is null && result.Error == YachtError.None)
        {
            foreach (YachtConnection disconnected in match.PendingDisconnects.Values.ToArray())
            {
                result = await Room(match).DisconnectAsync(disconnected);

                if (result.Error is YachtError.None or YachtError.StaleConnection or YachtError.Finished)
                    match.PendingDisconnects.Remove(disconnected.AccountId);

                if (result.Error == YachtError.StaleConnection)
                    result = result with { Error = YachtError.None };

                Observe(match, result);

                if (match.Final is not null)
                    break;
            }
        }

        return result;
    }

    private void Observe(Match match, YachtRoomResult result)
    {
        if (match.Final is not null)
            return;

        if (result.Game?.Status == YachtStatus.Completed)
            match.Final = result with { Error = YachtError.None };
        else if (result.Error is YachtError.RoomNotFound or YachtError.RoomConflict)
            match.Final = result;

        if (match.Final is not null)
        {
            match.FinishedAt = timeProvider.GetTimestamp();
            match.PendingDisconnects.Clear();
        }
    }

    private YachtError FindCurrent(YachtConnection connection, out Entry? entry)
    {
        entry = null;

        if (!IsValid(connection))
            return YachtError.InvalidMatchRequest;

        if (!_entries.TryGetValue(connection.AccountId, out entry))
            return YachtError.None;

        return entry.Connection == connection ? YachtError.None : YachtError.StaleConnection;
    }

    private bool ConnectionInUse(YachtConnection connection) => _entries.Values.Any(entry =>
        entry.Connection.AccountId != connection.AccountId && entry.Connection.ConnectionId == connection.ConnectionId);

    private static bool IsValid(YachtConnection? connection) => connection is not null && connection.AccountId != Guid.Empty &&
        connection.ConnectionId != Guid.Empty && connection.BindingVersion > 0;

    private IYachtRoomGrain Room(Match match) => GrainFactory.GetGrain<IYachtRoomGrain>(match.RoomId);
    private static YachtMatchResult Empty(YachtError error = YachtError.None) => new(error, YachtMatchStatus.None, null, null, null);

    private static YachtMatchResult ToResult(Entry entry, YachtRoomResult? room = null)
    {
        if (entry.Match is null)
            return new(YachtError.None, YachtMatchStatus.Waiting, entry.TicketId, null, null);

        room = entry.Match.Final ?? room;
        YachtMatchStatus status = room?.Game?.Status == YachtStatus.Completed ? YachtMatchStatus.Completed :
            entry.Match.Final is not null ? YachtMatchStatus.Unavailable :
            entry.Match.Initialized ? YachtMatchStatus.Matched : YachtMatchStatus.Preparing;
        return new(room?.Error ?? YachtError.None, status, entry.TicketId, entry.Match.RoomId, room?.Game);
    }

    private void EnsureTimer()
    {
        _timer ??= this.RegisterGrainTimer(SweepAsync, new GrainTimerCreationOptions
        {
            DueTime = TimeSpan.FromSeconds(5), Period = TimeSpan.FromSeconds(5), Interleave = false, KeepAlive = true
        });
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        Match[] matches = _entries.Values.Select(entry => entry.Match).OfType<Match>().Distinct().ToArray();

        foreach (Match match in matches)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await ReadMatchAsync(match);

                if (match.FinishedAt is long finished && timeProvider.GetElapsedTime(finished) >= ResultRetention)
                {
                    foreach (Entry entry in _entries.Values.Where(entry => ReferenceEquals(entry.Match, match)).ToArray())
                        Remove(entry);
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "야추 방 상태 재확인 실패: {RoomId}", match.RoomId);
            }
        }
    }

    private void Remove(Entry entry)
    {
        _entries.Remove(entry.Connection.AccountId);
        _waiting.Remove(entry);

        if (_entries.Count == 0)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }
}
