using Orleans;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;
using Response = OrleansGameServer.Common.Protocol.Response;

namespace OrleansGameServer.Networking;

internal partial class RequestDispatcher
{
    private static YachtCommand? CreateYachtCommand(OwnedRequest request) => request switch
    {
        OwnedRequest<JoinYachtRequest> => new(YachtAction.Join),
        OwnedRequest<GetYachtRequest> => new(YachtAction.Get),
        OwnedRequest<CancelYachtRequest> cancel => new(YachtAction.Cancel, TicketId: cancel.Payload.TicketId),
        OwnedRequest<RollYachtRequest> roll => new(YachtAction.Roll, RoomId: roll.Payload.RoomId, ExpectedVersion: roll.Payload.ExpectedVersion, HeldDiceMask: roll.Payload.HeldDiceMask),
        OwnedRequest<ScoreYachtRequest> score => new(YachtAction.Score, RoomId: score.Payload.RoomId, ExpectedVersion: score.Payload.ExpectedVersion, Category: (YachtCategory)score.Payload.Category),
        OwnedRequest<LeaveYachtRequest> leave => new(YachtAction.Leave, RoomId: leave.Payload.RoomId),
        _ => null
    };

    private async Task<Response> HandleYachtAsync(ClientSession session, YachtCommand command, CancellationToken cancellationToken)
    {
        Guid? accountId = await _sessionService.GetAuthenticatedAccountIdAsync(session, cancellationToken);

        if (accountId is null)
            return new(false, ErrorCode.NotAuthenticated, null);

        YachtConnection? previous = session.Yacht;
        session.Yacht = new(accountId.Value, session.ConnectionId, session.BindingVersion);
        IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(accountId.Value);
        // 종료가 진행 중인 신청을 추월하지 않도록 Grain 응답까지 기다린다.
        PlayerYachtResult result = await player.YachtAsync(session.ConnectionId, session.BindingVersion, command);

        if (result.ErrorCode != ErrorCode.None)
        {
            if (previous is null)
                session.Yacht = null;

            return new(false, result.ErrorCode, null);
        }

        YachtMatchResult match = result.Match ?? throw new InvalidDataException("야추 응답에 처리 결과가 없습니다.");

        if (match.Error == YachtError.None && match.Status == YachtMatchStatus.None)
            session.Yacht = null;

        return ToYachtResponse(match);
    }

    internal async Task DisconnectYachtAsync(ClientSession session)
    {
        if (session.Yacht is not { } connection)
            return;

        IPlayerGrain player = _clusterClient.GetGrain<IPlayerGrain>(connection.AccountId);
        PlayerYachtResult result = await player.YachtAsync(connection.ConnectionId, connection.BindingVersion, new(YachtAction.Disconnect));

        if (result.ErrorCode != ErrorCode.None || result.Match is null || result.Match.Error is not
            (YachtError.None or YachtError.StaleConnection or YachtError.Finished or YachtError.RoomNotFound or YachtError.MatchNotFound))
            throw new InvalidDataException("야추 연결 종료 결과를 확인해야 합니다.");

        if (session.Yacht == connection)
            session.Yacht = null;
    }

    private static Response ToYachtResponse(YachtMatchResult result)
    {
        ErrorCode error = result.Error switch
        {
            YachtError.None => ErrorCode.None,
            YachtError.NotParticipant => ErrorCode.YachtNotParticipant,
            YachtError.StaleConnection => ErrorCode.YachtStaleConnection,
            YachtError.StateChanged => ErrorCode.YachtStateChanged,
            YachtError.NotYourTurn => ErrorCode.YachtNotYourTurn,
            YachtError.WaitingForReconnect => ErrorCode.YachtWaitingForReconnect,
            YachtError.Finished => ErrorCode.YachtFinished,
            YachtError.InvalidHold => ErrorCode.YachtInvalidHold,
            YachtError.RollLimit => ErrorCode.YachtRollLimit,
            YachtError.RollRequired => ErrorCode.YachtRollRequired,
            YachtError.InvalidCategory => ErrorCode.YachtInvalidCategory,
            YachtError.CategoryUsed => ErrorCode.YachtCategoryUsed,
            YachtError.ReconnectExpired => ErrorCode.YachtReconnectExpired,
            YachtError.ConnectionInUse => ErrorCode.YachtConnectionInUse,
            YachtError.RoomNotFound => ErrorCode.YachtRoomNotFound,
            YachtError.RoomConflict => ErrorCode.YachtRoomConflict,
            YachtError.InvalidMatchRequest => ErrorCode.InvalidYachtRequest,
            YachtError.MatchNotFound => ErrorCode.YachtMatchNotFound,
            YachtError.MatchAlreadyStarted => ErrorCode.YachtMatchAlreadyStarted,
            YachtError.TicketMismatch => ErrorCode.YachtTicketMismatch,
            _ => throw new InvalidDataException("등록되지 않은 야추 오류입니다.")
        };
        YachtSnapshot? game = result.Game;
        YachtGameInfo? info = game is null ? null : new((YachtGameState)game.Status, game.Version, game.TurnNumber,
            game.CurrentPlayerId, game.RollCount, game.Dice,
            game.Players.Select(player => new YachtPlayerInfo(player.AccountId, player.Scores, player.Total, player.IsConnected,
                player.ReconnectRemaining is { } remaining ? (long)Math.Ceiling(remaining.TotalMilliseconds) : null)).ToArray(),
            game.WinnerId, game.EndReason is { } reason ? (YachtFinishReason)reason : null, game.LastHeldDiceMask);
        return new(error == ErrorCode.None, error, new YachtInfo((YachtMatchState)result.Status, result.TicketId, result.RoomId, info));
    }
}
