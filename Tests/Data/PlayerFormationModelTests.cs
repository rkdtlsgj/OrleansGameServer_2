using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using OrleansGameServer.Data;
using OrleansGameServer.Tests.Support;

namespace OrleansGameServer.Tests.Data;

public class PlayerFormationModelTests
{
    [Fact]
    public void Model_MapsFormationSlotsAndOwnership()
    {
        // 모델 구성만 확인한다. 실제 DB 연결은 열지 않는다.
        var options = new DbContextOptionsBuilder<GameDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=unused;Username=unused")
            .Options;
        using var db = new GameDbContext(options);

        // 서버 코드를 입력하기 전에도 컴파일되도록 이름으로 찾는다.
        var formation = db.Model.FindEntityType("OrleansGameServer.Data.PlayerFormation");
        Assert.NotNull(formation);
        Assert.Equal("player_formations", formation.GetTableName());

        var key = formation.FindPrimaryKey();
        Assert.NotNull(key);
        var accountId = Assert.Single(key.Properties);
        Assert.Equal("AccountId", accountId.Name);
        Assert.Equal(ValueGenerated.Never, accountId.ValueGenerated);
        Assert.Equal("pk_player_formations", key.GetName());

        (string Name, Type ClrType, string Column, string StoreType, bool Nullable)[] columns =
        [
            ("AccountId", typeof(Guid), "account_id", "uuid", false),
            ("MainCharacterId", typeof(int), "main_character_id", "integer", false),
            ("SubCharacter1Id", typeof(int?), "sub_character_1_id", "integer", true),
            ("SubCharacter2Id", typeof(int?), "sub_character_2_id", "integer", true),
            ("Version", typeof(long), "version", "bigint", false)
        ];

        // 최종 능력치를 중복 저장하거나 잘못된 외래 키용 열이 생기지 않아야 한다.
        Assert.Equal(5, formation.GetProperties().Count());
        foreach (var column in columns)
        {
            var property = formation.FindProperty(column.Name);
            Assert.NotNull(property);
            Assert.Equal(column.ClrType, property.ClrType);
            Assert.Equal(column.Column, property.GetColumnName());
            Assert.Equal(column.StoreType, property.GetColumnType());
            Assert.Equal(column.Nullable, property.IsNullable);
        }

        var foreignKeys = formation.GetForeignKeys().ToArray();
        Assert.Equal(4, foreignKeys.Length);

        var accountKey = Assert.Single(foreignKeys,
            foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(Account));
        Assert.Equal("AccountId", Assert.Single(accountKey.Properties).Name);
        Assert.Equal("Id", Assert.Single(accountKey.PrincipalKey.Properties).Name);
        Assert.Equal(DeleteBehavior.Restrict, accountKey.DeleteBehavior);
        Assert.Equal("fk_player_formations_accounts", accountKey.GetConstraintName());

        (string Property, string Constraint, bool Required)[] slots =
        [
            ("MainCharacterId", "fk_player_formations_main_characters", true),
            ("SubCharacter1Id", "fk_player_formations_sub1_characters", false),
            ("SubCharacter2Id", "fk_player_formations_sub2_characters", false)
        ];

        foreach (var slot in slots)
        {
            var foreignKey = Assert.Single(foreignKeys,
                candidate => candidate.Properties.Any(property => property.Name == slot.Property));
            Assert.Equal(typeof(PlayerCharacter), foreignKey.PrincipalEntityType.ClrType);
            Assert.Equal(new[] { "AccountId", slot.Property },
                foreignKey.Properties.Select(property => property.Name));
            Assert.Equal(new[] { "AccountId", "CharacterId" },
                foreignKey.PrincipalKey.Properties.Select(property => property.Name));
            Assert.Equal(slot.Required, foreignKey.IsRequired);
            Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);
            Assert.Equal(slot.Constraint, foreignKey.GetConstraintName());
        }
    }

    [PostgresFact]
    public async Task Constraints_RejectInvalidFormationAndCrossAccountOwnership()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        Guid otherId = Guid.Empty;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            otherId = await factory.CreateAccountAsync();
            await using GameDbContext db = factory.CreateDbContext();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO player_characters
                    (account_id, character_id, level, current_star, shard_count)
                VALUES ({accountId}, 1001, 1, 1, 0), ({accountId}, 1002, 1, 2, 0),
                    ({accountId}, 1003, 1, 3, 0), ({otherId}, 9999, 1, 1, 0)
                """, timeout.Token);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO player_formations
                    (account_id, main_character_id, sub_character_1_id, sub_character_2_id, version)
                VALUES ({accountId}, 1001, NULL, NULL, 1)
                """, timeout.Token);

            // 빈 서브, 서브2 단독, 서브1 단독, 두 명 모두 허용해야 한다.
            (int? Sub1, int? Sub2)[] validSupports =
                [(null, null), (null, 1003), (1002, null), (1002, 1003)];
            foreach (var slots in validSupports)
            {
                Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE player_formations
                    SET sub_character_1_id = {slots.Sub1}, sub_character_2_id = {slots.Sub2}
                    WHERE account_id = {accountId}
                    """, timeout.Token));
                var saved = await db.PlayerFormations.AsNoTracking()
                    .SingleAsync(x => x.AccountId == accountId, timeout.Token);
                Assert.Equal((slots.Sub1, slots.Sub2), (saved.SubCharacter1Id, saved.SubCharacter2Id));
            }

            PostgresException duplicate = await Assert.ThrowsAsync<PostgresException>(async () =>
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO player_formations (account_id, main_character_id, version)
                    VALUES ({accountId}, 1001, 1)
                    """, timeout.Token));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
            Assert.Equal("pk_player_formations", duplicate.ConstraintName);

            PostgresException missingAccount = await Assert.ThrowsAsync<PostgresException>(async () =>
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO player_formations (account_id, main_character_id, version)
                    VALUES ({Guid.NewGuid()}, 1001, 1)
                    """, timeout.Token));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missingAccount.SqlState);

            const string check = "ck_player_formations_valid";
            const string mainKey = "fk_player_formations_main_characters";
            const string sub1Key = "fk_player_formations_sub1_characters";
            const string sub2Key = "fk_player_formations_sub2_characters";
            (int Main, int? Sub1, int? Sub2, long Version, string Constraint)[] invalidSelections =
            [
                (0, 1002, 1003, 1, check), (-1, 1002, 1003, 1, check),
                (1001, 0, 1003, 1, check), (1001, -1, 1003, 1, check),
                (1001, 1002, 0, 1, check), (1001, 1002, -1, 1, check),
                (1001, 1002, 1003, 0, check), (1001, 1002, 1003, -1, check),
                (1001, 1001, 1003, 1, check), (1001, 1002, 1001, 1, check),
                (1001, 1002, 1002, 1, check),
                (9998, 1002, 1003, 1, mainKey),
                (1001, 9998, 1003, 1, sub1Key),
                (1001, 1002, 9998, 1, sub2Key),
                // 다른 계정에 보유 행이 있어도 이 계정의 슬롯에는 넣을 수 없다.
                (9999, 1002, 1003, 1, mainKey),
                (1001, 9999, 1003, 1, sub1Key),
                (1001, 1002, 9999, 1, sub2Key)
            ];

            foreach (var selection in invalidSelections)
            {
                PostgresException error = await Assert.ThrowsAsync<PostgresException>(async () =>
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE player_formations
                        SET main_character_id = {selection.Main},
                            sub_character_1_id = {selection.Sub1},
                            sub_character_2_id = {selection.Sub2}, version = {selection.Version}
                        WHERE account_id = {accountId}
                        """, timeout.Token));
                Assert.Equal(selection.Constraint == check
                    ? PostgresErrorCodes.CheckViolation : PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
                Assert.Equal(selection.Constraint, error.ConstraintName);

                var saved = await db.PlayerFormations.AsNoTracking()
                    .SingleAsync(x => x.AccountId == accountId, timeout.Token);
                Assert.Equal((1001, (int?)1002, (int?)1003, 1L),
                    (saved.MainCharacterId, saved.SubCharacter1Id, saved.SubCharacter2Id, saved.Version));
            }

            // 편성 중인 캐릭터는 ON DELETE RESTRICT 규칙으로 삭제가 거부되어야 한다.
            PostgresException deleteError = await Assert.ThrowsAsync<PostgresException>(async () =>
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM player_characters WHERE account_id = {accountId} AND character_id = 1001
                    """, timeout.Token));
            Assert.Equal(PostgresErrorCodes.RestrictViolation, deleteError.SqlState);
            Assert.Equal(mainKey, deleteError.ConstraintName);
            Assert.Equal(3, await db.PlayerCharacters.CountAsync(x => x.AccountId == accountId, timeout.Token));
            Assert.Equal(1, await db.PlayerFormations.CountAsync(x => x.AccountId == accountId, timeout.Token));
        }
        finally
        {
            try { await factory.DeleteAccountAsync(accountId); }
            finally
            {
                if (otherId != Guid.Empty)
                    await factory.DeleteAccountAsync(otherId);
            }
        }
    }

    [PostgresFact]
    public async Task Cleanup_RemovesFormationBeforeOwnedCharacters()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        Guid otherId = Guid.Empty;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            otherId = await factory.CreateAccountAsync();
            await using GameDbContext db = factory.CreateDbContext();
            foreach (Guid id in new[] { accountId, otherId })
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO player_characters
                        (account_id, character_id, level, current_star, shard_count)
                    VALUES ({id}, 1001, 1, 1, 0), ({id}, 1002, 1, 2, 0), ({id}, 1003, 1, 3, 0)
                    """, timeout.Token);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO player_formations
                        (account_id, main_character_id, sub_character_1_id, sub_character_2_id, version)
                    VALUES ({id}, 1001, 1002, 1003, 1)
                    """, timeout.Token);
            }

            await factory.DeleteAccountAsync(accountId);

            Assert.False(await db.PlayerFormations.AnyAsync(x => x.AccountId == accountId, timeout.Token));
            Assert.False(await db.PlayerCharacters.AnyAsync(x => x.AccountId == accountId, timeout.Token));
            Assert.False(await db.Accounts.AnyAsync(x => x.Id == accountId, timeout.Token));
            // 삭제 조건이 빠져 다른 테스트 계정까지 지우는 것도 검출한다.
            Assert.True(await db.Accounts.AnyAsync(x => x.Id == otherId, timeout.Token));
            Assert.Equal(3, await db.PlayerCharacters.CountAsync(x => x.AccountId == otherId, timeout.Token));
            var other = await db.PlayerFormations.AsNoTracking()
                .SingleAsync(x => x.AccountId == otherId, timeout.Token);
            Assert.Equal((1001, (int?)1002, (int?)1003, 1L),
                (other.MainCharacterId, other.SubCharacter1Id, other.SubCharacter2Id, other.Version));
        }
        finally
        {
            // 정리 함수가 실패하더라도 이번 테스트가 만든 편성은 직접 정리한다.
            foreach (Guid id in new[] { accountId, otherId }.Where(id => id != Guid.Empty))
            {
                await using GameDbContext db = factory.CreateDbContext();
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"DELETE FROM player_formations WHERE account_id = {id}");
                await factory.DeleteAccountAsync(id);
            }
        }
    }
}
