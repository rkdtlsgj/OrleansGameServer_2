using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Orleans;
using Orleans.TestingHost;
using Orleans.Hosting;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Grains;

public sealed class PlayerGrainTests
{
    [Fact]
    public async Task GetPlayerIdAsync_ReturnsTheRequestedAccountIdentity()
    {
        using TestCluster cluster = CreateCluster();

        try
        {
            await cluster.DeployAsync();
            Guid firstId = Guid.NewGuid();
            Guid secondId = Guid.NewGuid();

            Assert.Equal(firstId, await cluster.GrainFactory.GetGrain<IPlayerGrain>(firstId).GetPlayerIdAsync());
            Assert.Equal(secondId, await cluster.GrainFactory.GetGrain<IPlayerGrain>(secondId).GetPlayerIdAsync());
        }
        finally
        {
            await cluster.StopAllSilosAsync();
        }
    }

    [PostgresFact]
    public async Task GetPlayerAsync_PreservesBalancesAcrossHostRestarts()
    {
        // Grain 재생성 후 DB의 값을 읽는지, Orleans 직렬화가 실제 호출에서 동작하는지 함께 검증한다.
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        try
        {
            for (int run = 0; run < 2; run++)
            {
                using TestCluster cluster = CreateCluster();
                try
                {
                    await cluster.DeployAsync();
                    PlayerSnapshot player = Assert.IsType<PlayerSnapshot>(
                        await cluster.GrainFactory.GetGrain<IPlayerGrain>(accountId).GetPlayerAsync());
                    Assert.Equal(run == 0 ? new PlayerSnapshot(accountId, 0, 0, 20, 3, 0)
                        : new PlayerSnapshot(accountId, 37, 11, 9, 2, 150), player);
                    Assert.Null(await cluster.GrainFactory.GetGrain<IPlayerGrain>(Guid.NewGuid()).GetPlayerAsync());

                    if (run == 0)
                    {
                        await using GameDbContext db = factory.CreateDbContext();
                        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE player_wallets SET gold=37, elif=11, star_candy=9, dungeon_ticket=2, draw_points=150 WHERE account_id={accountId}");
                    }
                }
                finally
                {
                    await cluster.StopAllSilosAsync();
                }
            }
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [PostgresFact]
    public async Task GetCharacters_PreservesProgressAcrossHostRestarts()
    {
        // 잘못된 계정 키 전달, 재시작 시 초기화, 스냅샷 필드 누락을 함께 검출한다.
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        Guid? otherAccountId = null;
        PlayerCharacterSnapshot[] initial =
        [
            new(1001, "임시 수호자", 1, 1, 1, 0, 300, 30, 0, 20, 10),
            new(1002, "임시 사수", 1, 2, 2, 0, 180, 50, 0, 8, 8),
            new(1003, "임시 마법사", 1, 3, 3, 0, 150, 0, 60, 5, 15)
        ];

        try
        {
            otherAccountId = await factory.CreateAccountAsync();
            for (int run = 0; run < 2; run++)
            {
                using TestCluster cluster = CreateCluster();
                try
                {
                    await cluster.DeployAsync();
                    IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(accountId);
                    PlayerCharacterSnapshot[] expected = run == 0 ? initial :
                    [
                        new(1001, "임시 수호자", 7, 1, 4, 23, 615, 61, 0, 41, 20),
                        initial[1],
                        initial[2]
                    ];

                    PlayerCharacterSnapshot[]? actual = await player.GetCharactersAsync();
                    Assert.NotNull(actual);
                    Assert.Equal(expected, actual);

                    PlayerCharacterSnapshot[]? other = await cluster.GrainFactory
                        .GetGrain<IPlayerGrain>(otherAccountId.Value).GetCharactersAsync();
                    Assert.NotNull(other);
                    Assert.Equal(initial, other);
                    Assert.Null(await cluster.GrainFactory
                        .GetGrain<IPlayerGrain>(Guid.NewGuid()).GetCharactersAsync());

                    await using GameDbContext db = factory.CreateDbContext();
                    Assert.True(await db.Accounts.Where(x => x.Id == accountId)
                        .Select(x => x.StarterCharactersGranted).SingleAsync());
                    Assert.True(await db.Accounts.Where(x => x.Id == otherAccountId.Value)
                        .Select(x => x.StarterCharactersGranted).SingleAsync());

                    if (run == 0)
                    {
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            UPDATE player_characters SET level = 7, current_star = 4, shard_count = 23
                            WHERE account_id = {accountId} AND character_id = 1001
                            """);
                    }
                }
                finally
                {
                    await cluster.StopAllSilosAsync();
                }
            }
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);

            if (otherAccountId is Guid otherId)
                await factory.DeleteAccountAsync(otherId);
        }
    }

    [Fact]
    public async Task UpgradeCharacterStarAsync_ReturnsInputErrorsWithoutDatabaseWork()
    {
        // 실제 Grain 호출로 인수 전달과 오류 결과의 Orleans 직렬화를 검증한다.
        using TestCluster cluster = CreateCluster();
        try
        {
            await cluster.DeployAsync();
            IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(Guid.NewGuid());
            Assert.Equal(new CharacterUpgradeResult(ErrorCode.InvalidCharacterRequest, null, null),
                await player.UpgradeCharacterStarAsync(0, 1));
            Assert.Equal(new CharacterUpgradeResult(ErrorCode.InvalidCharacterRequest, null, null),
                await player.UpgradeCharacterStarAsync(1001, 6));
            Assert.Equal(new CharacterUpgradeResult(ErrorCode.CharacterNotFound, null, null),
                await player.UpgradeCharacterStarAsync(9999, 1));
        }
        finally
        {
            await cluster.StopAllSilosAsync();
        }
    }

    [PostgresFact]
    public async Task UpgradeCharacterStarAsync_RetryAfterHostRestartDoesNotChargeAgain()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            // 명시적인 테스트 DB에서 이번 테스트가 만든 계정만 준비한다.
            await new CharacterService(factory).GetOrCreateAsync(accountId, timeout.Token);
            await new PlayerService(factory).GetOrCreateAsync(accountId, timeout.Token);
            await using (GameDbContext db = factory.CreateDbContext())
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE player_characters SET level = 7, current_star = 1, shard_count = 30
                    WHERE account_id = {accountId} AND character_id = 1001;
                    UPDATE player_wallets SET gold = 30 WHERE account_id = {accountId};
                    """, timeout.Token);
            }

            for (int run = 0; run < 2; run++)
            {
                using TestCluster cluster = CreateCluster();
                try
                {
                    await cluster.DeployAsync();
                    IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(accountId);

                    if (run == 0)
                    {
                        // 성공 응답을 소비하지 않은 뒤 같은 요청을 재전송한다.
                        // 실제 TCP 유실을 재현하는 테스트는 아니다.
                        _ = await player.UpgradeCharacterStarAsync(1001, 1);
                    }
                    else
                    {
                        Assert.Equal(new CharacterUpgradeResult(ErrorCode.CharacterStarMismatch, null, null),
                            await player.UpgradeCharacterStarAsync(1001, 1));
                    }

                    PlayerCharacterSnapshot[]? characters = await player.GetCharactersAsync();
                    Assert.NotNull(characters);
                    Assert.Equal(new PlayerCharacterSnapshot(1001, "임시 수호자", 7, 1, 2, 20,
                        405, 40, 0, 27, 13), Assert.Single(characters, x => x.CharacterId == 1001));
                    PlayerSnapshot wallet = Assert.IsType<PlayerSnapshot>(await player.GetPlayerAsync());
                    Assert.Equal(20L, wallet.Gold);
                }
                finally
                {
                    await cluster.StopAllSilosAsync();
                }
            }
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [Fact]
    public async Task DrawCharacterAsync_ReturnsInputErrorWithoutDatabaseWork()
    {
        using TestCluster cluster = CreateCluster();
        try
        {
            await cluster.DeployAsync();
            IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(Guid.NewGuid());

            Assert.Equal(new CharacterAcquisitionResult(ErrorCode.InvalidDrawRequest, null),
                await player.DrawCharacterAsync(Guid.Empty));
        }
        finally
        {
            await cluster.StopAllSilosAsync();
        }
    }

    [Fact]
    public async Task ExchangeCharacterAsync_ReturnsInputErrorsWithoutDatabaseWork()
    {
        using TestCluster cluster = CreateCluster();
        try
        {
            await cluster.DeployAsync();
            IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(Guid.NewGuid());
            var expected = new CharacterAcquisitionResult(ErrorCode.InvalidExchangeRequest, null);

            Assert.Equal(expected, await player.ExchangeCharacterAsync(Guid.Empty, 1003));
            Guid exchangeId = Guid.CreateVersion7();
            Assert.Equal(expected, await player.ExchangeCharacterAsync(exchangeId, 0));
            Assert.Equal(expected, await player.ExchangeCharacterAsync(exchangeId, 1004));
        }
        finally
        {
            await cluster.StopAllSilosAsync();
        }
    }

    [PostgresFact]
    public async Task Acquisition_RetryAfterHostRestartPreservesResultsAndBalances()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        Guid drawId = Guid.CreateVersion7();
        Guid exchangeId = Guid.CreateVersion7();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            // 전용 테스트 DB에서 이번 테스트가 만든 계정만 준비한다.
            await new CharacterService(factory).GetOrCreateAsync(accountId, timeout.Token);
            await new PlayerService(factory).GetOrCreateAsync(accountId, timeout.Token);
            await using (GameDbContext db = factory.CreateDbContext())
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE player_wallets SET gold = 37, elif = 10, draw_points = 150,
                        star_candy = 9, dungeon_ticket = 2 WHERE account_id = {accountId};
                    UPDATE player_characters SET shard_count = 30 WHERE account_id = {accountId};
                    """, timeout.Token);
            }

            CharacterAcquisitionResult? firstDraw = null;
            CharacterAcquisitionResult expectedExchange = new(ErrorCode.None,
                new CharacterAcquisitionSnapshot(exchangeId, 1003, false, 20, 0, 0, 100));

            for (int run = 0; run < 2; run++)
            {
                using TestCluster cluster = CreateCluster();
                try
                {
                    await cluster.DeployAsync();
                    IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(accountId);

                    CharacterAcquisitionResult draw = await player.DrawCharacterAsync(drawId);

                    if (run == 0)
                        firstDraw = draw;
                    else
                        Assert.Equal(firstDraw, draw);

                    CharacterAcquisitionSnapshot acquisition = Assert.IsType<CharacterAcquisitionSnapshot>(draw.Acquisition);
                    long drawShards = acquisition.CharacterId switch
                    {
                        1001 => 1,
                        1002 => 5,
                        1003 => 20,
                        _ => throw new InvalidOperationException("허용하지 않은 캐릭터가 뽑혔습니다.")
                    };
                    Assert.Equal(new CharacterAcquisitionResult(ErrorCode.None,
                        new CharacterAcquisitionSnapshot(drawId, acquisition.CharacterId, false, drawShards, 10, 1, 0)), draw);
                    Assert.Equal(expectedExchange, await player.ExchangeCharacterAsync(exchangeId, 1003));

                    // 재시작 뒤에도 종류나 교환 대상을 바꿔 기존 성공을 덮어쓸 수 없다.
                    Assert.Equal(new CharacterAcquisitionResult(ErrorCode.AcquisitionRequestConflict, null),
                        await player.ExchangeCharacterAsync(drawId, 1003));
                    Assert.Equal(new CharacterAcquisitionResult(ErrorCode.AcquisitionRequestConflict, null),
                        await player.DrawCharacterAsync(exchangeId));
                    Assert.Equal(new CharacterAcquisitionResult(ErrorCode.AcquisitionRequestConflict, null),
                        await player.ExchangeCharacterAsync(exchangeId, 1002));

                    // 조회 시 자동 충전이 개입하지 않도록 저장된 값을 직접 검사한다.
                    await using GameDbContext db = factory.CreateDbContext();
                    PlayerWallet wallet = await db.PlayerWallets.AsNoTracking()
                        .SingleAsync(x => x.AccountId == accountId, timeout.Token);
                    Assert.Equal((37L, 0L, 51L, 9L, 2L),
                        (wallet.Gold, wallet.Elif, wallet.DrawPoints, wallet.StarCandy, wallet.DungeonTicket));

                    PlayerCharacter[] characters = await db.PlayerCharacters.AsNoTracking()
                        .Where(x => x.AccountId == accountId).OrderBy(x => x.CharacterId).ToArrayAsync(timeout.Token);
                    Assert.Equal(new[] { 1001, 1002, 1003 }, characters.Select(x => x.CharacterId));
                    foreach (PlayerCharacter character in characters)
                    {
                        long expectedShards = 30
                            + (character.CharacterId == acquisition.CharacterId ? drawShards : 0)
                            + (character.CharacterId == 1003 ? 20 : 0);
                        Assert.Equal(expectedShards, character.ShardCount);
                        Assert.Equal(1, character.Level);
                        Assert.Equal(character.CharacterId - 1000, character.CurrentStar);
                    }

                    CharacterAcquisition[] records = await db.CharacterAcquisitions.AsNoTracking()
                        .Where(x => x.AccountId == accountId).ToArrayAsync(timeout.Token);
                    Assert.Equal(2, records.Length);
                    Assert.Equal(CharacterAcquisitionType.Draw,
                        Assert.Single(records, x => x.OperationId == drawId).AcquisitionType);
                    Assert.Equal(CharacterAcquisitionType.Exchange,
                        Assert.Single(records, x => x.OperationId == exchangeId).AcquisitionType);
                }
                finally
                {
                    await cluster.StopAllSilosAsync();
                }
            }
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    [Fact]
    public async Task SetFormationAsync_RejectsInvalidSelectionWithoutDatabaseWork()
    {
        using TestCluster cluster = CreateCluster();
        try
        {
            await cluster.DeployAsync();
            IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(Guid.NewGuid());
            var expected = new PlayerFormationResult(ErrorCode.InvalidFormationRequest, null);

            Assert.Equal(expected, await player.SetFormationAsync(0, null, null, 0));
            Assert.Equal(expected, await player.SetFormationAsync(1001, 0, null, 0));
            Assert.Equal(expected, await player.SetFormationAsync(1001, null, -1, 0));
            Assert.Equal(expected, await player.SetFormationAsync(1001, 1001, null, 0));
            Assert.Equal(expected, await player.SetFormationAsync(1001, 1002, 1002, 0));
            Assert.Equal(expected, await player.SetFormationAsync(1001, null, 1003, -1));
        }
        finally
        {
            await cluster.StopAllSilosAsync();
        }
    }

    [PostgresFact]
    public async Task Formation_RestartPreservesSelectionAndRecalculatesStats()
    {
        var factory = new PostgresTestDatabase();
        Guid accountId = await factory.CreateAccountAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            Assert.NotNull(await new CharacterService(factory).GetOrCreateAsync(accountId, timeout.Token));
            Assert.NotNull(await new PlayerService(factory).GetOrCreateAsync(accountId, timeout.Token));
            await using (GameDbContext db = factory.CreateDbContext())
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE player_wallets SET gold = 40 WHERE account_id = {accountId};
                    UPDATE player_characters SET current_star = 4, shard_count = 80 WHERE account_id = {accountId} AND character_id = 1003;
                    """, timeout.Token);
            }

            var before = new PlayerFormationResult(ErrorCode.None, new PlayerFormationSnapshot(1002, 1001, 1003, 1, 230, 53, 8, 10, 11));
            var after = new PlayerFormationResult(ErrorCode.None, new PlayerFormationSnapshot(1002, 1001, 1003, 1, 235, 53, 10, 10, 11));
            for (int run = 0; run < 2; run++)
            {
                using TestCluster cluster = CreateCluster();
                try
                {
                    await cluster.DeployAsync();
                    IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(accountId);

                    if (run == 0)
                    {
                        Assert.Equal(new PlayerFormationResult(ErrorCode.FormationNotSet, null), await player.GetFormationAsync());
                        Assert.Equal(before, await player.SetFormationAsync(1002, 1001, 1003, 0));
                        Assert.Equal(ErrorCode.None, (await player.UpgradeCharacterStarAsync(1003, 4)).ErrorCode);
                    }

                    Assert.Equal(after, await player.GetFormationAsync());
                    Assert.Equal(new PlayerFormationResult(ErrorCode.FormationVersionMismatch, null), await player.SetFormationAsync(1002, 1001, 1003, 0));
                    Assert.Equal(after, await player.SetFormationAsync(1002, 1001, 1003, 1));

                    // 다른 계정 키에 현재 편성 정보가 섞이지 않아야 한다.
                    IPlayerGrain missingPlayer = cluster.GrainFactory.GetGrain<IPlayerGrain>(Guid.NewGuid());
                    Assert.Equal(new PlayerFormationResult(ErrorCode.NotAuthenticated, null), await missingPlayer.GetFormationAsync());
                    Assert.Equal(new PlayerFormationResult(ErrorCode.NotAuthenticated, null), await missingPlayer.SetFormationAsync(1002, 1001, 1003, 0));
                }
                finally
                {
                    await cluster.StopAllSilosAsync();
                }
            }

            await using GameDbContext check = factory.CreateDbContext();
            Assert.Equal(0L, (await check.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == accountId, timeout.Token)).Gold);
            PlayerCharacter upgraded = await check.PlayerCharacters.AsNoTracking().SingleAsync(x => x.AccountId == accountId && x.CharacterId == 1003, timeout.Token);
            Assert.Equal(5, upgraded.CurrentStar);
            Assert.Equal(0L, upgraded.ShardCount);
        }
        finally
        {
            await factory.DeleteAccountAsync(accountId);
        }
    }

