using Orleans;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;

namespace OrleansGameServer.Tests.Grains;

public sealed class YachtRoomGrainTests(YachtRoomGrainTests.Fixture fixture) : IClassFixture<YachtRoomGrainTests.Fixture>
{
    [Theory]
    [InlineData(5)]
    [InlineData(31)]
    public async Task Roll_ExposesTheSameHoldMaskToBothPlayersAndResetsItForTheNextTurn(int heldMask)
    {
        IYachtRoomGrain room = Room();
        YachtConnection first = Connection(1), second = Connection(2);
        YachtSnapshot initial = (await room.InitializeAsync(first, second)).Game!;
        Assert.Equal(0, initial.LastHeldDiceMask);
        YachtSnapshot rolled = (await room.RollAsync(first, initial.Version, 0)).Game!;
        YachtRoomResult rerolled = await room.RollAsync(first, rolled.Version, heldMask);
        Assert.Equal(YachtError.None, rerolled.Error);
        Assert.Equal(heldMask, rerolled.Game!.LastHeldDiceMask);

        foreach (YachtConnection player in new[] { first, second })
        {
            YachtSnapshot observed = (await room.GetAsync(player.AccountId)).Game!;
            Assert.Equal(heldMask, observed.LastHeldDiceMask);
            Assert.Equal(rerolled.Game.Version, observed.Version);
            Assert.Equal(rerolled.Game.Dice, observed.Dice);
        }

        YachtRoomResult changedTurn = await room.SelectScoreAsync(first, rerolled.Game.Version, YachtCategory.Choice);
        Assert.Equal(YachtError.None, changedTurn.Error);
        Assert.Equal(0, changedTurn.Game!.LastHeldDiceMask);
        Assert.Equal(second.AccountId, changedTurn.Game.CurrentPlayerId);
        Assert.Equal(0, (await room.GetAsync(second.AccountId)).Game!.LastHeldDiceMask);
    }

    [Fact]
    public async Task Initialize_RetryPreservesTheGameEvenAfterTheConnectionChanges()
    {
        IYachtRoomGrain room = Room();
        YachtConnection first = Connection(1), second = Connection(2);
        YachtRoomResult initial = await room.InitializeAsync(first, second);
        Assert.Equal(YachtError.None, initial.Error);
        YachtSnapshot start = Assert.IsType<YachtSnapshot>(initial.Game);
        Assert.Equal(first.AccountId, start.CurrentPlayerId);
        Assert.Equal(2, start.Players.Length);
        YachtRoomResult rolled = await room.RollAsync(first, start.Version, 0);
        Assert.Equal(YachtError.None, rolled.Error);
        YachtConnection next = first with { ConnectionId = Guid.NewGuid(), BindingVersion = 3 };
        YachtRoomResult resumed = await room.ReconnectAsync(next);
        Assert.Equal(YachtError.None, resumed.Error);
        YachtRoomResult retry = await room.InitializeAsync(first, second);
        Assert.Equal(resumed.Game!.Version, retry.Game!.Version);
        Assert.Equal(rolled.Game!.Dice, retry.Game.Dice);
        Assert.Equal(1, retry.Game.RollCount);
        Assert.Equal(YachtError.StaleConnection, (await room.DisconnectAsync(first)).Error);
        Assert.Equal(YachtStatus.Playing, (await room.GetAsync(first.AccountId)).Game!.Status);
        Assert.Equal(YachtError.RoomConflict, (await room.InitializeAsync(second, first)).Error);
        Assert.Equal(YachtError.RoomConflict, (await room.InitializeAsync(first, Connection(4))).Error);
    }

    [Fact]
    public async Task Room_RejectsUnknownAccountsWithoutReturningTheScoreboard()
    {
        IYachtRoomGrain room = Room();
        YachtConnection first = Connection(1), second = Connection(2), outsider = Connection(3);
        YachtRoomResult initialized = await room.InitializeAsync(first, second);
        long version = initialized.Game!.Version;
        YachtRoomResult[] rejected =
        [
            await room.GetAsync(outsider.AccountId),
            await room.RollAsync(outsider, version, 0),
            await room.SelectScoreAsync(outsider, version, YachtCategory.Choice),
            await room.ReconnectAsync(outsider),
            await room.DisconnectAsync(outsider)
        ];
        Assert.All(rejected, result => Assert.Equal(new YachtRoomResult(YachtError.NotParticipant, null), result));
        Assert.Equal(version, (await room.GetAsync(first.AccountId)).Game!.Version);
    }

    [Fact]
    public async Task ConcurrentRolls_WithTheSameVersionChangeTheGameOnlyOnce()
    {
        IYachtRoomGrain room = Room();
        YachtConnection first = Connection(1), second = Connection(2);
        long version = (await room.InitializeAsync(first, second)).Game!.Version;
        YachtRoomResult[] results = await Task.WhenAll(room.RollAsync(first, version, 0), room.RollAsync(first, version, 0));
        Assert.Single(results, result => result.Error == YachtError.None);
        Assert.Single(results, result => result.Error == YachtError.StateChanged);
        YachtSnapshot state = (await room.GetAsync(first.AccountId)).Game!;
        Assert.Equal(1, state.RollCount);
        Assert.Equal(5, state.Dice.Length);
        Assert.All(state.Dice, die => Assert.InRange(die, 1, 6));
        Assert.Equal(YachtError.None, (await room.SelectScoreAsync(first, state.Version, YachtCategory.Choice)).Error);
        Assert.Equal(second.AccountId, (await room.GetAsync(second.AccountId)).Game!.CurrentPlayerId);
    }

