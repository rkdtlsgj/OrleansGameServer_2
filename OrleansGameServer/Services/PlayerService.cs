using Microsoft.EntityFrameworkCore;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;

namespace OrleansGameServer.Services;


public class PlayerService
{
    private readonly IDbContextFactory<GameDbContext> _dbContextFactory;

    public PlayerService(IDbContextFactory<GameDbContext> dbContextFactory)
    {
        ArgumentNullException.ThrowIfNull(dbContextFactory);
        _dbContextFactory = dbContextFactory;
    }

    // 실제 계정이 존재할 때만 초기 행을 만든다. 재시도·동시 호출이 기존 잔액을 덮어쓰지 않는다.
    public async Task<PlayerSnapshot?> GetOrCreateAsync(Guid accountId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        // 조회부터 충전 저장까지 하나의 작업으로 묶는다.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        PlayerWallet? wallet = await LockOrCreateWalletAsync(db, accountId, cancellationToken);

        if (wallet is null)
            return null;

        WalletRecharge.Apply(wallet, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PlayerSnapshot(wallet.AccountId, wallet.Gold, wallet.Elif, wallet.StarCandy, wallet.DungeonTicket, wallet.DrawPoints);
    }

    // 호출자가 연 트랜잭션 안에서 지갑을 잠근다. 계정이 없으면 지갑도 만들지 않는다.
    internal static async Task<PlayerWallet?> LockOrCreateWalletAsync(GameDbContext db, Guid accountId, CancellationToken cancellationToken)
    {
        // FOR UPDATE: 같은 계정의 다른 변경 요청은 트랜잭션 종료까지 기다린다.
        // 속성 변경을 저장해야 하므로 AsNoTracking()은 사용하지 않는다.
        var query = db.PlayerWallets.FromSqlInterpolated($"""SELECT * FROM player_wallets WHERE account_id = {accountId} FOR UPDATE""");

        PlayerWallet? wallet = await query.SingleOrDefaultAsync(cancellationToken);

        if (wallet is null)
        {
            var initial = new PlayerWallet { AccountId = accountId };

            // 실제 계정이 있을 때만 생성한다.
            // 이미 생성되었다면 기존 재화를 덮어쓰지 않는다.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO player_wallets
                (account_id, gold, elif, star_candy, dungeon_ticket)
            SELECT
                id, {initial.Gold}, {initial.Elif},
                {initial.StarCandy}, {initial.DungeonTicket}
            FROM accounts
            WHERE id = {accountId}
            ON CONFLICT (account_id) DO NOTHING
            """, cancellationToken);

            wallet = await query.SingleOrDefaultAsync(cancellationToken);
        }

        return wallet;
    }
}
