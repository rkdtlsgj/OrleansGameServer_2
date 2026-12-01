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

public class StageDispatcherTests
{
    private static readonly DateTimeOffset CreatedAt = new(2026, 11, 3, 1, 2, 3, TimeSpan.Zero);

    [Fact]
    public async Task GetStages_UsesAuthenticatedAccountAndPreservesAllMetadata()
    {
        using var context = new DispatchContext();
        context.StagesResult = new(ErrorCode.None, new(1, CreatedAt.AddSeconds(3),
        [
            new(1, "초원길", 2001, long.MaxValue, 2147483648L, true, true),
            new(2, "숲속길", 2002, 20, 10, true, false),
            new(3, "바위길", 2003, 30, 10, false, false)
        ]) { FieldHuntHighestClearedStageId = 10 });

        JsonElement response = await context.DispatchAsync(Protocol.GetStages);
        Assert.True(response.GetProperty("Ok").GetBoolean());
        Assert.Equal("None", response.GetProperty("ErrorCode").GetString());
        JsonElement data = response.GetProperty("Data");
        Assert.Equal(10, data.GetProperty("FieldHuntHighestClearedStageId").GetInt32());
        StagesInfo actual = Assert.IsType<StagesInfo>(data.Deserialize<StagesInfo>());
        Assert.Equal(1, actual.HighestClearedStageId);
        Assert.Equal(CreatedAt.AddSeconds(3), actual.NextBattleAtUtc);
        Assert.Equal(new StageInfo[]
        {
            new(1, "초원길", 2001, long.MaxValue, 2147483648L, true, true),
            new(2, "숲속길", 2002, 20, 10, true, false),
            new(3, "바위길", 2003, 30, 10, false, false)
        }, actual.Stages);
        Assert.Equal(1, context.GrainCalls);
    }

    [Theory]
    [InlineData(BattleOutcome.Victory, true, long.MaxValue, 2147483648L)]
    [InlineData(BattleOutcome.Victory, false, 20L, 0L)]
    [InlineData(BattleOutcome.Victory, true, 0L, 10L)]
    [InlineData(BattleOutcome.Defeat, false, 0L, 0L)]
    [InlineData(BattleOutcome.RoundLimit, false, 0L, 0L)]
    public async Task BattleStage_UsesAuthenticatedAccountAndPreservesResult(BattleOutcome outcome, bool firstClear, long gold, long elif)
    {
        using var context = new DispatchContext();
        context.BattleTask = Task.FromResult(new PlayerStageBattleResult(ErrorCode.None,
            new(context.OperationId, 2, 2002, outcome, 17, long.MaxValue, 2147483648L,
                firstClear, gold, elif, 2, CreatedAt, CreatedAt.AddSeconds(3))));

        JsonElement response = await context.DispatchAsync(Protocol.BattleStage);
        Assert.True(response.GetProperty("Ok").GetBoolean());
        Assert.Equal("None", response.GetProperty("ErrorCode").GetString());
        JsonElement data = response.GetProperty("Data");
        Assert.Equal(outcome.ToString(), data.GetProperty("Outcome").GetString());
        StageBattleInfo actual = Assert.IsType<StageBattleInfo>(data.Deserialize<StageBattleInfo>());
        var rewards = new List<RewardItem>();

        if (gold > 0)
            rewards.Add(new(RewardType.Gold, gold));

        if (elif > 0)
            rewards.Add(new(RewardType.Elif, elif));

        Assert.Equal(rewards, actual.Rewards);
        Assert.Equal(new StageBattleInfo(context.OperationId, 2, 2002, outcome, 17,
            long.MaxValue, 2147483648L, firstClear, actual.Rewards, 2, CreatedAt, CreatedAt.AddSeconds(3)), actual);
        Assert.False(data.TryGetProperty("GoldGranted", out _));
        Assert.False(data.TryGetProperty("ElifGranted", out _));
        Assert.Equal(1, context.GrainCalls);
    }

    [Theory]
    [InlineData(ErrorCode.InvalidStageRequest)]
    [InlineData(ErrorCode.StageNotFound)]
    [InlineData(ErrorCode.StageLocked)]
    [InlineData(ErrorCode.StageBattleCooldown)]
    [InlineData(ErrorCode.StageBattleRequestConflict)]
    [InlineData(ErrorCode.FormationNotSet)]
    [InlineData(ErrorCode.CharactersNotInitialized)]
    [InlineData(ErrorCode.NotAuthenticated)]
    public async Task BattleStage_PreservesBusinessErrorsAndOmitsData(ErrorCode errorCode)
    {
        using var context = new DispatchContext();
        context.BattleTask = Task.FromResult(new PlayerStageBattleResult(errorCode, null));
        AssertFailure(await context.DispatchAsync(Protocol.BattleStage), errorCode);
        Assert.Equal(1, context.GrainCalls);
    }

