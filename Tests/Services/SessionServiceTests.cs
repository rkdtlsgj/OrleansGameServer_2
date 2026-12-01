using System.Net.Sockets;
using System.Security.Cryptography;
using OrleansGameServer.Networking;
using OrleansGameServer.Services;
using StackExchange.Redis;

namespace OrleansGameServer.Tests.Services;

public sealed class SessionServiceTests
{
    [RedisFact]
    public async Task Authentication_FollowsCurrentConnectionTokenAndExpiry()
    {
        // 실제 Redis를 쓰되 임의 ID의 키만 생성·정리한다. 기존 계정과 PostgreSQL은 건드리지 않는다.
        using var redis = await ConnectionMultiplexer.ConnectAsync(
            Environment.GetEnvironmentVariable("ORLEANS_GAME_TEST_REDIS")!);
        IDatabase database = redis.GetDatabase();
        var service = new SessionService(redis);
        Guid accountId = Guid.NewGuid();
        RedisKey accountKey = $"orleans-game:session:account:{accountId:N}";
        var ownedKeys = new HashSet<RedisKey> { accountKey };
        using var firstClient = new TcpClient();
        using var secondClient = new TcpClient();
        var first = new ClientSession(firstClient);
        var second = new ClientSession(secondClient);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        try
        {
            Assert.Null(await service.GetAuthenticatedAccountIdAsync(first, timeout.Token));

            string firstToken = await service.CreateSessionAsync(accountId, first, timeout.Token);
            ownedKeys.Add(TokenKey(firstToken));
            Assert.Equal(accountId, await service.GetAuthenticatedAccountIdAsync(first, timeout.Token));

            string secondToken = await service.CreateSessionAsync(accountId, second, timeout.Token);
            ownedKeys.Add(TokenKey(secondToken));
            Assert.Null(await service.GetAuthenticatedAccountIdAsync(first, timeout.Token));
            Assert.Equal(accountId, await service.GetAuthenticatedAccountIdAsync(second, timeout.Token));

            Assert.False(await service.LogoutSessionAsync(firstToken, second, timeout.Token));
            Assert.Equal(accountId, await service.GetAuthenticatedAccountIdAsync(second, timeout.Token));
            Assert.True(await service.LogoutSessionAsync(secondToken, second, timeout.Token));
            Assert.Null(await service.GetAuthenticatedAccountIdAsync(second, timeout.Token));

            string nextToken = await service.CreateSessionAsync(accountId, second, timeout.Token);
            RedisKey tokenKey = TokenKey(nextToken);
            ownedKeys.Add(tokenKey);

            // 역방향 토큰 매핑이 다른 계정을 가리키면 메모리 연결이 남아 있어도 인증하지 않는다.
            await database.StringSetAsync(tokenKey, Guid.NewGuid().ToString("N"), TimeSpan.FromMinutes(1));
            Assert.Null(await service.GetAuthenticatedAccountIdAsync(second, timeout.Token));
            await database.StringSetAsync(tokenKey, accountId.ToString("N"), TimeSpan.FromMinutes(1));
            Assert.Equal(accountId, await service.GetAuthenticatedAccountIdAsync(second, timeout.Token));

            // 실제 시간 대기 대신 이 테스트가 만든 계정 키만 즉시 만료시킨다.
            Assert.True(await database.KeyExpireAsync(accountKey, TimeSpan.Zero));
            Assert.Null(await service.GetAuthenticatedAccountIdAsync(second, timeout.Token));
        }
        finally
        {
            service.UnbindConnection(first);
            service.UnbindConnection(second);
            first.Close();
            second.Close();
            await database.KeyDeleteAsync(ownedKeys.ToArray());
        }
    }

    private static RedisKey TokenKey(string token)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Convert.FromHexString(token)));
        return $"orleans-game:session:token:{hash}";
    }
}

// 외부 저장소 없는 기본 테스트 실행을 유지한다. 명시적으로 테스트 Redis를 지정할 때만 실행한다.
internal sealed class RedisFactAttribute : FactAttribute
{
    public RedisFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ORLEANS_GAME_TEST_REDIS")))
            Skip = "통합 테스트를 실행하려면 ORLEANS_GAME_TEST_REDIS를 지정하세요.";
    }
}
