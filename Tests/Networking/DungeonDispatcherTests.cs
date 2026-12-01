using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Orleans;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Networking;
using OrleansGameServer.Services;
using StackExchange.Redis;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Networking;

public class DungeonDispatcherTests
{
    private const int RecoveryDungeonId = 4;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InProgressBattle_ReportsCombatAndKeepsRefundUntilTermination(bool disconnect)
    {
        using var context = new DispatchContext();
        await context.SendAsync(Protocol.EnterDungeon);
        var combat = new PlayerDungeonCombatSnapshot(1001, 2001, 1000, 3000, 333, 333, 120, 120)
        {
            TargetSlot = 1,
            MonsterAttackSequence = 2147483648L, LastAttackerSlot = 3,
            LastMonsterHit = new(2147483648L, 3, long.MaxValue),
            LastMonsterHits = [new(2147483647L, 1, 30), new(2147483648L, 3, long.MaxValue)],
            AliveMonsters = [new(1, 2001, 3000) { Hp = 2147483648L, MaxHp = long.MaxValue }, new(2, 2001, 5000) { HeightMm = 1800 }, new(3, 2001, 1000)],
            Platforms = [new(1, 0, 16000, 0), new(2, 2000, 14000, 1800)]
        };
        context.BattleTask = Task.FromResult(new PlayerDungeonSettlementResult(ErrorCode.None,
            new(context.RunId, 1, DungeonStatus.InProgress, 0, 0, 0, 0) { Combat = combat }));
        AssertSettlement(await context.SendAsync(Protocol.BattleDungeon), new DungeonSettlementInfo(context.RunId, 1, DungeonStatus.InProgress, [], [])
        {
            Combat = new(1001, 2001, 1000, 3000, 333, 333, 120, 120)
            {
                TargetSlot = 1,
                MonsterAttackSequence = 2147483648L, LastAttackerSlot = 3,
                LastMonsterHit = new(2147483648L, 3, long.MaxValue),
                LastMonsterHits = [new(2147483647L, 1, 30), new(2147483648L, 3, long.MaxValue)],
                AliveMonsters = [new(1, 2001, 3000) { Hp = 2147483648L, MaxHp = long.MaxValue }, new(2, 2001, 5000) { HeightMm = 1800 }, new(3, 2001, 1000)],
                Platforms = [new(1, 0, 16000, 0), new(2, 2000, 14000, 1800)]
            }
        });
        Assert.Equal((context.AccountId, context.RunId), context.Session.Dungeon);
        AssertFailure(await context.SendAsync(Protocol.GetFormation), ErrorCode.DungeonAlreadyInProgress);

        if (disconnect)
        {
            await context.Dispatcher.DisconnectDungeonAsync(context.Session);
            Assert.Equal(1, context.DisconnectCalls);
        }
        else
        {
            context.BattleTask = Task.FromResult(new PlayerDungeonSettlementResult(ErrorCode.None,
                new(context.RunId, 1, DungeonStatus.Cleared, 10, 0, 0, 0)
                {
                    Combat = combat with { PlayerPositionMm = 4000, MonsterPositionMm = 5000, PlayerHp = 325, MonsterHp = 0, TargetSlot = null, AliveMonsters = [] }
                }));
            AssertSettlement(await context.SendAsync(Protocol.BattleDungeon), new DungeonSettlementInfo(context.RunId, 1, DungeonStatus.Cleared,
                [new(RewardType.Gold, 10)], []) { Combat = new(1001, 2001, 4000, 5000, 325, 333, 0, 120)
                {
                    MonsterAttackSequence = 2147483648L, LastAttackerSlot = 3,
                    LastMonsterHit = new(2147483648L, 3, long.MaxValue),
                    LastMonsterHits = [new(2147483647L, 1, 30), new(2147483648L, 3, long.MaxValue)],
                    Platforms = [new(1, 0, 16000, 0), new(2, 2000, 14000, 1800)]
                } });
            Assert.Null(context.Session.Dungeon);
            await context.Dispatcher.DisconnectDungeonAsync(context.Session);
            Assert.Equal(0, context.DisconnectCalls);
        }

        Assert.Null(context.Session.Dungeon);
    }