    [Fact]
    public async Task GetStages_PreservesMissingAccountError()
    {
        using var context = new DispatchContext();
        context.StagesResult = new(ErrorCode.NotAuthenticated, null);
        AssertFailure(await context.DispatchAsync(Protocol.GetStages), ErrorCode.NotAuthenticated);
        Assert.Equal(1, context.GrainCalls);
    }

    [Theory]
    [InlineData(Protocol.GetStages, false)]
    [InlineData(Protocol.GetStages, true)]
    [InlineData(Protocol.BattleStage, false)]
    [InlineData(Protocol.BattleStage, true)]
    [InlineData(Protocol.FieldHunt, false)]
    [InlineData(Protocol.FieldHunt, true)]
    public async Task Dispatch_RejectsUnboundOrExpiredSessionBeforeGrain(Protocol protocol, bool expired)
    {
        using var context = new DispatchContext(unbound: !expired, expired: expired);
        AssertFailure(await context.DispatchAsync(protocol), ErrorCode.NotAuthenticated);
        Assert.Equal(0, context.GrainCalls);
    }

    [Theory]
    [InlineData(Protocol.GetStages)]
    [InlineData(Protocol.BattleStage)]
    [InlineData(Protocol.FieldHunt)]
    public async Task Dispatch_RejectsMissingSuccessData(Protocol protocol)
    {
        using var context = new DispatchContext();
        await Assert.ThrowsAsync<InvalidDataException>(() => context.DispatchAsync(protocol));
        Assert.False(context.HasResponse);
    }

    [Fact]
    public async Task BattleStage_CancelledWaitLeavesGrainTaskAvailableForSameOperationRetry()
    {
        using var context = new DispatchContext();
        var pending = new TaskCompletionSource<PlayerStageBattleResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.BattleTask = pending.Task;
        using var cancellation = new CancellationTokenSource();

        Task<JsonElement> dispatch = context.DispatchAsync(Protocol.BattleStage, cancellation.Token);
        Assert.Equal(1, context.GrainCalls);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatch);
        Assert.False(pending.Task.IsCompleted);
        Assert.False(context.HasResponse);

