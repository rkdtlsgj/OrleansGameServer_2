using System.Buffers;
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

public sealed class YachtDispatcherTests
{
    [Theory]
    [InlineData(Protocol.JoinYacht)]
    [InlineData(Protocol.GetYacht)]
    [InlineData(Protocol.CancelYacht)]
    [InlineData(Protocol.RollYacht)]
    [InlineData(Protocol.ScoreYacht)]
    [InlineData(Protocol.LeaveYacht)]
    public async Task UnauthenticatedRequest_DoesNotCallAnyGrain(Protocol protocol)
    {
        using var context = new Context();
        context.Sessions.UnbindConnection(context.Session);
        JsonElement result = await context.SendAsync(protocol);
        Assert.Equal("NotAuthenticated", result.GetProperty("ErrorCode").GetString());
        Assert.False(result.GetProperty("Ok").GetBoolean());
        Assert.Equal(0, context.Calls);
    }

    [Fact]
    public async Task Requests_UseAuthenticatedBindingAndReturnCommonState()
    {
        using var context = new Context();
        foreach (Protocol protocol in new[] { Protocol.JoinYacht, Protocol.GetYacht, Protocol.CancelYacht, Protocol.RollYacht, Protocol.ScoreYacht, Protocol.LeaveYacht })
        {
            JsonElement result = await context.SendAsync(protocol);
            Assert.True(result.GetProperty("Ok").GetBoolean());
            var info = Assert.IsType<YachtInfo>(result.GetProperty("Data").Deserialize<YachtInfo>());
            Assert.Equal(context.RoomId, info.RoomId);
            Assert.Equal(YachtMatchState.Matched, info.Status);
            Assert.Equal(29_500, info.Game!.Players[0].ReconnectRemainingMilliseconds);
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, info.Game.Dice);
            Assert.Equal(context.AccountId, info.Game.CurrentPlayerId);
            Assert.Equal(5, result.GetProperty("Data").GetProperty("Game").GetProperty("LastHeldDiceMask").GetInt32());
        }