    [Fact]
    public async Task EnterAndBattle_UseAuthenticatedIdentityAndReturnStoredAmounts()
    {
        using var context = new DispatchContext();
        JsonElement admitted = await context.SendAsync(Protocol.EnterDungeon);
        Assert.Equal(new DungeonAdmissionInfo(context.RunId, 1, DungeonStatus.InProgress, 10, 0, 10, 0),
            admitted.GetProperty("Data").Deserialize<DungeonAdmissionInfo>());
        Assert.Equal((context.AccountId, context.RunId), context.Session.Dungeon);
        JsonElement settled = await context.SendAsync(Protocol.BattleDungeon);
        AssertSettlement(settled, new DungeonSettlementInfo(context.RunId, 1, DungeonStatus.Cleared,
            [new(RewardType.Gold, 10)], []));
        Assert.Null(context.Session.Dungeon);
        await context.Dispatcher.DisconnectDungeonAsync(context.Session);
        Assert.Equal(0, context.DisconnectCalls);
    }

    [Theory]
    [InlineData(DungeonStatus.Cleared, long.MaxValue, 2147483648L, 0L, 0L)]
    [InlineData(DungeonStatus.Cleared, 0L, 19L, 0L, 0L)]
    [InlineData(DungeonStatus.Cleared, 0L, 0L, 0L, 0L)]
    [InlineData(DungeonStatus.Refunded, 0L, 0L, 10L, 0L)]
    [InlineData(DungeonStatus.Refunded, 0L, 0L, 0L, 3L)]
    public async Task Settlement_ReturnsOnlyPositiveSavedRewardsOrRefunds(DungeonStatus status, long gold, long elif, long candy, long tickets)
    {
        using var context = new DispatchContext();
        context.BattleTask = Task.FromResult(new PlayerDungeonSettlementResult(ErrorCode.None,
            new(context.RunId, 1, status, gold, elif, candy, tickets)));
        var rewards = new List<RewardItem>();
        var refunds = new List<RewardItem>();

        if (gold > 0)
            rewards.Add(new(RewardType.Gold, gold));

        if (elif > 0)
            rewards.Add(new(RewardType.Elif, elif));

        if (candy > 0)
            refunds.Add(new(RewardType.StarCandy, candy));

        if (tickets > 0)
            refunds.Add(new(RewardType.DungeonTicket, tickets));

        AssertSettlement(await context.SendAsync(Protocol.BattleDungeon),
            new DungeonSettlementInfo(context.RunId, 1, status, rewards.ToArray(), refunds.ToArray()));
    }

    [Theory]
    [InlineData(DungeonStatus.Cleared)]
    [InlineData(DungeonStatus.Refunded)]
    [InlineData(DungeonStatus.Canceled)]
    public async Task ReplayedTerminalAdmission_DoesNotLeaveAnActiveRun(DungeonStatus status)
    {
        using var context = new DispatchContext();
        long amount = status == DungeonStatus.Canceled ? 0 : 10;
        var receipt = new DungeonAdmissionInfo(context.RunId, 1, status, amount, 0, amount, 0);
        context.EntryTask = Task.FromResult(new PlayerDungeonAdmissionResult(ErrorCode.None,
            new(context.RunId, 1, status, amount, 0, amount, 0)));
        JsonElement response = await context.SendAsync(Protocol.EnterDungeon);
        Assert.Equal(receipt, response.GetProperty("Data").Deserialize<DungeonAdmissionInfo>());
        Assert.Equal(status.ToString(), response.GetProperty("Data").GetProperty("Status").GetString());
        Assert.Null(context.Session.Dungeon);
        await context.Dispatcher.DisconnectDungeonAsync(context.Session);
        Assert.Equal(0, context.DisconnectCalls);
    }

