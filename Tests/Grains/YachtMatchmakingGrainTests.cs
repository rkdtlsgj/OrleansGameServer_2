using Microsoft.Extensions.DependencyInjection;
using Orleans;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;

namespace OrleansGameServer.Tests.Grains;

public sealed class YachtMatchmakingGrainTests
{
    [Fact]
    public async Task Join_FifoAndConcurrentRetriesKeepExactlyTwoPlayersInEachRoom()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2), third = Connection(3), fourth = Connection(4);
        YachtMatchResult[] waiting = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => matcher.JoinAsync(first)));
        Assert.All(waiting, result => Assert.Equal(YachtMatchStatus.Waiting, result.Status));
        Assert.Single(waiting.Select(result => result.TicketId).Distinct());
        YachtMatchResult matched = await matcher.JoinAsync(second);
        Assert.Equal(YachtMatchStatus.Matched, matched.Status);
        Assert.Equal(first.AccountId, matched.Game!.CurrentPlayerId);
        Assert.Equal(new[] { first.AccountId, second.AccountId }, matched.Game.Players.Select(player => player.AccountId));
        YachtMatchResult[] repeated = await Task.WhenAll(matcher.JoinAsync(first), matcher.JoinAsync(second));
        Assert.All(repeated, result => Assert.Equal(matched.RoomId, result.RoomId));
        Assert.Equal(YachtMatchStatus.Waiting, (await matcher.JoinAsync(third)).Status);
        YachtMatchResult another = await matcher.JoinAsync(fourth);
        Assert.NotEqual(matched.RoomId, another.RoomId);
        Assert.Equal(third.AccountId, another.Game!.CurrentPlayerId);
        Assert.Equal(YachtMatchStatus.None, (await matcher.GetAsync(Connection(5))).Status);
    }

    [Fact]
    public async Task Cancel_UsesTheCurrentTicketAndCannotCancelAMatchedRoom()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2);
        Guid oldTicket = (await matcher.JoinAsync(first)).TicketId!.Value;
        Assert.Equal(YachtError.None, (await matcher.CancelAsync(first, oldTicket)).Error);
        YachtMatchResult fresh = await matcher.JoinAsync(first);
        Assert.NotEqual(oldTicket, fresh.TicketId);
        Assert.Equal(YachtError.TicketMismatch, (await matcher.CancelAsync(first, oldTicket)).Error);
        Assert.Equal(fresh.TicketId, (await matcher.GetAsync(first)).TicketId);
        YachtMatchResult match = await matcher.JoinAsync(second);
        Assert.Equal(YachtError.MatchAlreadyStarted, (await matcher.CancelAsync(first, fresh.TicketId!.Value)).Error);
        Assert.Equal(YachtError.MatchAlreadyStarted, (await matcher.LeaveAsync(first, match.RoomId!.Value)).Error);
        Assert.Equal(match.RoomId, (await matcher.GetAsync(first)).RoomId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOrLeaveAfterMatch_ReturnsTheCurrentGameWhenRejected(bool leave)
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2);
        Guid ticket = (await matcher.JoinAsync(first)).TicketId!.Value;
        YachtMatchResult match = await matcher.JoinAsync(second);
        IYachtRoomGrain room = host.Cluster.GrainFactory.GetGrain<IYachtRoomGrain>(match.RoomId!.Value);
        YachtSnapshot rolled = (await room.RollAsync(first, match.Game!.Version, 0)).Game!;
        YachtMatchResult rejected = leave ? await matcher.LeaveAsync(first, match.RoomId.Value) : await matcher.CancelAsync(first, ticket);

        Assert.Equal(YachtError.MatchAlreadyStarted, rejected.Error);
        Assert.Equal(YachtMatchStatus.Matched, rejected.Status);
        Assert.Equal(match.RoomId, rejected.RoomId);
        Assert.Equal(ticket, rejected.TicketId);
        Assert.NotNull(rejected.Game);
        Assert.Equal(rolled.Version, rejected.Game.Version);
        Assert.Equal(rolled.Dice, rejected.Game.Dice);
        Assert.Equal(rolled.CurrentPlayerId, rejected.Game.CurrentPlayerId);
    }

    [Fact]
    public async Task ConcurrentJoinAndCancel_NeverLeaveAHalfAssignedRoom()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2);
        Guid ticket = (await matcher.JoinAsync(first)).TicketId!.Value;
        Task<YachtMatchResult> join = matcher.JoinAsync(second);
        Task<YachtMatchResult> cancel = matcher.CancelAsync(first, ticket);
        await Task.WhenAll(join, cancel);
        YachtMatchResult canceled = await cancel;
        YachtMatchResult firstState = await matcher.GetAsync(first);
        YachtMatchResult secondState = await matcher.GetAsync(second);

        if (canceled.Error == YachtError.None)
        {
            Assert.Equal(YachtMatchStatus.None, firstState.Status);
            Assert.Equal(YachtMatchStatus.Waiting, secondState.Status);
        }
        else
        {
            Assert.Equal(YachtError.MatchAlreadyStarted, canceled.Error);
            Assert.Equal(YachtMatchStatus.Matched, firstState.Status);
            Assert.Equal(firstState.RoomId, secondState.RoomId);
            Assert.Equal(2, secondState.Game!.Players.Length);
        }
    }

    [Fact]
    public async Task Disconnect_RemovesWaitingPlayersAndReconnectRestoresTheSameRoom()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2);
        await matcher.JoinAsync(first);
        Assert.Equal(YachtMatchStatus.None, (await matcher.DisconnectAsync(first)).Status);
        Assert.Equal(YachtMatchStatus.Waiting, (await matcher.JoinAsync(second)).Status);
        YachtConnection next = NewConnection(first);
        YachtMatchResult match = await matcher.JoinAsync(next);
        IYachtRoomGrain room = host.Cluster.GrainFactory.GetGrain<IYachtRoomGrain>(match.RoomId!.Value);
        YachtSnapshot rolled = (await room.RollAsync(second, match.Game!.Version, 0)).Game!;
        Assert.Equal(YachtStatus.WaitingForReconnect, (await matcher.DisconnectAsync(next)).Game!.Status);
        host.Clock.Advance(TimeSpan.FromSeconds(29));
        YachtConnection resumed = NewConnection(next);
        YachtMatchResult result = await matcher.ReconnectAsync(resumed);
        Assert.Equal(YachtError.None, result.Error);
        Assert.Equal(match.RoomId, result.RoomId);
        Assert.Equal(rolled.Dice, result.Game!.Dice);
        Assert.Equal(YachtStatus.Playing, result.Game.Status);
        Assert.Equal(YachtError.StaleConnection, (await matcher.DisconnectAsync(next)).Error);
        Assert.Equal(YachtError.StaleConnection, (await matcher.JoinAsync(next)).Error);
        Assert.Equal(YachtStatus.Playing, (await matcher.GetAsync(resumed)).Game!.Status);
    }

    [Fact]
    public async Task Reconnect_UpdatesAWaitingBindingButRejectsOldOrSharedConnections()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2);
        Guid ticket = (await matcher.JoinAsync(first)).TicketId!.Value;
        YachtConnection next = NewConnection(first);
        Assert.Equal(ticket, (await matcher.ReconnectAsync(next)).TicketId);
        Assert.Equal(YachtError.StaleConnection, (await matcher.CancelAsync(first, ticket)).Error);
        Assert.Equal(YachtError.StaleConnection, (await matcher.DisconnectAsync(first)).Error);
        Assert.Equal(YachtError.ConnectionInUse, (await matcher.JoinAsync(second with { ConnectionId = next.ConnectionId })).Error);
        YachtMatchResult matched = await matcher.JoinAsync(second);
        Assert.Equal(YachtError.ConnectionInUse, (await matcher.ReconnectAsync(NewConnection(second) with { ConnectionId = next.ConnectionId })).Error);
        Assert.Equal(matched.RoomId, (await matcher.GetAsync(second)).RoomId);
        Assert.Equal(YachtError.InvalidMatchRequest, (await matcher.JoinAsync(first with { AccountId = Guid.Empty })).Error);
        Assert.Equal(YachtError.InvalidMatchRequest, (await matcher.JoinAsync(first with { BindingVersion = 0 })).Error);
    }

    [Fact]
    public async Task LostInitializationReply_RetriesTheReservedRoomWithoutResettingItsGame()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtRoomFaultFilter faults = Faults(host);
        YachtConnection first = Connection(1), second = Connection(2);
        await matcher.JoinAsync(first);
        Interlocked.Exchange(ref faults.FailInitializationOnce, 1);
        await Assert.ThrowsAsync<TimeoutException>(() => matcher.JoinAsync(second));
        YachtMatchResult retry = await matcher.JoinAsync(second);
        Assert.Equal(YachtMatchStatus.Matched, retry.Status);
        Assert.Equal(retry.RoomId, (await matcher.GetAsync(first)).RoomId);
        Assert.True(faults.InitializedRooms.Count >= 2);
        Assert.Single(faults.InitializedRooms.Distinct());
        IYachtRoomGrain room = host.Cluster.GrainFactory.GetGrain<IYachtRoomGrain>(retry.RoomId!.Value);
        YachtSnapshot rolled = (await room.RollAsync(first, retry.Game!.Version, 0)).Game!;
        Assert.Equal(rolled.Dice, (await matcher.JoinAsync(first)).Game!.Dice);
    }

    [Fact]
    public async Task DisconnectDuringUnconfirmedInitialization_IsRetriedAfterAnException()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtRoomFaultFilter faults = Faults(host);
        YachtConnection first = Connection(1), second = Connection(2);
        await matcher.JoinAsync(first);
        Interlocked.Exchange(ref faults.FailInitializationOnce, 1);
        await Assert.ThrowsAsync<TimeoutException>(() => matcher.JoinAsync(second));
        Interlocked.Exchange(ref faults.FailInitializationOnce, 1);
        await Assert.ThrowsAsync<TimeoutException>(() => matcher.DisconnectAsync(first));
        YachtMatchResult recovered = await matcher.GetAsync(second);
        Assert.Equal(YachtStatus.WaitingForReconnect, recovered.Game!.Status);
        Assert.Single(faults.InitializedRooms.Distinct());
        host.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(second.AccountId, (await WaitForState(matcher, second, YachtMatchStatus.Completed)).Game!.WinnerId);
    }

    [Fact]
    public async Task Sweep_RetriesFailedDisconnectAndNeverDisconnectsTheNewBinding()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2);
        await matcher.JoinAsync(first);
        YachtMatchResult match = await matcher.JoinAsync(second);
        IYachtRoomGrain room = host.Cluster.GrainFactory.GetGrain<IYachtRoomGrain>(match.RoomId!.Value);
        YachtRoomFaultFilter faults = Faults(host);
        Interlocked.Exchange(ref faults.FailDisconnectOnce, 1);
        await Assert.ThrowsAsync<TimeoutException>(() => matcher.DisconnectAsync(first));
        host.Clock.Advance(TimeSpan.FromSeconds(5));
        YachtSnapshot? paused = null;

        for (int i = 0; i < 100; i++)
        {
            paused = (await room.GetAsync(second.AccountId)).Game;

            if (paused?.Status == YachtStatus.WaitingForReconnect)
                break;

            await Task.Delay(25);
        }

        Assert.Equal(YachtStatus.WaitingForReconnect, paused!.Status);
        YachtConnection next = NewConnection(first);
        Assert.Equal(YachtStatus.Playing, (await matcher.ReconnectAsync(next)).Game!.Status);
        Assert.Equal(YachtError.StaleConnection, (await matcher.DisconnectAsync(first)).Error);
        host.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(YachtStatus.Playing, (await matcher.GetAsync(next)).Game!.Status);
    }

    [Fact]
    public async Task ObsoletePendingDisconnect_DoesNotReportAStaleConnectionToTheOtherPlayer()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2);
        await matcher.JoinAsync(first);
        YachtMatchResult match = await matcher.JoinAsync(second);
        IYachtRoomGrain room = host.Cluster.GrainFactory.GetGrain<IYachtRoomGrain>(match.RoomId!.Value);
        YachtRoomFaultFilter faults = Faults(host);
        Interlocked.Exchange(ref faults.FailDisconnectOnce, 1);
        await Assert.ThrowsAsync<TimeoutException>(() => matcher.DisconnectAsync(first));
        YachtConnection next = NewConnection(first);
        // 게임방의 복귀는 반영됐지만 매처가 아직 응답을 못 받은 상태를 만든다.
        await room.ReconnectAsync(next);
        YachtMatchResult opponent = await matcher.GetAsync(second);
        Assert.Equal(YachtError.None, opponent.Error);
        Assert.Equal(YachtStatus.Playing, opponent.Game!.Status);
        Assert.Equal(YachtError.None, (await matcher.ReconnectAsync(next)).Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HigherBindingDisconnect_IsRetriedWhetherRoomReconnectWasObservedOrNot(bool roomAlreadyReconnected)
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2);
        await matcher.JoinAsync(first);
        YachtMatchResult match = await matcher.JoinAsync(second);
        YachtConnection next = NewConnection(first);
        IYachtRoomGrain room = host.Cluster.GrainFactory.GetGrain<IYachtRoomGrain>(match.RoomId!.Value);

        if (roomAlreadyReconnected)
            await room.ReconnectAsync(next);

        YachtRoomFaultFilter faults = Faults(host);
        Interlocked.Exchange(ref faults.FailDisconnectOnce, 1);
        await Assert.ThrowsAsync<TimeoutException>(() => matcher.DisconnectAsync(next));
        Assert.Equal(YachtError.StaleConnection, (await matcher.DisconnectAsync(first)).Error);
        YachtMatchResult recovered = await matcher.GetAsync(second);
        Assert.Equal(YachtStatus.WaitingForReconnect, recovered.Game!.Status);
        Assert.False(recovered.Game.Players[0].IsConnected);
        host.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(second.AccountId, (await WaitForState(matcher, second, YachtMatchStatus.Completed)).Game!.WinnerId);
    }

    [Fact]
    public async Task HigherBindingDisconnect_CancelsAWaitingEntryWithoutCreatingARoom()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1);
        await matcher.JoinAsync(first);
        Assert.Equal(YachtMatchStatus.None, (await matcher.DisconnectAsync(NewConnection(first))).Status);
        Assert.False(await matcher.IsBusyAsync(first.AccountId));
        Assert.Empty(Faults(host).InitializedRooms);
    }

    [Fact]
    public async Task FinishedRoom_CanBeAcknowledgedBeforeJoiningANewMatch()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2);
        await matcher.JoinAsync(first);
        YachtMatchResult match = await matcher.JoinAsync(second);
        await matcher.DisconnectAsync(first);
        host.Clock.Advance(TimeSpan.FromSeconds(30));
        YachtMatchResult finished = await WaitForState(matcher, second, YachtMatchStatus.Completed);
        Assert.Equal(second.AccountId, finished.Game!.WinnerId);
        YachtConnection next = NewConnection(first);
        Assert.Equal(YachtMatchStatus.Completed, (await matcher.ReconnectAsync(next)).Status);
        Assert.Equal(YachtError.RoomNotFound, (await matcher.LeaveAsync(next, Guid.NewGuid())).Error);
        Assert.Equal(YachtError.None, (await matcher.LeaveAsync(next, match.RoomId!.Value)).Error);
        YachtMatchResult waiting = await matcher.JoinAsync(next);
        Assert.Equal(YachtMatchStatus.Waiting, waiting.Status);
        Assert.NotEqual(match.TicketId, waiting.TicketId);
        Assert.Equal(YachtError.None, (await matcher.LeaveAsync(second, match.RoomId.Value)).Error);
        YachtMatchResult another = await matcher.JoinAsync(second);
        Assert.NotEqual(match.RoomId, another.RoomId);
        Assert.Equal(YachtStatus.Playing, another.Game!.Status);
    }

    [Fact]
    public async Task Sweep_RemovesFinishedMembershipAfterFiveMinutesWithoutAClientLeave()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2);
        await matcher.JoinAsync(first);
        YachtMatchResult match = await matcher.JoinAsync(second);
        await matcher.DisconnectAsync(first);
        host.Clock.Advance(TimeSpan.FromSeconds(30));
        await WaitForState(matcher, second, YachtMatchStatus.Completed);
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        await WaitForState(matcher, second, YachtMatchStatus.None);
        Assert.Equal(YachtMatchStatus.None, (await matcher.GetAsync(first)).Status);
        Assert.Equal(YachtMatchStatus.Waiting, (await matcher.JoinAsync(second)).Status);
    }

    [Fact]
    public async Task MissingPreviouslyInitializedRoom_IsNotCreatedAgain()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = Matcher(host);
        YachtConnection first = Connection(1), second = Connection(2);
        await matcher.JoinAsync(first);
        YachtMatchResult match = await matcher.JoinAsync(second);
        YachtRoomFaultFilter faults = Faults(host);
        Interlocked.Exchange(ref faults.MissingRoomOnce, 1);
        YachtMatchResult missing = await matcher.GetAsync(first);
        Assert.Equal(YachtError.RoomNotFound, missing.Error);
        Assert.Equal(YachtMatchStatus.Unavailable, missing.Status);
        Assert.Equal(missing.RoomId, (await matcher.JoinAsync(first)).RoomId);
        Assert.Single(faults.InitializedRooms);
        Assert.Equal(YachtError.None, (await matcher.LeaveAsync(first, match.RoomId!.Value)).Error);
    }

    private static IYachtMatchmakingGrain Matcher(YachtTestCluster host) => host.Cluster.GrainFactory.GetGrain<IYachtMatchmakingGrain>(0);
    private static YachtConnection Connection(long version) => new(Guid.NewGuid(), Guid.NewGuid(), version);
    private static YachtConnection NewConnection(YachtConnection connection) => connection with { ConnectionId = Guid.NewGuid(), BindingVersion = connection.BindingVersion + 10 };
    private static YachtRoomFaultFilter Faults(YachtTestCluster host) => host.Cluster.GetSiloServiceProvider(host.Cluster.Primary.SiloAddress).GetRequiredService<YachtRoomFaultFilter>();

    private static async Task<YachtMatchResult> WaitForState(IYachtMatchmakingGrain matcher, YachtConnection connection, YachtMatchStatus status)
    {
        for (int i = 0; i < 100; i++)
        {
            YachtMatchResult result = await matcher.GetAsync(connection);

            if (result.Status == status)
                return result;

            await Task.Delay(25);
        }

        Assert.Fail($"매칭 상태가 {status}로 바뀌지 않았습니다.");
        throw new InvalidOperationException();
    }
}
