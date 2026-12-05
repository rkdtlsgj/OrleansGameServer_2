using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Common;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class MonsterRoamingTests
{
    [Fact]
    public void MonsterHealth_UsesCatalogValuesAndReportsOnlyTheLastActualHpLoss()
    {
        var combat = new HuntCombat(Player(attack: 100), [new(1, 2001, 0), new(2, 2002, 0)]);
        Assert.Null(combat.LastMonsterHit);
        Assert.Empty(combat.LastMonsterHits);
        Assert.Equal((120L, 120L), (combat.AliveMonsters[0].Hp, combat.AliveMonsters[0].MaxHp));
        Assert.Equal((160L, 160L), (combat.AliveMonsters[1].Hp, combat.AliveMonsters[1].MaxHp));

        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(0);
        PlayerHuntMonsterHitSnapshot[] first = [new(1, 1, 95), new(2, 2, 92)];
        Assert.Equal(first, combat.LastMonsterHits);
        Assert.Equal(first[^1], combat.LastMonsterHit);
        Assert.Equal((25L, 120L), (combat.AliveMonsters[0].Hp, combat.AliveMonsters[0].MaxHp));
        Assert.Equal((68L, 160L), (combat.AliveMonsters[1].Hp, combat.AliveMonsters[1].MaxHp));
        var previousSnapshot = combat.LastMonsterHits;
        combat.Update(999);
        combat.Update(999);
        Assert.Same(previousSnapshot, combat.LastMonsterHits);

        combat.Update(1000);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot[] { new(3, 1, 25) { OccurredAtMs = 1000 }, new(4, 2, 68) { OccurredAtMs = 1000 } }, combat.LastMonsterHits);
        Assert.Equal(combat.LastMonsterHits[^1], combat.LastMonsterHit);
        Assert.Empty(combat.AliveMonsters);
        Assert.Equal(first, previousSnapshot);
    }

    [Fact]
    public void SlowPoll_ReportsLatestHitWithoutCombiningEarlierHitsAndTerminalPollDoesNotRepeatIt()
    {
        var combat = new HuntCombat(Player(attack: 100), [new(1, 2001, 0), new(2, 2001, 0)]);
        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(3000);
        Assert.Empty(combat.AliveMonsters);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot(4, 2, 25) { OccurredAtMs = 1000 }, combat.LastMonsterHit);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot[] { new(3, 1, 25) { OccurredAtMs = 1000 }, new(4, 2, 25) { OccurredAtMs = 1000 } }, combat.LastMonsterHits);
        var terminalHits = combat.LastMonsterHits;
        combat.Update(60000);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot(4, 2, 25) { OccurredAtMs = 1000 }, combat.LastMonsterHit);
        Assert.Same(terminalHits, combat.LastMonsterHits);

        var restarted = new HuntCombat(Player(attack: 100), [new(1, 2001, 0)]);
        Assert.Null(restarted.LastMonsterHit);
        Assert.Empty(restarted.LastMonsterHits);
        Assert.Equal((120L, 120L), (restarted.AliveMonsters[0].Hp, restarted.AliveMonsters[0].MaxHp));
    }

    [Fact]
    public void OutOfRangeAndAirborneMovement_DoNotProduceMonsterHitEvents()
    {
        var combat = new HuntCombat(Player(), [new(1, 2001, 4000)]);
        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(500);
        Assert.Null(combat.LastMonsterHit);
        combat.ApplyControl(new(2, 0, true, false, false), 500);
        combat.Update(1000);
        Assert.True(combat.IsAirborne);
        Assert.Null(combat.LastMonsterHit);
        Assert.Equal((120L, 120L), (combat.AliveMonsters[0].Hp, combat.AliveMonsters[0].MaxHp));
    }

    [Fact]
    public void PlayerJump_DoesNotMakeTheMonsterCopyThePredictedLanding()
    {
        var combat = new HuntCombat(Player(attack: 0), [new(1, 2001, 4000)]);
        combat.ApplyControl(new(1, 1, false, false, false), 0);
        combat.ApplyControl(new(2, 1, false, false, false), 500);
        combat.ApplyControl(new(3, 0, true, false, false), 1000);
        combat.Update(1500);
        Assert.True(combat.IsAirborne);
        Assert.False(combat.Target.Airborne);
        Assert.Equal(0, combat.Target.Height);

        combat.Update(1700);
        Assert.Equal((1800, false), (combat.PlayerHeightMm, combat.IsAirborne));
        combat.Update(2050);
        Assert.False(combat.Target.Airborne);
        combat.Update(2150);
        Assert.True(combat.Target.Airborne);
        Assert.True(combat.Target.Height > 0);
    }

    [Theory]
    [InlineData(2000, 1800)]
    [InlineData(4000, 3600)]
    [InlineData(12000, 3600)]
    [InlineData(14000, 1800)]
    [InlineData(16000, 0)]
    public void ChasingAcrossPlatforms_DoesNotAlternateFloorsWithoutAttacking(int x, int height)
    {
        var combat = new HuntCombat(Player(10000, long.MaxValue), [new(1, 2001, x) { HeightMm = height }]);
        combat.Update(60000);
        Assert.Empty(combat.AliveMonsters);
        Assert.True(combat.PlayerHp > 0);
    }

    [Fact]
    public void AllLivingMonsters_MoveWhileThePlayerWaits()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock);
        combat.ApplyControl(new(1, 0, false, false, false));
        var original = combat.AliveMonsters;
        Advance(combat, clock, 500);

        foreach (var monster in original)
        {
            var moved = Assert.Single(combat.AliveMonsters, item => item.Slot == monster.Slot);
            Assert.NotEqual((monster.PositionMm, monster.HeightMm), (moved.PositionMm, moved.HeightMm));
        }
    }

    [Fact]
    public void NonTargetMonster_CanTouchThePlayerBeforeTheTargetComesIntoRange()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock);
        combat.ApplyControl(new(1, 0, false, false, false));
        Advance(combat, clock, 500);
        Assert.Equal(1, combat.TargetSlot);
        Assert.Equal(120, combat.TargetHp);
        Assert.Equal(332, combat.PlayerHp);
        Assert.Equal((1L, (int?)3), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
    }

    [Fact]
    public void ContactProtection_IsSharedAndRepeatedPollsDoNotDealExtraDamage()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock);
        Assert.Equal((0L, (int?)null), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
        combat.ApplyControl(new(1, 0, false, false, false));
        Advance(combat, clock, 500);
        Assert.Equal(332, combat.PlayerHp);
        Assert.Equal((1L, (int?)3), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
        Advance(combat, clock, 999);
        Assert.Equal(332, combat.PlayerHp);
        Assert.Equal((1L, (int?)3), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
        Advance(combat, clock, 1);
        Assert.Equal(331, combat.PlayerHp);
        Assert.Equal((2L, (int?)3), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
        combat.Update();
        Assert.Equal(331, combat.PlayerHp);
        Assert.Equal((2L, (int?)3), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
    }

    [Fact]
    public void Monster_PatrolsAtOneMeterPerSecondAndTurnsAtThePlatformEdge()
    {
        var monster = new MonsterEncounter(Player(), new(2, 2001, 15900));
        monster.Plan(0, 0, false, 0);
        monster.Advance(100);
        Assert.Equal(16000, monster.X);
        Assert.False(monster.Chasing);
        monster.Plan(0, 0, false, 100);
        monster.Advance(200);
        Assert.Equal(15900, monster.X);
    }

    [Fact]
    public void Monster_ChasesAcrossPlatformsAndKeepsItsCurrentJumpWhenThePlayerMovesAway()
    {
        var monster = new MonsterEncounter(Player(), new(1, 2001, 4000));
        monster.Plan(4000, 1800, false, 0);
        monster.Plan(4000, 1800, false, 400);
        monster.Advance(900);
        Assert.True(monster.Chasing);
        Assert.True(monster.Airborne);
        Assert.Equal(1800, monster.Height);
        monster.Plan(15000, 0, false, 900);
        monster.Advance(1400);
        Assert.Equal((4000, 1800, false), (monster.X, monster.Height, monster.Airborne));
        monster.Plan(15000, 0, false, 1400);
        monster.Advance(1700);
        Assert.Equal((4000, 1350, true), (monster.X, monster.Height, monster.Airborne));
        Assert.True(monster.Chasing);
        monster.Advance(2000);
        Assert.Equal((4000, 0, false), (monster.X, monster.Height, monster.Airborne));
    }

    [Theory]
    [InlineData(0, 3600, 1000, 600)]
    [InlineData(3600, 0, 600, 1000)]
    public void Monster_ReplansAtTheFirstLandingWhenThePlayerChangesFloors(int fromHeight, int targetHeight, int firstFlightMs, int returnFlightMs)
    {
        var monster = new MonsterEncounter(Player(), new(1, 2001, 4000) { HeightMm = fromHeight });
        monster.Plan(4000, targetHeight, false, 0);
        monster.Plan(4000, targetHeight, false, 400);
        int changedAt = 400 + firstFlightMs / 2;
        monster.Advance(changedAt);
        monster.Plan(4000, fromHeight, false, changedAt);
        monster.Advance(400 + firstFlightMs);
        Assert.Equal((4000, 1800, false), (monster.X, monster.Height, monster.Airborne));
        int returnAt = Math.Max(400 + firstFlightMs, changedAt + 400);
        monster.Plan(4000, fromHeight, false, returnAt);
        monster.Advance(returnAt + returnFlightMs);
        Assert.Equal((4000, fromHeight, false), (monster.X, monster.Height, monster.Airborne));
    }

    [Theory]
    [InlineData(1, 400)]
    [InlineData(2, 550)]
    [InlineData(3, 700)]
    [InlineData(4, 850)]
    [InlineData(5, 400)]
    public void Monster_WaitsForActualLandingAndReactsAtItsOwnDelay(int slot, int delayMs)
    {
        var monster = new MonsterEncounter(Player(), new(slot, 2001, 4000));
        monster.Plan(4000, 2000, true, 0);
        monster.Advance(1000);
        Assert.Equal((0, false), (monster.Height, monster.Airborne));

        monster.Plan(4000, 1800, false, 1000);
        monster.Plan(4000, 1800, false, 1000 + delayMs - 1);
        Assert.False(monster.Airborne);
        monster.Plan(4000, 1800, false, 1000 + delayMs);
        monster.Advance(1050 + delayMs);
        Assert.True(monster.Airborne);
        Assert.True(monster.Height > 0);
    }

    [Fact]
    public void PlayerJump_ResetsLandingWaitButHorizontalMovementDoesNot()
    {
        var monster = new MonsterEncounter(Player(), new(1, 2001, 4000));
        monster.Plan(4000, 1800, false, 0);
        monster.Plan(4000, 1900, true, 350);
        monster.Plan(4000, 1800, false, 500);
        monster.Plan(4050, 1800, false, 800);
        monster.Advance(850);
        monster.Plan(4050, 1800, false, 850);
        Assert.Equal((4050, 0, false), (monster.X, monster.Height, monster.Airborne));
        monster.Plan(4050, 1800, false, 900);
        monster.Advance(950);
        Assert.True(monster.Airborne);
    }

    [Fact]
    public void PlayerJump_CancelsAQueuedJumpButKeepsAnAlreadyStartedJump()
    {
        var walking = new MonsterEncounter(Player(), new(1, 2001, 0));
        walking.Plan(4000, 1800, false, 0);
        walking.Advance(400);
        walking.Plan(4000, 1800, false, 400);
        walking.Advance(1000);
        walking.Plan(4000, 2000, true, 1000);
        walking.Advance(2500);
        Assert.Equal((0, false), (walking.Height, walking.Airborne));

        var jumping = new MonsterEncounter(Player(), new(1, 2001, 4000));
        jumping.Plan(4000, 1800, false, 0);
        jumping.Plan(4000, 1800, false, 400);
        jumping.Advance(900);
        jumping.Plan(4000, 2000, true, 900);
        jumping.Advance(1400);
        Assert.Equal((4000, 1800, false), (jumping.X, jumping.Height, jumping.Airborne));
    }

    [Fact]
    public void OverlappingMonsters_UseSlotOrderAndOneProtectionTimer()
    {
        var combat = new HuntCombat(Player(attack: 0), [new(1, 2002, 0), new(2, 2003, 0)]);
        combat.Update(0);
        Assert.Equal(319, combat.PlayerHp);
        Assert.Equal((1L, (int?)1), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
        combat.Update(999);
        Assert.Equal(319, combat.PlayerHp);
        Assert.Equal((1L, (int?)1), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
        combat.Update(1000);
        Assert.Equal(305, combat.PlayerHp);
        Assert.Equal((2L, (int?)1), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
    }

    [Fact]
    public void KillingBlow_PrecedesContactDamage()
    {
        var combat = new HuntCombat(Player(attack: 125), [new(1, 2001, 0)]);
        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(0);
        Assert.Empty(combat.AliveMonsters);
        Assert.Equal(333, combat.PlayerHp);
        Assert.Equal(0, combat.Target.Hp);
        Assert.Equal((0L, (int?)null), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
    }

    [Fact]
    public void NewWave_KeepsHealthAttackCooldownAndContactProtection()
    {
        var combat = new HuntCombat(Player(attack: 65), [new(1, 2001, 1000)],
            slot => slot == 1 ? [new(2, 2003, 0)] : null);
        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(500);
        Assert.Equal(332, combat.PlayerHp);
        Assert.Equal((1L, (int?)1), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
        combat.Update(1000);
        Assert.Equal(2, combat.TargetSlot);
        Assert.Equal((332L, 500L), (combat.PlayerHp, combat.Target.Hp));
        combat.Update(1499);
        Assert.Equal(332, combat.PlayerHp);
        Assert.Equal((1L, (int?)1), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
        combat.Update(1500);
        Assert.Equal(307, combat.PlayerHp);
        Assert.Equal((2L, (int?)2), (combat.MonsterAttackSequence, combat.LastAttackerSlot));
        combat.Update(1999);
        Assert.Equal(500, combat.Target.Hp);
        combat.Update(2000);
        Assert.Equal(460, combat.Target.Hp);
    }

    [Fact]
    public void ContactChecksHeightDuringAJumpInsteadOfMakingAllAirborneMovementInvulnerable()
    {
        var combat = new HuntCombat(Player(), [new(1, 2001, 2000)]);
        combat.ApplyControl(new(1, 1, true, false, false), 0);
        combat.Update(500);
        Assert.True(combat.IsAirborne);
        Assert.True(combat.PlayerHeightMm > 700);
        Assert.Equal(333, combat.PlayerHp);
        combat.Update(550);
        Assert.True(combat.IsAirborne);
        Assert.Equal(606, combat.PlayerHeightMm);
        Assert.Equal(332, combat.PlayerHp);
    }

    [Fact]
    public void DelayedPollsAndDuplicateInputs_MatchFrequentPollsAcrossTickBoundaries()
    {
        var fastClock = new FakeTimeProvider();
        var slowClock = new FakeTimeProvider();
        var fast = Create(fastClock, stage: 10, hp: 10000, attack: 200);
        var slow = Create(slowClock, stage: 10, hp: 10000, attack: 200);

        for (int i = 0; i < 1001; i++)
            Advance(fast, fastClock, 7);

        Advance(slow, slowClock, 7007);
        EqualState(fast, slow);
        fast.ApplyControl(new(1, 1, true, false, false));
        slow.ApplyControl(new(1, 1, true, false, false));

        for (int i = 0; i < 100; i++)
            Advance(fast, fastClock, 31);

        Advance(slow, slowClock, 3100);
        EqualState(fast, slow);
        fast.ApplyControl(new(1, -1, true, false, true));
        slow.ApplyControl(new(1, -1, true, false, true));
        Assert.False(fast.AutoHunt);
        fast.ApplyControl(new(2, 0, false, false, true));
        slow.ApplyControl(new(2, 0, false, false, true));

        for (int i = 0; i < 1000; i++)
            Advance(fast, fastClock, 37);

        Advance(slow, slowClock, 37000);
        EqualState(fast, slow);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(333, 125)]
    public void TerminalCombat_FreezesEvenAfterALargeClockAdvance(long hp, long attack)
    {
        var combat = new HuntCombat(Player(hp, attack), [new(1, 2001, 0)]);
        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(0);
        var snapshot = (combat.PlayerHp, combat.PlayerPositionMm, combat.PlayerHeightMm, combat.Target.Hp, combat.MonsterAttackSequence, combat.LastAttackerSlot);
        var hit = Assert.IsType<PlayerHuntMonsterHitSnapshot>(combat.LastMonsterHit);
        combat.Update(86_400_000);
        combat.ApplyControl(new(1, 1, true, false, false), 86_400_000);
        Assert.Equal(snapshot, (combat.PlayerHp, combat.PlayerPositionMm, combat.PlayerHeightMm, combat.Target.Hp, combat.MonsterAttackSequence, combat.LastAttackerSlot));
        Assert.Equal(hit, combat.LastMonsterHit);
    }

    private static void EqualState(FieldHuntCombat first, FieldHuntCombat second)
    {
        Assert.Equal((first.MonsterAttackSequence, first.LastAttackerSlot), (second.MonsterAttackSequence, second.LastAttackerSlot));
        Assert.Equal(first.LastMonsterHit, second.LastMonsterHit);
        Assert.Equal(first.LastMonsterHits, second.LastMonsterHits);
        Assert.Equal((first.PlayerHp, first.PlayerPositionMm, first.PlayerHeightMm, first.TargetSlot, first.TargetHp, first.IsAirborne),
            (second.PlayerHp, second.PlayerPositionMm, second.PlayerHeightMm, second.TargetSlot, second.TargetHp, second.IsAirborne));
        Assert.Equal(first.AliveMonsters, second.AliveMonsters);
        Assert.Equal((first.Attempt.IsCleared, first.Attempt.IsFailed), (second.Attempt.IsCleared, second.Attempt.IsFailed));
    }

    private static Battle Player(long hp = 333, long attack = 35) => new(AttackType.Physical, hp, attack, 0, 20, 10);

    private static FieldHuntCombat Create(FakeTimeProvider clock, int stage = 1, long hp = 333, long attack = 35)
        => new(FieldHuntCatalog.Find(stage)!, new PlayerFormationSnapshot(1001, null, null, 1, hp, attack, 0, 20, 10), clock);

    private static void Advance(FieldHuntCombat combat, FakeTimeProvider clock, int milliseconds)
    {
        clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        combat.Update();
    }
}
