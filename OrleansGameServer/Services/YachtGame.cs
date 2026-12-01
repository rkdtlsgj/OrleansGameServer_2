using System.Security.Cryptography;
using Orleans;

namespace OrleansGameServer.Services;

public enum YachtStatus { Playing, WaitingForReconnect, Completed }
public enum YachtEndReason { ScoresCompleted, DisconnectTimeout, BothDisconnected }
public enum YachtError { None, NotParticipant, StaleConnection, StateChanged, NotYourTurn, WaitingForReconnect, Finished, InvalidHold, RollLimit, RollRequired, InvalidCategory, CategoryUsed, ReconnectExpired, ConnectionInUse, RoomNotFound, RoomConflict, InvalidMatchRequest, MatchNotFound, MatchAlreadyStarted, TicketMismatch }

[GenerateSerializer]
public sealed record YachtConnection([property: Id(0)] Guid AccountId, [property: Id(1)] Guid ConnectionId, [property: Id(2)] long BindingVersion);

[GenerateSerializer]
public sealed record YachtPlayerSnapshot([property: Id(0)] Guid AccountId, [property: Id(1)] int?[] Scores, [property: Id(2)] int Total,
    [property: Id(3)] bool IsConnected, [property: Id(4)] TimeSpan? ReconnectRemaining);

[GenerateSerializer]
public sealed record YachtSnapshot([property: Id(0)] YachtStatus Status, [property: Id(1)] long Version, [property: Id(2)] int TurnNumber,
    [property: Id(3)] Guid? CurrentPlayerId, [property: Id(4)] int RollCount, [property: Id(5)] int[] Dice,
    [property: Id(6)] YachtPlayerSnapshot[] Players, [property: Id(7)] Guid? WinnerId, [property: Id(8)] YachtEndReason? EndReason,
    [property: Id(9)] int LastHeldDiceMask = 0);

// 게임방 Grain이 직렬로 호출할 한 판의 상태다. 네트워크나 DB에는 직접 접근하지 않는다.
internal sealed class YachtGame
{
    private static readonly TimeSpan ReconnectTimeout = TimeSpan.FromSeconds(30);
    private readonly TimeProvider _timeProvider;
    private readonly Func<int> _rollDie;
    private readonly Player[] _players;
    private int[] _dice = [];
    private int _rollCount;
    private int _lastHeldDiceMask;
    private int _turnNumber = 1;
    private long _version = 1;
    private Guid? _winnerId;
    private YachtEndReason? _endReason;

    private sealed class Player(YachtConnection connection)
    {
        internal YachtConnection Connection = connection;
        internal readonly int?[] Scores = new int?[YachtRules.CategoryCount];
        internal long? DisconnectedAt;
    }

    private int CurrentPlayerIndex => (_turnNumber - 1) % 2;
    private YachtStatus Status => _endReason.HasValue ? YachtStatus.Completed :
        _players.Any(player => player.DisconnectedAt.HasValue) ? YachtStatus.WaitingForReconnect : YachtStatus.Playing;

    internal YachtGame(YachtConnection first, YachtConnection second, TimeProvider timeProvider, Func<int>? rollDie = null)
    {
        ValidateConnection(first);
        ValidateConnection(second);
        ArgumentNullException.ThrowIfNull(timeProvider);

        if (first.AccountId == second.AccountId || first.ConnectionId == second.ConnectionId)
            throw new ArgumentException("서로 다른 계정과 연결의 참가자 두 명이 필요합니다.");

        _players = [new(first), new(second)];
        _timeProvider = timeProvider;
        _rollDie = rollDie ?? (() => RandomNumberGenerator.GetInt32(1, 7));
    }

    internal YachtError Roll(YachtConnection connection, long expectedVersion, int heldDiceMask)
    {
        YachtError error = ValidateAction(connection, expectedVersion);

        if (error != YachtError.None)
            return error;

        if (heldDiceMask is < 0 or > 31 || (_rollCount == 0 && heldDiceMask != 0))
            return YachtError.InvalidHold;

        if (_rollCount == YachtRules.MaxRolls)
            return YachtError.RollLimit;

        // 난수 생성이 실패해도 일부 주사위만 바뀌지 않도록 새 배열을 완성한 뒤 적용한다.
        int[] dice = _rollCount == 0 ? new int[YachtRules.DiceCount] : (int[])_dice.Clone();

        for (int i = 0; i < dice.Length; i++)
        {
            if ((heldDiceMask & (1 << i)) != 0)
                continue;

            int value = _rollDie();

            if (value is < 1 or > 6)
                throw new InvalidOperationException("서버가 만든 주사위 눈이 범위를 벗어났습니다.");

            dice[i] = value;
        }

        _dice = dice;
        _lastHeldDiceMask = heldDiceMask;
        _rollCount++;
        _version++;
        return YachtError.None;
    }

    internal YachtError SelectScore(YachtConnection connection, long expectedVersion, YachtCategory category)
    {
        YachtError error = ValidateAction(connection, expectedVersion);

        if (error != YachtError.None)
            return error;

        if ((int)category is < 0 or >= YachtRules.CategoryCount)
            return YachtError.InvalidCategory;

        if (_rollCount == 0)
            return YachtError.RollRequired;

        Player player = _players[CurrentPlayerIndex];

        if (player.Scores[(int)category].HasValue)
            return YachtError.CategoryUsed;

        player.Scores[(int)category] = YachtRules.CalculateScore(category, _dice);
        _version++;

        if (_turnNumber == YachtRules.CategoryCount * 2)
        {
            int firstTotal = YachtRules.CalculateTotal(_players[0].Scores);
            int secondTotal = YachtRules.CalculateTotal(_players[1].Scores);
            Guid? winner = firstTotal == secondTotal ? null : _players[firstTotal > secondTotal ? 0 : 1].Connection.AccountId;
            Complete(YachtEndReason.ScoresCompleted, winner);
            return YachtError.None;
        }

        _turnNumber++;
        _rollCount = 0;
        _lastHeldDiceMask = 0;
        _dice = [];
        return YachtError.None;
    }

