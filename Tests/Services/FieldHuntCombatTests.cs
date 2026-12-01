using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class FieldHuntCombatTests
{
    [Fact]
    public void Approach_HitsAtRangeAndRespectsAttackInterval()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock);
        Assert.Equal(0, combat.PlayerPositionMm);
        Assert.Equal(1, combat.TargetSlot);
        Assert.Null(combat.LastMonsterHit);

        combat.ApplyControl(new(1, 1, false, false, false));
        Until(combat, clock, () => combat.TargetHp < 120);
        Assert.InRange(Math.Abs(combat.PlayerPositionMm - combat.AliveMonsters[0].PositionMm), 0, 1000);
        Assert.Equal(90L, combat.TargetHp);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot[] { new(1, 1, 30) { OccurredAtMs = 700 }, new(2, 3, 30) { OccurredAtMs = 700 } }, combat.LastMonsterHits);
        Assert.Equal(combat.LastMonsterHits[^1], combat.LastMonsterHit);
        Assert.Equal((90L, 120L), (combat.AliveMonsters[0].Hp, combat.AliveMonsters[0].MaxHp));
        combat.Update();
        Assert.Equal(90L, combat.TargetHp);

        Advance(combat, clock, 999);
        Assert.Equal(90L, combat.TargetHp);
        Advance(combat, clock, 1);
        Assert.Equal(60L, combat.TargetHp);
    }

    [Theory]
    [InlineData(1001, 35, 999, 90)]
    [InlineData(1003, 999, 35, 87)]
    [InlineData(1001, 1, 999, 119)]
    public void FirstHit_UsesMainAttackTypeAndFinalFormationStats(int mainId, int physical, int magic, long expectedHp)
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock, mainId: mainId, physical: physical, magic: magic);

        Until(combat, clock, () => combat.TargetHp < 120);
        Assert.Equal(expectedHp, combat.TargetHp);
    }

    [Fact]
    public void NextTarget_KeepsTheAttackCooldownAfterAKill()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock, physical: 125);

        var wave = combat.AliveMonsters;
        Assert.Equal(Enumerable.Range(1, 10), wave.Select(monster => monster.Slot));
        Assert.All(wave, monster => Assert.Equal(2001, monster.MonsterId));
        Assert.Equal(new[] { 0, 1800, 0 }, wave.Take(3).Select(monster => monster.HeightMm));
        Until(combat, clock, () => combat.TargetSlot == 2);
        Assert.False(combat.Attempt.IsAlive(1));
        Assert.False(combat.Attempt.IsAlive(3));
        Assert.Equal(8, combat.Attempt.RemainingFieldMonsters);
        Assert.Equal(2, combat.TargetSlot);
        Assert.Equal(wave.Where(monster => monster.Slot != 1 && monster.Slot != 3).Select(monster => monster.Slot), combat.AliveMonsters.Select(monster => monster.Slot));
        Assert.Equal(120L, combat.TargetHp);

        Advance(combat, clock, 999);
        Assert.Equal(120L, combat.TargetHp);
        Assert.Equal(2, combat.TargetSlot);
        Until(combat, clock, () => combat.TargetSlot != 2);
        Assert.False(combat.Attempt.IsAlive(2));
        Assert.NotNull(combat.TargetSlot);
        Assert.Contains(combat.LastMonsterHits, hit => hit.Slot == 2);
    }

    [Fact]
    public void DelayedUpdate_MatchesFrequentUpdatesAcrossKills()
    {
        var fastClock = new FakeTimeProvider();
        var slowClock = new FakeTimeProvider();
        var frequent = Create(fastClock);
        var delayed = Create(slowClock);

        for (int i = 0; i < 75; i++)
            Advance(frequent, fastClock, 125);

        Advance(delayed, slowClock, 9375);
        Assert.True(delayed.TargetSlot > 1);
        Assert.Equal(frequent.PlayerPositionMm, delayed.PlayerPositionMm);
        Assert.Equal(frequent.PlayerHeightMm, delayed.PlayerHeightMm);
        Assert.Equal(frequent.IsAirborne, delayed.IsAirborne);
        Assert.Equal(frequent.TargetSlot, delayed.TargetSlot);
        Assert.Equal(frequent.TargetHp, delayed.TargetHp);
        Assert.Equal(frequent.PlayerHp, delayed.PlayerHp);
        Assert.Equal(frequent.Attempt.RemainingFieldMonsters, delayed.Attempt.RemainingFieldMonsters);
    }

    [Fact]
    public void LastStage_HuntsTheWholeWaveThenTheBossAndStops()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock, stageId: 10, physical: 200, hp: 10000);

        Assert.Equal(20, combat.AliveMonsters.Length);
        Assert.DoesNotContain(combat.AliveMonsters, monster => monster.MonsterId == 2003);
        for (int i = 0; i < 20000 && !combat.Attempt.BossActive; i++)
            Advance(combat, clock, 10);

        Assert.True(combat.Attempt.BossActive);
        var boss = Assert.Single(combat.AliveMonsters);
        Assert.Equal((21, 2003), (boss.Slot, boss.MonsterId));
        Assert.Equal(21, combat.TargetSlot);
        Assert.Equal(500L, combat.TargetHp);
        Assert.Equal((500L, 500L), (boss.Hp, boss.MaxHp));

        for (int i = 0; i < 1000 && combat.TargetHp == 500; i++)
            Advance(combat, clock, 10);

        Assert.Equal(325L, combat.TargetHp);
        Assert.False(combat.Attempt.IsCleared);
        Advance(combat, clock, 2000);
        Assert.True(combat.Attempt.IsCleared);
        Assert.Empty(combat.AliveMonsters);
        Assert.Null(combat.TargetSlot);
        Assert.Equal(0L, combat.TargetHp);
        var lastHit = Assert.IsType<PlayerHuntMonsterHitSnapshot>(combat.LastMonsterHit);
        Assert.Equal((21, 150L), (lastHit.Slot, lastHit.Damage));

        int finalPosition = combat.PlayerPositionMm;
        Advance(combat, clock, 60000);
        Assert.Equal(finalPosition, combat.PlayerPositionMm);
        Assert.Null(combat.TargetSlot);
        Assert.Equal(0, combat.Attempt.RemainingFieldMonsters);
        Assert.Equal(lastHit, combat.LastMonsterHit);
    }

    [Fact]
    public void FailedAttempt_StopsMovingAndDefeatingMonsters()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock, physical: 125);
        Advance(combat, clock, 500);
        var beforeFailure = (combat.PlayerPositionMm, combat.Attempt.RemainingFieldMonsters, combat.RecentMonsterHits);
        Assert.True(combat.Attempt.Fail());

        Advance(combat, clock, 60000);
        Assert.Equal(beforeFailure, (combat.PlayerPositionMm, combat.Attempt.RemainingFieldMonsters, combat.RecentMonsterHits));
        Assert.False(combat.Attempt.IsCleared);
    }

    [Theory]
    [InlineData(1, 0, 30, 15)]
    [InlineData(1, 20, 0, 1)]
    [InlineData(3, 30, 10, 14)]
    public void Contact_UsesMonsterAttackTypeAndOneSecondProtection(int stageId, int physicalDefense, int magicDefense, int damage)
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock, stageId: stageId, physicalDefense: physicalDefense, magicDefense: magicDefense);
        Until(combat, clock, () => combat.PlayerHp < combat.PlayerMaxHp);
        Assert.Equal(333L - damage, combat.PlayerHp);
        combat.Update();
        Advance(combat, clock, 999);
        Assert.Equal(333L - damage, combat.PlayerHp);
        Until(combat, clock, () => combat.PlayerHp < 333L - damage);
        Assert.Equal(333L - 2 * damage, combat.PlayerHp);
    }

    [Fact]
    public void WaitingMonster_CanDefeatThePlayerBeforeTheCurrentTargetIsInRange()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock, physical: 125, hp: 1);
        Advance(combat, clock, 500);
        Assert.Equal(0L, combat.PlayerHp);
        Assert.True(combat.Attempt.IsFailed);
        Assert.Equal(120L, combat.TargetHp);
        Assert.Equal(10, combat.Attempt.RemainingFieldMonsters);
    }

    [Fact]
    public void Defeat_StopsAtDeathAndRetryRestoresTheFullWaveAndHealth()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock, stageId: 10, physical: 200, hp: 25);
        Assert.Throws<InvalidOperationException>(() => combat.Restart());

        Advance(combat, clock, 600000);
        Assert.True(combat.Attempt.IsFailed);
        Assert.False(combat.Attempt.IsCleared);
        Assert.Equal(0L, combat.PlayerHp);
        Assert.InRange(combat.TargetHp, 1L, 500L);
        Assert.True(combat.Attempt.RemainingFieldMonsters > 0);
        long hpAtDefeat = combat.TargetHp;
        Advance(combat, clock, 60000);
        Assert.Equal(hpAtDefeat, combat.TargetHp);

        FieldHuntCombat retry = combat.Restart();
        Assert.Null(retry.LastMonsterHit);
        Assert.Same(combat.Attempt.Stage, retry.Attempt.Stage);
        Assert.False(retry.Attempt.IsFailed);
        Assert.False(retry.Attempt.BossActive);
        Assert.Equal(25L, retry.PlayerHp);
        Assert.Equal(0, retry.PlayerPositionMm);
        Assert.Equal(20, retry.Attempt.RemainingFieldMonsters);
        Assert.All(Enumerable.Range(1, 20), slot => Assert.True(retry.Attempt.IsAlive(slot)));
        retry.Update();
        Assert.Equal(160L, retry.TargetHp);
        Assert.True(combat.Attempt.IsFailed);
    }

    [Fact]
    public void Victory_CannotBeRetriedAsDefeat()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock, physical: long.MaxValue, hp: long.MaxValue);
        Advance(combat, clock, 60000);
        Assert.True(combat.Attempt.IsCleared);
        Assert.True(combat.PlayerHp > 0);
        Assert.Throws<InvalidOperationException>(() => combat.Restart());
    }

    [Fact]
    public void GradeFourGuardianWithStarterSupports_ClearsStageNineWithAreaAttacks()
    {
        Assert.True(ClearsStage(9, 1001, 4));
    }

    [Fact]
    public void GradeFiveGuardianWithStarterSupports_ClearsAllTenStages()
    {
        for (int stageId = 1; stageId <= FieldHuntCatalog.Count; stageId++)
            Assert.True(ClearsStage(stageId, 1001, 5), $"수호자 5등급 메인 편성이 1-{stageId}에서 패배했습니다.");
    }

    [Theory]
    [InlineData(1001, 1)]
    [InlineData(1002, 1)]
    [InlineData(1003, 1)]
    [InlineData(1002, 4)]
    [InlineData(1003, 4)]
    public void FinalBoss_DefeatsBirthGradeTeamsAndTeamsWithPromotedGuardianInSupport(int mainId, int guardianStar)
    {
        Assert.False(ClearsStage(10, mainId, guardianStar));
    }

    private static bool ClearsStage(int stageId, int mainId, int guardianStar)
    {
        PlayerCharacter[] characters =
        [
            new() { CharacterId = 1001, CurrentStar = guardianStar },
            new() { CharacterId = 1002, CurrentStar = 2 },
            new() { CharacterId = 1003, CurrentStar = 3 }
        ];
        int[] subs = characters.Select(character => character.CharacterId).Where(id => id != mainId).ToArray();
        var formation = new PlayerFormation { MainCharacterId = mainId, SubCharacter1Id = subs[0], SubCharacter2Id = subs[1], Version = 1 };
        var clock = new FakeTimeProvider();
        var stage = Assert.IsType<FieldHuntStage>(FieldHuntCatalog.Find(stageId));
        var combat = new FieldHuntCombat(stage, CharacterService.CreateFormationSnapshot(formation, characters), clock);

        Advance(combat, clock, 600000);
        Assert.True(combat.Attempt.IsCleared || combat.Attempt.IsFailed);
        return combat.Attempt.IsCleared;
    }

    private static FieldHuntCombat Create(FakeTimeProvider clock, int stageId = 1, int mainId = 1001, long physical = 35, long magic = 35,
        long hp = 333, long physicalDefense = 20, long magicDefense = 10)
    {
        var stage = Assert.IsType<FieldHuntStage>(FieldHuntCatalog.Find(stageId));
        var formation = new PlayerFormationSnapshot(mainId, null, null, 1, hp, physical, magic, physicalDefense, magicDefense);
        return new FieldHuntCombat(stage, formation, clock);
    }

    private static void Advance(FieldHuntCombat combat, FakeTimeProvider clock, int milliseconds)
    {
        clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        combat.Update();
    }

    // 움직이는 몬스터의 첫 접촉·처치 시각을 관찰하고 그 뒤의 간격을 검사한다.
    private static void Until(FieldHuntCombat combat, FakeTimeProvider clock, Func<bool> condition)
    {
        for (int i = 0; i < 2000 && !condition(); i++)
            Advance(combat, clock, 50);

        Assert.True(condition(), "예상한 사냥 상태에 도달하지 못했습니다.");
    }
}
