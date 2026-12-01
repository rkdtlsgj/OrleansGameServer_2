using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public sealed class AccountServiceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CanceledRequest_DoesNotStartDatabaseWork(bool register)
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new AccountService(factory, new PasswordHasher<Account>());
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        // 테스트 전용 임의 값이며 실제 계정을 만들거나 DB에 연결하지 않는다.
        string password = Guid.NewGuid().ToString("N");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            if (register)
                await service.RegisterAsync(new RegisterRequest("test_user", password), stop.Token);
            else
                await service.AuthenticateAsync(new LoginRequest("test_user", password), stop.Token);
        });
        Assert.Equal(0, factory.Calls);
    }

    private sealed class UnexpectedDatabaseFactory : IDbContextFactory<GameDbContext>
    {
        internal int Calls { get; private set; }

        public GameDbContext CreateDbContext()
        {
            Calls++;
            throw new InvalidOperationException("취소된 요청이 DB 작업을 시작했습니다.");
        }

        public Task<GameDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(CreateDbContext());
        }
    }
}
