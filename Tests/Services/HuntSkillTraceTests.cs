using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Common;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Grains;
using OrleansGameServer.Networking;
using OrleansGameServer.Services;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Services;

public class HuntSkillTraceTests
{
    private static readonly Guid TraceHuntId = Guid.Parse("11111111-1111-4111-8111-111111111111");

    [Theory]
    [InlineData(3, 18)]
    [InlineData(20, 120)]
    public void OverlappingMonsters_ReportEverySkillHitAndExactHealthLoss(int monsterCount, int expectedHitCount)
    {
        var state = new HuntSkillState(new FakeTimeProvider());
        var combat = Create(monsterCount, state);
        var delayed = Create(monsterCount, new HuntSkillState(new FakeTimeProvider()));
        FieldHuntInfo initial = Map(combat, state, 0);
        var frames = new List<TraceFrame>();

        // 실제 공격력 125 - 골렘 방어력 25 = 일반 피해 100, 스킬 한 타는 20이다.
        for (int hit = 0; hit < 6; hit++)
        {
            long elapsedMs = hit * 100;
            combat.Update(elapsedMs);
            Assert.Equal(monsterCount, combat.LastMonsterHits.Length);
            Assert.Equal(monsterCount * (hit + 1), combat.RecentMonsterHits.Length);
            Assert.All(combat.LastMonsterHits, damage => Assert.Equal((20L, elapsedMs), (damage.Damage, damage.OccurredAtMs)));
            Assert.All(combat.AliveMonsters, monster => Assert.Equal(500 - 20 * (hit + 1), monster.Hp));
            FieldHuntInfo mapped = Map(combat, state, elapsedMs);
            Assert.Equal(combat.RecentMonsterHits.Select(damage => (damage.Sequence, damage.Slot, damage.Damage, damage.OccurredAtMs)),
                mapped.RecentMonsterHits.Select(damage => (damage.Sequence, damage.Slot, damage.Damage, damage.OccurredAtMs)));
            frames.Add(new(elapsedMs, mapped));
        }

        Assert.Equal(expectedHitCount, combat.RecentMonsterHits.Length);
        Assert.Equal(Enumerable.Range(1, expectedHitCount).Select(sequence => (long)sequence), combat.RecentMonsterHits.Select(hit => hit.Sequence));

        foreach (HuntMonsterInfo monster in initial.AliveMonsters)
        {
            PlayerHuntMonsterHitSnapshot[] hits = combat.RecentMonsterHits.Where(hit => hit.Slot == monster.Slot).ToArray();
            Assert.Equal(new long[] { 0, 100, 200, 300, 400, 500 }, hits.Select(hit => hit.OccurredAtMs));
            Assert.Equal(120, hits.Sum(hit => hit.Damage));
            Assert.Equal(monster.Hp - 120, Assert.Single(combat.AliveMonsters, current => current.Slot == monster.Slot).Hp);
        }

        // 조회가 500ms 늦거나 같은 응답을 다시 조회해도 순번·피해·체력은 같아야 한다.
        delayed.Update(500);
        Assert.Equal(combat.RecentMonsterHits, delayed.RecentMonsterHits);
        Assert.Equal(combat.AliveMonsters, delayed.AliveMonsters);
        PlayerHuntMonsterHitSnapshot[] previous = combat.RecentMonsterHits;
        combat.Update(500);
        Assert.Same(previous, combat.RecentMonsterHits);
        Assert.Equal(expectedHitCount, frames[^1].Hunt.RecentMonsterHits.Length);
        Assert.All(frames[^1].Hunt.RecentMonsterHits, hit => Assert.Equal(20, hit.Damage));
        Assert.Equal(9500, frames[^1].Hunt.SkillCooldownRemainingMs);
        Assert.Empty(initial.RecentMonsterHits);
        Assert.All(initial.AliveMonsters, monster => Assert.Equal(500, monster.Hp));

        if (monsterCount == 3)
            WriteTraceIfRequested(initial, frames, expectedHitCount);
    }