    [Fact]
    public async Task ReplayedAdmissionAndSettlement_PreserveTheSameRunAndReceipt()
    {
        using var context = new DispatchContext();
        JsonElement firstEntry = await context.SendAsync(Protocol.EnterDungeon);
        JsonElement repeatedEntry = await context.SendAsync(Protocol.EnterDungeon);
        Assert.Equal(firstEntry.GetRawText(), repeatedEntry.GetRawText());
        Assert.Equal((context.AccountId, context.RunId), context.Session.Dungeon);
        JsonElement firstSettlement = await context.SendAsync(Protocol.BattleDungeon);
        JsonElement repeatedSettlement = await context.SendAsync(Protocol.BattleDungeon);
        Assert.Equal(firstSettlement.GetRawText(), repeatedSettlement.GetRawText());
        Assert.Null(context.Session.Dungeon);
    }

    [Fact]
    public async Task EmptyAdmissionRunId_IsRejectedBeforeCallingGrain()
    {
        using var context = new DispatchContext();
        AssertFailure(await context.SendAsync(Protocol.EnterDungeon, Guid.Empty), ErrorCode.InvalidDungeonRequest);
        Assert.Equal(0, context.GrainCalls);
        Assert.Null(context.Session.Dungeon);
    }

    [Theory]
    [InlineData(Protocol.EnterDungeon, false)]
    [InlineData(Protocol.EnterDungeon, true)]
    [InlineData(Protocol.BattleDungeon, false)]
    [InlineData(Protocol.BattleDungeon, true)]
    [InlineData(Protocol.ResolveDungeon, false)]
    [InlineData(Protocol.ResolveDungeon, true)]
    public async Task UnauthenticatedRequest_DoesNotCallGrain(Protocol protocol, bool expired)
    {
        using var context = new DispatchContext(unbound: !expired, expired: expired);
        AssertFailure(await context.SendAsync(protocol), ErrorCode.NotAuthenticated);
        Assert.Equal(0, context.GrainCalls);
        Assert.Null(context.Session.Dungeon);
    }

    [Fact]
    public async Task FailedAdmission_ClearsOnlyTheNewAttempt()
    {
        using var context = new DispatchContext();
        context.EntryTask = Task.FromResult(new PlayerDungeonAdmissionResult(ErrorCode.NotEnoughStarCandy, null));
        AssertFailure(await context.SendAsync(Protocol.EnterDungeon), ErrorCode.NotEnoughStarCandy);
        Assert.Null(context.Session.Dungeon);

        context.Session.Dungeon = (context.AccountId, context.RunId);
        context.EntryTask = Task.FromResult(new PlayerDungeonAdmissionResult(ErrorCode.DungeonRunConflict, null));
        AssertFailure(await context.SendAsync(Protocol.EnterDungeon), ErrorCode.DungeonRunConflict);
        Assert.Equal((context.AccountId, context.RunId), context.Session.Dungeon);
        AssertFailure(await context.SendAsync(Protocol.EnterDungeon, Guid.NewGuid()), ErrorCode.DungeonAlreadyInProgress);
        Assert.Equal((context.AccountId, context.RunId), context.Session.Dungeon);
        Assert.Equal(2, context.GrainCalls);
    }

    [Theory]
    [InlineData(Protocol.GetCharacters)]
    [InlineData(Protocol.GetFormation)]
    [InlineData(Protocol.SetFormation)]
    [InlineData(Protocol.DrawCharacter)]
    [InlineData(Protocol.ExchangeCharacter)]
    [InlineData(Protocol.UpgradeCharacterStar)]
    [InlineData(Protocol.GetStages)]
    [InlineData(Protocol.BattleStage)]
    [InlineData(Protocol.SimulateBattle)]
    [InlineData(Protocol.Login)]
    [InlineData(Protocol.Resume)]
    [InlineData(Protocol.Register)]
    public async Task ActiveDungeon_RejectsOtherScreensAndAccountSwitches(Protocol protocol)
    {
        using var context = new DispatchContext();
        context.Session.Dungeon = (context.AccountId, context.RunId);
        AssertFailure(await context.SendAsync(protocol), ErrorCode.DungeonAlreadyInProgress);
        Assert.Equal(0, context.GrainCalls);
        Assert.Equal((context.AccountId, context.RunId), context.Session.Dungeon);
    }

