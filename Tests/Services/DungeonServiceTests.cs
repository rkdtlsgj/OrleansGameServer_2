using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Data;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

public class DungeonServiceTests
{
    [Theory]
    [InlineData(true, false, false, 1, ErrorCode.NotAuthenticated)]
    [InlineData(false, true, false, 1, ErrorCode.InvalidDungeonRequest)]
    [InlineData(false, false, true, 1, ErrorCode.InvalidDungeonRequest)]
    [InlineData(false, false, false, 0, ErrorCode.InvalidDungeonRequest)]
    [InlineData(false, false, false, -1, ErrorCode.InvalidDungeonRequest)]
    public async Task Enter_InvalidInputDoesNotOpenDatabase(bool emptyAccount, bool emptyRun, bool emptyConnection, int dungeonId, ErrorCode error)
    {
        var service = new DungeonService(new NoDatabase(), TimeProvider.System);
        var result = await service.EnterAsync(emptyAccount ? Guid.Empty : Guid.NewGuid(), emptyRun ? Guid.Empty : Guid.NewGuid(),
            emptyConnection ? Guid.Empty : Guid.NewGuid(), dungeonId, CancellationToken.None);
        Assert.Equal(error, result.ErrorCode);
        Assert.Null(result.Run);
    }

    [Fact]
    public async Task Enter_CancellationPrecedesValidation()
    {
        var service = new DungeonService(new NoDatabase(), TimeProvider.System);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.EnterAsync(Guid.Empty, Guid.Empty, Guid.Empty, 0, new CancellationToken(true)));
    }

    [PostgresFact]
    public async Task Enter_ConcurrentRetriesAndCompetingRunsChargeOnlyOnce()
    {
        var factory = new PostgresTestDatabase();
        var service = new DungeonService(factory, TimeProvider.System);
        Guid account = await factory.CreateAccountAsync();
        Guid connection = Guid.NewGuid(), first = Guid.NewGuid(), second = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await PrepareFormationAsync(factory, account, token);
            var results = await Task.WhenAll(new[] { first, second, first, second }
                .Select(id => service.EnterAsync(account, id, connection, 1, token)));
            var accepted = results.Where(r => r.ErrorCode == ErrorCode.None).ToArray();
            Assert.Equal(2, accepted.Length);
            var receipt = Assert.IsType<DungeonAdmission>(accepted[0].Run);
            Assert.Equal(receipt, accepted[1].Run);
            Assert.Contains(receipt.RunId, new[] { first, second });
            Assert.Equal((1, DungeonRunStatus.InProgress, 10L, 0L, 10L, 0L),
                (receipt.DungeonId, receipt.Status, receipt.StarCandyPaid, receipt.TicketsPaid, receipt.GoldOnClear, receipt.ElifOnClear));
            Assert.Equal(2, results.Count(r => r.ErrorCode == ErrorCode.DungeonAlreadyInProgress && r.Run is null));

            // 같은 입장 ID를 다른 던전에 쓰거나 새 연결이 진행 중인 판을 인수할 수 없다.
            Assert.Equal(ErrorCode.DungeonRunConflict, (await service.EnterAsync(account, receipt.RunId, connection, 2, token)).ErrorCode);
            Assert.Equal(ErrorCode.DungeonAlreadyInProgress, (await service.EnterAsync(account, receipt.RunId, Guid.NewGuid(), 1, token)).ErrorCode);
            await using var db = factory.CreateDbContext();
            var stored = await db.DungeonRuns.SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((receipt.RunId, connection), (stored.RunId, stored.ConnectionId));
            var wallet = await db.PlayerWallets.SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((10L, 3L, 0L, 0L), (wallet.StarCandy, wallet.DungeonTicket, wallet.Gold, wallet.Elif));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Enter_MissingAccountUnknownDungeonAndInsufficientFundsCreateNoRun()
    {
        var factory = new PostgresTestDatabase();
        var now = new DateTimeOffset(2026, 11, 6, 0, 0, 0, TimeSpan.Zero);
        var service = new DungeonService(factory, new FakeTimeProvider(now));
        Guid account = await factory.CreateAccountAsync(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            Assert.Equal(ErrorCode.NotAuthenticated, (await service.EnterAsync(Guid.NewGuid(), Guid.NewGuid(), connection, 1, token)).ErrorCode);
            Assert.Equal(ErrorCode.DungeonNotFound, (await service.EnterAsync(account, Guid.NewGuid(), connection, 9999, token)).ErrorCode);
            Assert.Equal(ErrorCode.CharactersNotInitialized, (await service.EnterAsync(account, Guid.NewGuid(), connection, 1, token)).ErrorCode);
            var characters = new CharacterService(factory);
            Assert.NotNull(await characters.GetOrCreateAsync(account, token));
            Assert.Equal(ErrorCode.FormationNotSet, (await service.EnterAsync(account, Guid.NewGuid(), connection, 1, token)).ErrorCode);
            Assert.Equal(ErrorCode.None, (await characters.SetFormationAsync(account, 1001, 1002, 1003, 0, token)).ErrorCode);
            await using var db = factory.CreateDbContext();
            Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == account, token));
            db.PlayerWallets.Add(new PlayerWallet { AccountId = account, StarCandy = 9, DungeonTicket = 0, StarCandyRechargeBaseUtc = now, DungeonTicketResetAtUtc = now });
            await db.SaveChangesAsync(token);
            Assert.Equal(ErrorCode.NotEnoughStarCandy, (await service.EnterAsync(account, Guid.NewGuid(), connection, 1, token)).ErrorCode);
            Assert.Equal(ErrorCode.NotEnoughDungeonTicket, (await service.EnterAsync(account, Guid.NewGuid(), connection, 2, token)).ErrorCode);
            Assert.False(await db.DungeonRuns.AnyAsync(x => x.AccountId == account, token));
            var wallet = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((9L, 0L), (wallet.StarCandy, wallet.DungeonTicket));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Enter_AfterKoreanMidnightRechargesBeforeChargingTicket()
    {
        var factory = new PostgresTestDatabase();
        var midnight = new DateTimeOffset(2026, 11, 5, 15, 0, 0, TimeSpan.Zero);
        var service = new DungeonService(factory, new FakeTimeProvider(midnight));
        Guid account = await factory.CreateAccountAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await PrepareFormationAsync(factory, account, token);
            await using var db = factory.CreateDbContext();
            db.PlayerWallets.Add(new PlayerWallet { AccountId = account, StarCandy = 0, DungeonTicket = 0, StarCandyRechargeBaseUtc = midnight.AddMinutes(-10), DungeonTicketResetAtUtc = midnight.AddMinutes(-10) });
            await db.SaveChangesAsync(token);
            var result = await service.EnterAsync(account, Guid.NewGuid(), Guid.NewGuid(), 2, token);
            Assert.Equal(ErrorCode.None, result.ErrorCode);
            var run = await db.DungeonRuns.SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((0L, 1L, 0L, 10L), (run.StarCandyPaid, run.TicketsPaid, run.GoldOnClear, run.ElifOnClear));
            var wallet = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((1L, 2L, midnight, midnight), (wallet.StarCandy, wallet.DungeonTicket, wallet.StarCandyRechargeBaseUtc, wallet.DungeonTicketResetAtUtc));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Enter_TerminalReplayUsesStoredReceiptBeforeCurrentCatalog()
    {
        var factory = new PostgresTestDatabase();
        var service = new DungeonService(factory, TimeProvider.System);
        Guid account = await factory.CreateAccountAsync(), runId = Guid.NewGuid(), originalConnection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await using var db = factory.CreateDbContext();
            // 이미 종료된 과거 던전은 현재 카탈로그에서 빠졌어도 당시 영수증을 조회한다.
            db.DungeonRuns.Add(new DungeonRun { AccountId = account, RunId = runId, ConnectionId = originalConnection, DungeonId = 9999, StarCandyPaid = 13, GoldOnClear = 19, Status = DungeonRunStatus.Cleared });
            await db.SaveChangesAsync(token);
            var replay = await service.EnterAsync(account, runId, Guid.NewGuid(), 9999, token);
            Assert.Equal(ErrorCode.None, replay.ErrorCode);
            var receipt = Assert.IsType<DungeonAdmission>(replay.Run);
            Assert.Equal((9999, runId, DungeonRunStatus.Cleared, 13L, 19L), (receipt.DungeonId, receipt.RunId, receipt.Status, receipt.StarCandyPaid, receipt.GoldOnClear));
            Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == account, token));
            var stored = await db.DungeonRuns.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal(originalConnection, stored.ConnectionId);
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    [PostgresFact]
    public async Task Enter_SaveFailureRollsBackLazyWalletAndAdmission()
    {
        var factory = new PostgresTestDatabase();
        var fault = new FailAfterSave();
        var failing = new DungeonService(new PostgresTestDatabase(fault), TimeProvider.System);
        Guid account = await factory.CreateAccountAsync(), run = Guid.NewGuid(), connection = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await PrepareFormationAsync(factory, account, token);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => failing.EnterAsync(account, run, connection, 1, token));
            Assert.Same(fault.Failure, failure);
            await using var db = factory.CreateDbContext();
            Assert.False(await db.DungeonRuns.AnyAsync(x => x.AccountId == account, token));
            Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == account, token));
            var retry = await new DungeonService(factory, TimeProvider.System).EnterAsync(account, run, connection, 1, token);
            Assert.Equal(ErrorCode.None, retry.ErrorCode);
            Assert.Equal(10L, await db.PlayerWallets.Where(x => x.AccountId == account).Select(x => x.StarCandy).SingleAsync(token));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    // 정상 입장 테스트에서는 실제 캐릭터 지급과 편성 저장 경로를 사용한다.
    internal static async Task PrepareFormationAsync(PostgresTestDatabase factory, Guid accountId, CancellationToken token)
    {
        var characters = new CharacterService(factory);
        Assert.NotNull(await characters.GetOrCreateAsync(accountId, token));
        Assert.Equal(ErrorCode.None, (await characters.SetFormationAsync(accountId, 1001, 1002, 1003, 0, token)).ErrorCode);
    }

    private sealed class NoDatabase : IDbContextFactory<GameDbContext>
    {
        public GameDbContext CreateDbContext() => throw new InvalidOperationException("입력 확인 중 DB를 열었습니다.");
    }

    private sealed class FailAfterSave : SaveChangesInterceptor
    {
        internal InvalidOperationException Failure { get; } = new("커밋 전 저장 실패를 재현합니다.");
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default) => throw Failure;
    }
}
