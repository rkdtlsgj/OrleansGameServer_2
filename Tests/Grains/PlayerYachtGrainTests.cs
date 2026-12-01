using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Orleans;
using Orleans.Hosting;
using Orleans.TestingHost;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Grains;

public sealed class PlayerYachtGrainTests
{
    [Fact]
    public async Task BusyPlayer_RejectsOtherBattlesBeforeDatabaseWork()
    {
        using TestCluster cluster = CreateCluster();

        try
        {
            await cluster.DeployAsync();
            var connection = new YachtConnection(Guid.NewGuid(), Guid.NewGuid(), 1);
            IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(connection.AccountId);
            IYachtMatchmakingGrain matcher = cluster.GrainFactory.GetGrain<IYachtMatchmakingGrain>(0);
            YachtMatchResult waiting = await matcher.JoinAsync(connection);
            PlayerYachtResult found = await player.YachtAsync(connection.ConnectionId, 1, new(YachtAction.Get));
            Assert.Equal(waiting.TicketId, found.Match!.TicketId);
            Assert.Equal(ErrorCode.YachtAlreadyInProgress, (await player.SimulateBattleAsync(2001)).ErrorCode);
            Assert.Equal(ErrorCode.YachtAlreadyInProgress, (await player.BattleStageAsync(Guid.NewGuid(), 1)).ErrorCode);
            Assert.Equal(ErrorCode.YachtAlreadyInProgress, (await player.EnterDungeonAsync(Guid.NewGuid(), connection.ConnectionId, 1)).ErrorCode);
            Assert.Equal(ErrorCode.YachtAlreadyInProgress,
                (await player.FieldHuntAsync(connection.ConnectionId, 1, Guid.NewGuid(), 1, FieldHuntAction.Start)).ErrorCode);
            Assert.Equal(ErrorCode.InvalidStageRequest,
                (await player.FieldHuntAsync(connection.ConnectionId, 1, Guid.Empty, 1, FieldHuntAction.Stop)).ErrorCode);
            Assert.Equal(0, Factory(cluster).Calls);
            await player.YachtAsync(connection.ConnectionId, 1, new(YachtAction.Cancel, TicketId: waiting.TicketId!.Value));
            Assert.Equal(ErrorCode.InvalidBattleRequest, (await player.SimulateBattleAsync(0)).ErrorCode);
        }
        finally
        {
            await cluster.StopAllSilosAsync();
        }
    }

    [Fact]
    public async Task PendingJoin_DisconnectAndNewBindingRemainInTheSamePlayerQueue()
    {
        using TestCluster cluster = CreateCluster();

        try
        {
            await cluster.DeployAsync();
            Guid accountId = Guid.NewGuid(), oldConnection = Guid.NewGuid(), newConnection = Guid.NewGuid();
            IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(accountId);
            BlockedDatabase factory = Factory(cluster);
            Task<PlayerYachtResult> join = player.YachtAsync(oldConnection, 1, new(YachtAction.Join));
            await factory.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task<PlayerYachtResult> disconnect = player.YachtAsync(oldConnection, 1, new(YachtAction.Disconnect));
            Task<PlayerYachtResult> reconnect = player.YachtAsync(newConnection, 2, new(YachtAction.Get));
            await Task.Delay(100);
            Assert.False(disconnect.IsCompleted);
            Assert.False(reconnect.IsCompleted);
            factory.Release.TrySetResult();
            await Assert.ThrowsAsync<InvalidOperationException>(() => join);
            Assert.Equal(YachtMatchStatus.None, (await disconnect).Match!.Status);
            Assert.Equal(YachtMatchStatus.None, (await reconnect).Match!.Status);
            Assert.Equal(YachtError.StaleConnection, (await player.YachtAsync(oldConnection, 1, new(YachtAction.Join))).Match!.Error);
            Assert.Equal(1, factory.Calls);
        }
        finally
        {
            Factory(cluster).Release.TrySetResult();
            await cluster.StopAllSilosAsync();
        }
    }

    private static BlockedDatabase Factory(TestCluster cluster) =>
        cluster.GetSiloServiceProvider(cluster.Primary.SiloAddress).GetRequiredService<BlockedDatabase>();

    private static TestCluster CreateCluster()
    {
        var builder = new TestClusterBuilder(1);
        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Logging:EventLog:LogLevel:Default"] = "None" }));
        builder.AddSiloBuilderConfigurator<SiloConfiguration>();
        return builder.Build();
    }

    public sealed class SiloConfiguration : ISiloConfigurator
    {
        public void Configure(ISiloBuilder siloBuilder)
        {
            siloBuilder.ConfigureServices(services =>
            {
                services.AddSingleton<BlockedDatabase>();
                services.AddSingleton<IDbContextFactory<GameDbContext>>(provider => provider.GetRequiredService<BlockedDatabase>());
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton<PlayerService>();
                services.AddSingleton<CharacterService>();
                services.AddSingleton<BattleService>();
                services.AddSingleton<StageService>();
                services.AddSingleton<FieldHuntRewardService>();
                services.AddSingleton<DungeonService>();
            });
        }
    }

    // 실제 DbContext를 만들지 않고 준비 작업의 대기와 실패만 재현한다.
    public sealed class BlockedDatabase : IDbContextFactory<GameDbContext>
    {
        internal int Calls;
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public GameDbContext CreateDbContext() => throw new InvalidOperationException("검증용 DB 생성 금지");

        public async Task<GameDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            Started.TrySetResult();
            await Release.Task;
            throw new InvalidOperationException("검증용 준비 작업 실패");
        }
    }
}
