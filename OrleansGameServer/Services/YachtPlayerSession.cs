using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Services;

// 계정의 비재진입 PlayerGrain이 호출 순서를 보장한다.
internal sealed class YachtPlayerSession
{
    private YachtConnection? _connection;
    private bool _closed;

    internal async Task<PlayerYachtResult> HandleAsync(YachtConnection connection, YachtCommand command,
        IYachtMatchmakingGrain matcher, Func<Guid, IYachtRoomGrain> room, Func<Task<ErrorCode>> prepareJoin)
    {
        if (connection is null || connection.AccountId == Guid.Empty || connection.ConnectionId == Guid.Empty ||
            connection.BindingVersion <= 0 || !IsValid(command))
            return Rejected(YachtError.InvalidMatchRequest);

        if (_connection is not null && _connection.AccountId != connection.AccountId)
            return Rejected(YachtError.NotParticipant);

        if (_connection is not null && (connection.BindingVersion < _connection.BindingVersion ||
            (connection.BindingVersion == _connection.BindingVersion && connection != _connection)))
            return Rejected(YachtError.StaleConnection);

        if (_closed && connection == _connection && command.Action != YachtAction.Disconnect)
            return Rejected(YachtError.StaleConnection);

        _connection = connection;
        _closed = command.Action == YachtAction.Disconnect;

        // 종료 의도를 매처에 먼저 남긴다. 별도 조회가 실패해도 종료 전달을 잃지 않는다.
        if (command.Action == YachtAction.Disconnect)
            return new(ErrorCode.None, await matcher.DisconnectAsync(connection));

        YachtMatchResult match = await matcher.ReconnectAsync(connection);

        if (command.Action == YachtAction.Get)
            return new(ErrorCode.None, match);

        if (match.Error != YachtError.None && !(command.Action == YachtAction.Leave && match.Status == YachtMatchStatus.Unavailable))
            return new(ErrorCode.None, match);

        if (command.Action == YachtAction.Join)
        {
            if (match.Status != YachtMatchStatus.None)
                return new(ErrorCode.None, match);

            ErrorCode prepared = await prepareJoin();

            if (prepared != ErrorCode.None)
                return new(prepared, null);

            return new(ErrorCode.None, await matcher.JoinAsync(connection));
        }

        if (command.Action == YachtAction.Cancel)
            return new(ErrorCode.None, await matcher.CancelAsync(connection, command.TicketId));

        if (command.RoomId != match.RoomId)
            return new(ErrorCode.None, match with { Error = YachtError.RoomNotFound });

        if (command.Action == YachtAction.Leave)
            return new(ErrorCode.None, await matcher.LeaveAsync(connection, command.RoomId));

        IYachtRoomGrain currentRoom = room(command.RoomId);
        YachtRoomResult result = command.Action == YachtAction.Roll
            ? await currentRoom.RollAsync(connection, command.ExpectedVersion, command.HeldDiceMask)
            : await currentRoom.SelectScoreAsync(connection, command.ExpectedVersion, command.Category);
        return new(ErrorCode.None, match with
        {
            Error = result.Error,
            Status = result.Game?.Status == YachtStatus.Completed ? YachtMatchStatus.Completed : match.Status,
            Game = result.Game
        });
    }

    private static bool IsValid(YachtCommand? command)
    {
        if (command is null || !Enum.IsDefined(command.Action))
            return false;

        return command.Action switch
        {
            YachtAction.Cancel => command.TicketId != Guid.Empty,
            YachtAction.Leave => command.RoomId != Guid.Empty,
            YachtAction.Roll => command.RoomId != Guid.Empty && command.ExpectedVersion > 0 && command.HeldDiceMask is >= 0 and <= 31,
            YachtAction.Score => command.RoomId != Guid.Empty && command.ExpectedVersion > 0 && Enum.IsDefined(command.Category),
            _ => true
        };
    }

    private static PlayerYachtResult Rejected(YachtError error) => new(ErrorCode.None, new(error, YachtMatchStatus.None, null, null, null));
}
