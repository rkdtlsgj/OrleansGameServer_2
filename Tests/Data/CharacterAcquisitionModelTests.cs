using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using OrleansGameServer.Data;
using OrleansGameServer.Tests.Support;

namespace OrleansGameServer.Tests.Data;

public class CharacterAcquisitionModelTests
{

    [Fact]
    public void Migrations_MatchCurrentModel()
    {
        // 모델과 마지막 migration snapshot만 비교한다. 실제 DB 적용 여부는 확인하지 않는다.
        var options = new DbContextOptionsBuilder<GameDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=unused;Username=unused")
            .Options;
        using var db = new GameDbContext(options);

        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Model_MapsDrawPoints()
    {
        // 모델 구성만 확인한다. DB 연결은 열지 않는다.
        var options = new DbContextOptionsBuilder<GameDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=unused;Username=unused")
            .Options;

        using var db = new GameDbContext(options);
        var wallet = db.Model.FindEntityType(typeof(PlayerWallet));
        Assert.NotNull(wallet);

        // 사용자 입력 전에도 컴파일되도록 속성을 이름으로 찾는다.
        var points = wallet.FindProperty("DrawPoints");
        Assert.NotNull(points);
        Assert.Equal(typeof(long), points.ClrType);
        Assert.False(points.IsNullable);
        Assert.Equal("draw_points", points.GetColumnName());
        Assert.Equal("bigint", points.GetColumnType());

        // C#의 기본값 0이 아니라 DB DEFAULT 0을 명시했는지 확인한다.
        var defaultValue = points.FindAnnotation(RelationalAnnotationNames.DefaultValue);
        Assert.NotNull(defaultValue);
        Assert.Equal(0L, Assert.IsType<long>(defaultValue.Value));
    }

    [Fact]
    public void Model_MapsAcquisitionHistory()
    {
        var options = new DbContextOptionsBuilder<GameDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=unused;Username=unused")
            .Options;

        using var db = new GameDbContext(options);
        // 사용자 입력 전에도 실행하여 미등록 모델을 검출한다.
        var acquisition = db.Model.FindEntityType("OrleansGameServer.Data.CharacterAcquisition");
        Assert.NotNull(acquisition);
        Assert.Equal("character_acquisitions", acquisition.GetTableName());

        var key = acquisition.FindPrimaryKey();
        Assert.NotNull(key);
        Assert.Equal(new[] { "AccountId", "OperationId" }, key.Properties.Select(x => x.Name));
        Assert.Equal("pk_character_acquisitions", key.GetName());
        Assert.All(key.Properties, property => Assert.Equal(ValueGenerated.Never, property.ValueGenerated));

        // 저장된 결과를 재사용할 수 있도록 식별자와 당시 증감량의 매핑을 확인한다.
        (string Name, Type ClrType, string Column, string StoreType)[] columns =
        [
            ("AccountId", typeof(Guid), "account_id", "uuid"),
            ("OperationId", typeof(Guid), "operation_id", "uuid"),
            ("CharacterId", typeof(int), "character_id", "integer"),
            ("IsNew", typeof(bool), "is_new", "boolean"),
            ("ShardsGranted", typeof(long), "shards_granted", "bigint"),
            ("ElifSpent", typeof(long), "elif_spent", "bigint"),
            ("DrawPointsGranted", typeof(long), "draw_points_granted", "bigint"),
            ("DrawPointsSpent", typeof(long), "draw_points_spent", "bigint"),
            ("CreatedAtUtc", typeof(DateTimeOffset), "created_at_utc", "timestamp with time zone")
        ];

        foreach (var column in columns)
        {
            var property = acquisition.FindProperty(column.Name);
            Assert.NotNull(property);
            Assert.Equal(column.ClrType, property.ClrType);
            Assert.Equal(column.Column, property.GetColumnName());
            Assert.Equal(column.StoreType, property.GetColumnType());
            Assert.False(property.IsNullable);
        }

        var type = acquisition.FindProperty("AcquisitionType");
        Assert.NotNull(type);
        Assert.True(type.ClrType.IsEnum);
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(type.ClrType));
        Assert.Equal(1, Convert.ToInt32(Enum.Parse(type.ClrType, "Draw")));
        Assert.Equal(2, Convert.ToInt32(Enum.Parse(type.ClrType, "Exchange")));
        Assert.Equal("acquisition_type", type.GetColumnName());
        Assert.Equal("integer", type.GetColumnType());
        Assert.False(type.IsNullable);

        var foreignKey = Assert.Single(acquisition.GetForeignKeys());
        Assert.Equal(typeof(Account), foreignKey.PrincipalEntityType.ClrType);
        Assert.Equal("AccountId", Assert.Single(foreignKey.Properties).Name);
        Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);
        Assert.Equal("fk_character_acquisitions_accounts", foreignKey.GetConstraintName());
    }

    [PostgresFact]
    public async Task Constraints_RejectInvalidAcquisition()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        Guid operationId = Guid.NewGuid();
        DateTimeOffset createdAt = DateTimeOffset.UtcNow;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await using GameDbContext db = factory.CreateDbContext();
            // 정상적인 신규 뽑기와 중복 교환을 먼저 저장해 지나치게 강한 CHECK도 검출한다.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO character_acquisitions
                    (account_id, operation_id, acquisition_type, character_id, is_new,
                     shards_granted, elif_spent, draw_points_granted, draw_points_spent, created_at_utc)
                VALUES
                    ({accountId}, {operationId}, 1, 1001, TRUE, 0, 10, 1, 0, {createdAt}),
                    ({accountId}, {Guid.NewGuid()}, 2, 1002, FALSE, 5, 0, 0, 100, {createdAt})
                """, timeout.Token);

            const string check = PostgresErrorCodes.CheckViolation;
            (Guid Account, Guid Operation, int Type, int Character, bool IsNew,
                long Shards, long Elif, long Granted, long Spent, string Code)[] invalidRows =
            [
                (accountId, operationId, 1, 1001, true, 0, 10, 1, 0, PostgresErrorCodes.UniqueViolation),
                (Guid.NewGuid(), Guid.NewGuid(), 1, 1001, true, 0, 10, 1, 0, PostgresErrorCodes.ForeignKeyViolation),
                (accountId, Guid.Empty, 1, 1001, true, 0, 10, 1, 0, check),
                (accountId, Guid.NewGuid(), 1, 0, true, 0, 10, 1, 0, check),
                (accountId, Guid.NewGuid(), 0, 1001, true, 0, 10, 1, 0, check),
                (accountId, Guid.NewGuid(), 3, 1001, true, 0, 10, 1, 0, check),
                (accountId, Guid.NewGuid(), 1, 1001, true, 1, 10, 1, 0, check),
                (accountId, Guid.NewGuid(), 1, 1001, false, 0, 10, 1, 0, check),
                (accountId, Guid.NewGuid(), 1, 1001, false, -1, 10, 1, 0, check),
                (accountId, Guid.NewGuid(), 1, 1001, true, 0, -1, 1, 0, check),
                (accountId, Guid.NewGuid(), 1, 1001, true, 0, 0, 1, 0, check),
                (accountId, Guid.NewGuid(), 1, 1001, true, 0, 10, 0, 0, check),
                (accountId, Guid.NewGuid(), 1, 1001, true, 0, 10, -1, 0, check),
                (accountId, Guid.NewGuid(), 1, 1001, true, 0, 10, 1, 1, check),
                (accountId, Guid.NewGuid(), 1, 1001, true, 0, 10, 1, -1, check),
                (accountId, Guid.NewGuid(), 2, 1002, false, 5, 1, 0, 100, check),
                (accountId, Guid.NewGuid(), 2, 1002, false, 5, -1, 0, 100, check),
                (accountId, Guid.NewGuid(), 2, 1002, false, 5, 0, 1, 100, check),
                (accountId, Guid.NewGuid(), 2, 1002, false, 5, 0, -1, 100, check),
                (accountId, Guid.NewGuid(), 2, 1002, false, 5, 0, 0, 0, check),
                (accountId, Guid.NewGuid(), 2, 1002, false, 5, 0, 0, -1, check)
            ];

            foreach (var row in invalidRows)
            {
                PostgresException error = await Assert.ThrowsAsync<PostgresException>(async () =>
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO character_acquisitions
                            (account_id, operation_id, acquisition_type, character_id, is_new,
                             shards_granted, elif_spent, draw_points_granted, draw_points_spent, created_at_utc)
                        VALUES ({row.Account}, {row.Operation}, {row.Type}, {row.Character}, {row.IsNew},
                            {row.Shards}, {row.Elif}, {row.Granted}, {row.Spent}, {createdAt})
                        """, timeout.Token));
                Assert.Equal(row.Code, error.SqlState);
                Assert.Equal(row.Code switch
                {
                    PostgresErrorCodes.UniqueViolation => "pk_character_acquisitions",
                    PostgresErrorCodes.ForeignKeyViolation => "fk_character_acquisitions_accounts",
                    _ => "ck_character_acquisitions_valid"
                }, error.ConstraintName);
            }

            PostgresException deleteError = await Assert.ThrowsAsync<PostgresException>(async () =>
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"DELETE FROM accounts WHERE id = {accountId}", timeout.Token));
            Assert.Equal(PostgresErrorCodes.RestrictViolation, deleteError.SqlState);
            Assert.Equal("fk_character_acquisitions_accounts", deleteError.ConstraintName);
            Assert.Equal(2, await db.CharacterAcquisitions.CountAsync(
                x => x.AccountId == accountId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }
}
