using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

public class StageServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 3, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    [InlineData(false, -1)]
    public async Task Battle_InvalidRequestDoesNotOpenDatabase(bool emptyOperation, int stageId)
    {
        var service = new StageService(new UnexpectedDatabaseFactory(), TimeProvider.System);
        var result = await service.BattleAsync(Guid.NewGuid(),
            emptyOperation ? Guid.Empty : Guid.NewGuid(), stageId, CancellationToken.None);
        Assert.Equal(new StageBattleAttemptResult(ErrorCode.InvalidStageRequest, null), result);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(9999)]
    public async Task Cancellation_PrecedesValidationAndDatabase(int stageId)
    {
        var service = new StageService(new UnexpectedDatabaseFactory(), TimeProvider.System);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.BattleAsync(Guid.NewGuid(), Guid.Empty, stageId, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.GetProgressAsync(Guid.NewGuid(), stop.Token));
    }

    [Fact]
    public async Task DatabaseFailure_IsNotReportedAsNormalBattleFailure()
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new StageService(factory, TimeProvider.System);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.BattleAsync(Guid.NewGuid(), Guid.NewGuid(), 1, CancellationToken.None));
        Assert.Same(factory.Failure, error);
    }

    [PostgresFact]
    public async Task GetProgress_CreatesOnceWithoutGrantingWalletOrBattle()
    {
        var factory = new PostgresTestDatabase();
        var service = new StageService(factory, new FakeTimeProvider(Start));
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            Assert.Equal(new StageProgressResult(ErrorCode.NotAuthenticated, null),
                await service.GetProgressAsync(Guid.NewGuid(), timeout.Token));
            var results = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => service.GetProgressAsync(accountId, timeout.Token)));
            Assert.All(results, result => Assert.Equal(
                new StageProgressResult(ErrorCode.None, new StageProgressSnapshot(0, DateTimeOffset.UnixEpoch)), result));

            await using GameDbContext db = factory.CreateDbContext();
            Assert.Equal(1, await db.PlayerStageProgresses.CountAsync(x => x.AccountId == accountId, timeout.Token));
            Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == accountId, timeout.Token));
            Assert.False(await db.StageBattles.AnyAsync(x => x.AccountId == accountId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task Battle_FirstAndRepeatVictoriesPersistRewardsProgressAndCooldown()
    {
        var factory = new PostgresTestDatabase();
        var clock = new FakeTimeProvider(Start.AddTicks(7));
        var service = new StageService(factory, clock);
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await PrepareFormationAsync(factory, accountId, timeout.Token);
            Guid firstOperation = Guid.NewGuid();
            var first = AssertSuccess(await service.BattleAsync(accountId, firstOperation, 1, timeout.Token));
            Assert.Equal((firstOperation, 1, 2001, BattleOutcome.Victory, 4, 330L, 0L),
                (first.OperationId, first.StageId, first.MonsterId, first.Outcome, first.Rounds, first.PlayerHp, first.EnemyHp));
            Assert.Equal((true, 10L, 10L, 1),
                (first.IsFirstClear, first.GoldGranted, first.ElifGranted, first.HighestClearedStageId));
            Assert.Equal(Start, first.CreatedAtUtc);
            Assert.Equal(Start.AddSeconds(3), first.NextBattleAtUtc);
            await AssertStoredStateAsync(factory, accountId, 1, 1, 10, 10, first.NextBattleAtUtc, timeout.Token);

            // 새 서비스도 DB에 저장된 재도전 시각을 사용해야 한다.
            var restarted = new StageService(factory, clock);
            Assert.Equal(new StageProgressResult(ErrorCode.None, new StageProgressSnapshot(1, Start.AddSeconds(3))),
                await restarted.GetProgressAsync(accountId, timeout.Token));
            string before = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(new StageBattleAttemptResult(ErrorCode.StageBattleCooldown, null),
                await restarted.BattleAsync(accountId, Guid.NewGuid(), 1, timeout.Token));
            clock.SetUtcNow(Start.AddSeconds(3).AddTicks(-1));
            Assert.Equal(new StageBattleAttemptResult(ErrorCode.StageBattleCooldown, null),
                await restarted.BattleAsync(accountId, Guid.NewGuid(), 1, timeout.Token));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));

            clock.SetUtcNow(Start.AddSeconds(3));
            var repeat = AssertSuccess(await restarted.BattleAsync(accountId, Guid.NewGuid(), 1, timeout.Token));
            Assert.Equal((false, 10L, 0L, 1),
                (repeat.IsFirstClear, repeat.GoldGranted, repeat.ElifGranted, repeat.HighestClearedStageId));
            await AssertStoredStateAsync(factory, accountId, 2, 1, 20, 10, Start.AddSeconds(6), timeout.Token);

            clock.Advance(TimeSpan.FromSeconds(3));
            var next = AssertSuccess(await restarted.BattleAsync(accountId, Guid.NewGuid(), 2, timeout.Token));
            Assert.Equal((true, 20L, 10L, 2),
                (next.IsFirstClear, next.GoldGranted, next.ElifGranted, next.HighestClearedStageId));
            await AssertStoredStateAsync(factory, accountId, 3, 2, 40, 20, Start.AddSeconds(9), timeout.Token);
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task Battle_RejectsMissingAccountLockedStageAndInvalidFormationWithoutChanges()
    {
        var factory = new PostgresTestDatabase();
        var service = new StageService(factory, new FakeTimeProvider(Start));
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            Assert.Equal(new StageBattleAttemptResult(ErrorCode.NotAuthenticated, null),
                await service.BattleAsync(Guid.NewGuid(), Guid.NewGuid(), 1, timeout.Token));
            string before = await ReadStateAsync(factory, accountId, timeout.Token);
            foreach (var test in new[]
            {
                (Stage: 9999, Error: ErrorCode.StageNotFound),
                (Stage: 2, Error: ErrorCode.StageLocked),
                (Stage: 1, Error: ErrorCode.CharactersNotInitialized)
            })
            {
                Assert.Equal(new StageBattleAttemptResult(test.Error, null),
                    await service.BattleAsync(accountId, Guid.NewGuid(), test.Stage, timeout.Token));
                Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
            }

            await new CharacterService(factory).GetOrCreateAsync(accountId, timeout.Token);
            before = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(new StageBattleAttemptResult(ErrorCode.FormationNotSet, null),
                await service.BattleAsync(accountId, Guid.NewGuid(), 1, timeout.Token));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task Battle_DefeatPersistsHistoryAndCooldownWithoutRewardsOrProgress()
    {
        var factory = new PostgresTestDatabase();
        var service = new StageService(factory, new FakeTimeProvider(Start));
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await PrepareFormationAsync(factory, accountId, timeout.Token, includeSubCharacters: false);
            await using (GameDbContext db = factory.CreateDbContext())
            {
                db.PlayerStageProgresses.Add(new PlayerStageProgress { AccountId = accountId, HighestClearedStageId = 2 });
                await db.SaveChangesAsync(timeout.Token);
            }
            Guid operationId = Guid.NewGuid();
            var result = AssertSuccess(await service.BattleAsync(accountId, operationId, 3, timeout.Token));
            Assert.Equal((BattleOutcome.Defeat, 12, 0L, 440L),
                (result.Outcome, result.Rounds, result.PlayerHp, result.EnemyHp));
            Assert.Equal((false, 0L, 0L, 2),
                (result.IsFirstClear, result.GoldGranted, result.ElifGranted, result.HighestClearedStageId));
            await AssertStoredStateAsync(factory, accountId, 1, 2, 0, 0, Start.AddSeconds(3), timeout.Token);
            Assert.Equal(result, AssertSuccess(await service.BattleAsync(accountId, operationId, 3, timeout.Token)));
            Assert.Equal(new StageBattleAttemptResult(ErrorCode.StageBattleCooldown, null),
                await service.BattleAsync(accountId, Guid.NewGuid(), 3, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task Battle_ReplayPreservesOriginalResultAfterFormationChangeAndLaterProgress()
    {
        var factory = new PostgresTestDatabase();
        var clock = new FakeTimeProvider(Start.AddTicks(7));
        var service = new StageService(factory, clock);
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await PrepareFormationAsync(factory, accountId, timeout.Token);
            Guid operationId = Guid.NewGuid();
            var first = AssertSuccess(await service.BattleAsync(accountId, operationId, 1, timeout.Token));
            Assert.Equal(ErrorCode.None, (await new CharacterService(factory)
                .SetFormationAsync(accountId, 1003, 1001, 1002, 1, timeout.Token)).ErrorCode);
            string before = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(first, AssertSuccess(await service.BattleAsync(accountId, operationId, 1, timeout.Token)));
            Assert.Equal(new StageBattleAttemptResult(ErrorCode.StageBattleRequestConflict, null),
                await service.BattleAsync(accountId, operationId, 9999, timeout.Token));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));

            clock.Advance(TimeSpan.FromSeconds(3));
            Assert.Equal(2, AssertSuccess(await service.BattleAsync(accountId, Guid.NewGuid(), 2, timeout.Token)).HighestClearedStageId);
            before = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(first, AssertSuccess(await new StageService(factory, clock)
                .BattleAsync(accountId, operationId, 1, timeout.Token)));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task Battle_ReplaysSavedResultBeforeCatalogAndFormationValidation()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        Guid operationId = Guid.NewGuid();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            // 현재 마스터에는 없는 예전 스테이지의 저장 결과를 준비한다.
            await using (GameDbContext db = factory.CreateDbContext())
            {
                db.StageBattles.Add(new StageBattle
                {
                    AccountId = accountId, OperationId = operationId, StageId = 9999, MonsterId = 9999,
                    Outcome = BattleOutcome.Victory, Rounds = 1, PlayerHp = 123, EnemyHp = 0,
                    IsFirstClear = false, GoldGranted = 10, ElifGranted = 0, HighestClearedStageId = 9999,
                    CreatedAtUtc = Start, NextBattleAtUtc = Start.AddSeconds(3)
                });
                await db.SaveChangesAsync(timeout.Token);
            }
            string before = await ReadStateAsync(factory, accountId, timeout.Token);
            var result = AssertSuccess(await new StageService(factory, new FakeTimeProvider(Start))
                .BattleAsync(accountId, operationId, 9999, timeout.Token));
            Assert.Equal((operationId, 9999, 9999, BattleOutcome.Victory, 1, 123L, 0L),
                (result.OperationId, result.StageId, result.MonsterId, result.Outcome, result.Rounds, result.PlayerHp, result.EnemyHp));
            Assert.Equal((false, 10L, 0L, 9999, Start, Start.AddSeconds(3)),
                (result.IsFirstClear, result.GoldGranted, result.ElifGranted, result.HighestClearedStageId, result.CreatedAtUtc, result.NextBattleAtUtc));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task Battle_ConcurrentRequestsGrantOnceAndOperationIdsRemainAccountScoped()
    {
        var factory = new PostgresTestDatabase();
        var clock = new FakeTimeProvider(Start);
        var service = new StageService(factory, clock);
        Guid accountId = await factory.CreateAccountAsync();
        Guid? otherId = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            otherId = await factory.CreateAccountAsync();
            await PrepareFormationAsync(factory, accountId, timeout.Token);
            await PrepareFormationAsync(factory, otherId.Value, timeout.Token, includeSubCharacters: false);
            Guid operationId = Guid.NewGuid();
            var duplicates = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => service.BattleAsync(accountId, operationId, 1, timeout.Token)));
            var first = AssertSuccess(duplicates[0]);
            Assert.All(duplicates, result => Assert.Equal(first, AssertSuccess(result)));
            await AssertStoredStateAsync(factory, accountId, 1, 1, 10, 10, Start.AddSeconds(3), timeout.Token);

            string before = await ReadStateAsync(factory, accountId, timeout.Token);
            var other = AssertSuccess(await service.BattleAsync(otherId.Value, operationId, 1, timeout.Token));
            Assert.Equal((5, 296L), (other.Rounds, other.PlayerHp));
            Assert.True(other.IsFirstClear);
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
            await AssertStoredStateAsync(factory, otherId.Value, 1, 1, 10, 10, Start.AddSeconds(3), timeout.Token);

            clock.Advance(TimeSpan.FromSeconds(3));
            var competing = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => service.BattleAsync(accountId, Guid.NewGuid(), 2, timeout.Token)));
            Assert.Single(competing, result => result.ErrorCode == ErrorCode.None);
            Assert.Equal(3, competing.Count(result => result.ErrorCode == ErrorCode.StageBattleCooldown));
            await AssertStoredStateAsync(factory, accountId, 2, 2, 30, 20, Start.AddSeconds(6), timeout.Token);
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);

            if (otherId is Guid id)
                await factory.DeleteAccountAsync(id);
        }
    }

    [PostgresFact]
    public async Task Battle_SaveBeforeCommitFailureRollsBackWalletProgressAndHistory()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (bool existingWallet in new[] { false, true })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PrepareFormationAsync(factory, accountId, timeout.Token);

                if (existingWallet)
                    await new PlayerService(factory).GetOrCreateAsync(accountId, timeout.Token);

                string before = await ReadStateAsync(factory, accountId, timeout.Token);
                var interceptor = new ThrowAfterSaveChangesInterceptor();
                var failing = new StageService(new PostgresTestDatabase(interceptor), new FakeTimeProvider(Start));
                Guid operationId = Guid.NewGuid();
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => failing.BattleAsync(accountId, operationId, 1, timeout.Token));
                Assert.Equal(1, interceptor.Calls);
                Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));

                Assert.True(AssertSuccess(await new StageService(factory, new FakeTimeProvider(Start))
                    .BattleAsync(accountId, operationId, 1, timeout.Token)).IsFirstClear);
                await AssertStoredStateAsync(factory, accountId, 1, 1, 10, 10, Start.AddSeconds(3), timeout.Token);
            }
            finally
            {
                await factory.DeleteAccountAsync(accountId);
            }
        }
    }

    [PostgresFact]
    public async Task Battle_RewardOverflowRollsBackAllChangesAndCanRetrySameOperation()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (bool overflowGold in new[] { true, false })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PrepareFormationAsync(factory, accountId, timeout.Token);
                await new PlayerService(factory).GetOrCreateAsync(accountId, timeout.Token);
                await using GameDbContext db = factory.CreateDbContext();
                long gold = overflowGold ? long.MaxValue : 0;
                long elif = overflowGold ? 0 : long.MaxValue;
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE player_wallets SET gold = {gold}, elif = {elif} WHERE account_id = {accountId}", timeout.Token);
                string before = await ReadStateAsync(factory, accountId, timeout.Token);
                var service = new StageService(factory, new FakeTimeProvider(Start));
                Guid operationId = Guid.NewGuid();
                await Assert.ThrowsAsync<OverflowException>(
                    () => service.BattleAsync(accountId, operationId, 1, timeout.Token));
                Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));

                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE player_wallets SET gold = 0, elif = 0 WHERE account_id = {accountId}", timeout.Token);
                Assert.True(AssertSuccess(await service.BattleAsync(accountId, operationId, 1, timeout.Token)).IsFirstClear);
                await AssertStoredStateAsync(factory, accountId, 1, 1, 10, 10, Start.AddSeconds(3), timeout.Token);
            }
            finally
            {
                await factory.DeleteAccountAsync(accountId);
            }
        }
    }

    private static StageBattleSnapshot AssertSuccess(StageBattleAttemptResult result)
    {
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        return Assert.IsType<StageBattleSnapshot>(result.Battle);
    }

    private static async Task PrepareFormationAsync(
        PostgresTestDatabase factory, Guid accountId, CancellationToken token, bool includeSubCharacters = true)
    {
        var characters = new CharacterService(factory);
        Assert.NotNull(await characters.GetOrCreateAsync(accountId, token));
        Assert.Equal(ErrorCode.None, (await characters.SetFormationAsync(accountId, 1001,
            includeSubCharacters ? 1002 : null, includeSubCharacters ? 1003 : null, 0, token)).ErrorCode);
    }

    private static async Task AssertStoredStateAsync(PostgresTestDatabase factory, Guid accountId,
        int battles, int highest, long gold, long elif, DateTimeOffset nextBattleAt, CancellationToken token)
    {
        await using GameDbContext db = factory.CreateDbContext();
        PlayerStageProgress progress = await db.PlayerStageProgresses.AsNoTracking()
            .SingleAsync(x => x.AccountId == accountId, token);
        Assert.Equal((highest, nextBattleAt), (progress.HighestClearedStageId, progress.NextBattleAtUtc));
        PlayerWallet wallet = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == accountId, token);
        Assert.Equal((gold, elif, 20L, 3L, 0L),
            (wallet.Gold, wallet.Elif, wallet.StarCandy, wallet.DungeonTicket, wallet.DrawPoints));
        Assert.Equal(battles, await db.StageBattles.CountAsync(x => x.AccountId == accountId, token));
    }

    // 인증 정보는 읽지 않고 테스트 계정의 게임 상태 전체를 비교한다.
    private static async Task<string> ReadStateAsync(PostgresTestDatabase factory, Guid accountId, CancellationToken token)
    {
        await using GameDbContext db = factory.CreateDbContext();
        return JsonSerializer.Serialize(new
        {
            Granted = await db.Accounts.Where(x => x.Id == accountId).Select(x => x.StarterCharactersGranted).SingleAsync(token),
            Wallet = await db.PlayerWallets.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == accountId, token),
            Progress = await db.PlayerStageProgresses.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == accountId, token),
            Battles = await db.StageBattles.AsNoTracking().Where(x => x.AccountId == accountId).OrderBy(x => x.OperationId).ToArrayAsync(token),
            Formation = await db.PlayerFormations.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == accountId, token),
            Characters = await db.PlayerCharacters.AsNoTracking().Where(x => x.AccountId == accountId).OrderBy(x => x.CharacterId).ToArrayAsync(token)
        });
    }

    private sealed class UnexpectedDatabaseFactory : IDbContextFactory<GameDbContext>
    {
        internal InvalidOperationException Failure { get; } = new("테스트용 DB 생성 실패입니다.");
        public GameDbContext CreateDbContext() => throw Failure;
        public Task<GameDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }

    private sealed class ThrowAfterSaveChangesInterceptor : SaveChangesInterceptor
    {
        internal int Calls { get; private set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("커밋 전 실패를 재현하는 테스트 전용 예외입니다.");
        }
    }
}