    private static TestCluster CreateCluster()
    {
        var builder = new TestClusterBuilder(1);
        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Logging:EventLog:LogLevel:Default"] = "None" }));
        builder.AddSiloBuilderConfigurator<PlayerSiloConfiguration>();
        return builder.Build();
    }

    [Fact]
    public async Task SimulateBattleAsync_RejectsInvalidMonsterWithoutDatabaseWork()
    {
        using TestCluster cluster = CreateCluster();
        try
        {
            await cluster.DeployAsync();
            IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(Guid.NewGuid());
            Assert.Equal(new PlayerBattleResult(ErrorCode.InvalidBattleRequest, null), await player.SimulateBattleAsync(0));
            Assert.Equal(new PlayerBattleResult(ErrorCode.InvalidBattleRequest, null), await player.SimulateBattleAsync(-1));
            Assert.Equal(new PlayerBattleResult(ErrorCode.MonsterNotFound, null), await player.SimulateBattleAsync(int.MaxValue));
        }
        finally
        {
            await cluster.StopAllSilosAsync();
        }
    }

    [Fact]
    public async Task BattleStageAsync_RejectsInvalidInputWithoutDatabaseWork()
    {
        using TestCluster cluster = CreateCluster();
        try
        {
            await cluster.DeployAsync();
            IPlayerGrain player = cluster.GrainFactory.GetGrain<IPlayerGrain>(Guid.NewGuid());
            var expected = new PlayerStageBattleResult(ErrorCode.InvalidStageRequest, null);
            Assert.Equal(expected, await player.BattleStageAsync(Guid.Empty, 1));
            Assert.Equal(expected, await player.BattleStageAsync(Guid.NewGuid(), 0));
            Assert.Equal(expected, await player.BattleStageAsync(Guid.NewGuid(), -1));
        }
        finally
        {
            await cluster.StopAllSilosAsync();
        }
    }

    public sealed class PlayerSiloConfiguration : ISiloConfigurator
    {
        public void Configure(ISiloBuilder siloBuilder)
        {
            // ID 조회는 DB를 열지 않는다. 재화·캐릭터 통합 테스트만 명시적 연결 설정을 사용한다.
            string connection = Environment.GetEnvironmentVariable("ORLEANS_GAME_TEST_POSTGRES")
                ?? "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Timeout=1";
            siloBuilder.ConfigureServices(services =>
            {
                services.AddDbContextFactory<GameDbContext>(options => options.UseNpgsql(connection));
                services.AddSingleton<PlayerService>();
                services.AddSingleton<CharacterService>();
                services.AddSingleton<BattleService>();
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton<StageService>();
                services.AddSingleton<FieldHuntRewardService>();
                services.AddSingleton<DungeonService>();
            });
        }
    }
}
