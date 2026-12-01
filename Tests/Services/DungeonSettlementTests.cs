using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Data;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

public class DungeonSettlementTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 5, 14, 40, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true, false, false, 0, ErrorCode.NotAuthenticated)]
    [InlineData(false, true, false, 0, ErrorCode.InvalidDungeonRequest)]
    [InlineData(false, false, true, 0, ErrorCode.InvalidDungeonRequest)]
    [InlineData(false, false, false, 99, ErrorCode.InvalidDungeonRequest)]
    public async Task Finish_InvalidInputDoesNotOpenDatabase(bool emptyAccount, bool emptyRun, bool emptyConnection, int reason, ErrorCode expected)
    {
        var service = new DungeonService(new NoDatabase(), TimeProvider.System);
        var result = await service.FinishAsync(emptyAccount ? Guid.Empty : Guid.NewGuid(), emptyRun ? Guid.Empty : Guid.NewGuid(),
            emptyConnection ? Guid.Empty : Guid.NewGuid(), (DungeonEndReason)reason, CancellationToken.None);
        Assert.Equal(expected, result.ErrorCode);
        Assert.Null(result.Settlement);
    }

    [Fact]
    public async Task Finish_CancellationPrecedesValidation()
    {
        var service = new DungeonService(new NoDatabase(), TimeProvider.System);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.FinishAsync(Guid.Empty, Guid.Empty, Guid.Empty, DungeonEndReason.Victory, new CancellationToken(true)));
    }

    [PostgresFact]
    public async Task Finish_ConcurrentVictoryAndDisconnectSettleOnceAndReplayLeavesNewRunActive()
    {
        var factory = new PostgresTestDatabase();
        var service = new DungeonService(factory, new FakeTimeProvider(Start));
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await using var db = factory.CreateDbContext();
            db.PlayerWallets.Add(NewWallet(account));
            await db.SaveChangesAsync(token);
            await DungeonServiceTests.PrepareFormationAsync(factory, account, token);
            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, run, connection, 1, token)).ErrorCode);

            var results = await Task.WhenAll(service.FinishAsync(account, run, connection, DungeonEndReason.Victory, token),
                service.FinishAsync(account, run, connection, DungeonEndReason.Disconnected, token));
            Assert.All(results, result => Assert.Equal(ErrorCode.None, result.ErrorCode));
            var receipt = Assert.IsType<DungeonSettlement>(results[0].Settlement);
            Assert.Equal(receipt, results[1].Settlement);
            Assert.Contains(receipt.Status, new[] { DungeonRunStatus.Cleared, DungeonRunStatus.Refunded });
            bool cleared = receipt.Status == DungeonRunStatus.Cleared;
            Assert.Equal((run, 1, cleared ? 10L : 0L, 0L, cleared ? 0L : 10L, 0L),
                (receipt.RunId, receipt.DungeonId, receipt.GoldGranted, receipt.ElifGranted, receipt.StarCandyRefunded, receipt.TicketsRefunded));

            // 다음 판 입장 후 새 연결에서 이전 판의 반대 결과를 보내도 처음 영수증이 돌아온다.
            Guid nextRun = Guid.NewGuid(), newConnection = Guid.NewGuid();
            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, nextRun, newConnection, 2, token)).ErrorCode);
            var replay = await service.FinishAsync(account, run, newConnection, cleared ? DungeonEndReason.Disconnected : DungeonEndReason.Victory, token);
            Assert.Equal(ErrorCode.None, replay.ErrorCode);
            Assert.Equal(receipt, replay.Settlement);
            var statuses = await db.DungeonRuns.Where(x => x.AccountId == account).ToDictionaryAsync(x => x.RunId, x => x.Status, token);
            Assert.Equal(receipt.Status, statuses[run]);
            Assert.Equal(DungeonRunStatus.InProgress, statuses[nextRun]);
            var wallet = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((cleared ? 10L : 0L, 0L, cleared ? 10L : 20L, 2L), (wallet.Gold, wallet.Elif, wallet.StarCandy, wallet.DungeonTicket));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Finish_VictoryPaysStoredElifReward()
    {
        var factory = new PostgresTestDatabase();
        var service = new DungeonService(factory, new FakeTimeProvider(Start));
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await using var db = factory.CreateDbContext();
            var wallet = NewWallet(account);
            wallet.DungeonTicket = 2;
            db.PlayerWallets.Add(wallet);
            // 과거 보상 37개를 저장해 현재 2번 던전의 보상 10개와 구분한다.
            db.DungeonRuns.Add(new DungeonRun { AccountId = account, RunId = run, ConnectionId = connection, DungeonId = 2, TicketsPaid = 1, ElifOnClear = 37 });
            await db.SaveChangesAsync(token);

            var result = await service.FinishAsync(account, run, connection, DungeonEndReason.Victory, token);
            Assert.Equal(ErrorCode.None, result.ErrorCode);
            var receipt = Assert.IsType<DungeonSettlement>(result.Settlement);
            Assert.Equal((DungeonRunStatus.Cleared, 0L, 37L, 0L, 0L),
                (receipt.Status, receipt.GoldGranted, receipt.ElifGranted, receipt.StarCandyRefunded, receipt.TicketsRefunded));
            var balance = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((0L, 37L, 20L, 2L), (balance.Gold, balance.Elif, balance.StarCandy, balance.DungeonTicket));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Finish_AfterKoreanMidnightRefundsFullStoredCostAfterTicketRecharge()
    {
        var factory = new PostgresTestDatabase();
        var midnight = Start.AddMinutes(20);
        var service = new DungeonService(factory, new FakeTimeProvider(midnight));
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await using var db = factory.CreateDbContext();
            var wallet = NewWallet(account);
            wallet.DungeonTicket = 1;
            db.PlayerWallets.Add(wallet);
            // 목록에서 사라진 과거 던전도 입장할 때 지불했던 입장권 두 장을 전부 돌려준다.
            db.DungeonRuns.Add(new DungeonRun { AccountId = account, RunId = run, ConnectionId = connection, DungeonId = 9999, TicketsPaid = 2, ElifOnClear = 15 });
            await db.SaveChangesAsync(token);

            var result = await service.FinishAsync(account, run, connection, DungeonEndReason.Defeat, token);
            Assert.Equal(ErrorCode.None, result.ErrorCode);
            var receipt = Assert.IsType<DungeonSettlement>(result.Settlement);
            Assert.Equal((run, 9999, DungeonRunStatus.Refunded, 0L, 0L, 0L, 2L),
                (receipt.RunId, receipt.DungeonId, receipt.Status, receipt.GoldGranted, receipt.ElifGranted, receipt.StarCandyRefunded, receipt.TicketsRefunded));
            var balance = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((0L, 0L, 22L, 5L, midnight), (balance.Gold, balance.Elif, balance.StarCandy, balance.DungeonTicket, balance.DungeonTicketResetAtUtc));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Finish_OnlyOwningAccountAndConnectionCanSettleActiveRun()
    {
        var factory = new PostgresTestDatabase();
        var service = new DungeonService(factory, new FakeTimeProvider(Start));
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await using var db = factory.CreateDbContext();
            db.PlayerWallets.Add(NewWallet(account));
            await db.SaveChangesAsync(token);
            await DungeonServiceTests.PrepareFormationAsync(factory, account, token);
            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, run, connection, 1, token)).ErrorCode);

            Guid otherAccount = await factory.CreateAccountAsync();
            try
            {
                var otherOwner = await service.FinishAsync(otherAccount, run, connection, DungeonEndReason.Victory, token);
                Assert.Equal(ErrorCode.DungeonRunNotFound, otherOwner.ErrorCode);
                Assert.Null(otherOwner.Settlement);
                Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == otherAccount, token));
            }
            finally { await factory.DeleteAccountAsync(otherAccount); }

            var wrongConnection = await service.FinishAsync(account, run, Guid.NewGuid(), DungeonEndReason.Disconnected, token);
            Assert.Equal(ErrorCode.DungeonConnectionMismatch, wrongConnection.ErrorCode);
            Assert.Null(wrongConnection.Settlement);
            var unknownRun = await service.FinishAsync(account, Guid.NewGuid(), connection, DungeonEndReason.Victory, token);
            Assert.Equal(ErrorCode.DungeonRunNotFound, unknownRun.ErrorCode);
            Assert.Null(unknownRun.Settlement);
            var missingAccount = await service.FinishAsync(Guid.NewGuid(), run, connection, DungeonEndReason.Victory, token);
            Assert.Equal(ErrorCode.NotAuthenticated, missingAccount.ErrorCode);
            Assert.Null(missingAccount.Settlement);

            var stored = await db.DungeonRuns.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((run, connection, DungeonRunStatus.InProgress), (stored.RunId, stored.ConnectionId, stored.Status));
            var balance = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((0L, 0L, 10L, 3L), (balance.Gold, balance.Elif, balance.StarCandy, balance.DungeonTicket));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Finish_SaveFailureRollsBackRewardRechargeAndStatusBeforeRetry()
    {
        var factory = new PostgresTestDatabase();
        var clock = new FakeTimeProvider(Start);
        var service = new DungeonService(factory, clock);
        var fault = new FailAfterSave();
        var failing = new DungeonService(new PostgresTestDatabase(fault), clock);
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await using var db = factory.CreateDbContext();
            var wallet = NewWallet(account);
            wallet.DungeonTicket = 1;
            db.PlayerWallets.Add(wallet);
            await db.SaveChangesAsync(token);
            await DungeonServiceTests.PrepareFormationAsync(factory, account, token);
            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, run, connection, 1, token)).ErrorCode);
            clock.Advance(TimeSpan.FromMinutes(20));

            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => failing.FinishAsync(account, run, connection, DungeonEndReason.Victory, token));
            Assert.Same(fault.Failure, failure);
            var runs = db.DungeonRuns.Where(x => x.AccountId == account).Select(x => x.Status);
            var balances = db.PlayerWallets.AsNoTracking().Where(x => x.AccountId == account);
            Assert.Equal(DungeonRunStatus.InProgress, await runs.SingleAsync(token));
            var beforeRetry = await balances.SingleAsync(token);
            Assert.Equal((0L, 0L, 10L, 1L, Start, Start), (beforeRetry.Gold, beforeRetry.Elif, beforeRetry.StarCandy, beforeRetry.DungeonTicket,
                beforeRetry.StarCandyRechargeBaseUtc, beforeRetry.DungeonTicketResetAtUtc));

            var result = await service.FinishAsync(account, run, connection, DungeonEndReason.Victory, token);
            Assert.Equal(ErrorCode.None, result.ErrorCode);
            Assert.Equal(DungeonRunStatus.Cleared, await runs.SingleAsync(token));
            var afterRetry = await balances.SingleAsync(token);
            var midnight = clock.GetUtcNow();
            Assert.Equal((10L, 0L, 12L, 3L, midnight, midnight), (afterRetry.Gold, afterRetry.Elif, afterRetry.StarCandy, afterRetry.DungeonTicket,
                afterRetry.StarCandyRechargeBaseUtc, afterRetry.DungeonTicketResetAtUtc));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Finish_MissingWalletLeavesRunActiveAndDoesNotCreateWallet()
    {
        var factory = new PostgresTestDatabase();
        var service = new DungeonService(factory, new FakeTimeProvider(Start));
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await using var db = factory.CreateDbContext();
            db.DungeonRuns.Add(new DungeonRun { AccountId = account, RunId = run, ConnectionId = connection, DungeonId = 1, StarCandyPaid = 10, GoldOnClear = 10 });
            await db.SaveChangesAsync(token);
            await Assert.ThrowsAsync<InvalidDataException>(() => service.FinishAsync(account, run, connection, DungeonEndReason.Disconnected, token));
            Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == account, token));
            Assert.Equal(DungeonRunStatus.InProgress, await db.DungeonRuns.Where(x => x.AccountId == account).Select(x => x.Status).SingleAsync(token));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    private static PlayerWallet NewWallet(Guid account) => new() { AccountId = account, StarCandyRechargeBaseUtc = Start, DungeonTicketResetAtUtc = Start };

    private sealed class NoDatabase : IDbContextFactory<GameDbContext>
    {
        public GameDbContext CreateDbContext() => throw new InvalidOperationException("정산 입력 확인 중 DB를 열었습니다.");
    }

    private sealed class FailAfterSave : SaveChangesInterceptor
    {
        internal InvalidOperationException Failure { get; } = new("정산 커밋 직전 실패를 재현합니다.");
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default) => throw Failure;
    }
}
