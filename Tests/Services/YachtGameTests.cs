using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class YachtGameTests
{
    [Fact]
    public void NewGame_StartsWithTwoEmptyScoreboardsAndTheFirstPlayersTurn()
    {
        var (game, _, first, second) = Create();
        YachtSnapshot state = game.GetSnapshot();
        Assert.Equal(YachtStatus.Playing, state.Status);
        Assert.Equal(first.AccountId, state.CurrentPlayerId);
        Assert.Equal(1, state.TurnNumber);
        Assert.Equal(0, state.RollCount);
        Assert.Equal(0, state.LastHeldDiceMask);
        Assert.Empty(state.Dice);
        Assert.Equal(new[] { first.AccountId, second.AccountId }, state.Players.Select(player => player.AccountId));
        Assert.All(state.Players, player =>
        {
            Assert.Equal(12, player.Scores.Length);
            Assert.All(player.Scores, score => Assert.Null(score));
            Assert.Equal(0, player.Total);
            Assert.True(player.IsConnected);
            Assert.Null(player.ReconnectRemaining);
        });
    }

    [Fact]
    public void Roll_KeepsSelectedDiceAndStopsAfterThreeRolls()
    {
        var dice = new Queue<int>([1, 2, 3, 4, 5, 6, 6, 6]);
        var (game, _, first, _) = Create(dice.Dequeue);
        Assert.Equal(YachtError.None, Roll(game, first));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, game.GetSnapshot().Dice);
        Assert.Equal(0, game.GetSnapshot().LastHeldDiceMask);
        Assert.Equal(YachtError.None, Roll(game, first, 0b01010));
        Assert.Equal(new[] { 6, 2, 6, 4, 6 }, game.GetSnapshot().Dice);
        Assert.Equal(0b01010, game.GetSnapshot().LastHeldDiceMask);
        Assert.Equal(YachtError.None, Roll(game, first, 0b11111));
        Assert.Equal(0b11111, game.GetSnapshot().LastHeldDiceMask);
        Assert.Empty(dice);
        Assert.Equal(3, game.GetSnapshot().RollCount);
        long version = game.GetSnapshot().Version;
        Assert.Equal(YachtError.RollLimit, Roll(game, first));
        Assert.Equal(version, game.GetSnapshot().Version);
        Assert.Equal(0b11111, game.GetSnapshot().LastHeldDiceMask);
    }

    [Fact]
    public void Roll_ReportsTheLatestSuccessfulHoldMaskAndClearsItForTheNextTurn()
    {
        var (game, _, first, second) = Create();
        Assert.Equal(YachtError.None, Roll(game, first));
        Assert.Equal(YachtError.None, Roll(game, first, 5));
        Assert.Equal(5, game.GetSnapshot().LastHeldDiceMask);
        Assert.Equal(YachtError.None, Roll(game, first, 0));
        Assert.Equal(0, game.GetSnapshot().LastHeldDiceMask);
        Assert.Equal(YachtError.None, Score(game, first, YachtCategory.Choice));
        Assert.Equal(YachtError.None, Roll(game, second));
        Assert.Equal(YachtError.None, Roll(game, second, 31));
        Assert.Equal(31, game.GetSnapshot().LastHeldDiceMask);
        Assert.Equal(YachtError.None, Score(game, second, YachtCategory.Choice));
        Assert.Equal(0, game.GetSnapshot().LastHeldDiceMask);
        Assert.Empty(game.GetSnapshot().Dice);
    }

    [Fact]
    public void RejectedActions_DoNotReplaceTheLastAcceptedHoldMask()
    {
        var (game, _, first, second) = Create();
        Assert.Equal(YachtError.None, Roll(game, first));
        long previousVersion = game.GetSnapshot().Version;
        Assert.Equal(YachtError.None, game.Roll(first, previousVersion, 5));
        YachtSnapshot accepted = game.GetSnapshot();
        Assert.Equal(YachtError.StateChanged, game.Roll(first, previousVersion, 31));
        Assert.Equal(YachtError.InvalidHold, Roll(game, first, 32));
        Assert.Equal(YachtError.NotYourTurn, Roll(game, second, 1));
        Assert.Equal(YachtError.InvalidCategory, Score(game, first, (YachtCategory)12));
        YachtSnapshot current = game.GetSnapshot();
        Assert.Equal(5, current.LastHeldDiceMask);
        Assert.Equal(accepted.Version, current.Version);
        Assert.Equal(accepted.RollCount, current.RollCount);
        Assert.Equal(accepted.Dice, current.Dice);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedReroll_PreservesDiceVersionAndTheLastAcceptedHoldMask(bool throws)
    {
        bool fail = false;
        int calls = 0;
        var (game, _, first, _) = Create(() => fail && ++calls == 2 ?
            (throws ? throw new InvalidOperationException("검증용 난수 실패") : 7) : 2);
        Assert.Equal(YachtError.None, Roll(game, first));
        Assert.Equal(YachtError.None, Roll(game, first, 5));
        YachtSnapshot accepted = game.GetSnapshot();
        fail = true;
        Assert.Throws<InvalidOperationException>(() => Roll(game, first, 0));
        YachtSnapshot current = game.GetSnapshot();
        Assert.Equal(5, current.LastHeldDiceMask);
        Assert.Equal(accepted.Version, current.Version);
        Assert.Equal(accepted.RollCount, current.RollCount);
        Assert.Equal(accepted.Dice, current.Dice);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(32)]
    [InlineData(int.MaxValue)]
    public void Roll_RejectsInvalidHoldMask(int mask)
    {
        var (game, _, first, _) = Create();
        Assert.Equal(YachtError.InvalidHold, Roll(game, first, mask));
        Assert.Empty(game.GetSnapshot().Dice);
    }

    [Fact]
    public void Roll_FirstRollCannotHoldDiceAndDuplicateVersionCannotRollAgain()
    {
        int calls = 0;
        var (game, _, first, _) = Create(() => { calls++; return 4; });
        long version = game.GetSnapshot().Version;
        Assert.Equal(YachtError.InvalidHold, game.Roll(first, version, 1));
        Assert.Equal(0, calls);
        Assert.Equal(YachtError.None, game.Roll(first, version, 0));
        Assert.Equal(YachtError.StateChanged, game.Roll(first, version, 0));
        Assert.Equal(5, calls);
        Assert.Equal(1, game.GetSnapshot().RollCount);
    }

    [Fact]
    public void Commands_RejectOtherAccountsOldConnectionsAndWrongTurns()
    {
        var (game, _, first, second) = Create();
        long version = game.GetSnapshot().Version;
        Assert.Equal(YachtError.NotParticipant, Roll(game, first with { AccountId = Guid.NewGuid() }));
        Assert.Equal(YachtError.StaleConnection, Roll(game, first with { ConnectionId = Guid.NewGuid() }));
        Assert.Equal(YachtError.StaleConnection, Roll(game, first with { BindingVersion = 2 }));
        Assert.Equal(YachtError.NotYourTurn, Roll(game, second));
        Assert.Equal(YachtError.NotYourTurn, Score(game, second, YachtCategory.Choice));
        Assert.Equal(YachtError.StateChanged, game.Roll(first, version + 1, 0));
        Assert.Equal(version, game.GetSnapshot().Version);
        Assert.Empty(game.GetSnapshot().Dice);
    }

    [Fact]
    public void SelectScore_RequiresARollAndChangesTurnOnlyOnce()
    {
        var (game, _, first, second) = Create(() => 6);
        Assert.Equal(YachtError.RollRequired, Score(game, first, YachtCategory.Choice));
        Assert.Equal(YachtError.None, Roll(game, first));
        long version = game.GetSnapshot().Version;
        Assert.Equal(YachtError.None, game.SelectScore(first, version, YachtCategory.Yacht));
        Assert.Equal(YachtError.StateChanged, game.SelectScore(first, version, YachtCategory.Yacht));
        YachtSnapshot state = game.GetSnapshot();
        Assert.Equal(second.AccountId, state.CurrentPlayerId);
        Assert.Equal(2, state.TurnNumber);
        Assert.Equal(50, state.Players[0].Scores[(int)YachtCategory.Yacht]);
        Assert.Equal(50, state.Players[0].Total);
        Assert.Equal(0, state.RollCount);
        Assert.Empty(state.Dice);
    }

    [Fact]
    public void SelectScore_CanUseZeroButCannotReuseACategoryOrUseAnUnknownOne()
    {
        var (game, _, first, second) = Create(() => 1);
        Assert.Equal(YachtError.None, Roll(game, first));
        Assert.Equal(YachtError.InvalidCategory, Score(game, first, (YachtCategory)12));
        Assert.Equal(YachtError.None, Score(game, first, YachtCategory.Sixes));
        Assert.Equal(0, game.GetSnapshot().Players[0].Scores[(int)YachtCategory.Sixes]);
        Assert.Equal(YachtError.None, Roll(game, second));
        Assert.Equal(YachtError.None, Score(game, second, YachtCategory.Choice));
        Assert.Equal(YachtError.None, Roll(game, first));
        long version = game.GetSnapshot().Version;
        Assert.Equal(YachtError.CategoryUsed, Score(game, first, YachtCategory.Sixes));
        Assert.Equal(version, game.GetSnapshot().Version);
        Assert.Equal(first.AccountId, game.GetSnapshot().CurrentPlayerId);
    }

    [Theory]
    [InlineData(1, 1, 70)]
    [InlineData(1, 3, 70)]
    [InlineData(6, 1, 50)]
    [InlineData(6, 3, 50)]
    public void SelectScore_YachtDependsOnTheFaceAndCannotBeRecordedTwice(int face, int rolls, int expected)
    {
        var (game, _, first, second) = Create(() => face);
        for (int roll = 0; roll < rolls; roll++)
            Assert.Equal(YachtError.None, Roll(game, first, roll == 0 ? 0 : 31));

        long version = game.GetSnapshot().Version;
        Assert.Equal(YachtError.None, game.SelectScore(first, version, YachtCategory.Yacht));
        Assert.Equal(YachtError.StateChanged, game.SelectScore(first, version, YachtCategory.Yacht));
        Assert.Equal(expected, game.GetSnapshot().Players[0].Scores[(int)YachtCategory.Yacht]);
        Assert.Equal(expected, game.GetSnapshot().Players[0].Total);

        Assert.Equal(YachtError.None, Roll(game, second));
        Assert.Equal(YachtError.None, Score(game, second, YachtCategory.Choice));
        Assert.Equal(YachtError.None, Roll(game, first));
        long beforeDuplicate = game.GetSnapshot().Version;
        Assert.Equal(YachtError.CategoryUsed, Score(game, first, YachtCategory.Yacht));
        Assert.Equal(beforeDuplicate, game.GetSnapshot().Version);
        Assert.Equal(expected, game.GetSnapshot().Players[0].Total);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullGame_CompletesAfterTwentyFourTurnsAndFreezesTheResult(bool tie)
    {
        int die = 1;
        var (game, time, first, second) = Create(() => die);

        for (int category = 0; category < 12; category++)
        {
            die = tie ? 1 : 6;
            Assert.Equal(YachtError.None, Roll(game, first));
            Assert.Equal(YachtError.None, Score(game, first, (YachtCategory)category));
            die = 1;
            Assert.Equal(YachtError.None, Roll(game, second));
            Assert.Equal(YachtError.None, Roll(game, second, 31));
            Assert.Equal(YachtError.None, Score(game, second, (YachtCategory)category));
        }

        YachtSnapshot result = game.GetSnapshot();
        Assert.Equal(YachtStatus.Completed, result.Status);
        Assert.Equal(YachtEndReason.ScoresCompleted, result.EndReason);
        Assert.Equal(tie ? null : (Guid?)first.AccountId, result.WinnerId);
        Assert.Null(result.CurrentPlayerId);
        Assert.Equal(24, result.TurnNumber);
        Assert.Equal(31, result.LastHeldDiceMask);
        Assert.Equal(tie ? 85 : 140, result.Players[0].Total);
        Assert.Equal(85, result.Players[1].Total);
        Assert.All(result.Players, player => Assert.All(player.Scores, score => Assert.NotNull(score)));
        Assert.Equal(YachtError.Finished, Roll(game, first));
        Assert.Equal(YachtError.Finished, Score(game, second, YachtCategory.Choice));
        Assert.Equal(YachtError.Finished, game.Disconnect(first));
        Assert.Equal(YachtError.Finished, game.Reconnect(NewConnection(first)));
        time.Advance(TimeSpan.FromDays(1));
        Assert.Equal(result.Version, game.GetSnapshot().Version);
        Assert.Equal(result.WinnerId, game.GetSnapshot().WinnerId);
        Assert.Equal(31, game.GetSnapshot().LastHeldDiceMask);
    }

    [Fact]
    public void Disconnect_PausesBothPlayersAndReconnectPreservesTheTurnAndDice()
    {
        var (game, time, first, second) = Create(() => 3);
        Roll(game, first);
        Roll(game, first, 5);
        YachtSnapshot before = game.GetSnapshot();
        Assert.Equal(YachtError.None, game.Disconnect(first));
        Assert.Equal(YachtStatus.WaitingForReconnect, game.GetSnapshot().Status);
        Assert.Equal(YachtError.WaitingForReconnect, Roll(game, second));
        Assert.Equal(YachtError.WaitingForReconnect, Score(game, first, YachtCategory.Choice));
        time.Advance(TimeSpan.FromMilliseconds(29999));
        YachtConnection next = NewConnection(first);
        Assert.Equal(YachtError.None, game.Reconnect(next));
        YachtSnapshot resumed = game.GetSnapshot();
        Assert.Equal(YachtStatus.Playing, resumed.Status);
        Assert.Equal(before.CurrentPlayerId, resumed.CurrentPlayerId);
        Assert.Equal(before.RollCount, resumed.RollCount);
        Assert.Equal(5, resumed.LastHeldDiceMask);
        Assert.Equal(before.Dice, resumed.Dice);
        Assert.Equal(before.Players[0].Scores, resumed.Players[0].Scores);
        Assert.Equal(YachtError.StateChanged, game.Roll(next, before.Version, 0));
        Assert.Equal(YachtError.None, Score(game, next, YachtCategory.Choice));
    }

    [Fact]
    public void DuplicateDisconnectAndPolling_DoNotExtendTheThirtySecondDeadline()
    {
        var (game, time, first, second) = Create();
        Assert.Equal(YachtError.None, game.Disconnect(first));
        long version = game.GetSnapshot().Version;
        time.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(YachtError.None, game.Disconnect(first));
        Assert.Equal(version, game.GetSnapshot().Version);
        Assert.Equal(TimeSpan.FromSeconds(10), game.GetSnapshot().Players[0].ReconnectRemaining);
        time.Advance(TimeSpan.FromMilliseconds(9999));
        Assert.Equal(YachtStatus.WaitingForReconnect, game.GetSnapshot().Status);
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(YachtError.Finished, game.Reconnect(NewConnection(first)));
        YachtSnapshot result = game.GetSnapshot();
        Assert.Equal(YachtStatus.Completed, result.Status);
        Assert.Equal(second.AccountId, result.WinnerId);
        Assert.Equal(YachtEndReason.DisconnectTimeout, result.EndReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HigherBindingDisconnect_ClosesWithoutReopeningOrExtendingGrace(bool alreadyDisconnected)
    {
        var (game, time, first, second) = Create();
        Roll(game, first);
        int[] dice = game.GetSnapshot().Dice;

        if (alreadyDisconnected)
        {
            game.Disconnect(first);
            time.Advance(TimeSpan.FromSeconds(20));
        }

        YachtConnection next = NewConnection(first);
        Assert.Equal(YachtError.ConnectionInUse, game.Disconnect(next with { ConnectionId = second.ConnectionId }));
        Assert.Equal(YachtError.StaleConnection, game.Disconnect(first with { ConnectionId = Guid.NewGuid() }));
        Assert.Equal(YachtError.None, game.Disconnect(next));
        YachtSnapshot closed = game.GetSnapshot();
        Assert.Equal(YachtStatus.WaitingForReconnect, closed.Status);
        Assert.False(closed.Players[0].IsConnected);
        Assert.Equal(TimeSpan.FromSeconds(alreadyDisconnected ? 10 : 30), closed.Players[0].ReconnectRemaining);
        Assert.Equal(dice, closed.Dice);
        Assert.Equal(YachtError.StaleConnection, game.Disconnect(first));
        Assert.Equal(YachtError.StaleConnection, game.Reconnect(next));
        Assert.Equal(YachtError.None, game.Disconnect(next));
        Assert.Equal(closed.Version, game.GetSnapshot().Version);
        time.Advance(TimeSpan.FromSeconds(alreadyDisconnected ? 10 : 30));
        Assert.Equal(second.AccountId, game.GetSnapshot().WinnerId);
    }

    [Fact]
    public void Timeout_IsAppliedByCommandsEvenWithoutAnEarlierPoll()
    {
        var (game, time, first, second) = Create();
        game.Disconnect(first);
        long version = game.GetSnapshot().Version;
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(YachtError.Finished, game.Roll(second, version, 0));
        Assert.Equal(second.AccountId, game.GetSnapshot().WinnerId);
    }

    [Fact]
    public void NewBinding_IgnoresThePreviousConnectionsLateDisconnectAndCommands()
    {
        var (game, _, first, _) = Create();
        YachtConnection next = NewConnection(first);
        Assert.Equal(YachtError.None, game.Reconnect(next));
        long version = game.GetSnapshot().Version;
        Assert.Equal(YachtError.None, game.Reconnect(next));
        Assert.Equal(YachtError.StaleConnection, game.Disconnect(first));
        Assert.Equal(YachtError.StaleConnection, Roll(game, first));
        Assert.Equal(YachtError.StaleConnection, game.Reconnect(first));
        Assert.Equal(YachtError.StaleConnection, game.Reconnect(next with { ConnectionId = Guid.NewGuid() }));
        Assert.Equal(version, game.GetSnapshot().Version);
        Assert.Equal(YachtStatus.Playing, game.GetSnapshot().Status);
        Assert.Equal(YachtError.None, Roll(game, next));
    }

    [Fact]
    public void ClosedConnection_CannotReconnectItselfAndOutsidersCannotChangeConnectionState()
    {
        var (game, _, first, _) = Create();
        YachtConnection outsider = NewConnection(first) with { AccountId = Guid.NewGuid() };
        Assert.Equal(YachtError.NotParticipant, game.Disconnect(outsider));
        Assert.Equal(YachtError.NotParticipant, game.Reconnect(outsider));
        game.Disconnect(first);
        Assert.Equal(YachtError.StaleConnection, game.Reconnect(first));
        Assert.Equal(YachtStatus.WaitingForReconnect, game.GetSnapshot().Status);
    }

    [Fact]
    public void Reconnect_CannotBindBothParticipantsToTheSameConnection()
    {
        var (game, _, first, second) = Create();
        long version = game.GetSnapshot().Version;
        YachtConnection shared = NewConnection(second) with { ConnectionId = first.ConnectionId };
        Assert.Equal(YachtError.ConnectionInUse, game.Reconnect(shared));
        Assert.Equal(version, game.GetSnapshot().Version);
        Assert.Equal(YachtError.None, Roll(game, first));
        Assert.Equal(YachtError.None, Score(game, first, YachtCategory.Choice));
        Assert.Equal(YachtError.None, Roll(game, second));
    }

    [Fact]
    public void BothDisconnected_KeepSeparateDeadlinesAndTheSecondPlayerMayReturnInTime()
    {
        var (game, time, first, second) = Create();
        game.Disconnect(first);
        time.Advance(TimeSpan.FromSeconds(10));
        game.Disconnect(second);
        time.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(YachtStatus.WaitingForReconnect, game.GetSnapshot().Status);
        Assert.Equal(TimeSpan.Zero, game.GetSnapshot().Players[0].ReconnectRemaining);
        Assert.Equal(YachtError.ReconnectExpired, game.Reconnect(NewConnection(first)));
        time.Advance(TimeSpan.FromMilliseconds(9999));
        Assert.Equal(YachtError.None, game.Reconnect(NewConnection(second)));
        YachtSnapshot result = game.GetSnapshot();
        Assert.Equal(YachtStatus.Completed, result.Status);
        Assert.Equal(second.AccountId, result.WinnerId);
        Assert.Equal(YachtEndReason.DisconnectTimeout, result.EndReason);
    }

    [Fact]
    public void BothDisconnected_ResumeOnlyWhenBothReturnAndEndWithoutWinnerWhenBothExpire()
    {
        var (game, time, first, second) = Create();
        game.Disconnect(first);
        game.Disconnect(second);
        YachtConnection next = NewConnection(first);
        Assert.Equal(YachtError.None, game.Reconnect(next));
        Assert.Equal(YachtStatus.WaitingForReconnect, game.GetSnapshot().Status);
        Assert.Equal(YachtError.WaitingForReconnect, Roll(game, next));
        YachtConnection nextSecond = NewConnection(second);
        Assert.Equal(YachtError.None, game.Reconnect(nextSecond));
        Assert.Equal(YachtStatus.Playing, game.GetSnapshot().Status);
        game.Disconnect(next);
        time.Advance(TimeSpan.FromSeconds(10));
        game.Disconnect(nextSecond);
        time.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(YachtStatus.WaitingForReconnect, game.GetSnapshot().Status);
        time.Advance(TimeSpan.FromSeconds(10));
        game.UpdateTimeouts();
        YachtSnapshot result = game.GetSnapshot();
        Assert.Equal(YachtStatus.Completed, result.Status);
        Assert.Equal(YachtEndReason.BothDisconnected, result.EndReason);
        Assert.Null(result.WinnerId);
    }

    [Fact]
    public void ANewDisconnectAfterSuccessfulReconnect_HasANewThirtySecondDeadline()
    {
        var (game, time, first, second) = Create();
        game.Disconnect(first);
        time.Advance(TimeSpan.FromSeconds(29));
        YachtConnection next = NewConnection(first);
        game.Reconnect(next);
        game.Disconnect(next);
        time.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(YachtStatus.WaitingForReconnect, game.GetSnapshot().Status);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(second.AccountId, game.GetSnapshot().WinnerId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Roll_DoesNotPartiallyChangeDiceWhenTheServerRandomSourceFails(bool throws)
    {
        int calls = 0;
        var (game, _, first, _) = Create(() => ++calls == 3 ?
            (throws ? throw new InvalidOperationException("검증용 난수 실패") : 7) : 2);
        long version = game.GetSnapshot().Version;
        Assert.Throws<InvalidOperationException>(() => Roll(game, first));
        Assert.Equal(version, game.GetSnapshot().Version);
        Assert.Empty(game.GetSnapshot().Dice);
        Assert.Equal(0, game.GetSnapshot().RollCount);
    }

    [Fact]
    public void Snapshots_DoNotExposeOwnedDiceScoresOrPlayerArrays()
    {
        var (game, _, first, _) = Create(() => 2);
        Roll(game, first);
        YachtSnapshot snapshot = game.GetSnapshot();
        snapshot.Dice[0] = 6;
        snapshot.Players[0].Scores[0] = 5;
        snapshot.Players[0] = snapshot.Players[1];
        YachtSnapshot current = game.GetSnapshot();
        Assert.Equal(new[] { 2, 2, 2, 2, 2 }, current.Dice);
        Assert.Equal(first.AccountId, current.Players[0].AccountId);
        Assert.Null(current.Players[0].Scores[0]);
    }

    [Fact]
    public void Constructor_RejectsMissingOrDuplicateParticipantsAndInvalidBindings()
    {
        var (_, time, first, second) = Create();
        Assert.Throws<ArgumentNullException>(() => new YachtGame(null!, second, time));
        Assert.Throws<ArgumentNullException>(() => new YachtGame(first, null!, time));
        Assert.Throws<ArgumentNullException>(() => new YachtGame(first, second, null!));
        Assert.Throws<ArgumentException>(() => new YachtGame(first, first, time));
        Assert.Throws<ArgumentException>(() => new YachtGame(first, second with { ConnectionId = first.ConnectionId }, time));
        Assert.Throws<ArgumentException>(() => new YachtGame(first with { AccountId = Guid.Empty }, second, time));
        Assert.Throws<ArgumentException>(() => new YachtGame(first with { ConnectionId = Guid.Empty }, second, time));
        Assert.Throws<ArgumentException>(() => new YachtGame(first with { BindingVersion = 0 }, second, time));
    }

    private static (YachtGame Game, FakeTimeProvider Time, YachtConnection First, YachtConnection Second) Create(Func<int>? rollDie = null)
    {
        var time = new FakeTimeProvider();
        var first = new YachtConnection(Guid.NewGuid(), Guid.NewGuid(), 1);
        var second = new YachtConnection(Guid.NewGuid(), Guid.NewGuid(), 2);
        return (new YachtGame(first, second, time, rollDie ?? (() => 1)), time, first, second);
    }

    private static YachtConnection NewConnection(YachtConnection connection) => connection with { ConnectionId = Guid.NewGuid(), BindingVersion = connection.BindingVersion + 10 };
    private static YachtError Roll(YachtGame game, YachtConnection connection, int mask = 0) => game.Roll(connection, game.GetSnapshot().Version, mask);
    private static YachtError Score(YachtGame game, YachtConnection connection, YachtCategory category) => game.SelectScore(connection, game.GetSnapshot().Version, category);
}
