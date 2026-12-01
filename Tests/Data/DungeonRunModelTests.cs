using Microsoft.EntityFrameworkCore;
using Npgsql;
using OrleansGameServer.Data;

namespace OrleansGameServer.Tests.Data;

public class DungeonRunModelTests
{
    [Fact]
    public void Model_StoresHistoryAndAllowsOnlyOneActiveRunPerAccount()
    {
        using var connection = new NpgsqlConnection();
        using var db = new GameDbContext(new DbContextOptionsBuilder<GameDbContext>().UseNpgsql(connection).Options);
        var run = db.Model.FindEntityType(typeof(DungeonRun));
        Assert.NotNull(run);
        Assert.Equal("dungeon_runs", run.GetTableName());
        Assert.Equal(new[] { "AccountId", "RunId" }, run.FindPrimaryKey()!.Properties.Select(x => x.Name));
        var active = Assert.Single(run.GetIndexes(), index => index.GetDatabaseName() == "ux_dungeon_runs_active_account");
        Assert.True(active.IsUnique);
        Assert.Equal("AccountId", Assert.Single(active.Properties).Name);
        Assert.Equal("status=1", active.GetFilter()!.Replace(" ", "").Replace("\"", "").Trim('(', ')'));
        var account = Assert.Single(run.GetForeignKeys());
        Assert.Equal(typeof(Account), account.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Restrict, account.DeleteBehavior);

        // 모델에서 PostgreSQL용 DDL만 생성한다. DB 연결을 열지 않는다.
        string ddl = db.Database.GenerateCreateScript().Replace("\"", "");
        Assert.Contains("CREATE UNIQUE INDEX ux_dungeon_runs_active_account ON dungeon_runs (account_id) WHERE", ddl);
        Assert.Contains("star_candy_paid bigint NOT NULL", ddl);
        Assert.Contains("tickets_paid bigint NOT NULL", ddl);
        Assert.Contains("gold_on_clear bigint NOT NULL", ddl);
        Assert.Contains("elif_on_clear bigint NOT NULL", ddl);
    }
}
