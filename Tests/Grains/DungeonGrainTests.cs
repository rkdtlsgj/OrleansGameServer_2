using Microsoft.Extensions.Configuration;
using Orleans;
using Orleans.TestingHost;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Grains;

public class DungeonGrainTests
{
    [Fact]
    public async Task Requests_RejectInvalidInputAcrossGrainBoundaryWithoutDatabaseWork()
    {
        var builder = new TestClusterBuilder(1);
        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Logging:EventLog:LogLevel:Default"] = "None" }));
        builder.AddSiloBuilderConfigurator<PlayerGrainTests.PlayerSiloConfiguration>();
        using TestCluster cluster = builder.Build();
        try
        {
            await cluster.DeployAsync();
            IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(Guid.NewGuid());
            var admissionError = new PlayerDungeonAdmissionResult(ErrorCode.InvalidDungeonRequest, null);
            var settlementError = new PlayerDungeonSettlementResult(ErrorCode.InvalidDungeonRequest, null);
            Guid runId = Guid.NewGuid();
            Guid connectionId = Guid.NewGuid();

            Assert.Equal(admissionError, await player.EnterDungeonAsync(Guid.Empty, connectionId, 1));
            Assert.Equal(admissionError, await player.EnterDungeonAsync(runId, Guid.Empty, 1));
            Assert.Equal(admissionError, await player.EnterDungeonAsync(runId, connectionId, 0));
            Assert.Equal(settlementError, await player.BattleDungeonAsync(Guid.Empty, connectionId));
            Assert.Equal(settlementError, await player.BattleDungeonAsync(runId, Guid.Empty));
            Assert.Equal(settlementError, await player.BattleDungeonAsync(runId, connectionId, new(0, 0, false, false, false)));
            Assert.Equal(settlementError, await player.BattleDungeonAsync(runId, connectionId, new(1, 2, false, false, false)));
            Assert.Equal(settlementError, await player.BattleDungeonAsync(runId, connectionId, new(1, 0, true, true, false)));
            Assert.Equal(new PlayerFieldHuntResult(ErrorCode.InvalidStageRequest, null),
                await player.FieldHuntAsync(connectionId, 1, runId, 1, Common.Protocol.FieldHuntAction.Start, new(0, 0, false, false, false)));
            Assert.Equal(settlementError, await player.DisconnectDungeonAsync(Guid.Empty, connectionId));
            Assert.Equal(settlementError, await player.DisconnectDungeonAsync(runId, Guid.Empty));
            Assert.Equal(settlementError, await player.ResolveDungeonAsync(Guid.Empty, connectionId, 1));
            Assert.Equal(settlementError, await player.ResolveDungeonAsync(runId, Guid.Empty, 1));
            Assert.Equal(settlementError, await player.ResolveDungeonAsync(runId, connectionId, 0));
        }
        finally
        {
            await cluster.StopAllSilosAsync();
        }
    }
}
