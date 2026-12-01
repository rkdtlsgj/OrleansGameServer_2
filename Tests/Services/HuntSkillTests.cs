using OrleansGameServer.Common;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;
using Microsoft.Extensions.Time.Testing;
using System.Reflection;

namespace OrleansGameServer.Tests.Services;

public class HuntSkillTests
{
    [Fact]
    public void AutomaticSkill_DealsTwentyPercentSixTimesAtHundredMillisecondIntervals()
    {
        // 골렘의 물리 방어 25를 뺀 기본 피해 100에서 스킬 1타는 20이다.
        var combat = new HuntCombat(new Battle(AttackType.Physical, 10000, 125, 0, 100, 100), [new(1, 2003, 0)]);

        for (int hit = 0; hit < 6; hit++)
        {
            combat.Update(hit * 100);
            Assert.Equal(500 - (hit + 1) * 20, Assert.Single(combat.AliveMonsters).Hp);
            Assert.Equal(new PlayerHuntMonsterHitSnapshot(hit + 1, 1, 20) { OccurredAtMs = hit * 100 }, Assert.Single(combat.LastMonsterHits));

            combat.Update(hit * 100 + 99);
            Assert.Equal(500 - (hit + 1) * 20, Assert.Single(combat.AliveMonsters).Hp);
        }

        Assert.Equal(new long[] { 0, 100, 200, 300, 400, 500 }, combat.RecentMonsterHits.Select(hit => hit.OccurredAtMs));
        combat.Update(999);
        Assert.Equal(380, Assert.Single(combat.AliveMonsters).Hp);
        combat.Update(1000);
        Assert.Equal(280, Assert.Single(combat.AliveMonsters).Hp);
        Assert.Equal(100, combat.LastMonsterHit!.Damage);
    }

