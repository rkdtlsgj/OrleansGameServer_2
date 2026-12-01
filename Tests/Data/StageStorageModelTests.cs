using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;

namespace OrleansGameServer.Tests.Data;

public class StageStorageModelTests
{
    [Fact]
    public void Model_StoresProgressPerAccountWithUtcCooldown()
    {
        using GameDbContext db = CreateModelContext();
        var progress = db.Model.FindEntityType("OrleansGameServer.Data.PlayerStageProgress");
        Assert.NotNull(progress);
        Assert.Equal("player_stage_progress", progress.GetTableName());
        var key = progress.FindPrimaryKey();
        Assert.NotNull(key);
        Assert.Equal("AccountId", Assert.Single(key.Properties).Name);
        Assert.Equal(ValueGenerated.Never, key.Properties[0].ValueGenerated);

        AssertColumn(progress, "AccountId", typeof(Guid), "account_id", "uuid");
        AssertColumn(progress, "HighestClearedStageId", typeof(int), "highest_cleared_stage_id", "integer");
        AssertColumn(progress, "NextBattleAtUtc", typeof(DateTimeOffset), "next_battle_at_utc", "timestamp with time zone");
        AssertAccountForeignKey(progress);
    }

    [Fact]
    public void Model_StoresReplayResultAndRestrictsFirstClearToOncePerAccountAndStage()
    {
        using GameDbContext db = CreateModelContext();
        var battle = db.Model.FindEntityType("OrleansGameServer.Data.StageBattle");
        Assert.NotNull(battle);
        Assert.Equal("stage_battles", battle.GetTableName());
        var key = battle.FindPrimaryKey();
        Assert.NotNull(key);
        Assert.Equal(new[] { "AccountId", "OperationId" }, key.Properties.Select(x => x.Name));
        Assert.All(key.Properties, property => Assert.Equal(ValueGenerated.Never, property.ValueGenerated));

        (string Name, Type Type, string Column, string StoreType)[] columns =
        [
            ("AccountId", typeof(Guid), "account_id", "uuid"),
            ("OperationId", typeof(Guid), "operation_id", "uuid"),
            ("StageId", typeof(int), "stage_id", "integer"),
            ("MonsterId", typeof(int), "monster_id", "integer"),
            ("Outcome", typeof(BattleOutcome), "outcome", "integer"),
            ("Rounds", typeof(int), "rounds", "integer"),
            ("PlayerHp", typeof(long), "player_hp", "bigint"),
            ("EnemyHp", typeof(long), "enemy_hp", "bigint"),
            ("IsFirstClear", typeof(bool), "is_first_clear", "boolean"),
            ("GoldGranted", typeof(long), "gold_granted", "bigint"),
            ("ElifGranted", typeof(long), "elif_granted", "bigint"),
            ("HighestClearedStageId", typeof(int), "highest_cleared_stage_id", "integer"),
            ("CreatedAtUtc", typeof(DateTimeOffset), "created_at_utc", "timestamp with time zone"),
            ("NextBattleAtUtc", typeof(DateTimeOffset), "next_battle_at_utc", "timestamp with time zone")
        ];
        foreach (var column in columns)
            AssertColumn(battle, column.Name, column.Type, column.Column, column.StoreType);

        // 서로 다른 요청 ID로 들어온 중복 최초 보상도 DB에서 차단한다.
        var firstClear = Assert.Single(battle.GetIndexes(), index => index.IsUnique &&
            index.Properties.Select(x => x.Name).SequenceEqual(new[] { "AccountId", "StageId" }));
        Assert.Equal("is_first_clear", firstClear.GetFilter());
        AssertAccountForeignKey(battle);
    }

    private static GameDbContext CreateModelContext()
    {
        // 모델 메타데이터만 읽으며 연결을 열지 않는다.
        var options = new DbContextOptionsBuilder<GameDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=unused;Username=unused")
            .Options;
        return new GameDbContext(options);
    }

    private static void AssertColumn(IEntityType entity, string name, Type type, string column, string storeType)
    {
        var property = entity.FindProperty(name);
        Assert.NotNull(property);
        Assert.Equal(type, property.ClrType);
        Assert.Equal(column, property.GetColumnName());
        Assert.Equal(storeType, property.GetColumnType());
        Assert.False(property.IsNullable);
    }

    private static void AssertAccountForeignKey(IEntityType entity)
    {
        var foreignKey = Assert.Single(entity.GetForeignKeys());
        Assert.Equal(typeof(Account), foreignKey.PrincipalEntityType.ClrType);
        Assert.Equal("AccountId", Assert.Single(foreignKey.Properties).Name);
        Assert.Equal("Id", Assert.Single(foreignKey.PrincipalKey.Properties).Name);
        Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);
    }
}