        var battle = new PlayerStageBattleSnapshot(context.OperationId, 2, 2002,
            BattleOutcome.Victory, 4, 300, 0, true, 20, 10, 2, CreatedAt, CreatedAt.AddSeconds(3));
        pending.SetResult(new(ErrorCode.None, battle));
        JsonElement response = await context.DispatchAsync(Protocol.BattleStage);
        Assert.Equal(context.OperationId, response.GetProperty("Data").GetProperty("OperationId").GetGuid());
        Assert.Equal(2, context.GrainCalls);
    }

    private static void AssertFailure(JsonElement response, ErrorCode errorCode)
    {
        Assert.False(response.GetProperty("Ok").GetBoolean());
        Assert.Equal(errorCode.ToString(), response.GetProperty("ErrorCode").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("Data").ValueKind);
    }

    [Fact]
    public async Task FieldHunt_UsesAuthenticatedAccountAndServerConnectionAndPreservesDefeat()
    {
        using var context = new DispatchContext();
        context.FieldHuntResult = new(ErrorCode.None, new(context.OperationId, 2, 1, "초원길", FieldHuntStatus.Defeated,
            0, 300, 2000, 10, false, null, null, 0)
            { MonsterAttackSequence = 5, LastAttackerSlot = 3, LastMonsterHit = new(4, 3, 30), LastMonsterHits = [new(3, 1, 15), new(4, 3, 30)] });
        JsonElement response = await context.DispatchAsync(Protocol.FieldHunt);
        Assert.True(response.GetProperty("Ok").GetBoolean());
        var snapshot = Assert.IsType<FieldHuntInfo>(response.GetProperty("Data").Deserialize<FieldHuntInfo>());
        Assert.Empty(snapshot.AliveMonsters);
        Assert.Empty(snapshot.Platforms);
        Assert.Empty(snapshot.RecentMonsterHits);
        Assert.Equal(new HuntMonsterHitInfo[] { new(3, 1, 15), new(4, 3, 30) }, snapshot.LastMonsterHits);
        Assert.Equal(new FieldHuntInfo(context.OperationId, 2, 1, "초원길", FieldHuntStatus.Defeated, 0, 300, 2000, 10, false, null, null, 0)
            { AliveMonsters = snapshot.AliveMonsters, Platforms = snapshot.Platforms, MonsterAttackSequence = 5, LastAttackerSlot = 3,
                LastMonsterHit = new(4, 3, 30), LastMonsterHits = snapshot.LastMonsterHits, RecentMonsterHits = snapshot.RecentMonsterHits }, snapshot);

        context.FieldHuntResult = new(ErrorCode.StageBattleRequestConflict, null);
        AssertFailure(await context.DispatchAsync(Protocol.FieldHunt), ErrorCode.StageBattleRequestConflict);
    }

    [Theory]
    [InlineData(true, 10)]
    [InlineData(false, 0)]
    public async Task FieldHunt_PreservesRewardsFromTheSettledAttempt(bool first, long elif)
    {
        using var context = new DispatchContext();
        context.FieldHuntResult = new(ErrorCode.None, new PlayerFieldHuntSnapshot(context.OperationId, 2, 10, "1-10", FieldHuntStatus.Active,
            300, 300, 0, 2, false, 19, 2002, 160)
        {
            AliveMonsters = [new(19, 2002, 9000) { HeightMm = 3600, Hp = 2147483648L, MaxHp = long.MaxValue }, new(20, 2002, 3000) { HeightMm = 1800 }],
            PlayerHeightMm = 2400, IsAirborne = true, AutoHunt = false,
            MonsterAttackSequence = 2147483648L, LastAttackerSlot = 20,
            LastMonsterHit = new(2147483648L, 19, long.MaxValue),
            LastMonsterHits = [new(2147483647L, 18, 30), new(2147483648L, 19, long.MaxValue)],
            Platforms = [new(1, 0, 16000, 0), new(2, 2000, 14000, 1800), new(3, 4000, 12000, 3600)],
            HighestClearedStageId = 10, LastClear = new(context.OperationId, 1, 10, first, 100, elif)
        });
        JsonElement response = await context.DispatchAsync(Protocol.FieldHunt);
        var state = Assert.IsType<FieldHuntInfo>(response.GetProperty("Data").Deserialize<FieldHuntInfo>());
        Assert.Equal(19, state.TargetSlot);
        Assert.Equal(new HuntMonsterInfo[] { new(19, 2002, 9000) { HeightMm = 3600, Hp = 2147483648L, MaxHp = long.MaxValue }, new(20, 2002, 3000) { HeightMm = 1800 } }, state.AliveMonsters);
        Assert.Equal(new HuntMonsterHitInfo(2147483648L, 19, long.MaxValue), state.LastMonsterHit);
        Assert.Equal(new HuntMonsterHitInfo[] { new(2147483647L, 18, 30), new(2147483648L, 19, long.MaxValue) }, state.LastMonsterHits);
        Assert.Equal(state.LastMonsterHits[^1], state.LastMonsterHit);
        Assert.Equal(2400, state.PlayerHeightMm);
        Assert.True(state.IsAirborne);
        Assert.False(state.AutoHunt);
        Assert.Equal((2147483648L, (int?)20), (state.MonsterAttackSequence, state.LastAttackerSlot));
        Assert.Equal(new HuntPlatformInfo[] { new(1, 0, 16000, 0), new(2, 2000, 14000, 1800), new(3, 4000, 12000, 3600) }, state.Platforms);
        var receipt = Assert.IsType<FieldHuntClearInfo>(state.LastClear);
        Assert.Equal(10, state.HighestClearedStageId);
        Assert.Equal(context.OperationId, receipt.HuntId);
        Assert.Equal(1, receipt.AttemptNumber);
        Assert.Equal(first, receipt.IsFirstClear);
        Assert.Equal(first ? [new RewardItem(RewardType.Gold, 100), new RewardItem(RewardType.Elif, 10)] :
            new[] { new RewardItem(RewardType.Gold, 100) }, receipt.Rewards);
    }

    // 외부 입출력만 대체하고 실제 세션 인증·Dispatcher·JSON 변환을 실행한다.
    private sealed class DispatchContext : IDisposable
    {
        private readonly TcpClient _client = new();
        private readonly ClientSession _session;
        private readonly SessionService _sessions;
        private readonly RequestDispatcher _dispatcher;
        private readonly Channel<Packet> _queue;

        internal Guid OperationId { get; } = Guid.NewGuid();
        internal int GrainCalls { get; private set; }
        internal PlayerStagesResult StagesResult { get; set; } = new(ErrorCode.None, null);
        internal PlayerFieldHuntResult FieldHuntResult { get; set; } = new(ErrorCode.None, null);
        internal Task<PlayerStageBattleResult> BattleTask { get; set; }
            = Task.FromResult(new PlayerStageBattleResult(ErrorCode.None, null));
        internal bool HasResponse => _queue.Reader.TryPeek(out _);

        internal DispatchContext(bool unbound = false, bool expired = false)
        {
            _session = new ClientSession(_client);
            Guid accountId = Guid.NewGuid();
            IDatabase database = Proxy<IDatabase>((method, args) =>
            {
                Assert.False(unbound, "연결되지 않은 세션이 Redis를 조회했습니다.");
                Assert.Equal(nameof(IDatabase.StringGetAsync), method.Name);
                string key = ((RedisKey)args[0]!).ToString();

                if (key == $"orleans-game:session:account:{accountId:N}")
                    return Task.FromResult(expired ? RedisValue.Null : (RedisValue)"test-hash");

                Assert.Equal("orleans-game:session:token:test-hash", key);
                return Task.FromResult((RedisValue)accountId.ToString("N"));
            });
            _sessions = new SessionService(Proxy<IConnectionMultiplexer>((method, _) =>
            {
                Assert.Equal(nameof(IConnectionMultiplexer.GetDatabase), method.Name);
                return database;
            }));
            IPlayerGrain player = Proxy<IPlayerGrain>((method, args) =>
            {
                GrainCalls++;

                if (method.Name == nameof(IPlayerGrain.FieldHuntAsync))
                {
                    Assert.Equal(_session.ConnectionId, args[0]);
                    Assert.True(_session.BindingVersion > 0);
                    Assert.Equal(_session.BindingVersion, args[1]);
                    Assert.Equal(OperationId, args[2]);
                    Assert.Equal(2, args[3]);
                    Assert.Equal(FieldHuntAction.Poll, args[4]);
                    Assert.Equal(new PlayerHuntControl(7, -1, true, false, false), args[5]);
                    return Task.FromResult(FieldHuntResult);
                }

                if (method.Name == nameof(IPlayerGrain.GetStagesAsync))
                {
                    Assert.Empty(args);
                    return Task.FromResult(StagesResult);
                }

                Assert.Equal(nameof(IPlayerGrain.BattleStageAsync), method.Name);
                Assert.Equal(OperationId, args[0]);
                Assert.Equal(2, args[1]);
                return BattleTask;
            });
            IClusterClient cluster = Proxy<IClusterClient>((method, args) =>
            {
                Assert.False(unbound || expired, "인증 실패 후 Grain을 호출했습니다.");
                Assert.Equal("GetGrain", method.Name);
                Assert.Equal(accountId, args[0]);
                Assert.NotEqual(OperationId, (Guid)args[0]!);
                return player;
            });
            var accounts = new AccountService(
                DispatchProxy.Create<IDbContextFactory<GameDbContext>, RequestDispatcherTests.UnusedDependencyProxy>(),
                new PasswordHasher<Account>());
            _dispatcher = new RequestDispatcher(cluster, accounts, _sessions);
            _queue = (Channel<Packet>)typeof(ClientSession).GetField("_outboundPackets", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_session)!;
            typeof(SessionService).GetMethod("BindConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_sessions, [accountId, _session]);

            if (unbound)
                _sessions.UnbindConnection(_session);
        }

        internal async Task<JsonElement> DispatchAsync(Protocol protocol, CancellationToken cancellationToken = default)
        {
            Guid requestId = Guid.NewGuid();
            Assert.NotEqual(requestId, OperationId);
            OwnedRequest request = protocol switch
            {
                Protocol.GetStages => new OwnedRequest<GetStagesRequest>(requestId, protocol, new()),
                Protocol.FieldHunt => new OwnedRequest<FieldHuntRequest>(requestId, protocol, new(OperationId, 2, FieldHuntAction.Poll) { Control = new(7, -1, true, false, false) }),
                _ => new OwnedRequest<BattleStageRequest>(requestId, protocol, new(OperationId, 2))
            };
            await _dispatcher.DispatchAsync(_session, request, cancellationToken);
            Assert.True(_queue.Reader.TryRead(out Packet packet));
            Assert.Equal(requestId, packet.Id);
            Assert.Equal(protocol, packet.Protocol);
            Assert.False(_queue.Reader.TryRead(out _));
            using JsonDocument json = JsonDocument.Parse(packet.Payload);
            return json.RootElement.Clone();
        }

        public void Dispose()
        {
            _sessions.UnbindConnection(_session);
            _session.Close();
            _client.Dispose();
        }
    }

    private static T Proxy<T>(Func<MethodInfo, object?[], object?> invoke) where T : class
    {
        T proxy = DispatchProxy.Create<T, BattleDispatcherTests.CallbackProxy>();
        ((BattleDispatcherTests.CallbackProxy)(object)proxy).InvokeCallback = invoke;
        return proxy;
    }
}