    [Fact]
    public void Skill_HitsBothSidesAndBoundaryButExcludesHeightAirborneAndOutside()
    {
        var combat = new HuntCombat(Player(100),
        [
            new(1, 2001, 3000), new(2, 2002, 5000), new(3, 2003, 5001),
            new(4, 2001, 4000) { HeightMm = 1800 }, new(5, 2001, 4000), new(6, 2003, 4000)
        ]);
        var movement = (HuntMovementState)typeof(HuntCombat).GetField("_movement", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(combat)!;
        typeof(HuntMovementState).GetProperty("X", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(movement, 4000);
        typeof(MonsterEncounter).GetProperty("Airborne", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Monsters(combat)[4], true);

        combat.Update(0);

        Assert.Equal(new[] { 1, 2, 6 }, combat.LastMonsterHits.Select(hit => hit.Slot));
        Assert.Equal(new long[] { 19, 18, 15 }, combat.LastMonsterHits.Select(hit => hit.Damage));
        Assert.Equal(new long?[] { 101, 142, 500, 120, 120, 485 }, combat.AliveMonsters.Select(monster => monster.Hp));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(29, 1)]
    [InlineData(34, 1)]
    [InlineData(35, 2)]
    public void Skill_UsesDefenseThenFloorsWithOneDamageMinimum(long attack, long expected)
    {
        var combat = new HuntCombat(Player(attack), [new(1, 2003, 0)]);
        combat.Update(500);

        Assert.Equal(6, combat.RecentMonsterHits.Length);
        Assert.All(combat.RecentMonsterHits, hit => Assert.Equal(expected, hit.Damage));
    }

    [Fact]
    public void FirstManualInput_DoesNotAutoCastAndQStartsExactlyOnce()
    {
        var state = new HuntSkillState(new FakeTimeProvider());
        var combat = new HuntCombat(Player(26), [new(1, 2003, 0)], skillState: state);
        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(500);
        Assert.Single(combat.RecentMonsterHits);
        Assert.Equal(0, state.RemainingMs(500));

        combat.ApplyControl(new(2, 0, false, false, false) { UseSkill = true }, 500);
        combat.Update(1050);
        Assert.Equal(7, combat.RecentMonsterHits.Length);
        Assert.Equal(new long[] { 550, 650, 750, 850, 950, 1050 }, combat.RecentMonsterHits.Skip(1).Select(hit => hit.OccurredAtMs));
        Assert.Equal(9500, state.RemainingMs(1050));

        // 입력 재전송은 대기시간이 끝나도 새 사용으로 바뀌지 않는다.
        combat.ApplyControl(new(2, 0, false, false, false) { UseSkill = true }, 10550);
        combat.Update(11050);
        Assert.DoesNotContain(combat.RecentMonsterHits, hit => hit.OccurredAtMs > 1050 && hit.OccurredAtMs % 1000 != 550);
        Assert.Equal(0, state.RemainingMs(11050));
    }

    [Fact]
    public void ManualQDuringCooldown_IsNotQueuedAndAutomaticModeCastsWhenReady()
    {
        var state = new HuntSkillState(new FakeTimeProvider());
        var combat = new HuntCombat(Player(26), [new(1, 2003, 0)], skillState: state);
        combat.ApplyControl(new(1, 0, false, false, false) { UseSkill = true }, 0);
        combat.Update(500);
        combat.ApplyControl(new(2, 0, false, false, false) { UseSkill = true }, 500);
        combat.Update(10500);
        Assert.Equal(16, combat.RecentMonsterHits.Length);
        Assert.Equal(0, state.RemainingMs(10500));

        combat.ApplyControl(new(3, 0, false, false, true), 10500);
        combat.Update(11050);
        Assert.Equal(22, combat.RecentMonsterHits.Length);
        Assert.Equal(9500, state.RemainingMs(11050));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(50)]
    public void DelayedFirstManualInput_DoesNotSpendTheAutomaticSkill(long inputAtMs)
    {
        var state = new HuntSkillState(new FakeTimeProvider());
        var combat = new HuntCombat(Player(26), [new(1, 2003, 0)], skillState: state);
        combat.ApplyControl(new(1, 0, false, false, false), inputAtMs);
        combat.Update(500);

        Assert.False(combat.AutoHunt);
        Assert.Single(combat.RecentMonsterHits);
        Assert.Equal(0, state.RemainingMs(500));
    }

    [Fact]
    public void ValidQ_SurvivesANewerMovementInputBeforeTheNextTick()
    {
        var combat = new HuntCombat(Player(26), [new(1, 2003, 0)]);
        combat.ApplyControl(new(1, 0, false, false, false), 0);
        combat.Update(0);
        combat.ApplyControl(new(2, 0, false, false, false) { UseSkill = true }, 1);
        combat.ApplyControl(new(3, 0, false, false, false), 2);
        combat.Update(550);

        Assert.Equal(new long[] { 0, 50, 150, 250, 350, 450, 550 }, combat.RecentMonsterHits.Select(hit => hit.OccurredAtMs));
    }

    [Fact]
    public void OutOfRangeOrAirborneQ_DoesNotConsumeOrQueueTheSkill()
    {
        var state = new HuntSkillState(new FakeTimeProvider());
        var combat = new HuntCombat(Player(26), [new(1, 2003, 3000)], skillState: state);
        combat.ApplyControl(new(1, 0, false, false, false) { UseSkill = true }, 0);
        combat.Update(2000);
        Assert.Equal(0, state.RemainingMs(2000));
        Assert.All(combat.RecentMonsterHits, hit => Assert.Equal(0, hit.OccurredAtMs % 1000));

        var airborne = new HuntCombat(Player(26), [new(1, 2003, 0)], skillState: state);
        airborne.ApplyControl(new(1, 0, true, false, false) { UseSkill = true }, 0);
        airborne.Update(500);
        Assert.Empty(airborne.RecentMonsterHits);
        Assert.Equal(0, state.RemainingMs(500));
    }

    [Fact]
    public void Skill_RechecksRangeAndDoesNotHitAReplacementBoss()
    {
        var combat = new HuntCombat(Player(125), [new(1, 2003, 0)]);
        combat.ApplyControl(new(1, 0, false, false, false) { UseSkill = true }, 0);
        combat.Update(0);
        typeof(MonsterEncounter).GetProperty("X", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Monsters(combat)[0], 5000);
        combat.Update(500);
        Assert.Single(combat.RecentMonsterHits);

        var defeated = new List<int>();
        var wave = new HuntCombat(Player(625), [new(1, 2001, 0), new(2, 2001, 0)], slot =>
        {
            defeated.Add(slot);
            return slot == 2 ? [new(21, 2003, 0)] : null;
        });
        wave.Update(500);
        Assert.Equal(new[] { 1, 2 }, defeated);
        Assert.Equal(new long[] { 120, 120 }, wave.RecentMonsterHits.Select(hit => hit.Damage));
        Assert.Equal((21, 500L), (Assert.Single(wave.AliveMonsters).Slot, wave.AliveMonsters[0].Hp));
    }

    [Fact]
    public void PlayerDeath_StopsTheRemainingHits()
    {
        var combat = new HuntCombat(new Battle(AttackType.Physical, 1, 125, 0, 0, 0), [new(1, 2003, 0)]);
        combat.Update(5000);

        Assert.Equal(0, combat.PlayerHp);
        Assert.Equal(20, Assert.Single(combat.RecentMonsterHits).Damage);
        Assert.Equal(480, Assert.Single(combat.AliveMonsters).Hp);
    }

    [Fact]
    public void RecentHits_KeepAllSixWavesAcrossSlowPollsAndHaveABoundedImmutableHistory()
    {
        var combat = new HuntCombat(Player(26), Enumerable.Range(1, 20).Select(slot => new PlayerHuntMonsterSnapshot(slot, 2003, 0)).ToArray());
        combat.Update(500);
        PlayerHuntMonsterHitSnapshot[] first = combat.RecentMonsterHits;
        Assert.Equal(120, first.Length);
        Assert.Equal(6, first.Count(hit => hit.Slot == 1));

        combat.Update(9000);
        Assert.Equal(256, combat.RecentMonsterHits.Length);
        Assert.Equal((45L, 300L), (combat.RecentMonsterHits[0].Sequence, combat.RecentMonsterHits[^1].Sequence));
        Assert.Equal(120, first.Length);
        Assert.Equal(120, first[^1].Sequence);
        var current = combat.RecentMonsterHits;
        combat.Update(9000);
        Assert.Same(current, combat.RecentMonsterHits);
    }

    [Fact]
    public void SharedCooldown_SurvivesFailureRestartAndFieldDungeonTransitions()
    {
        var clock = new FakeTimeProvider();
        var state = new HuntSkillState(clock);
        var formation = new PlayerFormationSnapshot(1001, null, null, 1, 10000, 35, 0, 100, 100);
        var field = new FieldHuntCombat(FieldHuntCatalog.Find(1)!, formation, clock, state);

        for (int i = 0; i < 100 && field.RecentMonsterHits.Length == 0; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(50));
            field.Update();
        }

        Assert.NotEmpty(field.RecentMonsterHits);
        Assert.Equal(9950, field.SkillCooldownRemainingMs);
        Assert.True(field.Attempt.Fail());
        FieldHuntCombat restarted = field.Restart();
        Assert.Equal(9950, restarted.SkillCooldownRemainingMs);
        Assert.Empty(restarted.RecentMonsterHits);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        var next = new FieldHuntCombat(FieldHuntCatalog.Find(2)!, formation, clock, state);
        var run = new DungeonRun { AccountId = Guid.NewGuid(), RunId = Guid.NewGuid(), ConnectionId = Guid.NewGuid(), DungeonId = 1 };
        var dungeon = new DungeonCombat(run, formation, DungeonCatalog.Find(1)!, clock, state);
        Assert.Equal(9450, next.SkillCooldownRemainingMs);
        Assert.Equal(9450, dungeon.SkillCooldownRemainingMs);
        clock.Advance(TimeSpan.FromMilliseconds(9450));
        Assert.Equal(0, next.SkillCooldownRemainingMs);
        Assert.Equal(0, dungeon.SkillCooldownRemainingMs);
    }

    private static Battle Player(long attack) => new(AttackType.Physical, 10000, attack, 0, 100, 100);
    private static List<MonsterEncounter> Monsters(HuntCombat combat) =>
        (List<MonsterEncounter>)typeof(HuntCombat).GetField("_monsters", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(combat)!;
}
