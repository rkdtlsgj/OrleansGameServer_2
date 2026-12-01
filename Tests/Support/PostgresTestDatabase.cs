using Microsoft.EntityFrameworkCore;
using OrleansGameServer.Data;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace OrleansGameServer.Tests.Support;

// 이미 마이그레이션한 테스트 전용 DB만 사용한다. 스키마 생성·삭제는 테스트에서 수행하지 않는다.
internal sealed class PostgresTestDatabase : IDbContextFactory<GameDbContext>
{
    private readonly DbContextOptions<GameDbContext> _options;

    internal PostgresTestDatabase(params IInterceptor[] interceptors)
    {
        _options = new DbContextOptionsBuilder<GameDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("ORLEANS_GAME_TEST_POSTGRES")
                ?? throw new InvalidOperationException("테스트 PostgreSQL 설정이 필요합니다."))
            .AddInterceptors(interceptors)
            .Options;
    }

    public GameDbContext CreateDbContext() => new(_options);

    internal async Task<Guid> CreateAccountAsync()
    {
        await using GameDbContext db = CreateDbContext();
        string name = "wallet_" + Guid.NewGuid().ToString("N")[..12];
        var account = new Account { UserName = name, NormalizedUserName = name.ToUpperInvariant(), PasswordHash = "test-only-unused" };
        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        return account.Id;
    }

    internal async Task DeleteAccountAsync(Guid accountId)
    {
        await using GameDbContext db = CreateDbContext();

        // 두 필드 사냥 테이블은 한 마이그레이션으로 생성된다.
        bool hasFieldHunt = await db.Database.SqlQueryRaw<bool>(
            "SELECT to_regclass('public.field_hunt_clear_receipts') IS NOT NULL AS \"Value\"").SingleAsync();

        if (hasFieldHunt)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM public.field_hunt_clear_receipts WHERE account_id = {accountId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM public.field_hunt_progress WHERE account_id = {accountId}");
        }

        // 던전 마이그레이션이 있는 테스트 DB에서는 이 계정의 입장 기록부터 정리한다.
        bool hasDungeonRuns = await db.Database.SqlQueryRaw<bool>(
            "SELECT to_regclass('public.dungeon_runs') IS NOT NULL AS \"Value\"").SingleAsync();

        if (hasDungeonRuns)
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM public.dungeon_runs WHERE account_id = {accountId}");

        // 이 테스트가 만든 계정의 전투 기록과 진행도만 정리한다.
        bool hasStageBattles = await db.Database.SqlQueryRaw<bool>(
            "SELECT to_regclass('public.stage_battles') IS NOT NULL AS \"Value\"").SingleAsync();

        if (hasStageBattles)
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM stage_battles WHERE account_id = {accountId}");

        bool hasStageProgress = await db.Database.SqlQueryRaw<bool>(
            "SELECT to_regclass('public.player_stage_progress') IS NOT NULL AS \"Value\"").SingleAsync();

        if (hasStageProgress)
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM player_stage_progress WHERE account_id = {accountId}");

        // 이 테스트 계정의 성공 기록을 먼저 지워 Restrict FK를 유지하며 정리한다.
        bool hasAcquisitions = await db.Database.SqlQueryRaw<bool>(
            "SELECT to_regclass('public.character_acquisitions') IS NOT NULL AS \"Value\"").SingleAsync();

        if (hasAcquisitions)
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM character_acquisitions WHERE account_id = {accountId}");

        // 편성이 캐릭터를 참조하므로 이 테스트 계정의 편성을 먼저 정리한다.
        bool hasFormations = await db.Database.SqlQueryRaw<bool>(
            "SELECT to_regclass('public.player_formations') IS NOT NULL AS \"Value\"").SingleAsync();

        if (hasFormations)
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM player_formations WHERE account_id = {accountId}");

        // 새 FK가 있으므로 이 테스트가 만든 보유 행부터 정리한다.
        bool hasCharacters = await db.Database.SqlQueryRaw<bool>(
            "SELECT to_regclass('public.player_characters') IS NOT NULL AS \"Value\"").SingleAsync();

        if (hasCharacters)
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM player_characters WHERE account_id = {accountId}");

        // 최초 TDD 실행에서는 accounts 마이그레이션만 적용되어 있을 수도 있다.
        bool hasWallets = await db.Database.SqlQueryRaw<bool>(
            "SELECT to_regclass('public.player_wallets') IS NOT NULL AS \"Value\"").SingleAsync();

        if (hasWallets)
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM player_wallets WHERE account_id = {accountId}");

        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM accounts WHERE id = {accountId}");
    }
}

internal sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ORLEANS_GAME_TEST_POSTGRES")))
            Skip = "통합 테스트를 실행하려면 ORLEANS_GAME_TEST_POSTGRES를 지정하세요.";
    }
}
