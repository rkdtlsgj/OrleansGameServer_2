using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class HuntControlTests
{
    [Fact]
    public void ManualDirection_ExpiresAndDuplicateInputDoesNotExtendIt()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock);
        combat.ApplyControl(new(1, 1, false, false, false));
        Advance(combat, clock, 500);
        Assert.Equal(1000, combat.PlayerPositionMm);
        combat.ApplyControl(new(1, 1, false, false, false));
        Advance(combat, clock, 500);
        Assert.Equal(1500, combat.PlayerPositionMm);
        Assert.False(combat.AutoHunt);
        combat.ApplyControl(new(2, -1, false, false, false));
        Advance(combat, clock, 250);
        Assert.Equal(1000, combat.PlayerPositionMm);
    }

    [Fact]
    public void ManualJump_DuplicateDoesNotRestartAndDownJumpLandsBelow()
    {
        var clock = new FakeTimeProvider();
        var combat = new MovementProbe(clock);
        Advance(combat, clock, 1000);
        combat.ApplyControl(new(1, 0, true, false, false));
        Advance(combat, clock, 500);
        Assert.True(combat.IsAirborne);
        Assert.Equal(1800, combat.PlayerHeightMm);
        combat.ApplyControl(new(1, 0, true, false, false));
        Advance(combat, clock, 500);
        Assert.False(combat.IsAirborne);
        Assert.Equal(1800, combat.PlayerHeightMm);
        combat.ApplyControl(new(2, 0, false, true, false));
        Advance(combat, clock, 300);
        Assert.True(combat.IsAirborne);
        Assert.Equal(1350, combat.PlayerHeightMm);
        Advance(combat, clock, 300);
        Assert.False(combat.IsAirborne);
        Assert.Equal(0, combat.PlayerHeightMm);
    }

    [Fact]
    public void ToggleDuringFlight_KeepsPositionHealthAndFinishesLanding()
    {
        var clock = new FakeTimeProvider();
        var combat = new MovementProbe(clock);
        Advance(combat, clock, 1000);
        combat.SetTarget(new(2, 2001, 5000) { HeightMm = 1800 });
        Advance(combat, clock, 500);
        Assert.True(combat.IsAirborne);
        var before = (combat.PlayerPositionMm, combat.PlayerHeightMm);
        combat.ApplyControl(new(1, 0, false, false, false));
        Assert.Equal(before, (combat.PlayerPositionMm, combat.PlayerHeightMm));
        Advance(combat, clock, 1000);
        Assert.Equal((2000, 1800, false), (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.IsAirborne));
        combat.ApplyControl(new(2, 0, false, false, true));
        Advance(combat, clock, 1000);
        Assert.Equal(4000, combat.PlayerPositionMm);
    }

    [Fact]
    public void ToggleAtAttackRange_DoesNotResetDamageOrCooldown()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock);
        Until(combat, clock, () => combat.TargetHp < 120);
        var before = (combat.TargetHp, combat.PlayerHp);
        combat.ApplyControl(new(1, 0, false, false, false));
        combat.ApplyControl(new(2, 0, false, false, true));
        Assert.Equal(before, (combat.TargetHp, combat.PlayerHp));
        Advance(combat, clock, 999);
        Assert.Equal(before.TargetHp, combat.TargetHp);
        Advance(combat, clock, 1);
        Assert.Equal(before.TargetHp - 30, combat.TargetHp);
    }

    [Fact]
    public void Dungeon_UsesTheSameManualMovementAndResumesTheSameWave()
    {
        var clock = new FakeTimeProvider();
        var run = new DungeonRun { AccountId = Guid.NewGuid(), ConnectionId = Guid.NewGuid(), RunId = Guid.NewGuid(), DungeonId = 1 };
        var combat = new DungeonCombat(run, Formation(35), DungeonCatalog.Find(1)!, clock);
        combat.ApplyControl(new(1, 1, false, false, false));
        clock.Advance(TimeSpan.FromMilliseconds(500));
        combat.Update();
        Assert.Equal(1000, combat.PlayerPositionMm);
        Assert.Equal(3, combat.AliveMonsters.Length);
        combat.ApplyControl(new(2, 0, false, false, true));
        clock.Advance(TimeSpan.FromMinutes(1));
        combat.Update();
        Assert.Empty(combat.AliveMonsters);
        Assert.Equal(0, combat.MonsterHp);
        Assert.InRange(combat.PlayerHp, 1, combat.PlayerMaxHp);
    }

    [Fact]
    public void ModeChanges_DoNotResetContactProtectionOrHealth()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock);
        Until(combat, clock, () => combat.PlayerHp < combat.PlayerMaxHp);
        long health = combat.PlayerHp;
        combat.ApplyControl(new(1, 0, false, false, false));
        combat.ApplyControl(new(2, 0, false, false, true));
        Assert.Equal(health, combat.PlayerHp);
        Advance(combat, clock, 999);
        Assert.Equal(health, combat.PlayerHp);
    }

    [Fact]
    public void NextMonster_KeepsManualModeInputExpiryAndSequence()
    {
        var clock = new FakeTimeProvider();
        var combat = Create(clock, 125);
        combat.ApplyControl(new(1, 1, false, false, false));
        Advance(combat, clock, 500);
        combat.ApplyControl(new(2, 1, false, false, false));
        Advance(combat, clock, 500);
        Assert.Equal(2, combat.TargetSlot);
        Assert.False(combat.AutoHunt);
        combat.ApplyControl(new(2, 0, false, false, true));
        Advance(combat, clock, 1000);
        Assert.Equal((2500, 0), (combat.PlayerPositionMm, combat.PlayerHeightMm));
        Assert.False(combat.AutoHunt);
        Assert.InRange(combat.AliveMonsters.Length, 1, 9);
    }

    [Fact]
    public void ManualFlight_CanSteerAndIgnoreAnotherJumpUntilLanding()
    {
        var clock = new FakeTimeProvider();
        var combat = new MovementProbe(clock);
        Advance(combat, clock, 1000);
        combat.ApplyControl(new(1, 1, true, false, false));
        Advance(combat, clock, 500);
        Assert.Equal((3000, 1800, true), (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.IsAirborne));
        combat.ApplyControl(new(2, 0, true, false, false));
        Advance(combat, clock, 500);
        Assert.Equal((3000, 1800, false), (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.IsAirborne));
    }

    [Fact]
    public void AutoEnabledDuringManualFlight_KeepsTheFlightAndThenApproachesTheOriginalTarget()
    {
        var clock = new FakeTimeProvider();
        var combat = new MovementProbe(clock);
        Advance(combat, clock, 1000);
        combat.ApplyControl(new(1, 0, true, false, false));
        Advance(combat, clock, 500);
        combat.ApplyControl(new(2, 0, false, false, true));
        Assert.Equal((2000, 1800, true), (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.IsAirborne));
        Advance(combat, clock, 500);
        Assert.Equal(1800, combat.PlayerHeightMm);
        Assert.True(combat.IsAirborne);
        Advance(combat, clock, 600);
        Assert.Equal((2000, 0, false), (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.IsAirborne));
    }

    [Fact]
    public void ManualFlightAndLease_DelayedUpdateMatchesFrequentUpdates()
    {
        var fastClock = new FakeTimeProvider();
        var slowClock = new FakeTimeProvider();
        var fast = new MovementProbe(fastClock);
        var slow = new MovementProbe(slowClock);
        Advance(fast, fastClock, 1000);
        Advance(slow, slowClock, 1000);
        var input = new HuntControlInfo(1, 1, true, false, false);
        fast.ApplyControl(input);
        slow.ApplyControl(input);

        for (int i = 0; i < 20; i++)
            Advance(fast, fastClock, 125);

        Advance(slow, slowClock, 2500);
        Assert.Equal((fast.PlayerPositionMm, fast.PlayerHeightMm, fast.IsAirborne),
            (slow.PlayerPositionMm, slow.PlayerHeightMm, slow.IsAirborne));
        Assert.Equal((3500, 1800, false), (slow.PlayerPositionMm, slow.PlayerHeightMm, slow.IsAirborne));
    }

    [Theory]
    [InlineData(0, 0, false, false)]
    [InlineData(1, 2, false, false)]
    [InlineData(1, 0, true, true)]
    public void InvalidControl_IsRejected(long sequence, int horizontal, bool jump, bool drop)
    {
        var combat = Create(new FakeTimeProvider());
        Assert.Throws<ArgumentException>(() => combat.ApplyControl(new(sequence, horizontal, jump, drop, false)));
    }

    [Fact]
    public void Control_UsesOneServerTimestampForMovementAndInput()
    {
        var clock = new AdvancingClock();
        var combat = new FieldHuntCombat(FieldHuntCatalog.Find(1)!, Formation(125), clock);
        clock.Milliseconds = 1995;
        int reads = clock.Reads;
        combat.ApplyControl(new(1, 0, false, false, false));
        Assert.Equal(1, clock.Reads - reads);
    }

    private sealed class AdvancingClock : TimeProvider
    {
        internal long Milliseconds { get; set; }
        internal int Reads { get; private set; }
        public override long TimestampFrequency => 1000;

        public override long GetTimestamp()
        {
            Reads++;
            long timestamp = Milliseconds;
            Milliseconds += 10;
            return timestamp;
        }
    }

    private static PlayerFormationSnapshot Formation(long physical) => new(1001, null, null, 1, 333, physical, 0, 20, 10);
    private static FieldHuntCombat Create(FakeTimeProvider clock, long physical = 35) => new(FieldHuntCatalog.Find(1)!, Formation(physical), clock);

    private static void Advance(FieldHuntCombat combat, FakeTimeProvider clock, int milliseconds)
    {
        clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        combat.Update();
    }

    private static void Until(FieldHuntCombat combat, FakeTimeProvider clock, Func<bool> condition)
    {
        for (int i = 0; i < 2000 && !condition(); i++)
            Advance(combat, clock, 50);

        Assert.True(condition());
    }

    private static void Advance(MovementProbe movement, FakeTimeProvider clock, int milliseconds)
    {
        clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        movement.Update();
    }

    // 입력과 비행 자체는 배회 몬스터 없이 고정 목표로 검증한다.
    private sealed class MovementProbe
    {
        private readonly FakeTimeProvider _clock;
        private readonly long _startedAt;
        private readonly HuntMovementState _movement = new();
        internal int PlayerPositionMm => _movement.X;
        internal int PlayerHeightMm => _movement.Y;
        internal bool IsAirborne => _movement.Airborne;
        private long NowMs => _clock.GetElapsedTime(_startedAt).Ticks / TimeSpan.TicksPerMillisecond;

        internal MovementProbe(FakeTimeProvider clock)
        {
            _clock = clock;
            _startedAt = clock.GetTimestamp();
            _movement.SetTarget(new(1, 2001, 3000), 0);
        }

        internal void Update() => _movement.AdvanceTo(NowMs);
        internal void SetTarget(PlayerHuntMonsterSnapshot target) => _movement.SetTarget(target, NowMs);

        internal void ApplyControl(HuntControlInfo control)
        {
            Update();
            _movement.ApplyControl(control, NowMs);
        }
    }
}
