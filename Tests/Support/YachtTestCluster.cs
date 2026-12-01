using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Orleans;
using Orleans.Hosting;
using Orleans.Runtime;
using Orleans.TestingHost;

namespace OrleansGameServer.Tests.Support;

// 게임 시계만 가짜 시간으로 진행하고, 클러스터 유지보수 시계는 실제 시간을 사용한다.
public sealed class YachtTestCluster : IAsyncDisposable
{
    public TestCluster Cluster { get; }
    public FakeTimeProvider Clock { get; }

    private YachtTestCluster(TestCluster cluster)
    {
        Cluster = cluster;
        Clock = cluster.GetSiloServiceProvider(cluster.Primary.SiloAddress).GetRequiredService<FakeTimeProvider>();
    }

    public static async Task<YachtTestCluster> StartAsync()
    {
        var builder = new TestClusterBuilder(1);
        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Logging:EventLog:LogLevel:Default"] = "None" }));
        builder.AddSiloBuilderConfigurator<YachtSiloConfiguration>();
        TestCluster cluster = builder.Build();

        try
        {
            await cluster.DeployAsync();
            return new YachtTestCluster(cluster);
        }
        catch
        {
            cluster.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Cluster.StopAllSilosAsync();
        }
        finally
        {
            Cluster.Dispose();
        }
    }

    public sealed class YachtSiloConfiguration : ISiloConfigurator
    {
        public void Configure(ISiloBuilder siloBuilder)
        {
            siloBuilder.ConfigureServices(services =>
            {
                services.AddSingleton<FakeTimeProvider>();
                services.AddSingleton<YachtRoomFaultFilter>();
                services.AddSingleton<IIncomingGrainCallFilter>(provider => provider.GetRequiredService<YachtRoomFaultFilter>());
                services.AddSingleton<TimeProvider>(provider => provider.GetRequiredService<FakeTimeProvider>());
                services.AddKeyedSingleton<TimeProvider>(TimeProviderNames.Grains, (provider, _) => provider.GetRequiredService<FakeTimeProvider>());

                foreach (string key in new[] { TimeProviderNames.Messaging, TimeProviderNames.SystemTimers, TimeProviderNames.Membership,
                    TimeProviderNames.ActivationManagement, TimeProviderNames.GrainDirectory })
                    services.AddKeyedSingleton<TimeProvider>(key, TimeProvider.System);
            });
        }
    }
}