    internal YachtError Disconnect(YachtConnection connection)
    {
        ValidateConnection(connection);
        UpdateTimeouts();
        int index = FindPlayer(connection);

        if (index < 0)
            return YachtError.NotParticipant;

        Player player = _players[index];

        if (connection.BindingVersion < player.Connection.BindingVersion ||
            (connection.BindingVersion == player.Connection.BindingVersion && connection != player.Connection))
            return YachtError.StaleConnection;

        if (connection.ConnectionId == _players[1 - index].Connection.ConnectionId)
            return YachtError.ConnectionInUse;

        if (_endReason.HasValue)
            return YachtError.Finished;

        if (player.Connection == connection && player.DisconnectedAt.HasValue)
            return YachtError.None;

        player.Connection = connection;
        // 복귀 응답을 잃은 새 연결의 종료도 받되, 이미 시작된 유예는 연장하지 않는다.
        player.DisconnectedAt ??= _timeProvider.GetTimestamp();
        _version++;
        return YachtError.None;
    }

    internal YachtError Reconnect(YachtConnection connection)
    {
        ValidateConnection(connection);
        UpdateTimeouts();
        int index = FindPlayer(connection);

        if (index < 0)
            return YachtError.NotParticipant;

        if (_endReason.HasValue)
            return YachtError.Finished;

        Player player = _players[index];

        if (HasExpired(player))
            return YachtError.ReconnectExpired;

        if (player.Connection == connection && !player.DisconnectedAt.HasValue)
            return YachtError.None;

        if (connection.BindingVersion <= player.Connection.BindingVersion)
            return YachtError.StaleConnection;

        if (connection.ConnectionId == _players[1 - index].Connection.ConnectionId)
            return YachtError.ConnectionInUse;

        player.Connection = connection;
        player.DisconnectedAt = null;
        _version++;
        UpdateTimeouts();
        return YachtError.None;
    }

    // 요청이 없는 동안에도 게임방의 타이머가 호출할 수 있도록 만료 처리를 분리한다.
    internal void UpdateTimeouts()
    {
        if (_endReason.HasValue)
            return;

        bool firstExpired = HasExpired(_players[0]);
        bool secondExpired = HasExpired(_players[1]);

        if (firstExpired && secondExpired)
            Complete(YachtEndReason.BothDisconnected, null);
        else if (firstExpired && !_players[1].DisconnectedAt.HasValue)
            Complete(YachtEndReason.DisconnectTimeout, _players[1].Connection.AccountId);
        else if (secondExpired && !_players[0].DisconnectedAt.HasValue)
            Complete(YachtEndReason.DisconnectTimeout, _players[0].Connection.AccountId);
    }

    internal YachtSnapshot GetSnapshot()
    {
        UpdateTimeouts();
        YachtPlayerSnapshot[] players = _players.Select(player => new YachtPlayerSnapshot(player.Connection.AccountId,
            (int?[])player.Scores.Clone(), YachtRules.CalculateTotal(player.Scores), !player.DisconnectedAt.HasValue,
            player.DisconnectedAt is long started ? RemainingTime(started) : null)).ToArray();

        return new(Status, _version, _turnNumber, _endReason.HasValue ? null : _players[CurrentPlayerIndex].Connection.AccountId,
            _rollCount, (int[])_dice.Clone(), players, _winnerId, _endReason, _lastHeldDiceMask);
    }

    private YachtError ValidateAction(YachtConnection connection, long expectedVersion)
    {
        UpdateTimeouts();
        int index = FindPlayer(connection);

        if (index < 0)
            return YachtError.NotParticipant;

        if (_players[index].Connection != connection)
            return YachtError.StaleConnection;

        if (_endReason.HasValue)
            return YachtError.Finished;

        if (Status == YachtStatus.WaitingForReconnect)
            return YachtError.WaitingForReconnect;

        if (expectedVersion != _version)
            return YachtError.StateChanged;

        return index == CurrentPlayerIndex ? YachtError.None : YachtError.NotYourTurn;
    }

    private int FindPlayer(YachtConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Array.FindIndex(_players, player => player.Connection.AccountId == connection.AccountId);
    }

    private static void ValidateConnection(YachtConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (connection.AccountId == Guid.Empty || connection.ConnectionId == Guid.Empty || connection.BindingVersion <= 0)
            throw new ArgumentException("인증된 계정·연결 ID와 양수 연결 버전이 필요합니다.", nameof(connection));
    }

    private bool HasExpired(Player player) => player.DisconnectedAt is long started && _timeProvider.GetElapsedTime(started) >= ReconnectTimeout;
    private TimeSpan RemainingTime(long started) => TimeSpan.FromTicks(Math.Max(0, (ReconnectTimeout - _timeProvider.GetElapsedTime(started)).Ticks));

    private void Complete(YachtEndReason reason, Guid? winnerId)
    {
        _endReason = reason;
        _winnerId = winnerId;
        _version++;
    }
}