    [Fact]
    public async Task ReplacedConnection_RefundUsesOriginalIdentityAfterUnbinding()
    {
        using var context = new DispatchContext();
        await context.SendAsync(Protocol.EnterDungeon);
        using var replacementClient = new TcpClient();
        var replacement = new ClientSession(replacementClient);
        context.Bind(replacement);
        Assert.True(context.Session.IsClosed);
        await context.Dispatcher.DisconnectDungeonAsync(context.Session);
        Assert.Equal(context.RunId, context.LastDisconnectedRun);
        Assert.Equal(1, context.DisconnectCalls);
        Assert.Null(context.Session.Dungeon);
        await context.Dispatcher.DisconnectDungeonAsync(context.Session);
        Assert.Equal(1, context.DisconnectCalls);
        replacement.Close();
        context.Sessions.UnbindConnection(replacement);
    }

    [Fact]
    public async Task Logout_RefundsBeforeSendingSuccess()
    {
        using var context = new DispatchContext();
        await context.SendAsync(Protocol.EnterDungeon);
        JsonElement response = await context.SendAsync(Protocol.Logout);
        Assert.True(response.GetProperty("Ok").GetBoolean());
        Assert.Equal(1, context.DisconnectCalls);
        Assert.Null(context.Session.Dungeon);
        Assert.Null(await context.Sessions.GetAuthenticatedAccountIdAsync(context.Session, CancellationToken.None));
    }

