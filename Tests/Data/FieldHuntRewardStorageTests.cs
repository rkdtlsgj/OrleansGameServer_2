using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using OrleansGameServer.Data;

namespace OrleansGameServer.Tests.Data;

public class FieldHuntRewardStorageTests
{
    [Fact]
    public void Model_KeysProgressByAccountAndLimitsFirstClearPerStage()
    {
        var options = new DbContextOptionsBuilder<GameDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=unused;Username=unused").Options;
        using var db = new GameDbContext(options);
        var progress = db.Model.FindEntityType(typeof(FieldHuntProgress));
        var receipt = db.Model.FindEntityType(typeof(FieldHuntClearReceipt));
        Assert.NotNull(progress);
        Assert.NotNull(receipt);
        Assert.Equal("field_hunt_progress", progress.GetTableName());
        Assert.Equal("field_hunt_clear_receipts", receipt.GetTableName());
        Assert.Equal("AccountId", Assert.Single(progress.FindPrimaryKey()!.Properties).Name);
        Assert.Equal(new[] { "AccountId", "HuntId", "AttemptNumber" }, receipt.FindPrimaryKey()!.Properties.Select(x => x.Name));

        var firstClear = Assert.Single(receipt.GetIndexes(), index => index.IsUnique &&
            index.Properties.Select(p => p.Name).SequenceEqual(new[] { "AccountId", "StageId" }));
        Assert.Equal("is_first_clear", firstClear.GetFilter());

        foreach (IEntityType entity in new[] { progress, receipt })
        {
            var owner = Assert.Single(entity.GetForeignKeys());
            Assert.Equal(typeof(Account), owner.PrincipalEntityType.ClrType);
            Assert.Equal("AccountId", Assert.Single(owner.Properties).Name);
            Assert.Equal(DeleteBehavior.Restrict, owner.DeleteBehavior);
        }
    }
}
