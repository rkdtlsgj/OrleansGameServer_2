using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

public class FieldHuntRewardServiceTests
{
    [PostgresFact]
    public async Task Clear_PersistsEachStageAndRepeatsLastStageForGoldOnly()
    {
        var factory = new PostgresTestDatabase();
        var service = Open(factory);
        Guid account = await factory.CreateAccountAsync(), hunt = Guid.NewGuid();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        CancellationToken token = timeout.Token;

        try
        {
            Assert.Equal(0, await service.GetHighestClearedStageIdAsync(account, token));
            Assert.Equal(ErrorCode.StageLocked, (await service.SettleAsync(account, Victory(hunt, 1, 2), token)).ErrorCode);
            var failed = Victory(hunt, 1, 1) with { Status = FieldHuntStatus.Defeated, PlayerHp = 0 };
            Assert.Equal(ErrorCode.InvalidStageRequest, (await service.SettleAsync(account, failed, token)).ErrorCode);
            await AssertNoWritesAsync(factory, account, token);

            for (int stage = 1; stage <= 10; stage++)
            {
                var receipt = Success(await service.SettleAsync(account, Victory(hunt, stage, stage), token));
                AssertReceipt(receipt, true, 10L * stage, 10, stage);
            }

            var restarted = Open(new PostgresTestDatabase());
            Assert.Equal(10, await restarted.GetHighestClearedStageIdAsync(account, token));
            var repeat = Success(await restarted.SettleAsync(account, Victory(hunt, 11, 10), token));
            AssertReceipt(repeat, false, 100, 0, 10);
            var latest = Assert.IsType<FieldHuntClearReceipt>(await restarted.FindReceiptAsync(account, hunt, null, token));
            Assert.Equal(11, latest.AttemptNumber);
            AssertReceipt(latest, false, 100, 0, 10);

            // 최고 진행도가 바뀐 뒤에도 처음 지급했던 영수증의 값은 유지된다.
            var first = Assert.IsType<FieldHuntClearReceipt>(await restarted.FindReceiptAsync(account, hunt, 1, token));
            AssertReceipt(first, true, 10, 10, 1);
            AssertReceipt(Success(await restarted.SettleAsync(account, Victory(hunt, 1, 1), token)), true, 10, 10, 1);
            Assert.Equal(ErrorCode.StageBattleRequestConflict, (await restarted.SettleAsync(account, Victory(hunt, 1, 2), token)).ErrorCode);
            await AssertStoredAsync(factory, account, 10, 650, 100, 11, token);
        }
        finally
        {
            await factory.DeleteAccountAsync(account);
        }
    }

