using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Data;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

public class DungeonResolutionTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 5, 14, 40, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true, false, false, 1, ErrorCode.NotAuthenticated)]
    [InlineData(false, true, false, 1, ErrorCode.InvalidDungeonRequest)]
    [InlineData(false, false, true, 1, ErrorCode.InvalidDungeonRequest)]
    [InlineData(false, false, false, 0, ErrorCode.InvalidDungeonRequest)]
    [InlineData(false, false, false, -1, ErrorCode.InvalidDungeonRequest)]
    public async Task Resolve_InvalidInputDoesNotOpenDatabase(bool emptyAccount, bool emptyRun, bool emptyConnection, int dungeonId, ErrorCode expected)
    {
        var service = new DungeonService(new NoDatabase(), TimeProvider.System);
        var result = await service.ResolveAsync(emptyAccount ? Guid.Empty : Guid.NewGuid(), emptyRun ? Guid.Empty : Guid.NewGuid(),
            emptyConnection ? Guid.Empty : Guid.NewGuid(), dungeonId, CancellationToken.None);
        Assert.Equal(expected, result.ErrorCode);
        Assert.Null(result.Settlement);
    }

    [Fact]
    public async Task Resolve_CancellationPrecedesValidation()
    {
        var service = new DungeonService(new NoDatabase(), TimeProvider.System);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ResolveAsync(Guid.Empty, Guid.Empty, Guid.Empty, 0, new CancellationToken(true)));
    }

    [PostgresFact]
    public async Task Resolve_MissingEntryPersistsCancellationBeforeLateEntryWithoutCreatingWallet()
    {
        var factory = new PostgresTestDatabase();
        var service = new DungeonService(factory, new FakeTimeProvider(Start));
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            // 이미 목록에서 빠진 던전도 저장된 요청 ID로 취소할 수 있어야 한다.
            var resolved = await service.ResolveAsync(account, run, connection, 9999, token);
            Assert.Equal(ErrorCode.None, resolved.ErrorCode);
            var receipt = Assert.IsType<DungeonSettlement>(resolved.Settlement);
            Assert.Equal(new DungeonSettlement(run, 9999, DungeonRunStatus.Canceled, 0, 0, 0, 0), receipt);

            var lateEntry = await service.EnterAsync(account, run, Guid.NewGuid(), 9999, token);
            Assert.Equal(ErrorCode.None, lateEntry.ErrorCode);
            var admission = Assert.IsType<DungeonAdmission>(lateEntry.Run);
            Assert.Equal((run, 9999, DungeonRunStatus.Canceled, 0L, 0L, 0L, 0L),
                (admission.RunId, admission.DungeonId, admission.Status, admission.StarCandyPaid, admission.TicketsPaid, admission.GoldOnClear, admission.ElifOnClear));
            Assert.Equal(resolved, await service.ResolveAsync(account, run, Guid.NewGuid(), 9999, token));
            Assert.Equal(receipt, (await service.BattleAsync(account, run, Guid.NewGuid(), new DungeonCombatSession(), token)).Settlement);
            Assert.Equal(resolved, await service.FinishAsync(account, run, Guid.NewGuid(), DungeonEndReason.Disconnected, token));

            await using var db = factory.CreateDbContext();
            var stored = await db.DungeonRuns.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((run, connection, 9999, DungeonRunStatus.Canceled), (stored.RunId, stored.ConnectionId, stored.DungeonId, stored.Status));
            Assert.Equal((0L, 0L, 0L, 0L), (stored.StarCandyPaid, stored.TicketsPaid, stored.GoldOnClear, stored.ElifOnClear));
            Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == account, token));
            Assert.False(await db.PlayerCharacters.AnyAsync(x => x.AccountId == account, token));
            Assert.False(await DungeonService.HasActiveRunAsync(db, account, token));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Resolve_PreviousConnectionRefundsOnceAndLateCleanupKeepsNextRunActive()
    {
        var factory = new PostgresTestDatabase();
        var service = new DungeonService(factory, new FakeTimeProvider(Start));
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), originalConnection = Guid.NewGuid(), newConnection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await PrepareAsync(factory, account, token);
            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, run, originalConnection, 1, token)).ErrorCode);
            var resolved = await service.ResolveAsync(account, run, newConnection, 1, token);
            Assert.Equal(ErrorCode.None, resolved.ErrorCode);
            Assert.Equal(new DungeonSettlement(run, 1, DungeonRunStatus.Refunded, 0, 0, 10, 0), resolved.Settlement);
            Assert.Equal(resolved, await service.ResolveAsync(account, run, Guid.NewGuid(), 1, token));

            Guid next = Guid.NewGuid();
            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, next, newConnection, 2, token)).ErrorCode);
            Assert.Equal(resolved, await service.FinishAsync(account, run, originalConnection, DungeonEndReason.Disconnected, token));
            Assert.Equal(resolved, await service.ResolveAsync(account, run, newConnection, 1, token));
            await using var db = factory.CreateDbContext();
            var rows = await db.DungeonRuns.AsNoTracking().Where(x => x.AccountId == account).ToDictionaryAsync(x => x.RunId, token);
            Assert.Equal(2, rows.Count);
            Assert.Equal((DungeonRunStatus.Refunded, originalConnection), (rows[run].Status, rows[run].ConnectionId));
            Assert.Equal((DungeonRunStatus.InProgress, newConnection), (rows[next].Status, rows[next].ConnectionId));
            var wallet = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((0L, 0L, 20L, 2L), (wallet.Gold, wallet.Elif, wallet.StarCandy, wallet.DungeonTicket));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Resolve_RejectsCurrentConnectionAndWrongDungeonAndKeepsAccountsIsolated()
    {
        var factory = new PostgresTestDatabase();
        var service = new DungeonService(factory, new FakeTimeProvider(Start));
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await PrepareAsync(factory, account, token);
            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, run, connection, 1, token)).ErrorCode);
            var sameConnection = await service.ResolveAsync(account, run, connection, 1, token);
            Assert.Equal(ErrorCode.DungeonAlreadyInProgress, sameConnection.ErrorCode);
            Assert.Null(sameConnection.Settlement);
            var wrongDungeon = await service.ResolveAsync(account, run, Guid.NewGuid(), 2, token);
            Assert.Equal(ErrorCode.DungeonRunConflict, wrongDungeon.ErrorCode);
            Assert.Null(wrongDungeon.Settlement);
            var missingAccount = await service.ResolveAsync(Guid.NewGuid(), run, Guid.NewGuid(), 1, token);
            Assert.Equal(ErrorCode.NotAuthenticated, missingAccount.ErrorCode);
            Assert.Null(missingAccount.Settlement);

            Guid otherAccount = await factory.CreateAccountAsync();
            try
            {
                // 입장 ID가 같아도 인증된 다른 계정에는 별개의 취소 기록만 만든다.
                var other = await service.ResolveAsync(otherAccount, run, Guid.NewGuid(), 1, token);
                Assert.Equal(ErrorCode.None, other.ErrorCode);
                Assert.Equal(DungeonRunStatus.Canceled, Assert.IsType<DungeonSettlement>(other.Settlement).Status);
                await using var db = factory.CreateDbContext();
                Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == otherAccount, token));
                var original = await db.DungeonRuns.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
                Assert.Equal((run, connection, DungeonRunStatus.InProgress), (original.RunId, original.ConnectionId, original.Status));
                var wallet = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
                Assert.Equal((0L, 0L, 10L, 3L), (wallet.Gold, wallet.Elif, wallet.StarCandy, wallet.DungeonTicket));
            }
            finally { await factory.DeleteAccountAsync(otherAccount); }
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Resolve_ConcurrentEntryAndResolutionNeverLeaveAnActiveRunOrLostEntryCost()
    {
        var factory = new PostgresTestDatabase();
        var service = new DungeonService(factory, new FakeTimeProvider(Start));
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), originalConnection = Guid.NewGuid(), recoveryConnection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await PrepareAsync(factory, account, token);
            Task<DungeonAdmissionResult> entry = service.EnterAsync(account, run, originalConnection, 1, token);
            Task<DungeonSettlementResult> resolution = service.ResolveAsync(account, run, recoveryConnection, 1, token);
            await Task.WhenAll(entry, resolution);
            Assert.Equal(ErrorCode.None, (await entry).ErrorCode);
            var resolved = await resolution;
            Assert.Equal(ErrorCode.None, resolved.ErrorCode);
            var receipt = Assert.IsType<DungeonSettlement>(resolved.Settlement);
            Assert.Contains(receipt.Status, new[] { DungeonRunStatus.Canceled, DungeonRunStatus.Refunded });
            Assert.Equal((0L, 0L, receipt.Status == DungeonRunStatus.Refunded ? 10L : 0L, 0L),
                (receipt.GoldGranted, receipt.ElifGranted, receipt.StarCandyRefunded, receipt.TicketsRefunded));
            Assert.Equal(resolved, await service.ResolveAsync(account, run, Guid.NewGuid(), 1, token));
            Assert.Equal(resolved, await service.FinishAsync(account, run, originalConnection, DungeonEndReason.Disconnected, token));
            var repeatedEntry = await service.EnterAsync(account, run, originalConnection, 1, token);
            Assert.Equal(ErrorCode.None, repeatedEntry.ErrorCode);
            Assert.Equal(receipt.Status, Assert.IsType<DungeonAdmission>(repeatedEntry.Run).Status);

            await using var db = factory.CreateDbContext();
            Assert.Equal(receipt.Status, await db.DungeonRuns.Where(x => x.AccountId == account).Select(x => x.Status).SingleAsync(token));
            Assert.False(await DungeonService.HasActiveRunAsync(db, account, token));
            var wallet = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((0L, 0L, 20L, 3L), (wallet.Gold, wallet.Elif, wallet.StarCandy, wallet.DungeonTicket));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Resolve_RacingBattlePreservesTheFirstTerminalResultWithoutRewardAndRefundTogether()
    {
        var factory = new PostgresTestDatabase();
        var clock = new FakeTimeProvider(Start);
        var service = new DungeonService(factory, clock);
        var session = new DungeonCombatSession();
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await PrepareAsync(factory, account, token);
            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, run, connection, 1, token)).ErrorCode);
            Assert.NotNull((await service.BattleAsync(account, run, connection, session, token)).Combat);
            clock.Advance(TimeSpan.FromSeconds(45));
            var battle = service.BattleAsync(account, run, connection, session, token);
            var resolve = service.ResolveAsync(account, run, Guid.NewGuid(), 1, token);
            await Task.WhenAll(battle, resolve);
            var finished = await battle;
            var resolved = await resolve;
            Assert.Equal(ErrorCode.None, finished.ErrorCode);
            Assert.Equal(ErrorCode.None, resolved.ErrorCode);
            Assert.Equal(finished.Settlement, resolved.Settlement);
            var receipt = Assert.IsType<DungeonSettlement>(finished.Settlement);
            Assert.Contains(receipt.Status, new[] { DungeonRunStatus.Cleared, DungeonRunStatus.Refunded });
            bool cleared = receipt.Status == DungeonRunStatus.Cleared;
            Assert.Equal((cleared ? 10L : 0L, 0L, cleared ? 0L : 10L, 0L),
                (receipt.GoldGranted, receipt.ElifGranted, receipt.StarCandyRefunded, receipt.TicketsRefunded));
            Assert.Equal(resolved, await service.ResolveAsync(account, run, Guid.NewGuid(), 1, token));
            await using var db = factory.CreateDbContext();
            var wallet = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((cleared ? 10L : 0L, 0L, cleared ? 10L : 20L, 3L), (wallet.Gold, wallet.Elif, wallet.StarCandy, wallet.DungeonTicket));
            Assert.Equal(receipt.Status, await db.DungeonRuns.Where(x => x.AccountId == account).Select(x => x.Status).SingleAsync(token));

            // 경합에서 환불이 먼저 끝나도 이미 클리어한 판을 재정산하지 않는 경로를 반드시 확인한다.
            Guid next = Guid.NewGuid();
            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, next, connection, 1, token)).ErrorCode);
            Assert.NotNull((await service.BattleAsync(account, next, connection, session, token)).Combat);
            clock.Advance(TimeSpan.FromSeconds(45));
            var victory = await service.BattleAsync(account, next, connection, session, token);
            Assert.Equal(ErrorCode.None, victory.ErrorCode);
            Assert.Equal(DungeonRunStatus.Cleared, Assert.IsType<DungeonSettlement>(victory.Settlement).Status);
            Assert.Equal(victory.Settlement, (await service.ResolveAsync(account, next, connection, 1, token)).Settlement);
            var afterReplay = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((wallet.Gold + 10, wallet.Elif, wallet.StarCandy - 10, wallet.DungeonTicket),
                (afterReplay.Gold, afterReplay.Elif, afterReplay.StarCandy, afterReplay.DungeonTicket));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Resolve_SaveFailureRollsBackMissingEntryCancellationBeforeRetry()
    {
        var factory = new PostgresTestDatabase();
        var clock = new FakeTimeProvider(Start);
        var fault = new FailAfterSave();
        var failing = new DungeonService(new PostgresTestDatabase(fault), clock);
        var service = new DungeonService(factory, clock);
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => failing.ResolveAsync(account, run, connection, 1, token));
            Assert.Same(fault.Failure, failure);
            await using var db = factory.CreateDbContext();
            Assert.False(await db.DungeonRuns.AnyAsync(x => x.AccountId == account, token));
            Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == account, token));

            var retry = await service.ResolveAsync(account, run, connection, 1, token);
            Assert.Equal(ErrorCode.None, retry.ErrorCode);
            Assert.Equal(new DungeonSettlement(run, 1, DungeonRunStatus.Canceled, 0, 0, 0, 0), retry.Settlement);
            Assert.Equal(DungeonRunStatus.Canceled, await db.DungeonRuns.Where(x => x.AccountId == account).Select(x => x.Status).SingleAsync(token));
            Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == account, token));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Resolve_SaveFailureRollsBackTicketRefundRechargeAndStatusBeforeRetry()
    {
        var factory = new PostgresTestDatabase();
        var clock = new FakeTimeProvider(Start);
        var service = new DungeonService(factory, clock);
        var fault = new FailAfterSave();
        var failing = new DungeonService(new PostgresTestDatabase(fault), clock);
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), originalConnection = Guid.NewGuid(), recoveryConnection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await PrepareAsync(factory, account, token);
            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, run, originalConnection, 2, token)).ErrorCode);
            clock.Advance(TimeSpan.FromMinutes(20));
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => failing.ResolveAsync(account, run, recoveryConnection, 2, token));
            Assert.Same(fault.Failure, failure);

            await using var db = factory.CreateDbContext();
            var beforeRetry = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((0L, 0L, 20L, 2L, Start, Start), (beforeRetry.Gold, beforeRetry.Elif, beforeRetry.StarCandy, beforeRetry.DungeonTicket,
                beforeRetry.StarCandyRechargeBaseUtc, beforeRetry.DungeonTicketResetAtUtc));
            Assert.Equal(DungeonRunStatus.InProgress, await db.DungeonRuns.Where(x => x.AccountId == account).Select(x => x.Status).SingleAsync(token));

            var resolved = await service.ResolveAsync(account, run, recoveryConnection, 2, token);
            Assert.Equal(ErrorCode.None, resolved.ErrorCode);
            Assert.Equal(new DungeonSettlement(run, 2, DungeonRunStatus.Refunded, 0, 0, 0, 1), resolved.Settlement);
            var afterRetry = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            DateTimeOffset midnight = clock.GetUtcNow();
            Assert.Equal((0L, 0L, 22L, 4L, midnight, midnight), (afterRetry.Gold, afterRetry.Elif, afterRetry.StarCandy, afterRetry.DungeonTicket,
                afterRetry.StarCandyRechargeBaseUtc, afterRetry.DungeonTicketResetAtUtc));
            var stored = await db.DungeonRuns.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((DungeonRunStatus.Refunded, originalConnection), (stored.Status, stored.ConnectionId));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    private static async Task PrepareAsync(PostgresTestDatabase factory, Guid account, CancellationToken token)
    {
        await DungeonServiceTests.PrepareFormationAsync(factory, account, token);
        await using var db = factory.CreateDbContext();
        db.PlayerWallets.Add(new PlayerWallet { AccountId = account, StarCandyRechargeBaseUtc = Start, DungeonTicketResetAtUtc = Start });
        await db.SaveChangesAsync(token);
    }

    private sealed class NoDatabase : IDbContextFactory<GameDbContext>
    {
        public GameDbContext CreateDbContext() => throw new InvalidOperationException("미확정 입장 입력 확인 중 DB를 열었습니다.");
    }

    private sealed class FailAfterSave : SaveChangesInterceptor
    {
        internal InvalidOperationException Failure { get; } = new("정리 커밋 전 저장 실패를 재현합니다.");
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default) => throw Failure;
    }
}