    [Fact]
    public async Task Timer_CompletesTheGameWithoutACommandOrAComputingRead()
    {
        IYachtRoomGrain room = Room();
        YachtConnection first = Connection(1), second = Connection(2);
        await room.InitializeAsync(first, second);
        Assert.Equal(YachtStatus.WaitingForReconnect, (await room.DisconnectAsync(first)).Game!.Status);
        fixture.Host.Clock.Advance(TimeSpan.FromSeconds(30));
        YachtSnapshot result = await WaitForStatus(room, second.AccountId, YachtStatus.Completed);
        Assert.Equal(second.AccountId, result.WinnerId);
        Assert.Equal(YachtEndReason.DisconnectTimeout, result.EndReason);
        long version = result.Version;
        fixture.Host.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(version, (await room.GetAsync(second.AccountId)).Game!.Version);
    }

    [Fact]
    public async Task Reconnect_BeforeThirtySecondsKeepsTheRolledDiceAndCancelsTheDeadline()
    {
        IYachtRoomGrain room = Room();
        YachtConnection first = Connection(1), second = Connection(2);
        YachtSnapshot initial = (await room.InitializeAsync(first, second)).Game!;
        YachtSnapshot rolled = (await room.RollAsync(first, initial.Version, 0)).Game!;
        await room.DisconnectAsync(first);
        fixture.Host.Clock.Advance(TimeSpan.FromMilliseconds(29999));
        YachtConnection next = first with { ConnectionId = Guid.NewGuid(), BindingVersion = 3 };
        YachtRoomResult resumed = await room.ReconnectAsync(next);
        Assert.Equal(YachtError.None, resumed.Error);
        Assert.Equal(YachtStatus.Playing, resumed.Game!.Status);
        Assert.Equal(rolled.Dice, resumed.Game.Dice);
        fixture.Host.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(YachtStatus.Playing, (await room.GetAsync(first.AccountId)).Game!.Status);
        Assert.Equal(YachtError.None, (await room.SelectScoreAsync(next, resumed.Game.Version, YachtCategory.Choice)).Error);
    }

    [Fact]
    public async Task UninitializedRoom_ReturnsRoomNotFoundAndEmptyRoomKeyIsRejected()
    {
        IYachtRoomGrain room = Room();
        YachtConnection first = Connection(1), second = Connection(2);
        YachtRoomResult[] results =
        [
            await room.GetAsync(first.AccountId), await room.RollAsync(first, 1, 0),
            await room.SelectScoreAsync(first, 1, YachtCategory.Choice),
            await room.ReconnectAsync(first), await room.DisconnectAsync(first)
        ];
        Assert.All(results, result => Assert.Equal(new YachtRoomResult(YachtError.RoomNotFound, null), result));
        IYachtRoomGrain empty = fixture.Host.Cluster.GrainFactory.GetGrain<IYachtRoomGrain>(Guid.Empty);
        Assert.Equal(YachtError.InvalidMatchRequest, (await empty.InitializeAsync(first, second)).Error);
        Assert.Equal(YachtError.InvalidMatchRequest, (await room.InitializeAsync(first, first)).Error);
        Assert.Equal(YachtError.InvalidMatchRequest, (await room.InitializeAsync(first with { BindingVersion = 0 }, second)).Error);
    }

    [Fact]
    public async Task OrleansResponses_DoNotExposeTheCachedArraysToCallers()
    {
        IYachtRoomGrain room = Room();
        YachtConnection first = Connection(1), second = Connection(2);
        YachtSnapshot initial = (await room.InitializeAsync(first, second)).Game!;
        YachtSnapshot rolled = (await room.RollAsync(first, initial.Version, 0)).Game!;
        int original = rolled.Dice[0];
        rolled.Dice[0] = 99;
        rolled.Players[0].Scores[0] = 99;
        rolled.Players[0] = rolled.Players[1];
        YachtSnapshot current = (await room.GetAsync(first.AccountId)).Game!;
        Assert.Equal(original, current.Dice[0]);
        Assert.Equal(first.AccountId, current.Players[0].AccountId);
        Assert.Null(current.Players[0].Scores[0]);
    }

    private IYachtRoomGrain Room() => fixture.Host.Cluster.GrainFactory.GetGrain<IYachtRoomGrain>(Guid.NewGuid());
    private static YachtConnection Connection(long version) => new(Guid.NewGuid(), Guid.NewGuid(), version);

    private static async Task<YachtSnapshot> WaitForStatus(IYachtRoomGrain room, Guid accountId, YachtStatus expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        YachtSnapshot state = (await room.GetAsync(accountId)).Game!;

        while (state.Status != expected)
        {
            await Task.Delay(20, timeout.Token);
            state = (await room.GetAsync(accountId)).Game!;
        }

        return state;
    }

    public sealed class Fixture : IAsyncLifetime
    {
        public YachtTestCluster Host { get; private set; } = null!;
        public async Task InitializeAsync() => Host = await YachtTestCluster.StartAsync();
        public async Task DisposeAsync() => await Host.DisposeAsync();
    }
}
