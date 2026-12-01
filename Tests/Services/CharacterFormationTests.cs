using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

public class CharacterFormationTests
{
    [Theory]
    [InlineData(0, null, null, 0L)]
    [InlineData(-1, null, null, 0L)]
    [InlineData(1001, 0, null, 0L)]
    [InlineData(1001, -1, null, 0L)]
    [InlineData(1001, null, 0, 0L)]
    [InlineData(1001, null, -1, 0L)]
    [InlineData(1001, null, null, -1L)]
    [InlineData(1001, 1001, null, 0L)]
    [InlineData(1001, null, 1001, 0L)]
    [InlineData(1001, 1002, 1002, 0L)]
    public async Task SetFormation_RejectsMalformedSelectionBeforeDatabase(int mainId, int? sub1Id, int? sub2Id, long version)
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);

        PlayerFormationResult result = await service.SetFormationAsync(Guid.NewGuid(), mainId, sub1Id, sub2Id, version, CancellationToken.None);

        Assert.Equal(new PlayerFormationResult(ErrorCode.InvalidFormationRequest, null), result);
        Assert.Equal(0, factory.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Formation_CanceledRequestDoesNotStartDatabaseWork(bool save)
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        // 잘못된 저장 입력보다 취소를 먼저 처리해야 한다.
        if (save)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SetFormationAsync(Guid.NewGuid(), 0, null, null, -1, stop.Token));
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetFormationAsync(Guid.NewGuid(), stop.Token));

        Assert.Equal(0, factory.Calls);
    }

    [Theory]
    [InlineData(1001, null, null)]
    [InlineData(1001, 1002, null)]
    [InlineData(1001, null, 1003)]
    [InlineData(1001, 1002, 1003)]
    [InlineData(9999, null, null)]
    public async Task SetFormation_ValidShapeReachesDatabaseAndPropagatesFailure(int mainId, int? sub1Id, int? sub2Id)
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetFormationAsync(Guid.NewGuid(), mainId, sub1Id, sub2Id, long.MaxValue, CancellationToken.None));

        Assert.Same(factory.Failure, error);
        Assert.Equal(1, factory.Calls);
    }

    [Fact]
    public async Task GetFormation_DatabaseFailureIsNotReportedAsMissingFormation()
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetFormationAsync(Guid.NewGuid(), CancellationToken.None));

        Assert.Same(factory.Failure, error);
        Assert.Equal(1, factory.Calls);
    }

    [PostgresFact]
    public async Task Formation_SaveReadAndClearSupports()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        Guid? otherAccountId = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            otherAccountId = await factory.CreateAccountAsync();
            await PreparePlayerAsync(factory, accountId, timeout.Token);
            await PreparePlayerAsync(factory, otherAccountId.Value, timeout.Token);
            Assert.Equal(ErrorCode.None, (await service.SetFormationAsync(otherAccountId.Value, 1003, null, null, 0, timeout.Token)).ErrorCode);
            string otherBefore = await ReadStateAsync(factory, otherAccountId.Value, timeout.Token);
            string unsetBefore = await ReadStateAsync(factory, accountId, timeout.Token);

            Assert.Equal(new PlayerFormationResult(ErrorCode.FormationNotSet, null), await service.GetFormationAsync(accountId, timeout.Token));
            Assert.Equal(unsetBefore, await ReadStateAsync(factory, accountId, timeout.Token));
            string progressBefore = await ReadStateAsync(factory, accountId, timeout.Token, includeFormation: false);

            PlayerFormationSnapshot[] cases =
            [
                new(1001, 1002, 1003, 1, 333, 35, 6, 21, 12),
                new(1001, 1003, 1002, 2, 333, 35, 6, 21, 12),
                new(1001, null, 1003, 3, 315, 30, 6, 20, 11),
                new(1001, null, null, 4, 300, 30, 0, 20, 10),
                new(1001, 1002, null, 5, 318, 35, 0, 20, 10),
                new(1002, 1001, 1003, 6, 225, 53, 6, 10, 10)
            ];

            foreach (PlayerFormationSnapshot expected in cases)
            {
                var result = await service.SetFormationAsync(accountId, expected.MainCharacterId, expected.SubCharacter1Id, expected.SubCharacter2Id, expected.Version - 1, timeout.Token);
                Assert.Equal(new PlayerFormationResult(ErrorCode.None, expected), result);
                Assert.Equal(result, await new CharacterService(factory).GetFormationAsync(accountId, timeout.Token));
                Assert.Equal(progressBefore, await ReadStateAsync(factory, accountId, timeout.Token, includeFormation: false));
            }

            PlayerCharacterSnapshot[]? characters = await service.GetOrCreateAsync(accountId, timeout.Token);
            Assert.NotNull(characters);
            Assert.Equal(new long[] { 300, 180, 150 }, characters.Select(x => x.MaxHp));
            Assert.Equal(progressBefore, await ReadStateAsync(factory, accountId, timeout.Token, includeFormation: false));
            Assert.Equal(otherBefore, await ReadStateAsync(factory, otherAccountId.Value, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);

            if (otherAccountId is Guid otherId)
                await factory.DeleteAccountAsync(otherId);
        }
    }

    [PostgresFact]
    public async Task Formation_FailuresPreserveAllState()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        Guid missingId = Guid.NewGuid();
        Guid? otherAccountId = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            string missingBefore = await ReadStateAsync(factory, missingId, timeout.Token);
            Assert.Equal(new PlayerFormationResult(ErrorCode.NotAuthenticated, null), await service.GetFormationAsync(missingId, timeout.Token));
            Assert.Equal(new PlayerFormationResult(ErrorCode.NotAuthenticated, null), await service.SetFormationAsync(missingId, 1001, null, null, 0, timeout.Token));
            Assert.Equal(missingBefore, await ReadStateAsync(factory, missingId, timeout.Token));

            string uninitializedBefore = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(new PlayerFormationResult(ErrorCode.CharactersNotInitialized, null), await service.GetFormationAsync(accountId, timeout.Token));
            Assert.Equal(new PlayerFormationResult(ErrorCode.CharactersNotInitialized, null), await service.SetFormationAsync(accountId, 1001, null, null, 0, timeout.Token));
            Assert.Equal(uninitializedBefore, await ReadStateAsync(factory, accountId, timeout.Token));

            await PreparePlayerAsync(factory, accountId, timeout.Token);
            otherAccountId = await factory.CreateAccountAsync();
            await PreparePlayerAsync(factory, otherAccountId.Value, timeout.Token);
            string otherBefore = await ReadStateAsync(factory, otherAccountId.Value, timeout.Token);
            Assert.Equal(ErrorCode.None, (await service.SetFormationAsync(accountId, 1001, null, null, 0, timeout.Token)).ErrorCode);

            // 다른 계정에는 1002가 있지만 이 계정에는 없도록 준비한다.
            await using GameDbContext db = factory.CreateDbContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM player_characters WHERE account_id = {accountId} AND character_id = 1002", timeout.Token);
            string before = await ReadStateAsync(factory, accountId, timeout.Token);

            Assert.Equal(new PlayerFormationResult(ErrorCode.CharacterNotOwned, null), await service.SetFormationAsync(accountId, 1002, null, null, 1, timeout.Token));
            Assert.Equal(new PlayerFormationResult(ErrorCode.CharacterNotOwned, null), await service.SetFormationAsync(accountId, 1001, 1002, null, 1, timeout.Token));
            Assert.Equal(new PlayerFormationResult(ErrorCode.CharacterNotOwned, null), await service.SetFormationAsync(accountId, 1001, null, 1002, 1, timeout.Token));
            Assert.Equal(new PlayerFormationResult(ErrorCode.CharacterNotFound, null), await service.SetFormationAsync(accountId, 9999, null, null, 1, timeout.Token));
            Assert.Equal(new PlayerFormationResult(ErrorCode.CharacterNotFound, null), await service.SetFormationAsync(accountId, 1001, null, 9999, 1, timeout.Token));

            // 버전 검사가 카탈로그·보유 검사보다 먼저 수행되어야 한다.
            Assert.Equal(new PlayerFormationResult(ErrorCode.FormationVersionMismatch, null), await service.SetFormationAsync(accountId, 9999, null, null, 0, timeout.Token));
            Assert.Equal(new PlayerFormationResult(ErrorCode.FormationVersionMismatch, null), await service.SetFormationAsync(accountId, 1002, null, null, 0, timeout.Token));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
            Assert.Equal(otherBefore, await ReadStateAsync(factory, otherAccountId.Value, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
            await factory.DeleteAccountAsync(missingId);

            if (otherAccountId is Guid otherId)
                await factory.DeleteAccountAsync(otherId);
        }
    }

    [PostgresFact]
    public async Task Formation_SameSelectionPreservesVersionButStaleVersionIsRejected()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        try
        {
            await PreparePlayerAsync(factory, accountId, timeout.Token);
            PlayerFormationResult first = await service.SetFormationAsync(accountId, 1001, null, 1003, 0, timeout.Token);
            Assert.Equal(new PlayerFormationResult(ErrorCode.None, new(1001, null, 1003, 1, 315, 30, 6, 20, 11)), first);
            string firstState = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(first, await service.SetFormationAsync(accountId, 1001, null, 1003, 1, timeout.Token));
            Assert.Equal(firstState, await ReadStateAsync(factory, accountId, timeout.Token));

            PlayerFormationResult second = await service.SetFormationAsync(accountId, 1002, 1001, 1003, 1, timeout.Token);
            Assert.Equal(new PlayerFormationResult(ErrorCode.None, new(1002, 1001, 1003, 2, 225, 53, 6, 10, 10)), second);
            string secondState = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(new PlayerFormationResult(ErrorCode.FormationVersionMismatch, null), await service.SetFormationAsync(accountId, 1002, 1001, 1003, 1, timeout.Token));
            Assert.Equal(new PlayerFormationResult(ErrorCode.FormationVersionMismatch, null), await service.SetFormationAsync(accountId, 1001, null, 1003, 1, timeout.Token));
            Assert.Equal(second, await service.SetFormationAsync(accountId, 1002, 1001, 1003, 2, timeout.Token));
            Assert.Equal(secondState, await ReadStateAsync(factory, accountId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task Formation_ConcurrentWritesHaveOneWinner()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            await PreparePlayerAsync(factory, accountId, timeout.Token);
            string progressBefore = await ReadStateAsync(factory, accountId, timeout.Token, includeFormation: false);

            // 최초 저장과 기존 편성 변경을 각각 경쟁시킨다. 두 번째의 선택은 첫 번째 결과와 다르다.
            foreach (long version in new[] { 0L, 1L })
            {
                Task<PlayerFormationResult> first = version == 0
                    ? service.SetFormationAsync(accountId, 1001, null, null, version, timeout.Token)
                    : service.SetFormationAsync(accountId, 1003, null, null, version, timeout.Token);
                Task<PlayerFormationResult> second = version == 0
                    ? service.SetFormationAsync(accountId, 1002, null, null, version, timeout.Token)
                    : service.SetFormationAsync(accountId, 1001, 1002, 1003, version, timeout.Token);
                PlayerFormationResult[] results = await Task.WhenAll(first, second);

                PlayerFormationResult winner = Assert.Single(results, x => x.ErrorCode == ErrorCode.None);
                PlayerFormationResult loser = Assert.Single(results, x => x.ErrorCode == ErrorCode.FormationVersionMismatch);
                Assert.NotNull(winner.Formation);
                Assert.Equal(version + 1, winner.Formation.Version);
                Assert.Null(loser.Formation);
                Assert.Equal(winner, await service.GetFormationAsync(accountId, timeout.Token));
                Assert.Equal(progressBefore, await ReadStateAsync(factory, accountId, timeout.Token, includeFormation: false));
            }
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task Formation_VersionOverflowPreservesStateAndSameSelectionStillSucceeds()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        try
        {
            await PreparePlayerAsync(factory, accountId, timeout.Token);
            Assert.Equal(ErrorCode.None, (await service.SetFormationAsync(accountId, 1001, null, null, 0, timeout.Token)).ErrorCode);
            await using GameDbContext db = factory.CreateDbContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE player_formations SET version = {long.MaxValue} WHERE account_id = {accountId}", timeout.Token);
            string before = await ReadStateAsync(factory, accountId, timeout.Token);

            Assert.Equal(new PlayerFormationResult(ErrorCode.None, new(1001, null, null, long.MaxValue, 300, 30, 0, 20, 10)), await service.SetFormationAsync(accountId, 1001, null, null, long.MaxValue, timeout.Token));
            await Assert.ThrowsAsync<OverflowException>(() => service.SetFormationAsync(accountId, 1001, null, 1003, long.MaxValue, timeout.Token));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task Formation_SubUpgradeAndReadAreConsistent()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            await PreparePlayerAsync(factory, accountId, timeout.Token);
            await using GameDbContext db = factory.CreateDbContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE player_characters SET current_star = 4, shard_count = 80 WHERE account_id = {accountId} AND character_id = 1003;
                UPDATE player_wallets SET gold = 40 WHERE account_id = {accountId};
                """, timeout.Token);
            var before = new PlayerFormationSnapshot(1002, 1001, 1003, 1, 230, 53, 8, 10, 11);
            var after = new PlayerFormationSnapshot(1002, 1001, 1003, 1, 235, 53, 10, 10, 11);
            Assert.Equal(new PlayerFormationResult(ErrorCode.None, before), await service.SetFormationAsync(accountId, 1002, 1001, 1003, 0, timeout.Token));

            Task<CharacterUpgradeResult> upgradeTask = service.UpgradeStarAsync(accountId, 1003, 4, timeout.Token);
            Task<PlayerFormationResult> readTask = service.GetFormationAsync(accountId, timeout.Token);
            await Task.WhenAll(upgradeTask, readTask);

            Assert.Equal(ErrorCode.None, upgradeTask.Result.ErrorCode);
            Assert.Equal(ErrorCode.None, readTask.Result.ErrorCode);
            Assert.NotNull(readTask.Result.Formation);
            Assert.Contains(readTask.Result.Formation, new[] { before, after });
            string stateAfterUpgrade = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(new PlayerFormationResult(ErrorCode.None, after), await service.GetFormationAsync(accountId, timeout.Token));
            Assert.Equal(stateAfterUpgrade, await ReadStateAsync(factory, accountId, timeout.Token));
            Assert.Equal(0L, await db.PlayerWallets.Where(x => x.AccountId == accountId).Select(x => x.Gold).SingleAsync(timeout.Token));
            Assert.Equal(0L, await db.PlayerCharacters.Where(x => x.AccountId == accountId && x.CharacterId == 1003).Select(x => x.ShardCount).SingleAsync(timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task Formation_RollsBackBeforeCommit()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        foreach (bool existing in new[] { false, true })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PreparePlayerAsync(factory, accountId, timeout.Token);

                if (existing)
                    Assert.Equal(ErrorCode.None, (await service.SetFormationAsync(accountId, 1001, null, null, 0, timeout.Token)).ErrorCode);

                long version = existing ? 1 : 0;
                string before = await ReadStateAsync(factory, accountId, timeout.Token);
                var interceptor = new ThrowAfterSaveChangesInterceptor();
                var failingService = new CharacterService(new PostgresTestDatabase(interceptor));

                InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => failingService.SetFormationAsync(accountId, 1001, 1002, 1003, version, timeout.Token));
                Assert.Same(interceptor.Failure, error);
                Assert.Equal(1, interceptor.Calls);
                Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
                Assert.Equal(new PlayerFormationResult(ErrorCode.None, new(1001, 1002, 1003, version + 1, 333, 35, 6, 21, 12)), await service.SetFormationAsync(accountId, 1001, 1002, 1003, version, timeout.Token));
            }
            finally
            {
                await factory.DeleteAccountAsync(accountId);
            }
        }
    }

    [PostgresFact]
    public async Task Formation_RejectsCorruptStoredCharacters()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        foreach (int characterId in new[] { 1003, 9999 })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PreparePlayerAsync(factory, accountId, timeout.Token);
                await using GameDbContext db = factory.CreateDbContext();

                if (characterId == 1003)
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE player_characters SET current_star = 1 WHERE account_id = {accountId} AND character_id = 1003", timeout.Token);
                    string beforeSave = await ReadStateAsync(factory, accountId, timeout.Token);
                    await Assert.ThrowsAsync<InvalidDataException>(() => service.SetFormationAsync(accountId, 1001, null, 1003, 0, timeout.Token));
                    Assert.Equal(beforeSave, await ReadStateAsync(factory, accountId, timeout.Token));
                }
                else
                {
                    db.PlayerCharacters.Add(new PlayerCharacter { AccountId = accountId, CharacterId = characterId, CurrentStar = 1 });
                }

                // DB 제약은 통과하지만 카탈로그나 등급과 맞지 않는 저장 상태를 준비한다.
                db.PlayerFormations.Add(new PlayerFormation { AccountId = accountId, MainCharacterId = 1001, SubCharacter2Id = characterId, Version = 1 });
                await db.SaveChangesAsync(timeout.Token);
                string beforeRead = await ReadStateAsync(factory, accountId, timeout.Token);
                await Assert.ThrowsAsync<InvalidDataException>(() => service.GetFormationAsync(accountId, timeout.Token));
                Assert.Equal(beforeRead, await ReadStateAsync(factory, accountId, timeout.Token));
            }
            finally
            {
                await factory.DeleteAccountAsync(accountId);
            }
        }
    }

    private sealed class ThrowAfterSaveChangesInterceptor : SaveChangesInterceptor
    {
        internal int Calls { get; private set; }
        internal InvalidOperationException Failure { get; } = new("편성 저장 후 커밋 전 실패를 재현합니다.");

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw Failure;
        }
    }

    // 테스트 계정에만 진행 상태와 과거 획득 기록을 준비한다.
    private static async Task PreparePlayerAsync(PostgresTestDatabase factory, Guid accountId, CancellationToken token)
    {
        Assert.NotNull(await new CharacterService(factory).GetOrCreateAsync(accountId, token));
        Assert.NotNull(await new PlayerService(factory).GetOrCreateAsync(accountId, token));
        await using GameDbContext db = factory.CreateDbContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE player_characters SET level = 7, shard_count = 20 WHERE account_id = {accountId};
            UPDATE player_wallets SET gold = 100, elif = 70, draw_points = 300 WHERE account_id = {accountId};
            """, token);
        db.CharacterAcquisitions.Add(new CharacterAcquisition
        {
            AccountId = accountId,
            OperationId = Guid.NewGuid(),
            AcquisitionType = CharacterAcquisitionType.Draw,
            CharacterId = 1001,
            IsNew = false,
            ShardsGranted = 1,
            ElifSpent = 10,
            DrawPointsGranted = 1,
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(token);
    }

    // 비밀번호 등 인증 정보는 읽지 않고, 테스트가 만든 계정의 변경 여부만 비교한다.
    private static async Task<string> ReadStateAsync(PostgresTestDatabase factory, Guid accountId, CancellationToken token, bool includeFormation = true)
    {
        await using GameDbContext db = factory.CreateDbContext();
        return JsonSerializer.Serialize(new
        {
            Granted = await db.Accounts.Where(x => x.Id == accountId).Select(x => (bool?)x.StarterCharactersGranted).SingleOrDefaultAsync(token),
            Formation = includeFormation ? await db.PlayerFormations.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == accountId, token) : null,
            Wallet = await db.PlayerWallets.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == accountId, token),
            Characters = await db.PlayerCharacters.AsNoTracking().Where(x => x.AccountId == accountId).OrderBy(x => x.CharacterId).ToArrayAsync(token),
            Results = await db.CharacterAcquisitions.AsNoTracking().Where(x => x.AccountId == accountId).OrderBy(x => x.OperationId).ToArrayAsync(token)
        });
    }

    private sealed class UnexpectedDatabaseFactory : IDbContextFactory<GameDbContext>
    {
        internal int Calls { get; private set; }
        internal InvalidOperationException Failure { get; } = new("테스트용 DB 생성 실패입니다.");

        public GameDbContext CreateDbContext()
        {
            Calls++;
            throw Failure;
        }

        public Task<GameDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