    [PostgresFact]
    public async Task ConcurrentClears_PayEachAttemptOnceAndOnlyOneFirstClear()
    {
        var factory = new PostgresTestDatabase();
        Guid account = await factory.CreateAccountAsync();
        var a = Victory(Guid.NewGuid(), 1, 1);
        var b = Victory(Guid.NewGuid(), 1, 1);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            var results = await Task.WhenAll(new[] { a, b, a, b }.Select(clear =>
                Open(factory).SettleAsync(account, clear, timeout.Token)));
            var receipts = results.Select(Success).ToArray();
            Assert.Equal(new[] { a.HuntId, b.HuntId, a.HuntId, b.HuntId }, receipts.Select(x => x.HuntId));
            Assert.Equal(receipts[0].IsFirstClear, receipts[2].IsFirstClear);
            Assert.Equal(receipts[1].IsFirstClear, receipts[3].IsFirstClear);
            Assert.NotEqual(receipts[0].IsFirstClear, receipts[1].IsFirstClear);
            Assert.All(receipts, row => AssertReceipt(row, row.IsFirstClear, 10, row.IsFirstClear ? 10 : 0, 1));
            await AssertStoredAsync(factory, account, 1, 20, 10, 2, timeout.Token);
        }
        finally
        {
            await factory.DeleteAccountAsync(account);
        }
    }

    [PostgresFact]
    public async Task SaveFailure_RollsBackLazyWalletProgressAndReceiptThenAllowsSameAttempt()
    {
        var factory = new PostgresTestDatabase();
        var interceptor = new ThrowAfterSave();
        var failing = Open(new PostgresTestDatabase(interceptor));
        Guid account = await factory.CreateAccountAsync();
        var victory = Victory(Guid.NewGuid(), 1, 1);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => failing.SettleAsync(account, victory, timeout.Token));
            Assert.Same(interceptor.Failure, error);
            await AssertNoWritesAsync(factory, account, timeout.Token);

            var retry = Open(factory);
            AssertReceipt(Success(await retry.SettleAsync(account, victory, timeout.Token)), true, 10, 10, 1);
            await AssertStoredAsync(factory, account, 1, 10, 10, 1, timeout.Token);
        }
        finally
        {
            await factory.DeleteAccountAsync(account);
        }
    }

    [PostgresFact]
    public async Task SameAttemptKey_OnDifferentAccountsHasIndependentProgressAndRewards()
    {
        var factory = new PostgresTestDatabase();
        var service = Open(factory);
        var victory = Victory(Guid.NewGuid(), 1, 1);
        Guid first = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            Guid second = await factory.CreateAccountAsync();
            try
            {
                AssertReceipt(Success(await service.SettleAsync(first, victory, timeout.Token)), true, 10, 10, 1);
                Assert.Null(await service.FindReceiptAsync(second, victory.HuntId, victory.AttemptNumber, timeout.Token));
                Assert.Equal(0, await service.GetHighestClearedStageIdAsync(second, timeout.Token));
                var other = Success(await service.SettleAsync(second, victory, timeout.Token));
                Assert.Equal(second, other.AccountId);
                AssertReceipt(other, true, 10, 10, 1);
                await AssertStoredAsync(factory, first, 1, 10, 10, 1, timeout.Token);
                await AssertStoredAsync(factory, second, 1, 10, 10, 1, timeout.Token);
            }
            finally
            {
                await factory.DeleteAccountAsync(second);
            }
        }
        finally
        {
            await factory.DeleteAccountAsync(first);
        }
    }

    private static IFieldHuntRewardStore Open(PostgresTestDatabase factory) => new FieldHuntRewardService(factory);

    private static PlayerFieldHuntSnapshot Victory(Guid hunt, int attempt, int stageId)
    {
        var stage = Assert.IsType<FieldHuntStage>(FieldHuntCatalog.Find(stageId));
        return new(hunt, attempt, stageId, stage.Name, FieldHuntStatus.Cleared, 100, 200, 12000, 0, false, null, null, 0);
    }

    private static FieldHuntClearReceipt Success((ErrorCode ErrorCode, FieldHuntClearReceipt? Receipt) result)
    {
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        return Assert.IsType<FieldHuntClearReceipt>(result.Receipt);
    }

    private static void AssertReceipt(FieldHuntClearReceipt row, bool first, long gold, long elif, int highest)
        => Assert.Equal((first, gold, elif, highest), (row.IsFirstClear, row.GoldGranted, row.ElifGranted, row.HighestClearedStageId));

    private static async Task AssertStoredAsync(PostgresTestDatabase factory, Guid account, int highest, long gold, long elif, int receipts, CancellationToken token)
    {
        await using var db = factory.CreateDbContext();
        var wallet = await db.PlayerWallets.SingleAsync(x => x.AccountId == account, token);
        Assert.Equal((gold, elif, 20L, 3L, 0L), (wallet.Gold, wallet.Elif, wallet.StarCandy, wallet.DungeonTicket, wallet.DrawPoints));
        Assert.Equal(highest, await db.FieldHuntProgresses.Where(x => x.AccountId == account).Select(x => x.HighestClearedStageId).SingleAsync(token));
        Assert.Equal(receipts, await db.FieldHuntClearReceipts.CountAsync(x => x.AccountId == account, token));
        Assert.False(await db.PlayerStageProgresses.AnyAsync(x => x.AccountId == account, token));
    }

    private static async Task AssertNoWritesAsync(PostgresTestDatabase factory, Guid account, CancellationToken token)
    {
        await using var db = factory.CreateDbContext();
        Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == account, token));
        Assert.False(await db.FieldHuntProgresses.AnyAsync(x => x.AccountId == account, token));
        Assert.False(await db.FieldHuntClearReceipts.AnyAsync(x => x.AccountId == account, token));
    }

    private sealed class ThrowAfterSave : SaveChangesInterceptor
    {
        internal InvalidOperationException Failure { get; } = new("정산 커밋 전 예외를 발생시키는 테스트입니다.");

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
            => throw Failure;
    }
}
