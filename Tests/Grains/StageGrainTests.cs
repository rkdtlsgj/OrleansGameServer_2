using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Orleans;
using Orleans.TestingHost;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Grains;

public class StageGrainTests
{
    [PostgresFact]
    public async Task Stages_RestartPreservesProgressAndReplaysOriginalBattleWithoutAdditionalRewards()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        Guid? fieldAccountId = null;
        Guid operationId = Guid.NewGuid();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            fieldAccountId = await factory.CreateAccountAsync();
            await using (GameDbContext setup = factory.CreateDbContext())
            {
                setup.FieldHuntProgresses.Add(new FieldHuntProgress { AccountId = fieldAccountId.Value, HighestClearedStageId = 10 });
                await setup.SaveChangesAsync(timeout.Token);
            }

            var characters = new CharacterService(factory);
            Assert.NotNull(await characters.GetOrCreateAsync(accountId, timeout.Token));
            Assert.Equal(ErrorCode.None,
                (await characters.SetFormationAsync(accountId, 1001, 1002, 1003, 0, timeout.Token)).ErrorCode);
            PlayerStageBattleResult? firstBattle = null;

            for (int run = 0; run < 2; run++)
            {
                var builder = new TestClusterBuilder(1);
                builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
                    new Dictionary<string, string?> { ["Logging:EventLog:LogLevel:Default"] = "None" }));
                builder.AddSiloBuilderConfigurator<PlayerGrainTests.PlayerSiloConfiguration>();
                using TestCluster cluster = builder.Build();
                try
                {
                    await cluster.DeployAsync();
                    IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(accountId);

                    if (run == 0)
                    {
                        PlayerStagesResult initial = await player.GetStagesAsync();
                        Assert.Equal(ErrorCode.None, initial.ErrorCode);
                        PlayerStagesSnapshot stages = Assert.IsType<PlayerStagesSnapshot>(initial.Stages);
                        Assert.Equal(0, stages.HighestClearedStageId);
                        Assert.Equal(0, stages.FieldHuntHighestClearedStageId);
                        Assert.Equal(DateTimeOffset.UnixEpoch, stages.NextBattleAtUtc);
                        Assert.Equal(new PlayerStageSnapshot[]
                        {
                            new(1, "초원길", 2001, 10, 10, true, false),
                            new(2, "숲속길", 2002, 20, 10, false, false),
                            new(3, "바위길", 2003, 30, 10, false, false)
                        }, stages.Stages);
                    }

                    // 응답을 못 받은 경우에도 같은 작업 ID로 저장 결과를 다시 요청한다.
                    PlayerStageBattleResult result = await player.BattleStageAsync(operationId, 1);

                    if (run == 0)
                        firstBattle = result;

                    Assert.Equal(firstBattle, result);
                    Assert.Equal(ErrorCode.None, result.ErrorCode);
                    PlayerStageBattleSnapshot battle = Assert.IsType<PlayerStageBattleSnapshot>(result.Battle);
                    Assert.Equal(new PlayerStageBattleSnapshot(operationId, 1, 2001, BattleOutcome.Victory,
                        4, 330, 0, true, 10, 10, 1, battle.CreatedAtUtc, battle.CreatedAtUtc.AddSeconds(3)), battle);
                    Assert.Equal(TimeSpan.Zero, battle.CreatedAtUtc.Offset);
                    Assert.Equal(result, await player.BattleStageAsync(operationId, 1));
                    Assert.Equal(new PlayerStageBattleResult(ErrorCode.StageBattleRequestConflict, null),
                        await player.BattleStageAsync(operationId, 2));

                    PlayerStagesResult progress = await player.GetStagesAsync();
                    Assert.Equal(ErrorCode.None, progress.ErrorCode);
                    PlayerStagesSnapshot current = Assert.IsType<PlayerStagesSnapshot>(progress.Stages);
                    Assert.Equal(1, current.HighestClearedStageId);
                    Assert.Equal(0, current.FieldHuntHighestClearedStageId);
                    Assert.Equal(battle.NextBattleAtUtc, current.NextBattleAtUtc);
                    Assert.Equal(new PlayerStageSnapshot[]
                    {
                        new(1, "초원길", 2001, 10, 10, true, true),
                        new(2, "숲속길", 2002, 20, 10, true, false),
                        new(3, "바위길", 2003, 30, 10, false, false)
                    }, current.Stages);

                    IPlayerGrain missing = cluster.GrainFactory.GetGrain<IPlayerGrain>(Guid.NewGuid());
                    Assert.Equal(new PlayerStagesResult(ErrorCode.NotAuthenticated, null), await missing.GetStagesAsync());
                    Assert.Equal(new PlayerStageBattleResult(ErrorCode.NotAuthenticated, null),
                        await missing.BattleStageAsync(operationId, 1));

                    IPlayerGrain fieldPlayer = cluster.GrainFactory.GetGrain<IPlayerGrain>(fieldAccountId.Value);
                    PlayerStagesResult saved = await fieldPlayer.GetStagesAsync();
                    Assert.Equal(ErrorCode.None, saved.ErrorCode);
                    PlayerStagesSnapshot field = Assert.IsType<PlayerStagesSnapshot>(saved.Stages);
                    Assert.Equal((0, 10), (field.HighestClearedStageId, field.FieldHuntHighestClearedStageId));

                    await using GameDbContext db = factory.CreateDbContext();
                    PlayerWallet wallet = await db.PlayerWallets.AsNoTracking()
                        .SingleAsync(x => x.AccountId == accountId, timeout.Token);
                    Assert.Equal((10L, 10L), (wallet.Gold, wallet.Elif));
                    Assert.Equal(1, await db.StageBattles.CountAsync(x => x.AccountId == accountId, timeout.Token));
                    Assert.False(await db.FieldHuntProgresses.AnyAsync(x => x.AccountId == accountId, timeout.Token));
                    Assert.False(await db.FieldHuntClearReceipts.AnyAsync(x => x.AccountId == accountId || x.AccountId == fieldAccountId.Value, timeout.Token));
                    Assert.False(await db.PlayerWallets.AnyAsync(x => x.AccountId == fieldAccountId.Value, timeout.Token));
                }
                finally
                {
                    await cluster.StopAllSilosAsync();
                }
            }
        }
        finally
        {
            try
            {
                if (fieldAccountId is Guid fieldId)
                    await factory.DeleteAccountAsync(fieldId);
            }
            finally
            {
                await factory.DeleteAccountAsync(accountId);
            }
        }
    }
}
