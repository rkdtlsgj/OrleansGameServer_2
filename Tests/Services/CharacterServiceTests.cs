using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

public class CharacterServiceTests
{
    [Fact]
    public void Constructor_RejectsNullFactory()
    {
        Assert.Throws<ArgumentNullException>(() => new CharacterService(null!));
    }

    [Fact]
    public async Task CanceledRequest_DoesNotStartDatabaseWork()
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.GetOrCreateAsync(Guid.NewGuid(), stop.Token));
        Assert.Equal(0, factory.Calls);
    }

    [PostgresFact]
    public async Task GetOrCreate_GrantsOnceAndPreservesProgress()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        Guid? otherAccountId = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        try
        {
            otherAccountId = await factory.CreateAccountAsync();
            PlayerCharacterSnapshot[]? first = await service.GetOrCreateAsync(accountId, timeout.Token);
            AssertStarterCharacters(first);

            // Grain의 직렬화에 의존하지 않고 서비스를 직접 동시에 호출한다.
            var concurrent = await Task.WhenAll(Enumerable.Range(0, 4).Select(
                _ => service.GetOrCreateAsync(otherAccountId.Value, timeout.Token)));
            foreach (PlayerCharacterSnapshot[]? result in concurrent)
                AssertStarterCharacters(result);

            await using GameDbContext db = factory.CreateDbContext();
            Assert.True(await db.Accounts.Where(x => x.Id == accountId)
                .Select(x => x.StarterCharactersGranted).SingleAsync(timeout.Token));
            Assert.True(await db.Accounts.Where(x => x.Id == otherAccountId.Value)
                .Select(x => x.StarterCharactersGranted).SingleAsync(timeout.Token));
            Assert.Equal(3, await db.PlayerCharacters.CountAsync(
                x => x.AccountId == otherAccountId.Value, timeout.Token));

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE player_characters SET level = 7, current_star = 4, shard_count = 23
                WHERE account_id = {accountId} AND character_id = 1001
                """, timeout.Token);

            var restartedService = new CharacterService(factory);
            PlayerCharacterSnapshot[]? again = await restartedService.GetOrCreateAsync(accountId, timeout.Token);
            Assert.NotNull(again);
            Assert.Equal(3, again.Length);
            Assert.Equal(new PlayerCharacterSnapshot(1001, "임시 수호자", 7, 1, 4, 23,
                615, 61, 0, 41, 20), again[0]);
            Assert.Equal(first![1], again[1]);
            Assert.Equal(first[2], again[2]);
            AssertStarterCharacters(await restartedService.GetOrCreateAsync(otherAccountId.Value, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);

            if (otherAccountId is Guid otherId)
                await factory.DeleteAccountAsync(otherId);
        }
    }

    [PostgresFact]
    public async Task GetOrCreate_PreservesExistingRowsAndDoesNotRepairCompletedGrant()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        try
        {
            await using GameDbContext db = factory.CreateDbContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO player_characters (account_id, character_id, level, current_star, shard_count)
                VALUES ({accountId}, 1001, 7, 4, 23)
                """, timeout.Token);

            PlayerCharacterSnapshot[]? first = await service.GetOrCreateAsync(accountId, timeout.Token);
            Assert.NotNull(first);
            Assert.Equal(3, first.Length);
            Assert.Equal((7, 4, 23L), (first[0].Level, first[0].CurrentStar, first[0].ShardCount));

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM player_characters WHERE account_id = {accountId} AND character_id = 1002
                """, timeout.Token);
            PlayerCharacterSnapshot[]? afterDelete = await service.GetOrCreateAsync(accountId, timeout.Token);
            Assert.NotNull(afterDelete);
            Assert.Equal(new[] { 1001, 1003 }, afterDelete.Select(x => x.CharacterId));

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM player_characters WHERE account_id = {accountId}", timeout.Token);
            PlayerCharacterSnapshot[]? empty = await service.GetOrCreateAsync(accountId, timeout.Token);
            Assert.NotNull(empty);
            Assert.Empty(empty);
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task GetOrCreate_RejectsMissingAccountsAndCorruptOwnership()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Assert.Null(await service.GetOrCreateAsync(Guid.NewGuid(), timeout.Token));

        // DB 범위 제약은 통과하지만 마스터와 맞지 않는 두 경우다.
        foreach (int characterId in new[] { 1003, 9999 })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await using GameDbContext db = factory.CreateDbContext();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO player_characters (account_id, character_id, level, current_star, shard_count)
                    VALUES ({accountId}, {characterId}, 1, 1, 0)
                    """, timeout.Token);

                await Assert.ThrowsAsync<InvalidDataException>(
                    () => service.GetOrCreateAsync(accountId, timeout.Token));
                Assert.False(await db.Accounts.Where(x => x.Id == accountId)
                    .Select(x => x.StarterCharactersGranted).SingleAsync(timeout.Token));
                PlayerCharacter stored = await db.PlayerCharacters.SingleAsync(
                    x => x.AccountId == accountId, timeout.Token);
                Assert.Equal(characterId, stored.CharacterId);
                Assert.Equal(1, stored.CurrentStar);
            }
            finally
            {
                await factory.DeleteAccountAsync(accountId);
            }
        }
    }

    [PostgresFact]
    public async Task GetOrCreate_RollsBackWhenSaveFinishesButCommitIsNotReached()
    {
        var factory = new PostgresTestDatabase();
        var interceptor = new ThrowAfterSaveChangesInterceptor();
        var failingService = new CharacterService(new PostgresTestDatabase(interceptor));
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => failingService.GetOrCreateAsync(accountId, timeout.Token));
            Assert.Equal(1, interceptor.Calls);

            await using GameDbContext db = factory.CreateDbContext();
            Assert.False(await db.Accounts.Where(x => x.Id == accountId)
                .Select(x => x.StarterCharactersGranted).SingleAsync(timeout.Token));
            Assert.Equal(0, await db.PlayerCharacters.CountAsync(x => x.AccountId == accountId, timeout.Token));

            AssertStarterCharacters(await new CharacterService(factory).GetOrCreateAsync(accountId, timeout.Token));
            Assert.True(await db.Accounts.Where(x => x.Id == accountId)
                .Select(x => x.StarterCharactersGranted).SingleAsync(timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [Theory]
    [InlineData(0, 1, ErrorCode.InvalidCharacterRequest)]
    [InlineData(-1, 1, ErrorCode.InvalidCharacterRequest)]
    [InlineData(1001, 0, ErrorCode.InvalidCharacterRequest)]
    [InlineData(1001, 6, ErrorCode.InvalidCharacterRequest)]
    [InlineData(9999, 1, ErrorCode.CharacterNotFound)]
    public async Task UpgradeStar_RejectsInvalidInputBeforeDatabaseWork(
        int characterId, int expectedStar, ErrorCode expectedError)
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);
        CharacterUpgradeResult result = await service.UpgradeStarAsync(
            Guid.NewGuid(), characterId, expectedStar, CancellationToken.None);

        Assert.Equal(new CharacterUpgradeResult(expectedError, null, null), result);
        Assert.Equal(0, factory.Calls);
    }

    [Fact]
    public async Task UpgradeStar_CanceledRequestDoesNotStartDatabaseWork()
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.UpgradeStarAsync(Guid.NewGuid(), 1001, 1, stop.Token));
        Assert.Equal(0, factory.Calls);
    }

    [PostgresFact]
    public async Task UpgradeStar_ConsumesExactCostsOnce()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await PrepareUpgradeAsync(factory, accountId, timeout.Token);
            await using GameDbContext db = factory.CreateDbContext();
            PlayerWallet beforeWallet = await db.PlayerWallets.AsNoTracking()
                .SingleAsync(x => x.AccountId == accountId, timeout.Token);
            (int Star, long Shards, long Gold, long RemainingShards, long RemainingGold, long Hp)[] cases =
            [
                (1, 30, 30, 20, 20, 405),
                (1, 10, 10, 0, 0, 405),
                (2, 20, 20, 0, 0, 510),
                (3, 40, 30, 0, 0, 615),
                (4, 80, 40, 0, 0, 720)
            ];

            foreach (var test in cases)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE player_characters SET current_star = {test.Star}, shard_count = {test.Shards}
                    WHERE account_id = {accountId} AND character_id = 1001;
                    UPDATE player_wallets SET gold = {test.Gold} WHERE account_id = {accountId};
                    """, timeout.Token);

                CharacterUpgradeResult result = await service.UpgradeStarAsync(accountId, 1001, test.Star, timeout.Token);
                Assert.Equal(ErrorCode.None, result.ErrorCode);
                Assert.NotNull(result.Character);
                Assert.Equal(test.Star + 1, result.Character.CurrentStar);
                Assert.Equal(test.RemainingShards, result.Character.ShardCount);
                Assert.Equal(test.RemainingGold, result.Gold);
                Assert.Equal(test.Hp, result.Character.MaxHp);
                Assert.Equal(7, result.Character.Level);
                Assert.Equal(1, result.Character.BaseStar);

                // 같은 기대 성급을 다시 보내면 추가로 소비하지 않는다.
                CharacterUpgradeResult repeated = await service.UpgradeStarAsync(accountId, 1001, test.Star, timeout.Token);
                Assert.Equal(new CharacterUpgradeResult(ErrorCode.CharacterStarMismatch, null, null), repeated);
                Assert.Equal((test.Star + 1, test.RemainingShards, test.RemainingGold, 150L),
                    await ReadUpgradeStateAsync(factory, accountId, timeout.Token));
            }

            PlayerWallet afterWallet = await db.PlayerWallets.AsNoTracking()
                .SingleAsync(x => x.AccountId == accountId, timeout.Token);
            Assert.Equal((beforeWallet.Elif, beforeWallet.StarCandy, beforeWallet.DungeonTicket, beforeWallet.DrawPoints,
                beforeWallet.StarCandyRechargeBaseUtc, beforeWallet.DungeonTicketResetAtUtc),
                (afterWallet.Elif, afterWallet.StarCandy, afterWallet.DungeonTicket, afterWallet.DrawPoints,
                afterWallet.StarCandyRechargeBaseUtc, afterWallet.DungeonTicketResetAtUtc));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task UpgradeStar_RejectsWithoutChangingState()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        Guid? otherAccountId = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await PrepareUpgradeAsync(factory, accountId, timeout.Token);
            await using GameDbContext db = factory.CreateDbContext();
            (int Star, int ExpectedStar, long Shards, long Gold, ErrorCode Error)[] cases =
            [
                (2, 1, 30, 30, ErrorCode.CharacterStarMismatch),
                (5, 4, 100, 100, ErrorCode.CharacterStarMismatch),
                (5, 5, 100, 100, ErrorCode.CharacterStarMaxReached),
                (1, 1, 9, 30, ErrorCode.NotEnoughCharacterShards),
                (1, 1, 30, 9, ErrorCode.NotEnoughGold),
                (1, 1, 0, 0, ErrorCode.NotEnoughCharacterShards)
            ];
            foreach (var test in cases)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE player_characters SET current_star = {test.Star}, shard_count = {test.Shards}
                    WHERE account_id = {accountId} AND character_id = 1001;
                    UPDATE player_wallets SET gold = {test.Gold} WHERE account_id = {accountId};
                    """, timeout.Token);

                Assert.Equal(new CharacterUpgradeResult(test.Error, null, null),
                    await service.UpgradeStarAsync(accountId, 1001, test.ExpectedStar, timeout.Token));
                Assert.Equal((test.Star, test.Shards, test.Gold, 150L),
                    await ReadUpgradeStateAsync(factory, accountId, timeout.Token));
            }

            Assert.Equal(new CharacterUpgradeResult(ErrorCode.NotAuthenticated, null, null),
                await service.UpgradeStarAsync(Guid.NewGuid(), 1001, 1, timeout.Token));
            otherAccountId = await factory.CreateAccountAsync();
            Assert.Equal(new CharacterUpgradeResult(ErrorCode.CharacterNotOwned, null, null),
                await service.UpgradeStarAsync(otherAccountId.Value, 1001, 1, timeout.Token));
            Assert.False(await db.PlayerCharacters.AnyAsync(x => x.AccountId == otherAccountId.Value, timeout.Token));
            Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == otherAccountId.Value, timeout.Token));

            // 보유 행은 있지만 지갑이 없어도 지갑을 새로 만들지 않는다.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE player_characters SET current_star = 1, shard_count = 30
                WHERE account_id = {accountId} AND character_id = 1001;
                DELETE FROM player_wallets WHERE account_id = {accountId};
                """, timeout.Token);
            Assert.Equal(new CharacterUpgradeResult(ErrorCode.NotEnoughGold, null, null),
                await service.UpgradeStarAsync(accountId, 1001, 1, timeout.Token));
            Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == accountId, timeout.Token));
            PlayerCharacter unchanged = await db.PlayerCharacters.AsNoTracking()
                .SingleAsync(x => x.AccountId == accountId && x.CharacterId == 1001, timeout.Token);
            Assert.Equal((1, 30L), (unchanged.CurrentStar, unchanged.ShardCount));

            // 태생 3성보다 낮은 DB 성급은 최대 성급/재화 부족 등의 정상 오류로 숨기지 않는다.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE player_characters SET current_star = 1
                WHERE account_id = {accountId} AND character_id = 1003
                """, timeout.Token);
            await Assert.ThrowsAsync<InvalidDataException>(
                () => service.UpgradeStarAsync(accountId, 1003, 1, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);

            if (otherAccountId is Guid otherId)
                await factory.DeleteAccountAsync(otherId);
        }
    }

    [PostgresFact]
    public async Task UpgradeStar_ConcurrentDuplicatesConsumeOnce()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await PrepareUpgradeAsync(factory, accountId, timeout.Token);
            CharacterUpgradeResult[] results = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => service.UpgradeStarAsync(accountId, 1001, 1, timeout.Token)));
            Assert.Single(results, x => x.ErrorCode == ErrorCode.None);
            Assert.Equal(3, results.Count(x => x.ErrorCode == ErrorCode.CharacterStarMismatch));
            Assert.Equal((2, 20L, 20L, 150L), await ReadUpgradeStateAsync(factory, accountId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task UpgradeStar_DifferentCharactersShareGoldWithWalletRecharge()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await PrepareUpgradeAsync(factory, accountId, timeout.Token);
            // 실제 충전 UPDATE가 승급과 겹치도록 준비한다. DB의 마이크로초 정밀도 차이도 피한다.
            DateTimeOffset rechargeBase = DateTimeOffset.FromUnixTimeSeconds(
                DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddMinutes(-25);
            DateTimeOffset ticketReset = rechargeBase.AddDays(-2);
            await using GameDbContext db = factory.CreateDbContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE player_wallets SET gold = 20, star_candy = 10, dungeon_ticket = 0,
                    star_candy_recharge_base_utc = {rechargeBase},
                    dungeon_ticket_reset_at_utc = {ticketReset}
                WHERE account_id = {accountId};
                UPDATE player_characters SET shard_count = 10
                WHERE account_id = {accountId} AND character_id = 1001;
                UPDATE player_characters SET shard_count = 20
                WHERE account_id = {accountId} AND character_id = 1002;
                """, timeout.Token);

            Task<CharacterUpgradeResult> first = service.UpgradeStarAsync(accountId, 1001, 1, timeout.Token);
            Task<CharacterUpgradeResult> second = service.UpgradeStarAsync(accountId, 1002, 2, timeout.Token);
            Task<PlayerSnapshot?> recharge = new PlayerService(factory).GetOrCreateAsync(accountId, timeout.Token);
            await Task.WhenAll(first, second, recharge);
            CharacterUpgradeResult[] results = [await first, await second];
            CharacterUpgradeResult winner = Assert.Single(results, x => x.ErrorCode == ErrorCode.None);
            Assert.Single(results, x => x.ErrorCode == ErrorCode.NotEnoughGold);
            Assert.NotNull(winner.Character);
            bool firstWon = winner.Character.CharacterId == 1001;
            PlayerWallet wallet = await db.PlayerWallets.AsNoTracking()
                .SingleAsync(x => x.AccountId == accountId, timeout.Token);
            Assert.Equal(firstWon ? 10L : 0L, wallet.Gold);
            Assert.Equal(150L, wallet.DrawPoints);
            Assert.Equal(12L, wallet.StarCandy);
            Assert.Equal(3L, wallet.DungeonTicket);
            Assert.Equal(rechargeBase.AddMinutes(20), wallet.StarCandyRechargeBaseUtc);
            Assert.InRange(wallet.DungeonTicketResetAtUtc, rechargeBase.AddMinutes(25), DateTimeOffset.UtcNow);
            PlayerSnapshot recharged = Assert.IsType<PlayerSnapshot>(await recharge);
            Assert.Equal(12L, recharged.StarCandy);
            Assert.Equal(3L, recharged.DungeonTicket);
            Assert.Equal(150L, recharged.DrawPoints);
            PlayerCharacter[] stored = await db.PlayerCharacters.AsNoTracking()
                .Where(x => x.AccountId == accountId).OrderBy(x => x.CharacterId).ToArrayAsync(timeout.Token);
            Assert.Equal(firstWon ? (2, 0L) : (1, 10L), (stored[0].CurrentStar, stored[0].ShardCount));
            Assert.Equal(firstWon ? (2, 20L) : (3, 0L), (stored[1].CurrentStar, stored[1].ShardCount));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task UpgradeStar_RollsBackWhenSaveFinishesButCommitIsNotReached()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await PrepareUpgradeAsync(factory, accountId, timeout.Token);
            var interceptor = new ThrowAfterSaveChangesInterceptor();
            var failing = new CharacterService(new PostgresTestDatabase(interceptor));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => failing.UpgradeStarAsync(accountId, 1001, 1, timeout.Token));
            Assert.Equal(1, interceptor.Calls);
            Assert.Equal((1, 30L, 30L, 150L), await ReadUpgradeStateAsync(factory, accountId, timeout.Token));

            CharacterUpgradeResult retry = await new CharacterService(factory)
                .UpgradeStarAsync(accountId, 1001, 1, timeout.Token);
            Assert.Equal(ErrorCode.None, retry.ErrorCode);
            Assert.Equal((2, 20L, 20L, 150L), await ReadUpgradeStateAsync(factory, accountId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [Fact]
    public async Task Draw_RejectsEmptyIdBeforeDatabaseWork()
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);

        CharacterAcquisitionResult result = await service.DrawAsync(
            Guid.NewGuid(), Guid.Empty, CancellationToken.None);

        Assert.Equal(new CharacterAcquisitionResult(ErrorCode.InvalidDrawRequest, null), result);
        Assert.Equal(0, factory.Calls);
    }

    [Fact]
    public async Task Exchange_RejectsEmptyIdBeforeDatabaseWork()
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);

        CharacterAcquisitionResult result = await service.ExchangeAsync(
            Guid.NewGuid(), Guid.Empty, 1001, CancellationToken.None);

        Assert.Equal(new CharacterAcquisitionResult(ErrorCode.InvalidExchangeRequest, null), result);
        Assert.Equal(0, factory.Calls);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1000)]
    [InlineData(1004)]
    public async Task Exchange_RejectsUnsupportedCharacterBeforeDatabaseWork(int characterId)
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);

        CharacterAcquisitionResult result = await service.ExchangeAsync(
            Guid.NewGuid(), Guid.NewGuid(), characterId, CancellationToken.None);

        Assert.Equal(new CharacterAcquisitionResult(ErrorCode.InvalidExchangeRequest, null), result);
        Assert.Equal(0, factory.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Draw_CanceledRequestDoesNotStartDatabaseWork(bool emptyId)
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        Guid drawId = emptyId ? Guid.Empty : Guid.NewGuid();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.DrawAsync(Guid.NewGuid(), drawId, stop.Token));
        Assert.Equal(0, factory.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exchange_CanceledRequestDoesNotStartDatabaseWork(bool invalidInput)
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        Guid exchangeId = invalidInput ? Guid.Empty : Guid.NewGuid();
        int characterId = invalidInput ? 1004 : 1001;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ExchangeAsync(Guid.NewGuid(), exchangeId, characterId, stop.Token));
        Assert.Equal(0, factory.Calls);
    }

    [Theory]
    [InlineData(true, 1001)]
    [InlineData(false, 1001)]
    [InlineData(false, 1002)]
    [InlineData(false, 1003)]
    public async Task Acquisition_ValidInputDoesNotHideDatabaseFailure(bool draw, int characterId)
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new CharacterService(factory);

        // 본문 작업 ID는 v4로 제한하지 않는다. 실제 DB는 연결하지 않는다.
        await Assert.ThrowsAsync<InvalidOperationException>(() => CallAcquisitionAsync(
            service, Guid.NewGuid(), Guid.CreateVersion7(), draw, characterId, CancellationToken.None));
        Assert.Equal(1, factory.Calls);
    }

    [PostgresFact]
    public async Task Acquisition_DuplicatesSaveExactCostsAndPreserveOtherState()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (var test in new[] { (Draw: true, Id: 1001), (Draw: false, Id: 1001), (Draw: false, Id: 1002), (Draw: false, Id: 1003) })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PrepareAcquisitionAsync(factory, accountId, 10, 150, true, timeout.Token);
                Guid operationId = Guid.CreateVersion7();
                CharacterAcquisitionResult result = await CallAcquisitionAsync(
                    new CharacterService(factory), accountId, operationId, test.Draw, test.Id, timeout.Token);
                CharacterAcquisitionSnapshot success = AssertAcquisitionSuccess(
                    result, operationId, test.Draw, false, test.Id);
                await AssertSavedAcquisitionsAsync(factory, accountId, 10, 150, true, [success], timeout.Token);
            }
            finally { await factory.DeleteAccountAsync(accountId); }
        }
    }

    [PostgresFact]
    public async Task Acquisition_UnownedCharactersStartAtBaseStarWithoutShards()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (var test in new[] { (Draw: true, Id: 1001), (Draw: false, Id: 1001), (Draw: false, Id: 1002), (Draw: false, Id: 1003) })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PrepareAcquisitionAsync(factory, accountId, 10, 100, false, timeout.Token);
                Guid operationId = Guid.NewGuid();
                CharacterAcquisitionResult result = await CallAcquisitionAsync(
                    new CharacterService(factory), accountId, operationId, test.Draw, test.Id, timeout.Token);
                CharacterAcquisitionSnapshot success = AssertAcquisitionSuccess(
                    result, operationId, test.Draw, true, test.Id);
                await AssertSavedAcquisitionsAsync(factory, accountId, 10, 100, false, [success], timeout.Token);
            }
            finally { await factory.DeleteAccountAsync(accountId); }
        }
    }

    [PostgresFact]
    public async Task Acquisition_RejectedRequestsLeaveNoChangesOrSuccessRecord()
    {
        var factory = new PostgresTestDatabase();
        var service = new CharacterService(factory);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (bool draw in new[] { true, false })
        {
            Assert.Equal(new CharacterAcquisitionResult(ErrorCode.NotAuthenticated, null),
                await CallAcquisitionAsync(service, Guid.NewGuid(), Guid.NewGuid(), draw, 1001, timeout.Token));

            // 최초 지급 미완료, 지갑 없음, 잔액 경계 바로 아래를 각각 검사한다.
            foreach (int scenario in new[] { 0, 1, 2 })
            {
                Guid accountId = await factory.CreateAccountAsync();
                try
                {
                    await PrepareAcquisitionAsync(factory, accountId, 9, 99, true, timeout.Token);
                    await using GameDbContext db = factory.CreateDbContext();

                    if (scenario == 0)
                        await db.Database.ExecuteSqlInterpolatedAsync(
                            $"UPDATE accounts SET starter_characters_granted = false WHERE id = {accountId}", timeout.Token);

                    if (scenario == 1)
                        await db.Database.ExecuteSqlInterpolatedAsync(
                            $"DELETE FROM player_wallets WHERE account_id = {accountId}", timeout.Token);

                    string before = await ReadAcquisitionStateAsync(factory, accountId, timeout.Token);
                    ErrorCode expected = scenario == 0 ? ErrorCode.CharactersNotInitialized
                        : draw ? ErrorCode.NotEnoughElif : ErrorCode.NotEnoughDrawPoints;
                    Assert.Equal(new CharacterAcquisitionResult(expected, null),
                        await CallAcquisitionAsync(service, accountId, Guid.NewGuid(), draw, 1001, timeout.Token));
                    Assert.Equal(before, await ReadAcquisitionStateAsync(factory, accountId, timeout.Token));
                }
                finally { await factory.DeleteAccountAsync(accountId); }
            }
        }
    }

    [PostgresFact]
    public async Task Acquisition_FailedIdCanSucceedAfterFunding()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (bool draw in new[] { true, false })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PrepareAcquisitionAsync(factory, accountId, 9, 99, true, timeout.Token);
                var service = new CharacterService(factory);
                Guid operationId = Guid.NewGuid();
                Assert.Equal(new CharacterAcquisitionResult(draw ? ErrorCode.NotEnoughElif : ErrorCode.NotEnoughDrawPoints, null),
                    await CallAcquisitionAsync(service, accountId, operationId, draw, 1002, timeout.Token));
                await using GameDbContext db = factory.CreateDbContext();
                Assert.False(await db.CharacterAcquisitions.AnyAsync(x => x.AccountId == accountId, timeout.Token));
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE player_wallets SET elif = 10, draw_points = 100 WHERE account_id = {accountId}", timeout.Token);

                CharacterAcquisitionResult result = await CallAcquisitionAsync(
                    service, accountId, operationId, draw, 1002, timeout.Token);
                CharacterAcquisitionSnapshot success = AssertAcquisitionSuccess(result, operationId, draw, false, 1002);
                Assert.Equal(result, await CallAcquisitionAsync(
                    service, accountId, operationId, draw, 1002, timeout.Token));
                await AssertSavedAcquisitionsAsync(factory, accountId, 10, 100, true, [success], timeout.Token);
            }
            finally { await factory.DeleteAccountAsync(accountId); }
        }
    }

    [PostgresFact]
    public async Task Acquisition_ConcurrentSameIdConsumesAndRecordsOnce()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (bool draw in new[] { true, false })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PrepareAcquisitionAsync(factory, accountId, 10, 150, true, timeout.Token);
                var service = new CharacterService(factory);
                Guid operationId = Guid.NewGuid();
                CharacterAcquisitionResult[] results = await Task.WhenAll(Enumerable.Range(0, 4).Select(
                    _ => CallAcquisitionAsync(service, accountId, operationId, draw, 1003, timeout.Token)));
                CharacterAcquisitionSnapshot success = AssertAcquisitionSuccess(results[0], operationId, draw, false, 1003);
                Assert.All(results, result => Assert.Equal(results[0], result));
                Assert.Equal(results[0], await CallAcquisitionAsync(
                    new CharacterService(factory), accountId, operationId, draw, 1003, timeout.Token));
                await AssertSavedAcquisitionsAsync(factory, accountId, 10, 150, true, [success], timeout.Token);
            }
            finally { await factory.DeleteAccountAsync(accountId); }
        }
    }

    [PostgresFact]
    public async Task Acquisition_ConflictingKindOrExchangeTargetLeavesHistoryUnchanged()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (bool draw in new[] { true, false })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PrepareAcquisitionAsync(factory, accountId, 10, 150, true, timeout.Token);
                var service = new CharacterService(factory);
                Guid operationId = Guid.NewGuid();
                CharacterAcquisitionResult first = await CallAcquisitionAsync(
                    service, accountId, operationId, draw, 1001, timeout.Token);
                AssertAcquisitionSuccess(first, operationId, draw, false, 1001);
                string before = await ReadAcquisitionStateAsync(factory, accountId, timeout.Token);

                Assert.Equal(new CharacterAcquisitionResult(ErrorCode.AcquisitionRequestConflict, null),
                    await CallAcquisitionAsync(service, accountId, operationId, !draw, 1001, timeout.Token));

                if (!draw)
                    Assert.Equal(new CharacterAcquisitionResult(ErrorCode.AcquisitionRequestConflict, null),
                        await service.ExchangeAsync(accountId, operationId, 1002, timeout.Token));

                Assert.Equal(before, await ReadAcquisitionStateAsync(factory, accountId, timeout.Token));
            }
            finally { await factory.DeleteAccountAsync(accountId); }
        }
    }

    [PostgresFact]
    public async Task Acquisition_ReplayUsesStoredAmountsBeforeCurrentEligibility()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (bool draw in new[] { true, false })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PrepareAcquisitionAsync(factory, accountId, 0, 0, true, timeout.Token);
                Guid operationId = Guid.NewGuid();
                // 과거 비용표의 성공 기록을 직접 준비한다. 현재 규칙으로 재계산하면 실패해야 한다.
                var historical = new CharacterAcquisition
                {
                    AccountId = accountId, OperationId = operationId,
                    AcquisitionType = draw ? CharacterAcquisitionType.Draw : CharacterAcquisitionType.Exchange,
                    CharacterId = 1003, IsNew = false, ShardsGranted = 41,
                    ElifSpent = draw ? 17 : 0, DrawPointsGranted = draw ? 3 : 0,
                    DrawPointsSpent = draw ? 0 : 80, CreatedAtUtc = DateTimeOffset.UtcNow
                };
                await using GameDbContext db = factory.CreateDbContext();
                db.CharacterAcquisitions.Add(historical);
                await db.SaveChangesAsync(timeout.Token);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE accounts SET starter_characters_granted = false WHERE id = {accountId};
                    DELETE FROM player_wallets WHERE account_id = {accountId};
                    DELETE FROM player_characters WHERE account_id = {accountId};
                    """, timeout.Token);
                string before = await ReadAcquisitionStateAsync(factory, accountId, timeout.Token);
                var expected = new CharacterAcquisitionResult(ErrorCode.None,
                    new(operationId, 1003, false, 41L, draw ? 17L : 0L, draw ? 3L : 0L, draw ? 0L : 80L));

                Assert.Equal(expected, await CallAcquisitionAsync(
                    new CharacterService(factory), accountId, operationId, draw, 1003, timeout.Token));
                Assert.Equal(before, await ReadAcquisitionStateAsync(factory, accountId, timeout.Token));
            }
            finally { await factory.DeleteAccountAsync(accountId); }
        }
    }

    [PostgresFact]
    public async Task Acquisition_SameIdInDifferentAccountsIsIndependent()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Guid firstId = await factory.CreateAccountAsync();
        Guid? secondId = null;
        try
        {
            secondId = await factory.CreateAccountAsync();
            await PrepareAcquisitionAsync(factory, firstId, 10, 150, true, timeout.Token);
            await PrepareAcquisitionAsync(factory, secondId.Value, 10, 150, true, timeout.Token);
            Guid operationId = Guid.NewGuid();
            var service = new CharacterService(factory);
            CharacterAcquisitionSnapshot first = AssertAcquisitionSuccess(
                await service.DrawAsync(firstId, operationId, timeout.Token), operationId, true, false, 1001);
            CharacterAcquisitionSnapshot second = AssertAcquisitionSuccess(
                await service.ExchangeAsync(secondId.Value, operationId, 1002, timeout.Token), operationId, false, false, 1002);
            await AssertSavedAcquisitionsAsync(factory, firstId, 10, 150, true, [first], timeout.Token);
            await AssertSavedAcquisitionsAsync(factory, secondId.Value, 10, 150, true, [second], timeout.Token);
        }
        finally
        {
            await factory.DeleteAccountAsync(firstId);

            if (secondId is Guid id)
                await factory.DeleteAccountAsync(id);
        }
    }

    [PostgresFact]
    public async Task Acquisition_DifferentIdsCannotOverspendSharedBalance()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (bool draw in new[] { true, false })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PrepareAcquisitionAsync(factory, accountId, 10, 100, true, timeout.Token);
                var service = new CharacterService(factory);
                Guid[] ids = [Guid.NewGuid(), Guid.NewGuid()];
                CharacterAcquisitionResult[] results = await Task.WhenAll(ids.Select(
                    id => CallAcquisitionAsync(service, accountId, id, draw, 1002, timeout.Token)));
                CharacterAcquisitionResult winner = Assert.Single(results, x => x.ErrorCode == ErrorCode.None);
                CharacterAcquisitionResult loser = Assert.Single(results,
                    x => x.ErrorCode == (draw ? ErrorCode.NotEnoughElif : ErrorCode.NotEnoughDrawPoints));
                Assert.Null(loser.Acquisition);
                int winnerIndex = Array.IndexOf(results, winner);
                CharacterAcquisitionSnapshot success = AssertAcquisitionSuccess(winner, ids[winnerIndex], draw, false, 1002);
                await AssertSavedAcquisitionsAsync(factory, accountId, 10, 100, true, [success], timeout.Token);
            }
            finally { await factory.DeleteAccountAsync(accountId); }
        }
    }

    [PostgresFact]
    public async Task Acquisition_DrawAndExchangeAt99PointsHaveSerializableOutcome()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await PrepareAcquisitionAsync(factory, accountId, 10, 99, true, timeout.Token);
            var service = new CharacterService(factory);
            Guid drawId = Guid.NewGuid(), exchangeId = Guid.NewGuid();
            Task<CharacterAcquisitionResult> draw = service.DrawAsync(accountId, drawId, timeout.Token);
            Task<CharacterAcquisitionResult> exchange = service.ExchangeAsync(accountId, exchangeId, 1003, timeout.Token);
            await Task.WhenAll(draw, exchange);
            CharacterAcquisitionSnapshot drawn = AssertAcquisitionSuccess(await draw, drawId, true, false, 1001);
            var successes = new List<CharacterAcquisitionSnapshot> { drawn };
            CharacterAcquisitionResult exchanged = await exchange;

            if (exchanged.ErrorCode == ErrorCode.None)
                successes.Add(AssertAcquisitionSuccess(exchanged, exchangeId, false, false, 1003));
            else
                Assert.Equal(new CharacterAcquisitionResult(ErrorCode.NotEnoughDrawPoints, null), exchanged);

            await AssertSavedAcquisitionsAsync(factory, accountId, 10, 99, true, successes.ToArray(), timeout.Token);
        }
        finally { await factory.DeleteAccountAsync(accountId); }
    }

    [PostgresFact]
    public async Task Acquisition_SaveBeforeCommitFailureRollsBackEveryChange()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (bool draw in new[] { true, false })
        foreach (bool owned in new[] { true, false })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PrepareAcquisitionAsync(factory, accountId, 10, 150, owned, timeout.Token);
                string before = await ReadAcquisitionStateAsync(factory, accountId, timeout.Token);
                Guid operationId = Guid.NewGuid();
                var interceptor = new ThrowAfterSaveChangesInterceptor();
                var failing = new CharacterService(new PostgresTestDatabase(interceptor));
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => CallAcquisitionAsync(failing, accountId, operationId, draw, 1002, timeout.Token));
                Assert.Equal(1, interceptor.Calls);
                Assert.Equal(before, await ReadAcquisitionStateAsync(factory, accountId, timeout.Token));

                CharacterAcquisitionResult retry = await CallAcquisitionAsync(
                    new CharacterService(factory), accountId, operationId, draw, 1002, timeout.Token);
                CharacterAcquisitionSnapshot success = AssertAcquisitionSuccess(retry, operationId, draw, !owned, 1002);
                await AssertSavedAcquisitionsAsync(factory, accountId, 10, 150, owned, [success], timeout.Token);
            }
            finally { await factory.DeleteAccountAsync(accountId); }
        }
    }

    [PostgresFact]
    public async Task Acquisition_OverflowLeavesWalletOwnershipAndHistoryUnchanged()
    {
        var factory = new PostgresTestDatabase();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        // 조각 오버플로는 모든 대상에 최대값을 넣어 무작위 당첨과 무관하게 재현한다.
        foreach (var test in new[] { (Draw: true, Points: true), (Draw: true, Points: false), (Draw: false, Points: false) })
        {
            Guid accountId = await factory.CreateAccountAsync();
            try
            {
                await PrepareAcquisitionAsync(factory, accountId, 10, 150, true, timeout.Token);
                await using GameDbContext db = factory.CreateDbContext();

                if (test.Points)
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE player_wallets SET draw_points = {long.MaxValue} WHERE account_id = {accountId}", timeout.Token);
                else
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE player_characters SET shard_count = {long.MaxValue} WHERE account_id = {accountId}", timeout.Token);

                string before = await ReadAcquisitionStateAsync(factory, accountId, timeout.Token);
                await Assert.ThrowsAsync<OverflowException>(() => CallAcquisitionAsync(
                    new CharacterService(factory), accountId, Guid.NewGuid(), test.Draw, 1003, timeout.Token));
                Assert.Equal(before, await ReadAcquisitionStateAsync(factory, accountId, timeout.Token));
            }
            finally { await factory.DeleteAccountAsync(accountId); }
        }
    }

    [PostgresFact]
    public async Task Acquisition_CorruptOwnershipIsNotChargedOrHiddenAsBusinessFailure()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await PrepareAcquisitionAsync(factory, accountId, 10, 150, true, timeout.Token);
            await using GameDbContext db = factory.CreateDbContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE player_characters SET current_star = 1
                WHERE account_id = {accountId} AND character_id = 1003
                """, timeout.Token);
            string before = await ReadAcquisitionStateAsync(factory, accountId, timeout.Token);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                new CharacterService(factory).ExchangeAsync(accountId, Guid.NewGuid(), 1003, timeout.Token));
            Assert.Equal(before, await ReadAcquisitionStateAsync(factory, accountId, timeout.Token));
        }
        finally { await factory.DeleteAccountAsync(accountId); }
    }

    [PostgresFact]
    public async Task Acquisition_ReplayAfterUpgradeAndExchangeReturnsOriginalResult()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await PrepareAcquisitionAsync(factory, accountId, 10, 150, true, timeout.Token);
            await using GameDbContext db = factory.CreateDbContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE player_characters SET current_star = character_id - 1000, shard_count = 100
                WHERE account_id = {accountId}
                """, timeout.Token);
            var service = new CharacterService(factory);
            Guid operationId = Guid.NewGuid();
            CharacterAcquisitionResult first = await service.DrawAsync(accountId, operationId, timeout.Token);
            CharacterAcquisitionSnapshot drawn = AssertAcquisitionSuccess(first, operationId, true, false, 1001);
            Assert.Equal(ErrorCode.None, (await service.UpgradeStarAsync(
                accountId, drawn.CharacterId, drawn.CharacterId - 1000, timeout.Token)).ErrorCode);
            Assert.Equal(ErrorCode.None, (await service.ExchangeAsync(
                accountId, Guid.NewGuid(), drawn.CharacterId, timeout.Token)).ErrorCode);

            string before = await ReadAcquisitionStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(first, await new CharacterService(factory).DrawAsync(accountId, operationId, timeout.Token));
            Assert.Equal(before, await ReadAcquisitionStateAsync(factory, accountId, timeout.Token));
        }
        finally { await factory.DeleteAccountAsync(accountId); }
    }

    [PostgresFact]
    public async Task Acquisition_ConcurrentRechargeAndUpgradeDoNotOverwriteBalances()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await PrepareAcquisitionAsync(factory, accountId, 10, 150, true, timeout.Token);
            DateTimeOffset rechargeBase = DateTimeOffset.FromUnixTimeSeconds(
                DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddMinutes(-25);
            DateTimeOffset ticketReset = rechargeBase.AddDays(-2);
            await using GameDbContext db = factory.CreateDbContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE player_wallets SET dungeon_ticket = 0,
                    star_candy_recharge_base_utc = {rechargeBase}, dungeon_ticket_reset_at_utc = {ticketReset}
                WHERE account_id = {accountId};
                UPDATE player_characters SET current_star = 1
                WHERE account_id = {accountId} AND character_id = 1001;
                """, timeout.Token);
            var service = new CharacterService(factory);
            Guid drawId = Guid.NewGuid(), exchangeId = Guid.NewGuid();
            Task<CharacterAcquisitionResult> draw = service.DrawAsync(accountId, drawId, timeout.Token);
            Task<CharacterAcquisitionResult> exchange = service.ExchangeAsync(accountId, exchangeId, 1002, timeout.Token);
            Task<CharacterUpgradeResult> upgrade = service.UpgradeStarAsync(accountId, 1001, 1, timeout.Token);
            Task<PlayerSnapshot?> recharge = new PlayerService(factory).GetOrCreateAsync(accountId, timeout.Token);
            await Task.WhenAll(draw, exchange, upgrade, recharge);
            CharacterAcquisitionSnapshot drawn = AssertAcquisitionSuccess(await draw, drawId, true, false, 1001);
            AssertAcquisitionSuccess(await exchange, exchangeId, false, false, 1002);
            Assert.Equal(ErrorCode.None, (await upgrade).ErrorCode);
            Assert.NotNull(await recharge);

            PlayerWallet wallet = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == accountId, timeout.Token);
            Assert.Equal((113L, 0L, 51L, 15L, 3L),
                (wallet.Gold, wallet.Elif, wallet.DrawPoints, wallet.StarCandy, wallet.DungeonTicket));
            Assert.Equal(rechargeBase.AddMinutes(20), wallet.StarCandyRechargeBaseUtc);
            Assert.InRange(wallet.DungeonTicketResetAtUtc, rechargeBase.AddMinutes(25), DateTimeOffset.UtcNow);
            PlayerCharacter[] characters = await db.PlayerCharacters.AsNoTracking()
                .Where(x => x.AccountId == accountId).OrderBy(x => x.CharacterId).ToArrayAsync(timeout.Token);
            Assert.Equal(new[] { 1001, 1002, 1003 }, characters.Select(x => x.CharacterId));
            foreach (PlayerCharacter character in characters)
            {
                Assert.Equal(7, character.Level);
                Assert.Equal(character.CharacterId == 1001 ? 2 : 5, character.CurrentStar);
                long beforeDraw = character.CharacterId switch { 1001 => 20L, 1002 => 35L, _ => 30L };
                Assert.Equal(beforeDraw + (drawn.CharacterId == character.CharacterId ? drawn.ShardsGranted : 0L),
                    character.ShardCount);
            }
            Assert.Equal(2, await db.CharacterAcquisitions.CountAsync(x => x.AccountId == accountId, timeout.Token));
        }
        finally { await factory.DeleteAccountAsync(accountId); }
    }

    private static Task<CharacterAcquisitionResult> CallAcquisitionAsync(
        CharacterService service, Guid accountId, Guid operationId,
        bool draw, int characterId, CancellationToken token)
    {
        return draw ? service.DrawAsync(accountId, operationId, token)
            : service.ExchangeAsync(accountId, operationId, characterId, token);
    }

    // 테스트가 만든 계정에만 재화와 보유 상태를 준비한다.
    private static async Task PrepareAcquisitionAsync(
        PostgresTestDatabase factory, Guid accountId, long elif, long points,
        bool owned, CancellationToken token)
    {
        await new CharacterService(factory).GetOrCreateAsync(accountId, token);
        await new PlayerService(factory).GetOrCreateAsync(accountId, token);
        await using GameDbContext db = factory.CreateDbContext();
        DateTimeOffset baseline = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE player_wallets SET gold = 123, elif = {elif}, draw_points = {points},
                star_candy = 13, dungeon_ticket = 2,
                star_candy_recharge_base_utc = {baseline}, dungeon_ticket_reset_at_utc = {baseline}
            WHERE account_id = {accountId};
            UPDATE player_characters SET level = 7, current_star = 5, shard_count = 30
            WHERE account_id = {accountId};
            """, token);

        if (!owned)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM player_characters WHERE account_id = {accountId}", token);
    }

    private static CharacterAcquisitionSnapshot AssertAcquisitionSuccess(
        CharacterAcquisitionResult result, Guid operationId, bool draw, bool isNew, int selectedId)
    {
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        CharacterAcquisitionSnapshot acquisition = Assert.IsType<CharacterAcquisitionSnapshot>(result.Acquisition);
        Assert.Equal(operationId, acquisition.OperationId);
        Assert.Contains(acquisition.CharacterId, new[] { 1001, 1002, 1003 });

        if (!draw)
            Assert.Equal(selectedId, acquisition.CharacterId);

        Assert.Equal(isNew, acquisition.IsNew);
        long expectedShards = isNew ? 0L : acquisition.CharacterId switch
        {
            1001 => 1L, 1002 => 5L, 1003 => 20L,
            _ => throw new InvalidOperationException("예상하지 않은 캐릭터입니다.")
        };
        Assert.Equal(expectedShards, acquisition.ShardsGranted);
        Assert.Equal(draw ? 10L : 0L, acquisition.ElifSpent);
        Assert.Equal(draw ? 1L : 0L, acquisition.DrawPointsGranted);
        Assert.Equal(draw ? 0L : 100L, acquisition.DrawPointsSpent);
        return acquisition;
    }

    private static async Task AssertSavedAcquisitionsAsync(
        PostgresTestDatabase factory, Guid accountId, long initialElif, long initialPoints,
        bool owned, CharacterAcquisitionSnapshot[] successes, CancellationToken token)
    {
        // 이미 독립적인 수치로 검증한 성공 결과만 합산한다. 재생 응답은 중복해서 넣지 않는다.
        await using GameDbContext db = factory.CreateDbContext();
        PlayerWallet wallet = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == accountId, token);
        Assert.Equal(initialElif - successes.Sum(x => x.ElifSpent), wallet.Elif);
        Assert.Equal(initialPoints + successes.Sum(x => x.DrawPointsGranted - x.DrawPointsSpent), wallet.DrawPoints);
        Assert.Equal((123L, 13L, 2L), (wallet.Gold, wallet.StarCandy, wallet.DungeonTicket));
        DateTimeOffset baseline = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(baseline, wallet.StarCandyRechargeBaseUtc);
        Assert.Equal(baseline, wallet.DungeonTicketResetAtUtc);
        Assert.True(await db.Accounts.Where(x => x.Id == accountId).Select(x => x.StarterCharactersGranted).SingleAsync(token));

        PlayerCharacter[] characters = await db.PlayerCharacters.AsNoTracking()
            .Where(x => x.AccountId == accountId).OrderBy(x => x.CharacterId).ToArrayAsync(token);
        int[] expectedIds = owned ? [1001, 1002, 1003]
            : successes.Select(x => x.CharacterId).Distinct().Order().ToArray();
        Assert.Equal(expectedIds, characters.Select(x => x.CharacterId));
        foreach (PlayerCharacter character in characters)
        {
            Assert.Equal(owned ? 7 : 1, character.Level);
            Assert.Equal(owned ? 5 : character.CharacterId - 1000, character.CurrentStar);
            Assert.Equal((owned ? 30L : 0L) + successes
                .Where(x => x.CharacterId == character.CharacterId).Sum(x => x.ShardsGranted), character.ShardCount);
        }

        CharacterAcquisition[] records = await db.CharacterAcquisitions.AsNoTracking()
            .Where(x => x.AccountId == accountId).ToArrayAsync(token);
        Assert.Equal(successes.Length, records.Length);
        foreach (CharacterAcquisitionSnapshot success in successes)
        {
            CharacterAcquisition record = Assert.Single(records, x => x.OperationId == success.OperationId);
            Assert.Equal(success.ElifSpent == 10 ? CharacterAcquisitionType.Draw : CharacterAcquisitionType.Exchange,
                record.AcquisitionType);
            Assert.Equal(success.CharacterId, record.CharacterId);
            Assert.Equal(success.IsNew, record.IsNew);
            Assert.Equal(success.ShardsGranted, record.ShardsGranted);
            Assert.Equal(success.ElifSpent, record.ElifSpent);
            Assert.Equal(success.DrawPointsGranted, record.DrawPointsGranted);
            Assert.Equal(success.DrawPointsSpent, record.DrawPointsSpent);
            Assert.NotEqual(default, record.CreatedAtUtc);
            Assert.Equal(TimeSpan.Zero, record.CreatedAtUtc.Offset);
        }
    }

    // 실패·재생 전후 전체 저장 값을 비교한다. 문자열은 소스가 아닌 실제 DB 조회 결과다.
    private static async Task<string> ReadAcquisitionStateAsync(
        PostgresTestDatabase factory, Guid accountId, CancellationToken token)
    {
        await using GameDbContext db = factory.CreateDbContext();
        return JsonSerializer.Serialize(new
        {
            Granted = await db.Accounts.Where(x => x.Id == accountId)
                .Select(x => x.StarterCharactersGranted).SingleAsync(token),
            Wallet = await db.PlayerWallets.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == accountId, token),
            Characters = await db.PlayerCharacters.AsNoTracking().Where(x => x.AccountId == accountId)
                .OrderBy(x => x.CharacterId).ToArrayAsync(token),
            Results = await db.CharacterAcquisitions.AsNoTracking().Where(x => x.AccountId == accountId)
                .OrderBy(x => x.OperationId).ToArrayAsync(token)
        });
    }

    // 전용 DB에서 테스트가 만든 계정에만 검증용 잔액을 준비한다.
    private static async Task PrepareUpgradeAsync(PostgresTestDatabase factory, Guid accountId, CancellationToken token)
    {
        await new CharacterService(factory).GetOrCreateAsync(accountId, token);
        await new PlayerService(factory).GetOrCreateAsync(accountId, token);
        await using GameDbContext db = factory.CreateDbContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE player_characters SET level = 7, current_star = 1, shard_count = 30
            WHERE account_id = {accountId} AND character_id = 1001;
            UPDATE player_wallets SET gold = 30, draw_points = 150 WHERE account_id = {accountId};
            """, token);
    }

    private static async Task<(int Star, long Shards, long Gold, long DrawPoints)> ReadUpgradeStateAsync(
        PostgresTestDatabase factory, Guid accountId, CancellationToken token)
    {
        await using GameDbContext db = factory.CreateDbContext();
        PlayerCharacter character = await db.PlayerCharacters.SingleAsync(
            x => x.AccountId == accountId && x.CharacterId == 1001, token);
        PlayerWallet wallet = await db.PlayerWallets.AsNoTracking()
            .SingleAsync(x => x.AccountId == accountId, token);
        return (character.CurrentStar, character.ShardCount, wallet.Gold, wallet.DrawPoints);
    }

    private static void AssertStarterCharacters(PlayerCharacterSnapshot[]? actual)
    {
        Assert.NotNull(actual);
        // 성장 계산 코드를 기대값에 재사용하지 않는다.
        PlayerCharacterSnapshot[] expected =
        [
            new(1001, "임시 수호자", 1, 1, 1, 0, 300, 30, 0, 20, 10),
            new(1002, "임시 사수", 1, 2, 2, 0, 180, 50, 0, 8, 8),
            new(1003, "임시 마법사", 1, 3, 3, 0, 150, 0, 60, 5, 15)
        ];
        Assert.Equal(expected, actual);
    }

    private sealed class UnexpectedDatabaseFactory : IDbContextFactory<GameDbContext>
    {
        internal int Calls { get; private set; }

        public GameDbContext CreateDbContext()
        {
            Calls++;
            throw new InvalidOperationException("취소된 요청이 DB 작업을 시작했습니다.");
        }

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
