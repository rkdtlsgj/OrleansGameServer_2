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

public class CharacterAcquisitionDispatcherTests
{
    [Theory]
    [InlineData(Protocol.DrawCharacter, true, 0L, 10L, 1L, 0L)]
    [InlineData(Protocol.DrawCharacter, false, 20L, 10L, 1L, 0L)]
    [InlineData(Protocol.ExchangeCharacter, true, 0L, 0L, 0L, 100L)]
    [InlineData(Protocol.ExchangeCharacter, false, long.MaxValue, 0L, 0L, 100L)]
    public async Task DispatchAsync_UsesSavedAmountsAndReturnsRewardItems(
        Protocol protocol, bool isNew, long shards, long elifSpent, long pointsGranted, long pointsSpent)
    {
        var snapshot = new CharacterAcquisitionSnapshot(Guid.NewGuid(), 1003, isNew, shards, elifSpent, pointsGranted, pointsSpent);
        JsonElement response = await DispatchAsync(protocol, new(ErrorCode.None, snapshot), snapshot.OperationId);
        Assert.True(response.GetProperty("Ok").GetBoolean());
        Assert.Equal("None", response.GetProperty("ErrorCode").GetString());
        JsonElement data = response.GetProperty("Data");
        CharacterAcquisitionInfo info = Assert.IsType<CharacterAcquisitionInfo>(data.Deserialize<CharacterAcquisitionInfo>());
        Assert.Equal(snapshot.OperationId, info.OperationId);
        Assert.Equal(snapshot.CharacterId, info.CharacterId);
        Assert.Equal(isNew, info.IsNew);
        Assert.Equal(elifSpent, info.ElifSpent);
        Assert.Equal(pointsSpent, info.DrawPointsSpent);
        Assert.Equal(new RewardItem(isNew ? RewardType.Character : RewardType.CharacterShard, isNew ? 1 : shards, 1003), info.Rewards[0]);
        Assert.Equal(pointsGranted > 0 ? 2 : 1, info.Rewards.Length);

        if (pointsGranted > 0)
            Assert.Equal(new RewardItem(RewardType.DrawPoints, pointsGranted), info.Rewards[1]);

        Assert.All(info.Rewards, reward => Assert.True(reward.Amount > 0));
        Assert.False(data.TryGetProperty("ShardsGranted", out _));
        Assert.False(data.TryGetProperty("DrawPointsGranted", out _));
    }

    [Theory]
    [InlineData(Protocol.DrawCharacter, ErrorCode.NotEnoughElif)]
    [InlineData(Protocol.ExchangeCharacter, ErrorCode.NotEnoughDrawPoints)]
    public async Task DispatchAsync_FailureDoesNotContainRewards(Protocol protocol, ErrorCode errorCode)
    {
        JsonElement response = await DispatchAsync(protocol, new(errorCode, null), Guid.NewGuid());
        Assert.False(response.GetProperty("Ok").GetBoolean());
        Assert.Equal(errorCode.ToString(), response.GetProperty("ErrorCode").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("Data").ValueKind);
    }

    // 저장소와 Grain만 대체하고 인증부터 송신 패킷 생성까지 실제 코드를 실행한다.
    private static async Task<JsonElement> DispatchAsync(Protocol protocol, CharacterAcquisitionResult result, Guid operationId)
    {
        Guid accountId = Guid.NewGuid();
        Guid requestId = Guid.NewGuid();
        int grainCalls = 0;
        IDatabase database = Proxy<IDatabase>((method, args) =>
        {
            Assert.Equal(nameof(IDatabase.StringGetAsync), method.Name);
            string key = ((RedisKey)args[0]!).ToString();

            if (key == $"orleans-game:session:account:{accountId:N}")
                return Task.FromResult((RedisValue)"test-hash");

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
            Assert.Equal(protocol == Protocol.DrawCharacter ? nameof(IPlayerGrain.DrawCharacterAsync) : nameof(IPlayerGrain.ExchangeCharacterAsync), method.Name);
            Assert.Equal(operationId, args[0]);

            if (protocol == Protocol.ExchangeCharacter)
                Assert.Equal(1003, args[1]);

            grainCalls++;
            return Task.FromResult(result);
        });
        IClusterClient cluster = Proxy<IClusterClient>((method, args) =>
        {
            Assert.Equal("GetGrain", method.Name);
            Assert.Equal(accountId, args[0]);
            return player;
        });
        var accounts = new AccountService(DispatchProxy.Create<IDbContextFactory<GameDbContext>, RequestDispatcherTests.UnusedDependencyProxy>(), new PasswordHasher<Account>());
        var dispatcher = new RequestDispatcher(cluster, accounts, sessions);
        using var client = new TcpClient();
        var session = new ClientSession(client);
        typeof(SessionService).GetMethod("BindConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(sessions, [accountId, session]);

        try
        {
            OwnedRequest request = protocol == Protocol.DrawCharacter
                ? new OwnedRequest<DrawCharacterRequest>(requestId, protocol, new(operationId))
                : new OwnedRequest<ExchangeCharacterRequest>(requestId, protocol, new(operationId, 1003));
            await dispatcher.DispatchAsync(session, request, CancellationToken.None);
            var queue = (Channel<Packet>)typeof(ClientSession).GetField("_outboundPackets", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(session)!;
            Assert.True(queue.Reader.TryRead(out Packet packet));
            Assert.Equal(requestId, packet.Id);
            Assert.Equal(protocol, packet.Protocol);
            Assert.Equal(1, grainCalls);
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
        T proxy = DispatchProxy.Create<T, BattleDispatcherTests.CallbackProxy>();
        ((BattleDispatcherTests.CallbackProxy)(object)proxy).InvokeCallback = invoke;
        return proxy;
    }
}
