using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Orleans;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Networking;
using OrleansGameServer.Services;
using StackExchange.Redis;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Networking;

public class BattleDispatcherTests
{
    [Theory]
    [InlineData(BattleOutcome.Victory, 4, 330L, 0L)]
    [InlineData(BattleOutcome.Defeat, 14, 0L, 360L)]
    [InlineData(BattleOutcome.RoundLimit, 100, long.MaxValue, 2147483648L)]
    public async Task DispatchAsync_UsesAuthenticatedKeyAndReturnsAllOutcomes(BattleOutcome outcome, int rounds, long playerHp, long enemyHp)
    {
        var result = new PlayerBattleResult(ErrorCode.None, new(2003, outcome, rounds, playerHp, enemyHp));
        JsonElement response = await DispatchAsync(result);
        Assert.True(response.GetProperty("Ok").GetBoolean());
        Assert.Equal("None", response.GetProperty("ErrorCode").GetString());
        JsonElement data = response.GetProperty("Data");
        Assert.Equal(outcome.ToString(), data.GetProperty("Outcome").GetString());
        Assert.Equal(new BattleInfo(2003, outcome, rounds, playerHp, enemyHp), data.Deserialize<BattleInfo>());
    }

    [Theory]
    [InlineData(ErrorCode.InvalidBattleRequest)]
    [InlineData(ErrorCode.MonsterNotFound)]
    [InlineData(ErrorCode.FormationNotSet)]
    [InlineData(ErrorCode.CharactersNotInitialized)]
    [InlineData(ErrorCode.NotAuthenticated)]
    public async Task DispatchAsync_PreservesServiceFailure(ErrorCode errorCode)
    {
        JsonElement response = await DispatchAsync(new(errorCode, null));
        Assert.False(response.GetProperty("Ok").GetBoolean());
        Assert.Equal(errorCode.ToString(), response.GetProperty("ErrorCode").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("Data").ValueKind);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(2003, false)]
    [InlineData(2003, true)]
    public async Task DispatchAsync_RejectsUnboundOrExpiredSessionBeforeGrain(int monsterId, bool expired)
    {
        JsonElement response = await DispatchAsync(new(ErrorCode.None, null), monsterId, unbound: !expired, expired: expired);
        Assert.False(response.GetProperty("Ok").GetBoolean());
        Assert.Equal("NotAuthenticated", response.GetProperty("ErrorCode").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("Data").ValueKind);
    }

    [Fact]
    public Task DispatchAsync_RejectsMissingSuccessData() => Assert.ThrowsAsync<InvalidDataException>(() => DispatchAsync(new(ErrorCode.None, null)));

    // 외부 입출력만 대체하고 실제 세션 인증·Dispatcher·JSON 변환을 실행한다.
    private static async Task<JsonElement> DispatchAsync(PlayerBattleResult result, int monsterId = 2003, bool unbound = false, bool expired = false)
    {
        Guid accountId = Guid.NewGuid();
        Guid requestId = Guid.NewGuid();
        int grainCalls = 0;
        IDatabase database = Proxy<IDatabase>((method, args) =>
        {
            Assert.Equal(nameof(IDatabase.StringGetAsync), method.Name);
            string key = ((RedisKey)args[0]!).ToString();

            if (key == $"orleans-game:session:account:{accountId:N}")
                return Task.FromResult(expired ? RedisValue.Null : (RedisValue)"test-hash");

            Assert.Equal("orleans-game:session:token:test-hash", key);
            return Task.FromResult((RedisValue)accountId.ToString("N"));
        });
        var sessions = new SessionService(Proxy<IConnectionMultiplexer>((method, _) =>
        {
            Assert.Equal(nameof(IConnectionMultiplexer.GetDatabase), method.Name);
            return database;
        }));
        IPlayerGrain player = Proxy<IPlayerGrain>((method, args) =>
        {
            Assert.Equal(nameof(IPlayerGrain.SimulateBattleAsync), method.Name);
            Assert.Equal(monsterId, args[0]);
            grainCalls++;
            return Task.FromResult(result);
        });
        IClusterClient cluster = Proxy<IClusterClient>((method, args) =>
        {
            Assert.False(unbound || expired, "인증 실패 후 Grain을 호출했습니다.");
            Assert.Equal("GetGrain", method.Name);
            Assert.Equal(accountId, args[0]);
            Assert.NotEqual(requestId, (Guid)args[0]!);
            return player;
        });
        var accounts = new AccountService(DispatchProxy.Create<IDbContextFactory<GameDbContext>, RequestDispatcherTests.UnusedDependencyProxy>(), new PasswordHasher<Account>());
        var dispatcher = new RequestDispatcher(cluster, accounts, sessions);
        using var client = new TcpClient();
        var session = new ClientSession(client);
        typeof(SessionService).GetMethod("BindConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(sessions, [accountId, session]);

        if (unbound)
            sessions.UnbindConnection(session);

        try
        {
            await dispatcher.DispatchAsync(session, new OwnedRequest<SimulateBattleRequest>(requestId, Protocol.SimulateBattle, new(monsterId)), CancellationToken.None);
            var queue = (Channel<Packet>)typeof(ClientSession).GetField("_outboundPackets", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
            Assert.True(queue.Reader.TryRead(out Packet packet));
            Assert.Equal(requestId, packet.Id);
            Assert.Equal(Protocol.SimulateBattle, packet.Protocol);
            Assert.Equal(unbound || expired ? 0 : 1, grainCalls);
            Assert.False(queue.Reader.TryRead(out _));
            using JsonDocument json = JsonDocument.Parse(packet.Payload);
            return json.RootElement.Clone();
        }
        finally
        {
            sessions.UnbindConnection(session);
            session.Close();
        }
    }

    private static T Proxy<T>(Func<MethodInfo, object?[], object?> invoke) where T : class
    {
        T proxy = DispatchProxy.Create<T, CallbackProxy>();
        ((CallbackProxy)(object)proxy).InvokeCallback = invoke;
        return proxy;
    }

    public class CallbackProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> InvokeCallback { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => InvokeCallback(targetMethod!, args!);
    }
}
