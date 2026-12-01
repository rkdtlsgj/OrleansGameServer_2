using Microsoft.EntityFrameworkCore;
using OrleansGameServer.Data;
using Npgsql;
using OrleansGameServer.Tests.Support;

namespace OrleansGameServer.Tests.Data;

public class PlayerCharacterModelTests
{
    [Fact]
    public void Model_MapsOwnershipAndGrantFlag()
    {
        // 모델 구성에만 사용한다. 실제 연결은 열지 않는다.
        var options = new DbContextOptionsBuilder<GameDbContext>()
            .UseNpgsql(
                "Host=127.0.0.1;Port=1;Database=unused;Username=unused")
            .Options;

        using var db = new GameDbContext(options);

        // 아직 클래스가 없어도 테스트를 실행할 수 있도록 이름으로 찾는다.
        var character = db.Model.FindEntityType(
            "OrleansGameServer.Data.PlayerCharacter");

        Assert.NotNull(character);
        Assert.Equal("player_characters", character.GetTableName());

        var primaryKey = character.FindPrimaryKey();

        Assert.NotNull(primaryKey);
        Assert.Equal(
            new[] { "AccountId", "CharacterId" },
            primaryKey.Properties.Select(x => x.Name));

        var account = db.Model.FindEntityType(typeof(Account));

        Assert.NotNull(account);

        var grantProperty = account.FindProperty(
            "StarterCharactersGranted");

        Assert.NotNull(grantProperty);
        Assert.False(grantProperty.IsNullable);
        Assert.Equal(false, grantProperty.GetDefaultValue());
    }

    [PostgresFact]
    public async Task Constraints_RejectInvalidOwnership()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        try
        {
            await using GameDbContext db = factory.CreateDbContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO player_characters (account_id, character_id, level, current_star, shard_count)
                VALUES ({accountId}, 1001, 1, 1, 0)
                """, timeout.Token);

            (Guid AccountId, int CharacterId, int Level, int Star, long Shards, string Code)[] invalidRows =
            [
                (accountId, 1001, 1, 1, 0L, PostgresErrorCodes.UniqueViolation),
                (Guid.NewGuid(), 1001, 1, 1, 0L, PostgresErrorCodes.ForeignKeyViolation),
                (accountId, 0, 1, 1, 0L, PostgresErrorCodes.CheckViolation),
                (accountId, 1002, 0, 1, 0L, PostgresErrorCodes.CheckViolation),
                (accountId, 1002, 1, 0, 0L, PostgresErrorCodes.CheckViolation),
                (accountId, 1002, 1, 6, 0L, PostgresErrorCodes.CheckViolation),
                (accountId, 1002, 1, 1, -1L, PostgresErrorCodes.CheckViolation)
            ];

            foreach (var row in invalidRows)
            {
                PostgresException exception = await Assert.ThrowsAsync<PostgresException>(async () =>
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO player_characters (account_id, character_id, level, current_star, shard_count)
                        VALUES ({row.AccountId}, {row.CharacterId}, {row.Level}, {row.Star}, {row.Shards})
                        """, timeout.Token));

                Assert.Equal(row.Code, exception.SqlState);
            }

            Assert.Equal(1, await db.PlayerCharacters.CountAsync(x => x.AccountId == accountId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }
}
