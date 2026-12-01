using Microsoft.EntityFrameworkCore;
using Npgsql;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;

namespace OrleansGameServer.Tests.Services;

public sealed class PlayerServiceTests
{
    [PostgresFact]
    public async Task GetOrCreateAsync_CreatesOnceAndPreservesStoredBalances()
    {
        // 최초 생성이 반복 지급으로 바뀌거나 계정 필터가 빠지면 실패한다.
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        Guid secondId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var service = new PlayerService(factory);

        try
        {
            PlayerSnapshot player = Assert.IsType<PlayerSnapshot>(await service.GetOrCreateAsync(accountId, timeout.Token));
            Assert.Equal(new PlayerSnapshot(accountId, 0, 0, 20, 3, 0), player);

            // 서비스 호출을 직접 병렬 실행하여 Grain 직렬화에만 의존하지 않는 최초 생성을 검증한다.
            PlayerSnapshot?[] concurrent = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => service.GetOrCreateAsync(secondId, timeout.Token)));
            Assert.All(concurrent, result => Assert.Equal(new PlayerSnapshot(secondId, 0, 0, 20, 3, 0), result));

            await using GameDbContext db = factory.CreateDbContext();
            long count = await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM player_wallets WHERE account_id = {secondId}")
                .SingleAsync(timeout.Token);
            Assert.Equal(1L, count);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE player_wallets SET gold=37, elif=11, star_candy=9, dungeon_ticket=2, draw_points=150 WHERE account_id={accountId}", timeout.Token);
            Assert.Equal(new PlayerSnapshot(accountId, 37, 11, 9, 2, 150),
                await service.GetOrCreateAsync(accountId, timeout.Token));

            var restarted = new PlayerService(new PostgresTestDatabase());
            Assert.Equal(new PlayerSnapshot(accountId, 37, 11, 9, 2, 150), await restarted.GetOrCreateAsync(accountId, timeout.Token));
            Assert.Equal(new PlayerSnapshot(secondId, 0, 0, 20, 3, 0), await restarted.GetOrCreateAsync(secondId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
            await factory.DeleteAccountAsync(secondId);
        }
    }

    [PostgresFact]
    public async Task GetOrCreateAsync_RejectsMissingAccountsAndNegativeBalances()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        var service = new PlayerService(factory);
        try
        {
            Assert.Null(await service.GetOrCreateAsync(Guid.NewGuid(), CancellationToken.None));
            Assert.IsType<PlayerSnapshot>(await service.GetOrCreateAsync(accountId, CancellationToken.None));
            await using GameDbContext db = factory.CreateDbContext();
            PostgresException error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE player_wallets SET gold=-1 WHERE account_id={accountId}"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            PostgresException pointsError = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE player_wallets SET draw_points=-1 WHERE account_id={accountId}"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, pointsError.SqlState);
            Assert.Equal("ck_player_wallets_non_negative", pointsError.ConstraintName);
            Assert.Equal(new PlayerSnapshot(accountId, 0, 0, 20, 3, 0), await service.GetOrCreateAsync(accountId, CancellationToken.None));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }
}