    [Fact]
    public void EarlyKill_ReportsOnlyActualHealthLossAndNoSixthHitForTheDeadMonster()
    {
        var combat = new HuntCombat(Player(130), [new(1, 2001, 500), new(2, 2003, 500), new(3, 2003, 500)]);
        combat.Update(500);

        Assert.Equal(17, combat.RecentMonsterHits.Length);
        Assert.Equal(new long[] { 25, 25, 25, 25, 20 }, combat.RecentMonsterHits.Where(hit => hit.Slot == 1).Select(hit => hit.Damage));
        Assert.DoesNotContain(combat.RecentMonsterHits, hit => hit.Slot == 1 && hit.OccurredAtMs == 500);
        Assert.Equal(new[] { 2, 3 }, combat.LastMonsterHits.Select(hit => hit.Slot));
        Assert.All(combat.AliveMonsters, monster => Assert.Equal(374, monster.Hp));
        Assert.Equal(372, combat.RecentMonsterHits.Sum(hit => hit.Damage));
        Assert.Equal(1120 - 372, combat.AliveMonsters.Sum(monster => monster.Hp));
        Assert.All(combat.RecentMonsterHits, hit => Assert.True(hit.Damage > 0));
    }

    [Fact]
    public void JumpDuringSkill_DoesNotInventHitsOutsideTheGroundedAttackRange()
    {
        var combat = Create(3, new HuntSkillState(new FakeTimeProvider()));
        combat.ApplyControl(new(1, 0, false, false, false) { UseSkill = true }, 0);
        combat.Update(0);
        combat.ApplyControl(new(2, 0, true, false, false), 50);
        combat.Update(500);

        Assert.True(combat.IsAirborne);
        Assert.Equal(3, combat.RecentMonsterHits.Length);
        Assert.All(combat.RecentMonsterHits, hit => Assert.Equal((20L, 0L), (hit.Damage, hit.OccurredAtMs)));
        Assert.All(combat.AliveMonsters, monster => Assert.Equal(480, monster.Hp));
    }

    private static HuntCombat Create(int monsterCount, HuntSkillState state) => new(Player(125),
        Enumerable.Range(1, monsterCount).Select(slot => new PlayerHuntMonsterSnapshot(slot, 2003, 500)).ToArray(), skillState: state);

    private static Battle Player(long attack) => new(AttackType.Physical, 10000, attack, 0, 100, 100);

    // 서버 전투 결과를 실제 TCP 응답 변환기에 통과시켜 Unity에 전달되는 필드를 확인한다.
    private static FieldHuntInfo Map(HuntCombat combat, HuntSkillState state, long elapsedMs)
    {
        var snapshot = new PlayerFieldHuntSnapshot(TraceHuntId, 1, 1, "겹친 몬스터 6연타 검증", FieldHuntStatus.Active,
            combat.PlayerHp, 10000, combat.PlayerPositionMm, combat.AliveMonsters.Length, false, combat.TargetSlot, 2003, combat.Target.Hp)
        {
            AliveMonsters = combat.AliveMonsters,
            PlayerHeightMm = combat.PlayerHeightMm,
            IsAirborne = combat.IsAirborne,
            Platforms = HuntMovement.Platforms,
            AutoHunt = combat.AutoHunt,
            MonsterAttackSequence = combat.MonsterAttackSequence,
            LastAttackerSlot = combat.LastAttackerSlot,
            LastMonsterHit = combat.LastMonsterHit,
            LastMonsterHits = combat.LastMonsterHits,
            RecentMonsterHits = combat.RecentMonsterHits,
            SkillCooldownRemainingMs = state.RemainingMs(elapsedMs)
        };
        var result = new PlayerFieldHuntResult(ErrorCode.None, snapshot);
        var method = typeof(RequestDispatcher).GetMethod("ToFieldHuntResponse", BindingFlags.Static | BindingFlags.NonPublic)!;
        var response = Assert.IsType<Response>(method.Invoke(null, [result]));
        Assert.True(response.Ok);
        return Assert.IsType<FieldHuntInfo>(response.Data);
    }

    // 기본 테스트는 파일을 쓰지 않는다. 시각 검증을 요청한 실행에서만 서버 응답을 보관한다.
    private static void WriteTraceIfRequested(FieldHuntInfo initial, List<TraceFrame> frames, int expectedHitCount)
    {
        string? requestedPath = Environment.GetEnvironmentVariable("ORLEANS_GAME_HIT_TRACE_PATH");

        if (string.IsNullOrWhiteSpace(requestedPath))
            return;

        string path = Path.GetFullPath(requestedPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var trace = new { Initial = initial, Frames = frames, ExpectedHitCount = expectedHitCount, ExpectedDamagePerMonster = 120 };
        File.WriteAllText(path, JsonSerializer.Serialize(trace, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed record TraceFrame(long ElapsedMs, FieldHuntInfo Hunt);
}
