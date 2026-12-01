using System.Collections.Concurrent;
using System.Text.Json;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.LoadTests;

internal sealed class LoadUser(string name, string password)
{
    private string? _token;

    internal string Name { get; } = name;
    internal string Password { get; } = password;
    internal Guid AccountId { get; private set; }
    internal LoadConnection Connection { get; private set; } = null!;
    internal TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal ConcurrentDictionary<(Guid HuntId, int AttemptNumber), FieldHuntClearInfo> Clears { get; } = [];

    internal async Task PrepareAsync(CancellationToken token)
    {
        Connection = await LoadConnection.ConnectAsync(token);
        Guid registered = await Connection.RequestAsync<Guid>(Protocol.Register, new RegisterRequest(Name, Password), token);
        _token = await Connection.RequestAsync<string>(Protocol.Login, new LoginRequest(Name, Password), token);
        PlayerInfo player = await Connection.RequestAsync<PlayerInfo>(Protocol.GetPlayer, new GetPlayerRequest(), token);
        AccountId = player.PlayerId;

        if (AccountId == Guid.Empty || AccountId != registered)
            throw new LoadRequestException("RegisteredAccountMismatch");

        await Connection.RequestAsync<JsonElement>(Protocol.GetCharacters, new GetCharactersRequest(), token);
        PlayerFormationInfo formation = await Connection.RequestAsync<PlayerFormationInfo>(Protocol.SetFormation, new SetFormationRequest(1001, 1002, 1003, 0), token);

        if (formation.MainCharacterId != 1001 || formation.SubCharacter1Id != 1002 || formation.SubCharacter2Id != 1003 || formation.Version != 1)
            throw new LoadRequestException("FormationMismatch");
    }

    internal async Task CloseAsync()
    {
        if (Connection is null)
            return;

        try
        {
            if (_token is not null && Connection.IsAvailable)
                await Connection.RequestAsync<JsonElement>(Protocol.Logout, new LogoutRequest(_token), CancellationToken.None);
        }
        finally
        {
            _token = null;
            await Connection.DisposeAsync();
        }
    }

    internal void RecordClear(FieldHuntClearInfo? clear)
    {
        if (clear is null)
            return;

        if (Clears.TryGetValue((clear.HuntId, clear.AttemptNumber), out FieldHuntClearInfo? previous))
        {
            if (!LoadWorkloads.SameClear(previous, clear))
                throw new LoadRequestException("ChangedClearReceipt");

            return;
        }

        Clears.TryAdd((clear.HuntId, clear.AttemptNumber), clear);
    }
}

internal static class LoadWorkloads
{
    private static readonly SemaphoreSlim _matching = new(1, 1);

    internal static async Task RunFieldAsync(LoadUser user, CancellationToken token)
    {
        FieldHuntInfo? hunt = null;
        Guid huntId = Guid.NewGuid();
        int polls = 0;

        try
        {
            token.ThrowIfCancellationRequested();
            hunt = await FieldAsync(user, huntId, 1, FieldHuntAction.Start);
            user.Ready.TrySetResult();

            while (true)
            {
                token.ThrowIfCancellationRequested();
                await Task.Delay(200, token);

                if (hunt.Status == FieldHuntStatus.Cleared)
                {
                    FieldHuntInfo repeated = await FieldAsync(user, huntId, hunt.AttemptNumber, FieldHuntAction.Poll);

                    if (hunt.LastClear is null || repeated.LastClear is null || repeated.Status != FieldHuntStatus.Cleared ||
                        !SameClear(hunt.LastClear, repeated.LastClear))
                        throw new LoadRequestException("ClearReplayMismatch");
                }

                FieldHuntAction action = hunt.Status is FieldHuntStatus.Cleared or FieldHuntStatus.Defeated ? FieldHuntAction.Next : FieldHuntAction.Poll;
                hunt = await FieldAsync(user, huntId, hunt.AttemptNumber, action);

                if (++polls % 5 == 0)
                {
                    if (polls % 10 == 0)
                    {
                        StagesInfo stages = await user.Connection.RequestAsync<StagesInfo>(Protocol.GetStages, new GetStagesRequest(), CancellationToken.None);

                        if (stages.FieldHuntHighestClearedStageId is null or < 0 or > 10)
                            throw new LoadRequestException("StagesMismatch");
                    }
                    else
                    {
                        PlayerInfo player = await user.Connection.RequestAsync<PlayerInfo>(Protocol.GetPlayer, new GetPlayerRequest(), CancellationToken.None);

                        if (player.PlayerId != user.AccountId || player.Gold < 0 || player.Elif < 0)
                            throw new LoadRequestException("PlayerMismatch");
                    }
                }
            }
        }
        finally
        {
            user.Connection.Observe = null;

            if (hunt is not null && user.Connection.IsAvailable)
            {
                FieldHuntInfo stopped = await FieldAsync(user, huntId, hunt.AttemptNumber, FieldHuntAction.Stop);

                if (stopped.Status != FieldHuntStatus.Stopped)
                    throw new LoadRequestException("FieldStopMismatch");
            }
        }
    }

