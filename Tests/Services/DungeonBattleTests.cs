using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using OrleansGameServer.Tests.Support;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

public class DungeonBattleTests
{
    [Theory]
    [InlineData(true, false, false, ErrorCode.NotAuthenticated)]
    [InlineData(false, true, false, ErrorCode.InvalidDungeonRequest)]
    [InlineData(false, false, true, ErrorCode.InvalidDungeonRequest)]
    public async Task Battle_InvalidIdentityDoesNotOpenDatabase(bool emptyAccount, bool emptyRun, bool emptyConnection, ErrorCode expected)
    {
        var service = new DungeonService(new NoDatabase(), TimeProvider.System);
        var result = await service.BattleAsync(emptyAccount ? Guid.Empty : Guid.NewGuid(), emptyRun ? Guid.Empty : Guid.NewGuid(),
            emptyConnection ? Guid.Empty : Guid.NewGuid(), new DungeonCombatSession(), CancellationToken.None);
        Assert.Equal(expected, result.ErrorCode);
        Assert.Null(result.Settlement);
    }

    [Fact]
    public async Task Battle_CancellationPrecedesValidation()
    {
        var service = new DungeonService(new NoDatabase(), TimeProvider.System);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.BattleAsync(Guid.Empty, Guid.Empty, Guid.Empty, new DungeonCombatSession(), new CancellationToken(true)));
    }

    [Fact]
    public async Task Battle_PollUsesServerTimeForMovementHitsAndContactsWithoutOpeningDatabase()
    {
        var clock = new FakeTimeProvider();
        var combat = CreateCombat(clock, 2001, 333);
        var session = new DungeonCombatSession { Current = combat };
        var service = new DungeonService(new NoDatabase(), clock);

        async Task PollAsync(int moveMs)
        {
            clock.Advance(TimeSpan.FromMilliseconds(moveMs));
            var update = await service.BattleAsync(combat.AccountId, combat.RunId, combat.ConnectionId, session, CancellationToken.None);
            Assert.Equal(ErrorCode.None, update.ErrorCode);
            Assert.Same(combat, update.Combat);
            Assert.Null(update.Settlement);

            var state = (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.PlayerHp, combat.MonsterHp, combat.TargetSlot, combat.IsAirborne);
            var monsters = combat.AliveMonsters;
            var hit = combat.LastMonsterHit;
            var hits = combat.LastMonsterHits;
            var recent = combat.RecentMonsterHits;
            long cooldown = combat.SkillCooldownRemainingMs;
            var repeated = await service.BattleAsync(combat.AccountId, combat.RunId, combat.ConnectionId, session, CancellationToken.None);
            Assert.Equal(ErrorCode.None, repeated.ErrorCode);
            Assert.Same(combat, repeated.Combat);
            Assert.Null(repeated.Settlement);
            Assert.Equal(state, (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.PlayerHp, combat.MonsterHp, combat.TargetSlot, combat.IsAirborne));
            Assert.Equal(monsters, combat.AliveMonsters);
            Assert.Equal(hit, combat.LastMonsterHit);
            Assert.Same(hits, combat.LastMonsterHits);
            Assert.Same(recent, combat.RecentMonsterHits);
            Assert.Equal(cooldown, combat.SkillCooldownRemainingMs);
            Assert.Equal(combat.LastMonsterHits.LastOrDefault(), combat.LastMonsterHit);
        }

        Assert.Equal(3000, combat.MonsterPositionMm);
        var originalMonsters = combat.AliveMonsters;
        Assert.Equal(new[] { 1, 2, 3 }, originalMonsters.Select(monster => monster.Slot));
        Assert.Equal(new[] { 3000, 5000, 1000 }, originalMonsters.Select(monster => monster.PositionMm));
        Assert.Equal(new[] { 0, 1800, 0 }, originalMonsters.Select(monster => monster.HeightMm));
        Assert.All(originalMonsters, monster => Assert.Equal(2001, monster.MonsterId));
        Assert.All(originalMonsters, monster => Assert.Equal((120L, 120L), (monster.Hp, monster.MaxHp)));
        Assert.Null(combat.LastMonsterHit);
        Assert.Empty(combat.LastMonsterHits);
        await PollAsync(0);
        Assert.Equal((0, 333L, combat.MonsterMaxHp), (combat.PlayerPositionMm, combat.PlayerHp, combat.MonsterHp));
        Assert.Equal(new PlayerHuntMonsterHitSnapshot(1, 3, 6) { OccurredAtMs = 0 }, combat.LastMonsterHit);
        Assert.Equal(10000, combat.SkillCooldownRemainingMs);
        await PollAsync(150);
        Assert.True(combat.PlayerPositionMm > 0);
        Assert.Equal(333, combat.PlayerHp);
        var movedMonsters = combat.AliveMonsters;
        Assert.Equal(originalMonsters.Select(monster => (monster.Slot, monster.MonsterId)), movedMonsters.Select(monster => (monster.Slot, monster.MonsterId)));
        for (int index = 0; index < movedMonsters.Length; index++)
            Assert.NotEqual((originalMonsters[index].PositionMm, originalMonsters[index].HeightMm), (movedMonsters[index].PositionMm, movedMonsters[index].HeightMm));

        // 표적에 닿기 전에도 다른 살아 있는 몬스터와 접촉하면 피해를 받는다.
        await PollAsync(50);
        Assert.InRange(combat.PlayerHp, 1, 332);
        Assert.Equal(combat.MonsterMaxHp, combat.MonsterHp);
        Assert.Equal(1, combat.TargetSlot);
        long hpAfterContact = combat.PlayerHp;
        bool sawAttack = false;
        for (int tick = 0; tick < 150 && combat.TargetSlot == 1; tick++)
        {
            await PollAsync(100);
            sawAttack |= combat.TargetSlot == 1 && combat.MonsterHp < combat.MonsterMaxHp;
        }

        Assert.True(sawAttack);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot(14, 2, 30) { OccurredAtMs = 4000 }, combat.LastMonsterHit);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot[]
        {
            new(13, 1, 30) { OccurredAtMs = 4000 }, new(14, 2, 30) { OccurredAtMs = 4000 }
        }, combat.LastMonsterHits);
        Assert.Equal(2, combat.TargetSlot);
        Assert.InRange(combat.PlayerHp, 1, hpAfterContact);
        Assert.Equal(originalMonsters.Where(monster => monster.Slot == 2).Select(monster => (monster.Slot, monster.MonsterId)),
            combat.AliveMonsters.Select(monster => (monster.Slot, monster.MonsterId)));
    }

    [Theory]
    [InlineData(2001, 333, true)]
    [InlineData(2003, 1, false)]
    public async Task Battle_FailedSettlementKeepsTerminalHealthAndRunForRetry(int monsterId, long hp, bool victory)
    {
        var clock = new FakeTimeProvider();
        var combat = CreateCombat(clock, monsterId, hp);
        var session = new DungeonCombatSession { Current = combat };
        var db = new NoDatabase();
        var service = new DungeonService(db, clock);

        clock.Advance(TimeSpan.FromMinutes(1));
        var firstFailure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.BattleAsync(combat.AccountId, combat.RunId, combat.ConnectionId, session, CancellationToken.None));
        Assert.Same(db.Failure, firstFailure);
        Assert.Equal(victory, combat.PlayerHp > 0);
        Assert.Equal(victory, combat.MonsterHp == 0);
        Assert.Equal(victory, combat.TargetSlot is null);
        Assert.Equal(victory, combat.AliveMonsters.Length == 0);

        // 정산 저장이 실패한 뒤에도 종료 순간의 판과 체력·좌표를 그대로 다시 사용한다.
        var terminal = (combat.RunId, combat.PlayerHp, combat.MonsterHp, combat.PlayerPositionMm,
            combat.PlayerHeightMm, combat.MonsterPositionMm, combat.MonsterHeightMm, combat.TargetSlot, combat.IsAirborne);
        var attack = (combat.MonsterAttackSequence, combat.LastAttackerSlot);
        var lastHit = combat.LastMonsterHit;
        var lastHits = combat.LastMonsterHits;
        var recentHits = combat.RecentMonsterHits;

        if (victory)
            Assert.Equal(new PlayerHuntMonsterHitSnapshot(17, 2, 30) { OccurredAtMs = 7000 }, lastHit);

        Assert.True(combat.MonsterAttackSequence > 0);
        Assert.NotNull(combat.LastAttackerSlot);
        var remainingMonsters = combat.AliveMonsters;
        foreach (int elapsedMs in new[] { 0, 60000 })
        {
            clock.Advance(TimeSpan.FromMilliseconds(elapsedMs));
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.BattleAsync(combat.AccountId, combat.RunId, combat.ConnectionId, session, CancellationToken.None));
            Assert.Same(db.Failure, failure);
            Assert.Equal(terminal, (combat.RunId, combat.PlayerHp, combat.MonsterHp, combat.PlayerPositionMm,
                combat.PlayerHeightMm, combat.MonsterPositionMm, combat.MonsterHeightMm, combat.TargetSlot, combat.IsAirborne));
            Assert.Equal(remainingMonsters, combat.AliveMonsters);
            Assert.Equal(attack, (combat.MonsterAttackSequence, combat.LastAttackerSlot));
            Assert.Equal(lastHit, combat.LastMonsterHit);
            Assert.Same(lastHits, combat.LastMonsterHits);
            Assert.Same(recentHits, combat.RecentMonsterHits);
            Assert.Same(combat, session.Current);
        }

        session.Clear(Guid.NewGuid());
        Assert.Same(combat, session.Current);
        session.Clear(combat.RunId);
        Assert.Null(session.Current);
    }

    private static DungeonCombat CreateCombat(FakeTimeProvider clock, int monsterId, long hp)
    {
        var run = new DungeonRun { AccountId = Guid.NewGuid(), ConnectionId = Guid.NewGuid(), RunId = Guid.NewGuid(), DungeonId = monsterId == 2001 ? 1 : 3 };
        var formation = new PlayerFormationSnapshot(1001, null, null, 1, hp, 35, 0, 20, 10);
        return new DungeonCombat(run, formation, Assert.IsType<DungeonDefinition>(DungeonCatalog.Find(run.DungeonId)), clock);
    }

    [PostgresFact]
    public async Task Battle_ServerFormationDeterminesRewardOrRefundAndReplaysStoredReceipt()
    {
        var factory = new PostgresTestDatabase();
        var now = new DateTimeOffset(2026, 11, 6, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        var service = new DungeonService(factory, clock);
        var session = new DungeonCombatSession();
        Guid account = await factory.CreateAccountAsync(), connection = Guid.NewGuid();
        Guid slimeRun = Guid.NewGuid(), golemRun = Guid.NewGuid();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        try
        {
            await DungeonServiceTests.PrepareFormationAsync(factory, account, token);
            await using var db = factory.CreateDbContext();
            db.PlayerWallets.Add(new PlayerWallet { AccountId = account, Elif = 10, StarCandyRechargeBaseUtc = now, DungeonTicketResetAtUtc = now });
            await db.SaveChangesAsync(token);
            var characters = new CharacterService(factory);
            Guid drawId = Guid.NewGuid();
            var drawn = await characters.DrawAsync(account, drawId, token);
            Assert.Equal(ErrorCode.None, drawn.ErrorCode);
            Assert.False(await DungeonService.HasActiveRunAsync(db, account, token));
            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, slimeRun, connection, 1, token)).ErrorCode);
            Assert.True(await DungeonService.HasActiveRunAsync(db, account, token));

            // 던전 진행 중에도 이미 성공한 요청의 영수증은 같은 결과로 조회한다.
            Assert.Equal(drawn, await characters.DrawAsync(account, drawId, token));

            // 편성과 재화를 바꾸거나 다른 전투를 시작하는 경로도 진행 중인 던전을 확인한다.
            Assert.Equal(ErrorCode.DungeonAlreadyInProgress, (await characters.UpgradeStarAsync(account, 1001, 1, token)).ErrorCode);
            Assert.Equal(ErrorCode.DungeonAlreadyInProgress, (await characters.DrawAsync(account, Guid.NewGuid(), token)).ErrorCode);
            Assert.Equal(ErrorCode.DungeonAlreadyInProgress, (await characters.ExchangeAsync(account, Guid.NewGuid(), 1001, token)).ErrorCode);
            Assert.Equal(ErrorCode.DungeonAlreadyInProgress, (await characters.SetFormationAsync(account, 1002, 1001, 1003, 1, token)).ErrorCode);
            Assert.Equal(ErrorCode.DungeonAlreadyInProgress, (await characters.GetFormationAsync(account, token)).ErrorCode);
            Assert.Equal(ErrorCode.DungeonAlreadyInProgress, (await new BattleService(characters).SimulateAsync(account, 2001, token)).ErrorCode);
            Assert.Equal(ErrorCode.DungeonAlreadyInProgress, (await new StageService(factory, new FakeTimeProvider(now)).BattleAsync(account, Guid.NewGuid(), 1, token)).ErrorCode);

            var started = await service.BattleAsync(account, slimeRun, connection, session, token);
            Assert.Equal(ErrorCode.None, started.ErrorCode);
            Assert.Null(started.Settlement);
            var combat = Assert.IsType<DungeonCombat>(started.Combat);
            Assert.Equal((2001, 0, combat.MonsterMaxHp), (combat.MonsterId, combat.PlayerPositionMm, combat.MonsterHp));
            var rejected = await service.BattleAsync(account, slimeRun, Guid.NewGuid(), session, token);
            Assert.Equal(ErrorCode.DungeonConnectionMismatch, rejected.ErrorCode);
            Assert.Same(combat, session.Current);
            Assert.True(await DungeonService.HasActiveRunAsync(db, account, token));
            clock.Advance(TimeSpan.FromSeconds(45));
            var victory = await service.BattleAsync(account, slimeRun, connection, session, token);
            Assert.Equal(ErrorCode.None, victory.ErrorCode);
            Assert.Equal(0L, Assert.IsType<DungeonCombat>(victory.Combat).MonsterHp);
            Assert.Null(session.Current);
            var victoryReceipt = Assert.IsType<DungeonSettlement>(victory.Settlement);
            Assert.Equal((DungeonRunStatus.Cleared, 10L, 0L), (victoryReceipt.Status, victoryReceipt.GoldGranted, victoryReceipt.StarCandyRefunded));
            Assert.False(await DungeonService.HasActiveRunAsync(db, account, token));

            Assert.Equal(ErrorCode.None, (await service.EnterAsync(account, golemRun, connection, 3, token)).ErrorCode);
            Assert.Null((await service.BattleAsync(account, golemRun, connection, session, token)).Settlement);
            clock.Advance(TimeSpan.FromSeconds(45));
            var defeat = await service.BattleAsync(account, golemRun, connection, session, token);
            Assert.Equal(ErrorCode.None, defeat.ErrorCode);
            Assert.Equal(0L, Assert.IsType<DungeonCombat>(defeat.Combat).PlayerHp);
            Assert.Null(session.Current);
            var defeatReceipt = Assert.IsType<DungeonSettlement>(defeat.Settlement);
            Assert.Equal((DungeonRunStatus.Refunded, 0L, 10L), (defeatReceipt.Status, defeatReceipt.GoldGranted, defeatReceipt.StarCandyRefunded));
            Assert.False(await DungeonService.HasActiveRunAsync(db, account, token));

            // 종료 후 편성이 없어져도 저장한 영수증을 반환하고 재계산·재지급하지 않는다.
            await db.PlayerFormations.Where(x => x.AccountId == account).ExecuteDeleteAsync(token);
            Assert.Equal(victoryReceipt, (await service.BattleAsync(account, slimeRun, Guid.NewGuid(), session, token)).Settlement);
            Assert.Equal(defeatReceipt, (await service.BattleAsync(account, golemRun, Guid.NewGuid(), session, token)).Settlement);
            var wallet = await db.PlayerWallets.AsNoTracking().SingleAsync(x => x.AccountId == account, token);
            Assert.Equal((10L, 0L, 10L, 3L), (wallet.Gold, wallet.Elif, wallet.StarCandy, wallet.DungeonTicket));
            Assert.Equal(2, await db.DungeonRuns.CountAsync(x => x.AccountId == account, token));
        }
        finally { await factory.DeleteAccountAsync(account); }
    }

    private sealed class NoDatabase : IDbContextFactory<GameDbContext>
    {
        internal InvalidOperationException Failure { get; } = new("던전 테스트에서 DB 열기를 요청했습니다.");
        public GameDbContext CreateDbContext() => throw Failure;
    }
}
