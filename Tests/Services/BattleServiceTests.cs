using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OrleansGameServer.Common;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

using OrleansGameServer.Common.Protocol;

public class BattleServiceTests
{
    [Fact]
    public void Constructor_RejectsNull() => Assert.Throws<ArgumentNullException>(() => new BattleService(null!));

    [Theory]
    [InlineData(0, ErrorCode.InvalidBattleRequest)]
    [InlineData(-1, ErrorCode.InvalidBattleRequest)]
    [InlineData(9999, ErrorCode.MonsterNotFound)]
    public async Task InvalidMonster_DoesNotOpenDatabase(int monsterId, ErrorCode expected)
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new BattleService(new CharacterService(factory));
        Assert.Equal(new BattleAttemptResult(expected, null), await service.SimulateAsync(Guid.NewGuid(), monsterId, CancellationToken.None));
        Assert.Equal(0, factory.Calls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9999)]
    [InlineData(2001)]
    public async Task Cancellation_PrecedesValidationAndDatabase(int monsterId)
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new BattleService(new CharacterService(factory));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SimulateAsync(Guid.NewGuid(), monsterId, stop.Token));
        Assert.Equal(0, factory.Calls);
    }

    [Fact]
    public async Task ValidMonster_PropagatesDatabaseFailure()
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new BattleService(new CharacterService(factory));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.SimulateAsync(Guid.NewGuid(), 2001, CancellationToken.None));
        Assert.Same(factory.Failure, error);
        Assert.Equal(1, factory.Calls);
    }

    [Fact]
    public async Task StartFieldHunt_CancelledStartDoesNotReadFormation()
    {
        var factory = new UnexpectedDatabaseFactory();
        var service = new BattleService(new CharacterService(factory));
        var stage = Assert.IsType<FieldHuntStage>(FieldHuntCatalog.Find(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.StartFieldHuntAsync(Guid.NewGuid(), stage, TimeProvider.System, new CancellationToken(true)));
        Assert.Equal(0, factory.Calls);
    }

    [Fact]
    public void PhysicalFormation_UsesFinalStatsWithoutApplyingSubBonusAgain()
    {
        var formation = new PlayerFormationSnapshot(1001, 1002, 1003, 7, 333, 35, 999, 21, 999);
        var monster = new MonsterDefinition(1, "검산용", AttackType.Physical, 120, 25, 999, 5, 999);
        // 피해 30, 반격 4. 마지막 공격에는 반격이 없다.
        Assert.Equal(new BattleResult(BattleOutcome.Victory, 4, 321, 0), BattleService.SimulateFormation(formation, monster));
    }

    [Fact]
    public void MagicFormation_UsesMainAttackTypeAndMagicDefense()
    {
        var formation = new PlayerFormationSnapshot(1003, 1001, 1002, 2, 198, 999, 60, 999, 16);
        var monster = new MonsterDefinition(2, "검산용", AttackType.Magic, 160, 999, 24, 999, 5);
        Assert.Equal(new BattleResult(BattleOutcome.Victory, 3, 182, 0), BattleService.SimulateFormation(formation, monster));
    }

    [Fact]
    public void FormationStats_PreserveLongValues()
    {
        long hp = (long)int.MaxValue + 100;
        var formation = new PlayerFormationSnapshot(1001, null, null, 1, hp, hp, 0, 0, 0);
        var monster = new MonsterDefinition(1, "큰 값", AttackType.Physical, hp - 1, 1, 0, 0, 0);
        Assert.Equal(new BattleResult(BattleOutcome.Victory, 1, hp, 0), BattleService.SimulateFormation(formation, monster));
    }

    [Fact]
    public void SimulateFormation_RejectsNullInputs()
    {
        var formation = new PlayerFormationSnapshot(1001, null, null, 1, 100, 10, 0, 0, 0);
        var monster = new MonsterDefinition(1, "검산용", AttackType.Physical, 10, 1, 0, 0, 0);
        Assert.Throws<ArgumentNullException>(() => BattleService.SimulateFormation(null!, monster));
        Assert.Throws<ArgumentNullException>(() => BattleService.SimulateFormation(formation, null!));
    }

    [Fact]
    public void MissingMainDefinition_IsDataError()
    {
        var formation = new PlayerFormationSnapshot(9999, null, null, 1, 100, 10, 0, 0, 0);
        var monster = new MonsterDefinition(1, "검산용", AttackType.Physical, 10, 1, 0, 0, 0);
        Assert.Throws<InvalidDataException>(() => BattleService.SimulateFormation(formation, monster));
    }

    [PostgresFact]
    public async Task Battle_ReadsCurrentAccountFormationAndGrowthWithoutChangingState()
    {
        var factory = new PostgresTestDatabase();
        var characters = new CharacterService(factory);
        var service = new BattleService(characters);
        Guid accountId = await factory.CreateAccountAsync();
        Guid? otherId = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            otherId = await factory.CreateAccountAsync();
            await PrepareAsync(factory, accountId, timeout.Token);
            await PrepareAsync(factory, otherId.Value, timeout.Token);
            Assert.Equal(ErrorCode.None, (await characters.SetFormationAsync(accountId, 1001, 1002, 1003, 0, timeout.Token)).ErrorCode);
            Assert.Equal(ErrorCode.None, (await characters.SetFormationAsync(otherId.Value, 1001, null, null, 0, timeout.Token)).ErrorCode);
            string before = await ReadStateAsync(factory, accountId, timeout.Token);
            string otherBefore = await ReadStateAsync(factory, otherId.Value, timeout.Token);
            var expected = new BattleAttemptResult(ErrorCode.None, new(BattleOutcome.Victory, 4, 330, 0));
            Assert.Equal(expected, await service.SimulateAsync(accountId, 2001, timeout.Token));
            Assert.Equal(expected, await service.SimulateAsync(accountId, 2001, timeout.Token));
            Assert.Equal(new BattleAttemptResult(ErrorCode.None, new(BattleOutcome.Defeat, 14, 0, 360)), await service.SimulateAsync(accountId, 2003, timeout.Token));
            Assert.Equal(new BattleAttemptResult(ErrorCode.None, new(BattleOutcome.Victory, 5, 296, 0)), await service.SimulateAsync(otherId.Value, 2001, timeout.Token));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
            Assert.Equal(otherBefore, await ReadStateAsync(factory, otherId.Value, timeout.Token));
            Assert.Equal(ErrorCode.None, (await characters.SetFormationAsync(accountId, 1003, 1001, 1002, 1, timeout.Token)).ErrorCode);
            before = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(new BattleAttemptResult(ErrorCode.None, new(BattleOutcome.Victory, 3, 182, 0)), await service.SimulateAsync(accountId, 2002, timeout.Token));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
            Assert.Equal(ErrorCode.None, (await characters.SetFormationAsync(accountId, 1001, 1002, 1003, 2, timeout.Token)).ErrorCode);
            // 테스트 계정의 승급 재료만 준비하고 실제 승급 경로를 사용한다.
            await using (GameDbContext db = factory.CreateDbContext())
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE player_characters SET shard_count = 10 WHERE account_id = {accountId} AND character_id = 1001", timeout.Token);
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE player_wallets SET gold = 10 WHERE account_id = {accountId}", timeout.Token);
            }
            Assert.Equal(ErrorCode.None, (await characters.UpgradeStarAsync(accountId, 1001, 1, timeout.Token)).ErrorCode);
            before = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(new BattleAttemptResult(ErrorCode.None, new(BattleOutcome.Victory, 3, 436, 0)), await service.SimulateAsync(accountId, 2001, timeout.Token));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
            Assert.Equal(otherBefore, await ReadStateAsync(factory, otherId.Value, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);

            if (otherId is Guid id)
                await factory.DeleteAccountAsync(id);
        }
    }

    [PostgresFact]
    public async Task Battle_PropagatesFormationErrorsWithoutGrantingOrChangingData()
    {
        var factory = new PostgresTestDatabase();
        var service = new BattleService(new CharacterService(factory));
        Guid missingId = Guid.NewGuid();
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            string missingBefore = await ReadStateAsync(factory, missingId, timeout.Token);
            Assert.Equal(new BattleAttemptResult(ErrorCode.NotAuthenticated, null), await service.SimulateAsync(missingId, 2001, timeout.Token));
            Assert.Equal(missingBefore, await ReadStateAsync(factory, missingId, timeout.Token));
            string before = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(new BattleAttemptResult(ErrorCode.CharactersNotInitialized, null), await service.SimulateAsync(accountId, 2001, timeout.Token));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
            await PrepareAsync(factory, accountId, timeout.Token);
            before = await ReadStateAsync(factory, accountId, timeout.Token);
            Assert.Equal(new BattleAttemptResult(ErrorCode.FormationNotSet, null), await service.SimulateAsync(accountId, 2001, timeout.Token));
            Assert.Equal(before, await ReadStateAsync(factory, accountId, timeout.Token));
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task StartFieldHunt_UsesSavedFormationAtStart()
    {
        var factory = new PostgresTestDatabase();
        var characters = new CharacterService(factory);
        var service = new BattleService(characters);
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var stage = Assert.IsType<FieldHuntStage>(FieldHuntCatalog.Find(1));
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        try
        {
            var unprepared = await service.StartFieldHuntAsync(accountId, stage, clock, timeout.Token);
            Assert.Equal(ErrorCode.CharactersNotInitialized, unprepared.ErrorCode);
            Assert.Null(unprepared.Combat);

            await PrepareAsync(factory, accountId, timeout.Token);
            Assert.Equal(ErrorCode.None, (await characters.SetFormationAsync(accountId, 1001, null, null, 0, timeout.Token)).ErrorCode);
            var started = await service.StartFieldHuntAsync(accountId, stage, clock, timeout.Token);
            Assert.Equal(ErrorCode.None, started.ErrorCode);
            var combat = Assert.IsType<FieldHuntCombat>(started.Combat);

            Assert.Equal(ErrorCode.None, (await characters.SetFormationAsync(accountId, 1003, null, null, 1, timeout.Token)).ErrorCode);
            clock.Advance(TimeSpan.FromSeconds(1));
            combat.Update();
            Assert.Equal(95L, combat.TargetHp);
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    private static async Task PrepareAsync(PostgresTestDatabase factory, Guid accountId, CancellationToken token)
    {
        Assert.NotNull(await new CharacterService(factory).GetOrCreateAsync(accountId, token));
        Assert.NotNull(await new PlayerService(factory).GetOrCreateAsync(accountId, token));
    }

    // 인증 정보는 읽지 않고 테스트 계정의 게임 상태만 비교한다.
    private static async Task<string> ReadStateAsync(PostgresTestDatabase factory, Guid accountId, CancellationToken token)
    {
        await using GameDbContext db = factory.CreateDbContext();
        return JsonSerializer.Serialize(new
        {
            Granted = await db.Accounts.Where(x => x.Id == accountId).Select(x => (bool?)x.StarterCharactersGranted).SingleOrDefaultAsync(token),
            Formation = await db.PlayerFormations.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == accountId, token),
            Wallet = await db.PlayerWallets.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == accountId, token),
            Characters = await db.PlayerCharacters.AsNoTracking().Where(x => x.AccountId == accountId).OrderBy(x => x.CharacterId).ToArrayAsync(token)
        });
    }

    private sealed class UnexpectedDatabaseFactory : IDbContextFactory<GameDbContext>
    {
        internal int Calls { get; private set; }
        internal InvalidOperationException Failure { get; } = new("테스트용 DB 생성 실패입니다.");
        public GameDbContext CreateDbContext()
        {
            Calls++;
            throw Failure;
        }
        public Task<GameDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