    private static async Task<FieldHuntInfo> FieldAsync(LoadUser user, Guid huntId, int attempt, FieldHuntAction action)
    {
        // 예약 중지만 취소한다. 이미 보낸 요청은 5초 제한 안에서 결과를 받아 정산 여부를 기록한다.
        FieldHuntInfo info = await user.Connection.RequestAsync<FieldHuntInfo>(Protocol.FieldHunt, new FieldHuntRequest(huntId, attempt, action), CancellationToken.None);

        if (info.HuntId != huntId || info.AttemptNumber != attempt + (action == FieldHuntAction.Next ? 1 : 0) ||
            info.PlayerHp < 0 || info.PlayerHp > info.PlayerMaxHp || info.RemainingFieldMonsters < 0 ||
            (action != FieldHuntAction.Stop && info.Status == FieldHuntStatus.Stopped))
            throw new LoadRequestException("FieldStateMismatch");

        user.RecordClear(info.LastClear);
        return info;
    }

    internal static bool SameClear(FieldHuntClearInfo first, FieldHuntClearInfo second) =>
        first.HuntId == second.HuntId && first.AttemptNumber == second.AttemptNumber && first.StageId == second.StageId &&
        first.IsFirstClear == second.IsFirstClear && first.Rewards.SequenceEqual(second.Rewards);

