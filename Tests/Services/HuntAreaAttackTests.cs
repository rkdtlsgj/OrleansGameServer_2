using System.Reflection;
using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Common;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class HuntAreaAttackTests
{
    [Fact]
    public void Attack_HitsBothSidesAndBoundaryUsingEachDefenseButExcludesOtherHeightAirborneAndOutside()
    {
        var combat = new HuntCombat(Player(100),
        [
            new(1, 2001, 3000), new(2, 2002, 5000), new(3, 2003, 5001),
            new(4, 2001, 4000) { HeightMm = 1800 }, new(5, 2001, 4000), new(6, 2003, 4000)
        ]);
        // 경계 조건만 검사하도록 첫 틱 직전의 좌표와 공중 상태를 준비한다.
        var movement = (HuntMovementState)typeof(HuntCombat).GetField("_movement", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(combat)!;
        typeof(HuntMovementState).GetProperty("X", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(movement, 4000);
        var monsters = (List<MonsterEncounter>)typeof(HuntCombat).GetField("_monsters", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(combat)!;
        typeof(MonsterEncounter).GetProperty("Airborne", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(monsters[4], true);

        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(0);
        Assert.Equal(new long?[] { 25, 68, 500, 120, 120, 425 }, combat.AliveMonsters.Select(monster => monster.Hp));
        Assert.Equal(new PlayerHuntMonsterHitSnapshot[] { new(1, 1, 95), new(2, 2, 92), new(3, 6, 75) }, combat.LastMonsterHits);
        Assert.Equal(combat.LastMonsterHits[^1], combat.LastMonsterHit);
    }

    [Fact]
    public void AttackCooldown_IsSharedByAllVictimsAndDuplicatePollDoesNotHitAgain()
    {
        var combat = new HuntCombat(Player(35), [new(1, 2001, 0), new(2, 2001, 0)]);
        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(0);
        Assert.All(combat.AliveMonsters, monster => Assert.Equal(90, monster.Hp));
        var firstAttack = combat.LastMonsterHits;
        combat.Update(999);
        combat.Update(999);
        Assert.All(combat.AliveMonsters, monster => Assert.Equal(90, monster.Hp));
        Assert.Same(firstAttack, combat.LastMonsterHits);
        combat.Update(1000);
        Assert.All(combat.AliveMonsters, monster => Assert.Equal(60, monster.Hp));
        Assert.Equal(new PlayerHuntMonsterHitSnapshot[] { new(1, 1, 30), new(2, 2, 30) }, firstAttack);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot[] { new(3, 1, 30) { OccurredAtMs = 1000 }, new(4, 2, 30) { OccurredAtMs = 1000 } }, combat.LastMonsterHits);
    }

    [Fact]
    public void NearbySecondaryMonster_DoesNotStartAnAttackWhileCurrentTargetIsOutOfRange()
    {
        var combat = new HuntCombat(Player(1000), [new(1, 2001, 3000), new(2, 2001, 0)]);
        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(0);
        Assert.All(combat.AliveMonsters, monster => Assert.Equal(120, monster.Hp));
        Assert.Null(combat.LastMonsterHit);
        Assert.Empty(combat.LastMonsterHits);
    }

    [Fact]
    public void SimultaneousKills_InvokeCallbacksOnceInSlotOrderAndDoNotAttackTheNewBoss()
    {
        var defeated = new List<int>();
        var combat = new HuntCombat(Player(1000), [new(3, 2001, 0), new(1, 2001, 0), new(2, 2001, 0)], slot =>
        {
            defeated.Add(slot);
            return slot == 3 ? [new(21, 2003, 0)] : null;
        });

        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(0);
        Assert.Equal(new[] { 1, 2, 3 }, defeated);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot[] { new(1, 1, 120), new(2, 2, 120), new(3, 3, 120) }, combat.LastMonsterHits);
        var boss = Assert.Single(combat.AliveMonsters);
        Assert.Equal((21, 500L), (boss.Slot, boss.Hp));
        Assert.Equal(9975, combat.PlayerHp);
        combat.Update(999);
        Assert.Equal(500, Assert.Single(combat.AliveMonsters).Hp);
        Assert.Equal(new[] { 1, 2, 3 }, defeated);
        combat.Update(1000);
        Assert.Empty(combat.AliveMonsters);
        Assert.Equal(new[] { 1, 2, 3, 21 }, defeated);
        Assert.Equal(new PlayerHuntMonsterHitSnapshot(4, 21, 500) { OccurredAtMs = 1000 }, Assert.Single(combat.LastMonsterHits));
    }

    [Fact]
    public void SimultaneousKills_RemoveEveryDeadMonsterBeforeContactDamage()
    {
        var combat = new HuntCombat(Player(1000), [new(1, 2001, 0), new(2, 2002, 0)]);
        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(0);
        Assert.Empty(combat.AliveMonsters);
        Assert.Equal(10000, combat.PlayerHp);
        Assert.Equal(0, combat.MonsterAttackSequence);
    }

    [Fact]
    public void FinalFieldMonsterWithLowerSlot_StillSpawnsTheFixedBossSlot()
    {
        var stage = FieldHuntCatalog.Find(10)!;
        var combat = new FieldHuntCombat(stage, new PlayerFormationSnapshot(1001, null, null, 1, 10000, 1000, 0, 20, 10), new FakeTimeProvider());

        // 마지막 일반 몬스터가 20번이라고 가정하지 않도록 1번만 남긴다.
        for (int slot = 2; slot <= stage.FieldMonsterCount; slot++)
            Assert.True(combat.Attempt.ReportDefeat(slot));

        var callback = typeof(FieldHuntCombat).GetMethod("OnDefeated", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var spawned = Assert.IsType<PlayerHuntMonsterSnapshot[]>(callback.Invoke(combat, [1]));
        Assert.Equal((21, 2003), (Assert.Single(spawned).Slot, spawned[0].MonsterId));
        Assert.True(combat.Attempt.BossActive);
        Assert.Null(callback.Invoke(combat, [1]));
        Assert.True(combat.Attempt.ReportDefeat(21));
        Assert.True(combat.Attempt.IsCleared);
    }

    private static Battle Player(long attack) => new(AttackType.Physical, 10000, attack, 0, 20, 10);
}
