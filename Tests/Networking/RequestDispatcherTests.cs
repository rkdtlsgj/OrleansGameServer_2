using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Orleans;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Networking;
using OrleansGameServer.Services;
using StackExchange.Redis;

namespace OrleansGameServer.Tests.Networking;

public sealed class RequestDispatcherTests
{
    [Theory]
    [InlineData(Protocol.GetCharacters)]
    [InlineData(Protocol.UpgradeCharacterStar)]
    [InlineData(Protocol.DrawCharacter)]
    [InlineData(Protocol.ExchangeCharacter)]
    [InlineData(Protocol.GetFormation)]
    [InlineData(Protocol.SetFormation)]
    [InlineData(Protocol.SimulateBattle)]
    public async Task DispatchAsync_RejectsUnauthenticatedCharacterRequests(Protocol protocol)
    {
        // 외부 저장소와 Grain 호출은 허용하지 않되, 실제 인증 서비스와 처리기를 실행한다.
        var sessions = new SessionService(
            DispatchProxy.Create<IConnectionMultiplexer, UnusedDependencyProxy>());
        var accounts = new AccountService(
            DispatchProxy.Create<IDbContextFactory<GameDbContext>, UnusedDependencyProxy>(),
            new PasswordHasher<Account>());
        var dispatcher = new RequestDispatcher(
            DispatchProxy.Create<IClusterClient, UnusedDependencyProxy>(), accounts, sessions);
        using var client = new TcpClient();
        var session = new ClientSession(client);
        Guid requestId = Guid.NewGuid();
        OwnedRequest request = protocol switch
        {
            Protocol.GetCharacters => new OwnedRequest<GetCharactersRequest>(
                requestId, protocol, new GetCharactersRequest()),
            Protocol.UpgradeCharacterStar => new OwnedRequest<UpgradeCharacterStarRequest>(
                requestId, protocol, new UpgradeCharacterStarRequest(1001, 1)),
            Protocol.DrawCharacter => new OwnedRequest<DrawCharacterRequest>(
                requestId, protocol, new DrawCharacterRequest(Guid.CreateVersion7())),
            Protocol.ExchangeCharacter => new OwnedRequest<ExchangeCharacterRequest>(
                requestId, protocol, new ExchangeCharacterRequest(Guid.CreateVersion7(), 1003)),
            Protocol.GetFormation => new OwnedRequest<GetFormationRequest>(requestId, protocol, new GetFormationRequest()),
            Protocol.SetFormation => new OwnedRequest<SetFormationRequest>(requestId, protocol, new SetFormationRequest(1001, null, 1003, 0)),
            Protocol.SimulateBattle => new OwnedRequest<SimulateBattleRequest>(requestId, protocol, new SimulateBattleRequest(2001)),
            _ => throw new InvalidOperationException("검사할 캐릭터 요청이 아닙니다.")
        };

        try
        {
            await dispatcher.DispatchAsync(session, request, CancellationToken.None);

            // 기존 ClientSessionTests와 같은 접근: 제품 코드에 큐 조회용 테스트 API를 추가하지 않는다.
            var queue = (Channel<Packet>)typeof(ClientSession)
                .GetField("_outboundPackets", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(session)!;
            Assert.True(queue.Reader.TryRead(out Packet packet));
            Assert.Equal(requestId, packet.Id);
            Assert.Equal(protocol, packet.Protocol);
            using JsonDocument json = JsonDocument.Parse(packet.Payload);
            Assert.False(json.RootElement.GetProperty("Ok").GetBoolean());
            Assert.Equal("NotAuthenticated", json.RootElement.GetProperty("ErrorCode").GetString());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("Data").ValueKind);
            Assert.False(queue.Reader.TryRead(out _));
            Assert.False(session.IsClosed);
        }
        finally
        {
            session.Close();
        }
    }

    public class UnusedDependencyProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            // SessionService 생성은 핸들만 얻는다. 실제 Redis 명령은 미인증 경로에서 실행되면 안 된다.
            if (targetMethod?.Name == nameof(IConnectionMultiplexer.GetDatabase)
                && targetMethod.ReturnType == typeof(IDatabase))
                return Create<IDatabase, UnusedDependencyProxy>();

            throw new InvalidOperationException($"미인증 요청에서 외부 의존성이 호출됐습니다: {targetMethod?.Name}");
        }
    }
}