    internal static async Task RunYachtAsync(LoadUser first, LoadUser second, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            YachtInfo state = await PairAsync(first, second, token);

            while (state.Game!.Status != YachtGameState.Completed)
            {
                YachtGameInfo before = state.Game;
                LoadUser current = before.CurrentPlayerId == first.AccountId ? first : second;
                LoadUser peer = current == first ? second : first;

                if (before.CurrentPlayerId != current.AccountId || before.Status != YachtGameState.Playing)
                    throw new LoadRequestException("YachtTurnMismatch");

                await Task.Delay(200, token);
                state = await YachtAsync(current, Protocol.RollYacht, new RollYachtRequest(state.RoomId!.Value, before.Version, 0));
                ValidateRoll(before, state.Game!, 0);
                await VerifyPeerAsync(peer, state, token);

                await Task.Delay(200, token);
                before = state.Game!;
                state = await YachtAsync(current, Protocol.RollYacht, new RollYachtRequest(state.RoomId!.Value, before.Version, 3));
                ValidateRoll(before, state.Game!, 3);
                await VerifyPeerAsync(peer, state, token);

                await Task.Delay(200, token);
                before = state.Game!;
                YachtPlayerInfo player = before.Players.Single(x => x.AccountId == current.AccountId);
                int category = Array.FindIndex(player.Scores, score => score is null);

                if (category < 0)
                    throw new LoadRequestException("YachtScoreSlotsFull");

                state = await YachtAsync(current, Protocol.ScoreYacht,
                    new ScoreYachtRequest(state.RoomId!.Value, before.Version, (YachtScoreCategory)category));
                YachtGameInfo scored = state.Game!;
                YachtPlayerInfo updated = scored.Players.Single(x => x.AccountId == current.AccountId);

                if (updated.Scores[category] is null || updated.Scores.Count(x => x.HasValue) != player.Scores.Count(x => x.HasValue) + 1 ||
                    scored.Version <= before.Version || (scored.Status != YachtGameState.Completed && scored.CurrentPlayerId != peer.AccountId))
                    throw new LoadRequestException("YachtScoreMismatch");

                await VerifyPeerAsync(peer, state, token);
            }

            Guid room = state.RoomId!.Value;
            YachtInfo leftFirst = await YachtAsync(first, Protocol.LeaveYacht, new LeaveYachtRequest(room));
            YachtInfo leftSecond = await YachtAsync(second, Protocol.LeaveYacht, new LeaveYachtRequest(room));

            if (leftFirst.Status != YachtMatchState.None || leftSecond.Status != YachtMatchState.None)
                throw new LoadRequestException("YachtLeaveMismatch");
        }
    }

    private static async Task<YachtInfo> PairAsync(LoadUser first, LoadUser second, CancellationToken token)
    {
        // 공용 대기열에 다른 작업의 참가자가 끼어들지 않도록 두 신청을 한 묶음으로 보낸다.
        await _matching.WaitAsync(token);

        try
        {
            YachtInfo waiting = await YachtAsync(first, Protocol.JoinYacht, new JoinYachtRequest());

            if (waiting.Status != YachtMatchState.Waiting)
                throw new LoadRequestException("YachtQueueMismatch");

            YachtInfo joined = await YachtAsync(second, Protocol.JoinYacht, new JoinYachtRequest());
            YachtInfo firstState = await YachtAsync(first, Protocol.GetYacht, new GetYachtRequest());

            if (joined.Status != YachtMatchState.Matched || firstState.Status != YachtMatchState.Matched ||
                joined.Game is null || firstState.Game is null || joined.RoomId is null || joined.RoomId != firstState.RoomId ||
                joined.Game.Players.Length != 2 || !joined.Game.Players.Select(x => x.AccountId).ToHashSet().SetEquals([first.AccountId, second.AccountId]))
                throw new LoadRequestException("YachtPairMismatch");

            ValidateSameGame(joined, firstState);
            first.Ready.TrySetResult();
            second.Ready.TrySetResult();
            return firstState;
        }
        finally
        {
            _matching.Release();
        }
    }

    private static async Task VerifyPeerAsync(LoadUser peer, YachtInfo expected, CancellationToken token)
    {
        await Task.Delay(200, token);
        YachtInfo actual = await YachtAsync(peer, Protocol.GetYacht, new GetYachtRequest());
        ValidateSameGame(expected, actual);
    }

    private static void ValidateSameGame(YachtInfo expected, YachtInfo actual)
    {
        YachtGameInfo? first = expected.Game;
        YachtGameInfo? second = actual.Game;

        if (first is null || second is null || expected.RoomId != actual.RoomId || expected.Status != actual.Status ||
            first.Version != second.Version || first.Status != second.Status || first.CurrentPlayerId != second.CurrentPlayerId ||
            first.RollCount != second.RollCount || first.TurnNumber != second.TurnNumber || first.LastHeldDiceMask != second.LastHeldDiceMask ||
            !first.Dice.SequenceEqual(second.Dice) || first.Players.Length != second.Players.Length)
            throw new LoadRequestException("YachtPeerMismatch");

        foreach (YachtPlayerInfo player in first.Players)
        {
            YachtPlayerInfo? other = second.Players.SingleOrDefault(x => x.AccountId == player.AccountId);

            if (other is null || other.Total != player.Total || !other.Scores.SequenceEqual(player.Scores) || !other.IsConnected)
                throw new LoadRequestException("YachtPeerMismatch");
        }
    }

    private static void ValidateRoll(YachtGameInfo before, YachtGameInfo after, int mask)
    {
        if (after.Version != before.Version + 1 || after.RollCount != before.RollCount + 1 || after.CurrentPlayerId != before.CurrentPlayerId ||
            after.Dice.Length != 5 || after.Dice.Any(value => value is < 1 or > 6) || after.LastHeldDiceMask != mask ||
            (mask == 3 && (after.Dice[0] != before.Dice[0] || after.Dice[1] != before.Dice[1])))
            throw new LoadRequestException("YachtRollMismatch");
    }

    private static Task<YachtInfo> YachtAsync(LoadUser user, Protocol protocol, IRequest request) =>
        user.Connection.RequestAsync<YachtInfo>(protocol, request, CancellationToken.None);
}