        Assert.Equal(new[] { YachtAction.Join, YachtAction.Get, YachtAction.Cancel, YachtAction.Roll, YachtAction.Score, YachtAction.Leave }, context.Commands.Select(command => command.Action));
        Assert.Equal(context.TicketId, context.Commands[2].TicketId);
        Assert.Equal(context.RoomId, context.Commands[3].RoomId);
        Assert.Equal(7, context.Commands[3].ExpectedVersion);
        Assert.Equal(5, context.Commands[3].HeldDiceMask);
        Assert.Equal(YachtCategory.FullHouse, context.Commands[4].Category);
    }

    [Fact]
    public async Task RuleFailure_PreservesLatestStateAndPreparationFailureIsSeparate()
    {
        using var context = new Context();
        context.Result = context.State(YachtError.StateChanged);
        JsonElement result = await context.SendAsync(Protocol.RollYacht);
        Assert.False(result.GetProperty("Ok").GetBoolean());
        Assert.Equal("YachtStateChanged", result.GetProperty("ErrorCode").GetString());
        Assert.Equal(7, result.GetProperty("Data").GetProperty("Game").GetProperty("Version").GetInt64());
        Assert.Equal(5, result.GetProperty("Data").GetProperty("Game").GetProperty("LastHeldDiceMask").GetInt32());
        context.Result = new(ErrorCode.DungeonAlreadyInProgress, null);
        result = await context.SendAsync(Protocol.JoinYacht);
        Assert.Equal("DungeonAlreadyInProgress", result.GetProperty("ErrorCode").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("Data").ValueKind);
    }

    [Theory]
    [InlineData(Protocol.Login)]
    [InlineData(Protocol.Resume)]
    public async Task TrackedGame_BlocksRebindingUntilMembershipIsReleased(Protocol protocol)
    {
        using var context = new Context();
        await context.SendAsync(Protocol.GetYacht);
        JsonElement result = await context.SendAsync(protocol);
        Assert.Equal("YachtAlreadyInProgress", result.GetProperty("ErrorCode").GetString());
        Assert.Equal(1, context.Calls);
        context.Result = new(ErrorCode.None, new(YachtError.None, YachtMatchStatus.None, null, null, null));
        await context.SendAsync(Protocol.LeaveYacht);
        Assert.Null(context.Session.Yacht);
    }

    [Fact]
    public async Task PendingJoin_IgnoresConnectionCancellationAndRetainsCleanupIdentity()
    {
        using var context = new Context();
        using var stop = new CancellationTokenSource();
        var pending = new TaskCompletionSource<PlayerYachtResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Handler = command => command.Action == YachtAction.Disconnect ? Task.FromResult(context.State()) : pending.Task;
        Task dispatch = context.Dispatcher.DispatchAsync(context.Session, context.Request(Protocol.JoinYacht), stop.Token).AsTask();
        await context.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new YachtConnection(context.AccountId, context.Session.ConnectionId, context.Session.BindingVersion), context.Session.Yacht);
        stop.Cancel();
        Assert.False(dispatch.IsCompleted);
        pending.SetResult(context.State());
        await dispatch;
        context.Sessions.UnbindConnection(context.Session);
        await context.Dispatcher.DisconnectYachtAsync(context.Session);
        Assert.Equal(YachtAction.Disconnect, context.Commands[^1].Action);
        Assert.Null(context.Session.Yacht);
    }

    [Fact]
    public async Task AmbiguousFailure_RetainsOriginalIdentityForCleanupRetry()
    {
        using var context = new Context();
        context.Handler = _ => Task.FromException<PlayerYachtResult>(new IOException("검증용 응답 유실"));
        await Assert.ThrowsAsync<IOException>(() => context.SendAsync(Protocol.JoinYacht));
        YachtConnection original = Assert.IsType<YachtConnection>(context.Session.Yacht);
        await Assert.ThrowsAsync<IOException>(() => context.Dispatcher.DisconnectYachtAsync(context.Session));
        Assert.Equal(original, context.Session.Yacht);
        context.Handler = _ => Task.FromResult(context.State(YachtError.StaleConnection));
        await context.Dispatcher.DisconnectYachtAsync(context.Session);
        Assert.Null(context.Session.Yacht);
    }

    [Fact]
    public async Task Logout_CleansYachtEvenIfDungeonCleanupThrows()
    {
        using var context = new Context();
        await context.SendAsync(Protocol.JoinYacht);
        context.Session.Dungeon = (context.AccountId, Guid.NewGuid());
        context.FailDungeonCleanup = true;
        await Assert.ThrowsAsync<IOException>(() => context.SendAsync(Protocol.Logout));
        Assert.Equal(YachtAction.Disconnect, context.Commands[^1].Action);
        Assert.Null(context.Session.Yacht);
    }

    [Fact]
    public async Task TcpFinally_PeerClosesDuringJoin_DisconnectsThroughTheSamePlayer()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var peer = new TcpClient();
        using var context = new Context();
        context.Sessions.UnbindConnection(context.Session);
        context.ExpectedConnection = null;
        var pending = new TaskCompletionSource<PlayerYachtResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Handler = command => command.Action == YachtAction.Disconnect ? Task.FromResult(context.State()) : pending.Task;
        Task? run = null;

        try
        {
            await peer.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
            TcpClient accepted = await listener.AcceptTcpClientAsync(timeout.Token);
            using var server = new TcpServer(context.Dispatcher, context.Sessions, NullLogger<TcpServer>.Instance);
            run = (Task)typeof(TcpServer).GetMethod("RunSessionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(server, [accepted, timeout.Token])!;
            var writer = new ArrayBufferWriter<byte>();
            PacketCodec.Encode(new Packet(Guid.NewGuid(), Protocol.Resume, JsonSerializer.SerializeToUtf8Bytes(new ResumeRequest(Context.FakeToken))), writer);
            PacketCodec.Encode(new Packet(Guid.NewGuid(), Protocol.JoinYacht, JsonSerializer.SerializeToUtf8Bytes(new JoinYachtRequest())), writer);
            await peer.GetStream().WriteAsync(writer.WrittenMemory, timeout.Token);
            await context.Started.Task.WaitAsync(timeout.Token);
            peer.Dispose();
            Assert.False(run.IsCompleted);
            pending.SetResult(context.State());
            await run.WaitAsync(timeout.Token);
            Assert.Equal(new[] { YachtAction.Join, YachtAction.Disconnect }, context.Commands.Select(command => command.Action));
            Assert.NotEqual(context.Session.ConnectionId, context.ExpectedConnection);
        }
        finally
        {
            peer.Dispose();
            pending.TrySetResult(context.State());
            timeout.Cancel();

            if (run is not null)
                await Record.ExceptionAsync(() => run.WaitAsync(TimeSpan.FromSeconds(10)));
        }
    }

    private sealed class Context : IDisposable
    {
        internal const string FakeToken = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        private readonly TcpClient _client = new();
        private readonly Channel<Packet> _queue;
        internal Guid AccountId { get; } = Guid.NewGuid();
        internal Guid RoomId { get; } = Guid.NewGuid();
        internal Guid TicketId { get; } = Guid.NewGuid();
        internal ClientSession Session { get; }
        internal SessionService Sessions { get; }
        internal RequestDispatcher Dispatcher { get; }
        internal PlayerYachtResult Result { get; set; }
        internal Func<YachtCommand, Task<PlayerYachtResult>>? Handler { get; set; }
        internal List<YachtCommand> Commands { get; } = [];
        internal int Calls => Commands.Count;
        internal Guid? ExpectedConnection { get; set; }
        internal long? ExpectedBinding { get; set; }
        internal bool FailDungeonCleanup { get; set; }
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Context()
        {
            Session = new ClientSession(_client);
            Result = State();
            ExpectedConnection = Session.ConnectionId;
            string hash = Convert.ToHexString(SHA256.HashData(Convert.FromHexString(FakeToken)));
            var values = new Dictionary<string, RedisValue>
            {
                [$"orleans-game:session:account:{AccountId:N}"] = hash,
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
                return Task.FromResult(values.GetValueOrDefault(((RedisKey)args[0]!).ToString(), RedisValue.Null));
            });
            Sessions = new SessionService(Proxy<IConnectionMultiplexer>((_, _) => database));
            IPlayerGrain player = Proxy<IPlayerGrain>((method, args) =>
            {
                if (method.Name == nameof(IPlayerGrain.DisconnectDungeonAsync) && FailDungeonCleanup)
                    return Task.FromException<PlayerDungeonSettlementResult>(new IOException("검증용 던전 정산 오류"));

                Assert.Equal(nameof(IPlayerGrain.YachtAsync), method.Name);
                ExpectedConnection ??= (Guid)args[0]!;
                ExpectedBinding ??= (long)args[1]!;
                Assert.Equal(ExpectedConnection, args[0]);
                Assert.Equal(ExpectedBinding, args[1]);
                var command = Assert.IsType<YachtCommand>(args[2]);
                Commands.Add(command);
                Started.TrySetResult();
                return Handler?.Invoke(command) ?? Task.FromResult(Result);
            });
            IClusterClient cluster = Proxy<IClusterClient>((method, args) =>
            {
                Assert.Equal("GetGrain", method.Name);
                Assert.Equal(AccountId, args[0]);
                return player;
            });
            var accounts = new AccountService(DispatchProxy.Create<IDbContextFactory<GameDbContext>, RequestDispatcherTests.UnusedDependencyProxy>(), new PasswordHasher<Account>());
            Dispatcher = new RequestDispatcher(cluster, accounts, Sessions);
            _queue = (Channel<Packet>)typeof(ClientSession).GetField("_outboundPackets", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Session)!;
            typeof(SessionService).GetMethod("BindConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Sessions, [AccountId, Session]);
        }

        internal PlayerYachtResult State(YachtError error = YachtError.None) => new(ErrorCode.None,
            new(error, YachtMatchStatus.Matched, TicketId, RoomId,
                new(YachtStatus.Playing, 7, 1, AccountId, 2, [1, 2, 3, 4, 5],
                    [new(AccountId, new int?[12], 0, true, TimeSpan.FromMilliseconds(29_500)), new(Guid.NewGuid(), new int?[12], 0, true, null)], null, null, 5)));

        internal OwnedRequest Request(Protocol protocol)
        {
            Guid id = Guid.NewGuid();
            return protocol switch
            {
                Protocol.JoinYacht => new OwnedRequest<JoinYachtRequest>(id, protocol, new()),
                Protocol.GetYacht => new OwnedRequest<GetYachtRequest>(id, protocol, new()),
                Protocol.CancelYacht => new OwnedRequest<CancelYachtRequest>(id, protocol, new(TicketId)),
                Protocol.RollYacht => new OwnedRequest<RollYachtRequest>(id, protocol, new(RoomId, 7, 5)),
                Protocol.ScoreYacht => new OwnedRequest<ScoreYachtRequest>(id, protocol, new(RoomId, 7, YachtScoreCategory.FullHouse)),
                Protocol.LeaveYacht => new OwnedRequest<LeaveYachtRequest>(id, protocol, new(RoomId)),
                Protocol.Logout => new OwnedRequest<LogoutRequest>(id, protocol, new(FakeToken)),
                Protocol.Login => new OwnedRequest<LoginRequest>(id, protocol, new("", "")),
                Protocol.Resume => new OwnedRequest<ResumeRequest>(id, protocol, new(FakeToken)),
                _ => throw new ArgumentOutOfRangeException(nameof(protocol))
            };
        }

        internal async Task<JsonElement> SendAsync(Protocol protocol)
        {
            OwnedRequest request = Request(protocol);
            await Dispatcher.DispatchAsync(Session, request, CancellationToken.None);
            Assert.True(_queue.Reader.TryRead(out Packet packet));
            Assert.Equal(request.Id, packet.Id);
            Assert.Equal(protocol, packet.Protocol);
            using JsonDocument json = JsonDocument.Parse(packet.Payload);
            return json.RootElement.Clone();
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
