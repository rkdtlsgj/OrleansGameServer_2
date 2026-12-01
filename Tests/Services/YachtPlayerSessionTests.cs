using Orleans;
using Microsoft.Extensions.DependencyInjection;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

public sealed class YachtPlayerSessionTests
{
    [Fact]
    public async Task Disconnect_RecordsIntentEvenWhenRoomInitializationRetryFails()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        var first = new Player(host);
        var second = new Player(host);
        YachtRoomFaultFilter faults = host.Cluster.GetSiloServiceProvider(host.Cluster.Primary.SiloAddress)
            .GetRequiredService<YachtRoomFaultFilter>();
        await first.Send(YachtAction.Join);
        Interlocked.Exchange(ref faults.FailInitializationOnce, 1);
        await Assert.ThrowsAsync<TimeoutException>(() => second.Send(YachtAction.Join));
        Interlocked.Exchange(ref faults.FailInitializationOnce, 1);
        await Assert.ThrowsAsync<TimeoutException>(() => first.Send(YachtAction.Disconnect));
        YachtMatchResult recovered = (await second.Send(YachtAction.Get)).Match!;
        Assert.Equal(YachtStatus.WaitingForReconnect, recovered.Game!.Status);
        Assert.False(recovered.Game.Players[0].IsConnected);
    }

    [Fact]
    public async Task Join_PreparesOnlyANewEntryAndLeavesNoEntryWhenPreparationFails()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        var player = new Player(host);
        player.PreparationError = ErrorCode.DungeonAlreadyInProgress;
        PlayerYachtResult rejected = await player.Send(YachtAction.Join);
        Assert.Equal(ErrorCode.DungeonAlreadyInProgress, rejected.ErrorCode);
        Assert.Null(rejected.Match);
        Assert.Equal(YachtMatchStatus.None, (await player.Send(YachtAction.Get)).Match!.Status);
        player.PreparationError = ErrorCode.None;
        PlayerYachtResult waiting = await player.Send(YachtAction.Join);
        Assert.Equal(YachtMatchStatus.Waiting, waiting.Match!.Status);
        Assert.Equal(waiting, await player.Send(YachtAction.Join));
        Assert.Equal(2, player.PreparationCalls);
        Assert.Equal(YachtError.TicketMismatch, (await player.Send(YachtAction.Cancel, ticketId: Guid.NewGuid())).Match!.Error);
        Assert.Equal(YachtMatchStatus.None, (await player.Send(YachtAction.Cancel, ticketId: waiting.Match.TicketId!.Value)).Match!.Status);
    }

    [Fact]
    public async Task Game_UsesOnlyTheCurrentRoomAndRejectsDuplicateVersion()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        var first = new Player(host);
        var second = new Player(host);
        await first.Send(YachtAction.Join);
        YachtMatchResult match = (await second.Send(YachtAction.Join)).Match!;
        long version = match.Game!.Version;
        Assert.Equal(YachtError.RoomNotFound, (await first.Send(YachtAction.Roll, roomId: Guid.NewGuid(), version: version)).Match!.Error);
        YachtMatchResult rolled = (await first.Send(YachtAction.Roll, roomId: match.RoomId!.Value, version: version)).Match!;
        Assert.Equal(YachtError.None, rolled.Error);
        Assert.Equal(5, rolled.Game!.Dice.Length);
        Assert.Equal(YachtError.StateChanged, (await first.Send(YachtAction.Roll, roomId: match.RoomId.Value, version: version)).Match!.Error);
        YachtMatchResult scored = (await first.Send(YachtAction.Score, roomId: match.RoomId.Value,
            version: rolled.Game.Version, category: YachtCategory.Choice)).Match!;
        Assert.Equal(YachtError.None, scored.Error);
        Assert.Equal(rolled.Game.Dice.Sum(), scored.Game!.Players[0].Scores[(int)YachtCategory.Choice]);
        Assert.Equal(second.Connection.AccountId, scored.Game.CurrentPlayerId);
        Assert.Equal(YachtError.MatchAlreadyStarted, (await first.Send(YachtAction.Leave, roomId: match.RoomId.Value)).Match!.Error);
    }

    [Fact]
    public async Task ClosedBinding_CannotCreateALateQueueButHigherBindingCanJoin()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        var player = new Player(host);
        Assert.Equal(YachtMatchStatus.None, (await player.Send(YachtAction.Disconnect)).Match!.Status);
        Assert.Equal(YachtError.StaleConnection, (await player.Send(YachtAction.Join)).Match!.Error);
        Assert.Equal(YachtMatchStatus.None, (await player.Send(YachtAction.Disconnect)).Match!.Status);
        Assert.Equal(0, player.PreparationCalls);
        player.Connection = player.Connection with { ConnectionId = Guid.NewGuid(), BindingVersion = 2 };
        Assert.Equal(YachtMatchStatus.Waiting, (await player.Send(YachtAction.Join)).Match!.Status);
    }

    [Fact]
    public async Task NewBinding_ResumesTheSameRoomAndIgnoresTheOldDisconnect()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        var first = new Player(host);
        var second = new Player(host);
        await first.Send(YachtAction.Join);
        YachtMatchResult match = (await second.Send(YachtAction.Join)).Match!;
        Assert.Equal(YachtStatus.WaitingForReconnect, (await first.Send(YachtAction.Disconnect)).Match!.Game!.Status);
        YachtConnection old = first.Connection;
        host.Clock.Advance(TimeSpan.FromSeconds(29));
        first.Connection = old with { ConnectionId = Guid.NewGuid(), BindingVersion = 2 };
        YachtMatchResult resumed = (await first.Send(YachtAction.Get)).Match!;
        Assert.Equal(match.RoomId, resumed.RoomId);
        Assert.Equal(YachtStatus.Playing, resumed.Game!.Status);
        YachtConnection current = first.Connection;
        first.Connection = old;
        Assert.Equal(YachtError.StaleConnection, (await first.Send(YachtAction.Disconnect)).Match!.Error);
        first.Connection = current;
        host.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(YachtStatus.Playing, (await first.Send(YachtAction.Get)).Match!.Game!.Status);
    }

    [Fact]
    public async Task RepeatedDisconnect_DoesNotRestartGraceOrReopenTheBinding()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        var first = new Player(host);
        var second = new Player(host);
        await first.Send(YachtAction.Join);
        YachtMatchResult match = (await second.Send(YachtAction.Join)).Match!;
        await first.Send(YachtAction.Disconnect);
        host.Clock.Advance(TimeSpan.FromSeconds(20));
        await first.Send(YachtAction.Disconnect);
        host.Clock.Advance(TimeSpan.FromSeconds(10));
        YachtMatchResult completed = (await second.Send(YachtAction.Get)).Match!;
        Assert.Equal(YachtStatus.Completed, completed.Game!.Status);
        Assert.Equal(second.Connection.AccountId, completed.Game.WinnerId);
        Assert.Equal(YachtMatchStatus.None, (await second.Send(YachtAction.Leave, roomId: match.RoomId!.Value)).Match!.Status);
    }

    [Theory]
    [InlineData(YachtAction.Roll, 0, 0, YachtCategory.Aces)]
    [InlineData(YachtAction.Roll, 1, 32, YachtCategory.Aces)]
    [InlineData(YachtAction.Score, 1, 0, (YachtCategory)99)]
    [InlineData((YachtAction)99, 1, 0, YachtCategory.Aces)]
    public async Task InvalidCommand_IsRejectedBeforeAnyPreparation(YachtAction action, long version, int held, YachtCategory category)
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        var player = new Player(host);
        YachtMatchResult rejected = (await player.Send(action, roomId: Guid.NewGuid(), version: version, held: held, category: category)).Match!;
        Assert.Equal(YachtError.InvalidMatchRequest, rejected.Error);
        Assert.Equal(0, player.PreparationCalls);
    }

    [Fact]
    public async Task Busy_RemainsUntilCancellationOrCompletedRoomLeave()
    {
        await using YachtTestCluster host = await YachtTestCluster.StartAsync();
        IYachtMatchmakingGrain matcher = host.Cluster.GrainFactory.GetGrain<IYachtMatchmakingGrain>(0);
        var first = new Player(host);
        var second = new Player(host);
        Assert.False(await matcher.IsBusyAsync(first.Connection.AccountId));
        YachtMatchResult waiting = (await first.Send(YachtAction.Join)).Match!;
        Assert.True(await matcher.IsBusyAsync(first.Connection.AccountId));
        await first.Send(YachtAction.Cancel, ticketId: waiting.TicketId!.Value);
        Assert.False(await matcher.IsBusyAsync(first.Connection.AccountId));
        await first.Send(YachtAction.Join);
        YachtMatchResult match = (await second.Send(YachtAction.Join)).Match!;
        await first.Send(YachtAction.Disconnect);
        host.Clock.Advance(TimeSpan.FromSeconds(30));
        await second.Send(YachtAction.Get);
        Assert.True(await matcher.IsBusyAsync(second.Connection.AccountId));
        await second.Send(YachtAction.Leave, roomId: match.RoomId!.Value);
        Assert.False(await matcher.IsBusyAsync(second.Connection.AccountId));
    }

    private sealed class Player(YachtTestCluster host)
    {
        private readonly YachtPlayerSession _session = new();
        internal YachtConnection Connection { get; set; } = new(Guid.NewGuid(), Guid.NewGuid(), 1);
        internal ErrorCode PreparationError { get; set; }
        internal int PreparationCalls { get; private set; }

        internal Task<PlayerYachtResult> Send(YachtAction action, Guid ticketId = default, Guid roomId = default,
            long version = 0, int held = 0, YachtCategory category = YachtCategory.Aces) =>
            _session.HandleAsync(Connection, new(action, ticketId, roomId, version, held, category),
                host.Cluster.GrainFactory.GetGrain<IYachtMatchmakingGrain>(0),
                id => host.Cluster.GrainFactory.GetGrain<IYachtRoomGrain>(id), Prepare);

        private Task<ErrorCode> Prepare()
        {
            PreparationCalls++;
            return Task.FromResult(PreparationError);
        }
    }
}