    [Fact]
    public async Task ReplayOfOlderBattle_DoesNotForgetCurrentRun()
    {
        using var context = new DispatchContext();
        Guid currentRun = Guid.NewGuid();
        context.Session.Dungeon = (context.AccountId, currentRun);
        await context.SendAsync(Protocol.BattleDungeon);
        Assert.Equal((context.AccountId, currentRun), context.Session.Dungeon);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Resolve_RefundReceiptClearsOnlyMatchingAccountAndRun(bool sameAccount, bool sameRun)
    {
        using var context = new DispatchContext();
        var active = (sameAccount ? context.AccountId : Guid.NewGuid(), sameRun ? context.RunId : Guid.NewGuid());
        context.Session.Dungeon = active;
        context.ResolveResult = new(ErrorCode.None, new(context.RunId, RecoveryDungeonId, DungeonStatus.Refunded, 0, 0, 0, 1));

        AssertSettlement(await context.SendAsync(Protocol.ResolveDungeon), new DungeonSettlementInfo(context.RunId, RecoveryDungeonId,
            DungeonStatus.Refunded, [], [new(RewardType.DungeonTicket, 1)]));
        Assert.Equal(1, context.GrainCalls);

        if (sameAccount && sameRun)
            Assert.Null(context.Session.Dungeon);
        else
            Assert.Equal(active, context.Session.Dungeon);
    }

    [Theory]
    [InlineData(ErrorCode.DungeonAlreadyInProgress)]
    [InlineData(ErrorCode.DungeonRunConflict)]
    public async Task Resolve_RejectionRetainsTheActiveRun(ErrorCode error)
    {
        using var context = new DispatchContext();
        context.Session.Dungeon = (context.AccountId, context.RunId);
        context.ResolveResult = new(error, null);
        AssertFailure(await context.SendAsync(Protocol.ResolveDungeon), error);
        Assert.Equal(1, context.GrainCalls);
        Assert.Equal((context.AccountId, context.RunId), context.Session.Dungeon);
    }

    [Fact]
    public async Task Resolve_AuthenticatedTcpSessionReturnsCanceledReceiptWithEmptyArrays()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var peer = new TcpClient();
        await peer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
        using var context = new DispatchContext(client: await listener.AcceptTcpClientAsync(timeout.Token));
        Task run = context.Session.RunAsync((request, token) => context.Dispatcher.DispatchAsync(context.Session, request, token), timeout.Token);
        try
        {
            var packetId = Guid.NewGuid();
            var writer = new ArrayBufferWriter<byte>();
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new ResolveDungeonRequest(context.RunId, RecoveryDungeonId), RequestJsonContext.Default.ResolveDungeonRequest);
            PacketCodec.Encode(new Packet(packetId, Protocol.ResolveDungeon, payload), writer);
            NetworkStream stream = peer.GetStream();
            await stream.WriteAsync(writer.WrittenMemory, timeout.Token);

            // TCP는 한 번의 읽기에 응답 전체가 도착한다고 보장하지 않는다.
            byte[] prefix = new byte[PacketCodec.BodySize];
            await stream.ReadExactlyAsync(prefix, timeout.Token);
            int bodyLength = BinaryPrimitives.ReadInt32BigEndian(prefix);
            Assert.InRange(bodyLength, PacketCodec.HeaderSize - prefix.Length, PacketCodec.MaxBodyLength);
            byte[] wire = new byte[prefix.Length + bodyLength];
            prefix.CopyTo(wire, 0);
            await stream.ReadExactlyAsync(wire.AsMemory(prefix.Length), timeout.Token);
            var input = new ReadOnlySequence<byte>(wire);
            Assert.True(PacketCodec.TryDecode(ref input, out PacketView response));
            Assert.True(input.IsEmpty);
            Assert.Equal(packetId, response.Id);
            Assert.Equal(Protocol.ResolveDungeon, response.Protocol);
            using JsonDocument json = JsonDocument.Parse(response.Payload);
            AssertSettlement(json.RootElement, new DungeonSettlementInfo(context.RunId, RecoveryDungeonId, DungeonStatus.Canceled, [], []));
            Assert.Equal(1, context.GrainCalls);
            Assert.Null(context.Session.Dungeon);
        }
        finally
        {
            context.Session.Close();
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task AmbiguousAdmissionFailure_KeepsRefundIdentityAndRetriesCleanup()
    {
        using var context = new DispatchContext();
        context.EntryTask = Task.FromException<PlayerDungeonAdmissionResult>(new IOException("입장 응답 유실을 재현합니다."));
        await Assert.ThrowsAsync<IOException>(() => context.SendAsync(Protocol.EnterDungeon));
        Assert.Equal((context.AccountId, context.RunId), context.Session.Dungeon);
        context.DisconnectTask = Task.FromException<PlayerDungeonSettlementResult>(new IOException("정산 응답 유실을 재현합니다."));
        await Assert.ThrowsAsync<IOException>(() => context.Dispatcher.DisconnectDungeonAsync(context.Session));
        Assert.NotNull(context.Session.Dungeon);
        context.DisconnectTask = Task.FromResult(new PlayerDungeonSettlementResult(ErrorCode.DungeonRunNotFound, null));
        await context.Dispatcher.DisconnectDungeonAsync(context.Session);
        Assert.Null(context.Session.Dungeon);
    }

    [Fact]
    public async Task ClosingConnection_WaitsForAdmissionThenAllowsRefund()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            using var peer = new TcpClient();
            await peer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
            using TcpClient accepted = await listener.AcceptTcpClientAsync(timeout.Token);
            using var context = new DispatchContext(client: accepted);
            var pending = new TaskCompletionSource<PlayerDungeonAdmissionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            context.EntryTask = pending.Task;
            Task run = context.Session.RunAsync((request, token) => context.Dispatcher.DispatchAsync(context.Session, request, token), timeout.Token);
            var writer = new ArrayBufferWriter<byte>();
            PacketCodec.Encode(new Packet(Guid.NewGuid(), Protocol.EnterDungeon,
                JsonSerializer.SerializeToUtf8Bytes(new EnterDungeonRequest(context.RunId, 1))), writer);
            await peer.GetStream().WriteAsync(writer.WrittenMemory, timeout.Token);
            await context.EntryStarted.Task.WaitAsync(timeout.Token);

            context.Session.Close();
            Assert.False(run.IsCompleted);
            Assert.NotNull(context.Session.Dungeon);
            pending.SetResult(context.Admission());
            await run.WaitAsync(timeout.Token);
            context.Sessions.UnbindConnection(context.Session);
            await context.Dispatcher.DisconnectDungeonAsync(context.Session);
            Assert.Equal(1, context.DisconnectCalls);
            Assert.Null(context.Session.Dungeon);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task TcpServer_PeerClosesDuringAdmission_RefundsInFinally()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var peer = new TcpClient();
        using var context = new DispatchContext(unbound: true);
        context.ExpectedConnectionId = null;
        var pending = new TaskCompletionSource<PlayerDungeonAdmissionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.EntryTask = pending.Task;
        Task? run = null;
        try
        {
            await peer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
            TcpClient accepted = await listener.AcceptTcpClientAsync(timeout.Token);
            using var server = new TcpServer(context.Dispatcher, context.Sessions, NullLogger<TcpServer>.Instance);
            run = (Task)typeof(TcpServer).GetMethod("RunSessionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(server, [accepted, timeout.Token])!;
            var writer = new ArrayBufferWriter<byte>();
            PacketCodec.Encode(new Packet(Guid.NewGuid(), Protocol.Resume,
                JsonSerializer.SerializeToUtf8Bytes(new ResumeRequest(DispatchContext.SessionToken))), writer);
            PacketCodec.Encode(new Packet(Guid.NewGuid(), Protocol.EnterDungeon,
                JsonSerializer.SerializeToUtf8Bytes(new EnterDungeonRequest(context.RunId, 1))), writer);
            await peer.GetStream().WriteAsync(writer.WrittenMemory, timeout.Token);
            await context.EntryStarted.Task.WaitAsync(timeout.Token);
            peer.Dispose();
            Assert.False(run.IsCompleted);
            pending.SetResult(context.Admission());
            await run.WaitAsync(timeout.Token);

            Assert.Equal(1, context.DisconnectCalls);
            Assert.Equal(context.RunId, context.LastDisconnectedRun);
            Assert.NotEqual(context.Session.ConnectionId, context.ExpectedConnectionId);
            var bindings = (Dictionary<Guid, Guid>)typeof(SessionService)
                .GetField("_accountsByConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(context.Sessions)!;
            Assert.Empty(bindings);
        }
        finally
        {
            peer.Dispose();
            pending.TrySetResult(context.Admission());
            timeout.Cancel();
            listener.Stop();

            if (run is not null)
                await Record.ExceptionAsync(() => run.WaitAsync(TimeSpan.FromSeconds(10)));
        }
    }

    private static void AssertFailure(JsonElement response, ErrorCode code)
    {
        Assert.False(response.GetProperty("Ok").GetBoolean());
        Assert.Equal(code.ToString(), response.GetProperty("ErrorCode").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("Data").ValueKind);
    }

    private static void AssertSettlement(JsonElement response, DungeonSettlementInfo expected)
    {
        Assert.True(response.GetProperty("Ok").GetBoolean());
        Assert.Equal("None", response.GetProperty("ErrorCode").GetString());
        JsonElement data = response.GetProperty("Data");
        DungeonSettlementInfo actual = Assert.IsType<DungeonSettlementInfo>(data.Deserialize<DungeonSettlementInfo>());
        Assert.Equal(expected.Rewards, actual.Rewards);
        Assert.Equal(expected.Refunds, actual.Refunds);
        if (expected.Combat is { } combat)
        {
            var state = Assert.IsType<DungeonCombatInfo>(actual.Combat);
            Assert.Equal(combat.AliveMonsters, state.AliveMonsters);
            Assert.Equal(combat.Platforms, state.Platforms);
            Assert.Equal(combat.LastMonsterHits, state.LastMonsterHits);
            Assert.Equal(combat.RecentMonsterHits, state.RecentMonsterHits);
            Assert.Equal(combat with { AliveMonsters = state.AliveMonsters, Platforms = state.Platforms, LastMonsterHits = state.LastMonsterHits, RecentMonsterHits = state.RecentMonsterHits }, state);
        }
        else
            Assert.Null(actual.Combat);

        Assert.Equal(expected with { Rewards = actual.Rewards, Refunds = actual.Refunds, Combat = actual.Combat }, actual);
        Assert.Equal(expected.Status.ToString(), data.GetProperty("Status").GetString());
        Assert.False(data.TryGetProperty("GoldGranted", out _));
        Assert.False(data.TryGetProperty("ElifGranted", out _));
        Assert.False(data.TryGetProperty("StarCandyRefunded", out _));
        Assert.False(data.TryGetProperty("TicketsRefunded", out _));
    }

    private sealed class DispatchContext : IDisposable
    {
        private readonly TcpClient _client;
        private readonly Channel<Packet> _queue;
        internal const string SessionToken = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        internal Guid AccountId { get; } = Guid.NewGuid();
        internal Guid RunId { get; } = Guid.NewGuid();
        internal ClientSession Session { get; }
        internal SessionService Sessions { get; }
        internal RequestDispatcher Dispatcher { get; }
        internal int GrainCalls { get; private set; }
        internal int DisconnectCalls { get; private set; }
        internal Guid LastDisconnectedRun { get; private set; }
        internal Guid? ExpectedConnectionId { get; set; }
        internal Task<PlayerDungeonAdmissionResult> EntryTask { get; set; }
        internal Task<PlayerDungeonSettlementResult> BattleTask { get; set; }
        internal PlayerDungeonSettlementResult ResolveResult { get; set; }
        internal Task<PlayerDungeonSettlementResult> DisconnectTask { get; set; }
        internal TaskCompletionSource EntryStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal DispatchContext(bool unbound = false, bool expired = false, TcpClient? client = null)
        {
            _client = client ?? new TcpClient();
            Session = new ClientSession(_client);
            ExpectedConnectionId = Session.ConnectionId;
            string hash = Convert.ToHexString(SHA256.HashData(Convert.FromHexString(SessionToken)));
            var values = new Dictionary<string, RedisValue>
            {
                [$"orleans-game:session:account:{AccountId:N}"] = expired ? RedisValue.Null : hash,
                [$"orleans-game:session:token:{hash}"] = AccountId.ToString("N")
            };
            ITransaction transaction = Proxy<ITransaction>((method, args) =>
            {
                if (method.Name == nameof(ITransaction.AddCondition))
                    return null;

                if (method.Name == nameof(ITransaction.ExecuteAsync))
                    return Task.FromResult(true);

                string key = ((RedisKey)args[0]!).ToString();

                if (method.Name == nameof(IDatabase.KeyDeleteAsync))
                    return Task.FromResult(values.Remove(key));

                Assert.Equal(nameof(IDatabase.StringSetAsync), method.Name);
                values[key] = (RedisValue)args[1]!;
                return Task.FromResult(true);
            });
            IDatabase database = Proxy<IDatabase>((method, args) =>
            {
                if (method.Name == nameof(IDatabase.CreateTransaction))
                    return transaction;

                Assert.Equal(nameof(IDatabase.StringGetAsync), method.Name);
                string key = ((RedisKey)args[0]!).ToString();

                return Task.FromResult(values.GetValueOrDefault(key, RedisValue.Null));
            });
            Sessions = new SessionService(Proxy<IConnectionMultiplexer>((method, _) =>
            {
                Assert.Equal(nameof(IConnectionMultiplexer.GetDatabase), method.Name);
                return database;
            }));
            EntryTask = Task.FromResult(Admission());
            BattleTask = Task.FromResult(new PlayerDungeonSettlementResult(ErrorCode.None, new(RunId, 1, DungeonStatus.Cleared, 10, 0, 0, 0)));
            ResolveResult = new(ErrorCode.None, new(RunId, RecoveryDungeonId, DungeonStatus.Canceled, 0, 0, 0, 0));
            DisconnectTask = Task.FromResult(new PlayerDungeonSettlementResult(ErrorCode.None, new(RunId, 1, DungeonStatus.Refunded, 0, 0, 10, 0)));
            IPlayerGrain player = Proxy<IPlayerGrain>((method, args) =>
            {
                GrainCalls++;
                ExpectedConnectionId ??= (Guid)args[1]!;
                Assert.Equal(ExpectedConnectionId, args[1]);

                if (method.Name == nameof(IPlayerGrain.EnterDungeonAsync))
                {
                    Assert.Equal(RunId, args[0]);
                    Assert.Equal(1, args[2]);
                    EntryStarted.TrySetResult();
                    return EntryTask;
                }

                if (method.Name == nameof(IPlayerGrain.BattleDungeonAsync))
                {
                    Assert.Equal(new PlayerHuntControl(12, 0, false, true, false), args[2]);
                    return BattleTask;
                }

                if (method.Name == nameof(IPlayerGrain.ResolveDungeonAsync))
                {
                    Assert.Equal(RunId, args[0]);
                    Assert.Equal(RecoveryDungeonId, args[2]);
                    return Task.FromResult(ResolveResult);
                }

                Assert.Equal(nameof(IPlayerGrain.DisconnectDungeonAsync), method.Name);
                DisconnectCalls++;
                LastDisconnectedRun = (Guid)args[0]!;
                return DisconnectTask;
            });
            IClusterClient cluster = Proxy<IClusterClient>((method, args) =>
            {
                Assert.Equal("GetGrain", method.Name);
                Assert.Equal(AccountId, args[0]);
                return player;
            });
            var accounts = new AccountService(DispatchProxy.Create<IDbContextFactory<GameDbContext>,
                RequestDispatcherTests.UnusedDependencyProxy>(), new PasswordHasher<Account>());
            Dispatcher = new RequestDispatcher(cluster, accounts, Sessions);
            _queue = (Channel<Packet>)typeof(ClientSession).GetField("_outboundPackets", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Session)!;
            Bind(Session);

            if (unbound)
                Sessions.UnbindConnection(Session);
        }

        internal PlayerDungeonAdmissionResult Admission() => new(ErrorCode.None, new(RunId, 1, DungeonStatus.InProgress, 10, 0, 10, 0));

        internal void Bind(ClientSession session) => typeof(SessionService).GetMethod("BindConnection", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(Sessions, [AccountId, session]);

        internal async Task<JsonElement> SendAsync(Protocol protocol, Guid? runId = null)
        {
            Guid packetId = Guid.NewGuid();
            OwnedRequest request = CreateRequest(protocol, packetId, runId ?? RunId);
            await Dispatcher.DispatchAsync(Session, request, CancellationToken.None);
            Assert.True(_queue.Reader.TryRead(out Packet response));
            Assert.Equal(packetId, response.Id);
            Assert.Equal(protocol, response.Protocol);
            using JsonDocument json = JsonDocument.Parse(response.Payload);
            return json.RootElement.Clone();
        }

        private static OwnedRequest CreateRequest(Protocol protocol, Guid packetId, Guid runId)
        {
            Common.Protocol.IRequest body = protocol switch
            {
                Protocol.EnterDungeon => new EnterDungeonRequest(runId, 1),
                Protocol.BattleDungeon => new BattleDungeonRequest(runId) { Control = new(12, 0, false, true, false) },
                Protocol.ResolveDungeon => new ResolveDungeonRequest(runId, RecoveryDungeonId),
                Protocol.Logout => new LogoutRequest(SessionToken),
                Protocol.GetCharacters => new GetCharactersRequest(),
                Protocol.GetFormation => new GetFormationRequest(),
                Protocol.SetFormation => new SetFormationRequest(1001, null, null, 0),
                Protocol.DrawCharacter => new DrawCharacterRequest(Guid.NewGuid()),
                Protocol.ExchangeCharacter => new ExchangeCharacterRequest(Guid.NewGuid(), 1001),
                Protocol.UpgradeCharacterStar => new UpgradeCharacterStarRequest(1001, 1),
                Protocol.GetStages => new GetStagesRequest(),
                Protocol.BattleStage => new BattleStageRequest(Guid.NewGuid(), 1),
                Protocol.SimulateBattle => new SimulateBattleRequest(2001),
                Protocol.Login => new LoginRequest("", ""),
                Protocol.Resume => new ResumeRequest(SessionToken),
                Protocol.Register => new RegisterRequest("", ""),
                _ => throw new ArgumentOutOfRangeException(nameof(protocol))
            };
            var packet = new PacketView(packetId, protocol, new ReadOnlySequence<byte>(JsonSerializer.SerializeToUtf8Bytes(body, body.GetType())));
            return RequestMaterializer.Materialize(packet);
        }

        public void Dispose()
        {
            Sessions.UnbindConnection(Session);
            Session.Close();
            _client.Dispose();
        }
    }

    private static T Proxy<T>(Func<MethodInfo, object?[], object?> callback) where T : class
    {
        T proxy = DispatchProxy.Create<T, BattleDispatcherTests.CallbackProxy>();
        ((BattleDispatcherTests.CallbackProxy)(object)proxy).InvokeCallback = callback;
        return proxy;
    }
}
