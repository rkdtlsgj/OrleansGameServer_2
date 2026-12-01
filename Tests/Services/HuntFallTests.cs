using Microsoft.Extensions.Time.Testing;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class HuntFallTests
{
    [Fact]
    public void Dungeon_RightPlatformEdgeFallsAndGroundStopsAtTheWorldBoundary()
    {
        var clock = new FakeTimeProvider();
        var formation = new PlayerFormationSnapshot(1001, null, null, 1, 100000, 1, 0, 20, 10);
        var run = new DungeonRun { AccountId = Guid.NewGuid(), RunId = Guid.NewGuid(), ConnectionId = Guid.NewGuid(), DungeonId = 1 };
        var combat = new DungeonCombat(run, formation, DungeonCatalog.Find(1)!, clock);
        void Step(int milliseconds)
        {
            clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
            combat.Update();
        }

        combat.ApplyControl(new(1, 1, false, false, false));
        Step(500);
        combat.ApplyControl(new(2, 1, false, false, false));
        Step(500);
        combat.ApplyControl(new(3, 0, true, false, false));
        Step(1000);

        for (int sequence = 4; sequence <= 11; sequence++)
        {
            combat.ApplyControl(new(sequence, 1, false, false, false));
            Step(750);
        }

        Assert.Equal((14000, 1800, false), (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.IsAirborne));
        combat.ApplyControl(new(12, 1, false, false, false));
        Step(301);
        Assert.Equal((14602, 1350, true), (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.IsAirborne));
        Assert.Equal(3, combat.AliveMonsters.Length);
        Assert.True(combat.PlayerHp > 0);
        Step(300);
        Assert.Equal((15202, 0, false), (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.IsAirborne));
        combat.ApplyControl(new(13, 1, false, false, false));
        Step(2000);
        Assert.Equal((16000, 0, false), (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.IsAirborne));
        Assert.Equal(run.RunId, combat.RunId);
    }

    [Fact]
    public void WalkingOffMiddlePlatform_FallsToGround()
    {
        var clock = new FakeTimeProvider();
        var combat = AtMiddleLeft(clock);
        combat.ApplyControl(new(2, -1, false, false, false));
        Advance(combat, clock, 1);
        Assert.Equal((1998, 1800, true), Position(combat));
        Advance(combat, clock, 300);
        Assert.Equal((1398, 1350, true), Position(combat));
        Advance(combat, clock, 300);
        Assert.Equal((798, 0, false), Position(combat));
    }

    [Fact]
    public void WalkingOffUpperPlatform_LandsOnMiddlePlatform()
    {
        var clock = new FakeTimeProvider();
        var combat = AtUpperLeft(clock);
        combat.ApplyControl(new(5, -1, false, false, false));
        Advance(combat, clock, 601);
        Assert.Equal((2798, 1800, false), Position(combat));
    }

    [Fact]
    public void ExactPlatformEdge_IsSupportedUntilTheNextMillisecond()
    {
        var clock = new FakeTimeProvider();
        var combat = AtUpperLeft(clock);
        combat.ApplyControl(new(5, 1, false, false, false));
        Advance(combat, clock, 1);
        combat.ApplyControl(new(6, -1, false, false, false));
        Advance(combat, clock, 1);
        Assert.Equal((4000, 3600, false), Position(combat));
        Advance(combat, clock, 1);
        Assert.Equal((3998, 3600, true), Position(combat));
    }

    [Theory]
    [InlineData(749, 3998, true)]
    [InlineData(750, 4000, false)]
    public void LeaseExpiryAtPlatformEdge_UsesTheLastSupportedPosition(int moveRightMs, int expectedX, bool falling)
    {
        var clock = new FakeTimeProvider();
        var combat = AtUpperLeft(clock);
        combat.ApplyControl(new(5, 1, false, false, false));
        Advance(combat, clock, moveRightMs);
        combat.ApplyControl(new(6, -1, false, false, false));
        Advance(combat, clock, 750);
        Assert.Equal((expectedX, 3600, falling), Position(combat));
        Advance(combat, clock, 100);
        Assert.Equal(expectedX, combat.PlayerPositionMm);
        Assert.Equal(falling, combat.IsAirborne);
    }

    [Fact]
    public void SteeringBackUnderTheOriginalPlatform_DoesNotSnapUpToIt()
    {
        var clock = new FakeTimeProvider();
        var combat = AtUpperLeft(clock);
        combat.ApplyControl(new(5, -1, false, false, false));
        Advance(combat, clock, 101);
        combat.ApplyControl(new(6, 1, false, false, false));
        Advance(combat, clock, 201);
        Assert.Equal((4200, 3147, true), Position(combat));
        Advance(combat, clock, 299);
        Assert.Equal((4798, 1800, false), Position(combat));
    }

    [Fact]
    public void RepeatedAutoToggleDuringFall_PreservesGravityAndResumesOnlyAfterLanding()
    {
        var clock = new FakeTimeProvider();
        var combat = AtUpperLeft(clock);
        combat.ApplyControl(new(5, -1, false, false, false));
        Advance(combat, clock, 301);
        combat.ApplyControl(new(6, 0, false, false, true));
        Advance(combat, clock, 100);
        Assert.Equal((3398, 2800, true), Position(combat));
        combat.ApplyControl(new(7, 1, false, false, false));
        Advance(combat, clock, 100);
        Assert.Equal((3598, 2350, true), Position(combat));
        combat.ApplyControl(new(8, 0, false, false, true));
        Advance(combat, clock, 100);
        Assert.Equal((3598, 1800, true), Position(combat));
        Advance(combat, clock, 600);
        Assert.Equal((3598, 0, false), Position(combat));
        Assert.True(combat.AutoHunt);
    }

    [Fact]
    public void InputLeaseExpiry_StopsHorizontalMovementButNotGravity()
    {
        var clock = new FakeTimeProvider();
        var combat = AtMiddleLeft(clock);
        combat.ApplyControl(new(2, 1, false, false, false));
        Advance(combat, clock, 500);
        combat.ApplyControl(new(3, -1, false, false, false));
        Advance(combat, clock, 800);
        Assert.Equal(1500, combat.PlayerPositionMm);
        Assert.True(combat.IsAirborne);
        Assert.InRange(combat.PlayerHeightMm, 1, 1799);
        Advance(combat, clock, 301);
        Assert.Equal((1500, 0, false), Position(combat));
    }

    [Fact]
    public void DirectionChangeAndJumpDuringFall_DoNotResetVerticalVelocity()
    {
        var clock = new FakeTimeProvider();
        var combat = AtMiddleLeft(clock);
        combat.ApplyControl(new(2, -1, false, false, false));
        Advance(combat, clock, 301);
        combat.ApplyControl(new(3, 1, true, false, false));
        Advance(combat, clock, 300);
        Assert.Equal((1998, 0, false), Position(combat));
    }

    [Fact]
    public void AutoEnabledDuringFall_WaitsForLandingBeforeApproachingTarget()
    {
        var clock = new FakeTimeProvider();
        var combat = AtMiddleLeft(clock);
        combat.ApplyControl(new(2, -1, false, false, false));
        Advance(combat, clock, 301);
        combat.ApplyControl(new(3, 0, false, false, true));
        Assert.Equal((1398, 1350, true), Position(combat));
        Advance(combat, clock, 300);
        Assert.Equal((1398, 0, false), Position(combat));
        Advance(combat, clock, 301);
        Assert.Equal((2000, 0, false), Position(combat));
    }

    [Fact]
    public void FallingAndLanding_DelayedUpdateMatchesFrequentUpdates()
    {
        var fastClock = new FakeTimeProvider();
        var slowClock = new FakeTimeProvider();
        var fast = AtUpperLeft(fastClock);
        var slow = AtUpperLeft(slowClock);
        fast.ApplyControl(new(5, -1, false, false, false));
        slow.ApplyControl(new(5, -1, false, false, false));

        for (int i = 0; i < 25; i++)
            Advance(fast, fastClock, 40);

        Advance(slow, slowClock, 1000);
        Assert.Equal(Position(fast), Position(slow));
        Assert.Equal((2500, 1800, false), Position(slow));
        fast.ApplyControl(new(6, -1, false, false, false));
        slow.ApplyControl(new(6, -1, false, false, false));

        for (int i = 0; i < 25; i++)
            Advance(fast, fastClock, 40);

        Advance(slow, slowClock, 1000);
        Assert.Equal(Position(fast), Position(slow));
        Assert.Equal((1000, 0, false), Position(slow));
    }

    [Fact]
    public void GroundEdge_StopsAtWorldBoundaryWithoutFalling()
    {
        var clock = new FakeTimeProvider();
        var combat = new MovementProbe(clock);
        combat.ApplyControl(new(1, -1, false, false, false));
        Advance(combat, clock, 1000);
        Assert.Equal((0, 0, false), Position(combat));
    }

    private static MovementProbe AtMiddleLeft(FakeTimeProvider clock)
    {
        var combat = new MovementProbe(clock);
        Advance(combat, clock, 1000);
        combat.ApplyControl(new(1, 0, true, false, false));
        Advance(combat, clock, 1000);
        Assert.Equal((2000, 1800, false), Position(combat));
        return combat;
    }

    private static MovementProbe AtUpperLeft(FakeTimeProvider clock)
    {
        var combat = AtMiddleLeft(clock);
        combat.ApplyControl(new(2, 1, false, false, false));
        Advance(combat, clock, 750);
        combat.ApplyControl(new(3, 1, false, false, false));
        Advance(combat, clock, 250);
        combat.ApplyControl(new(4, 0, true, false, false));
        Advance(combat, clock, 1000);
        Assert.Equal((4000, 3600, false), Position(combat));
        return combat;
    }

    private static (int X, int Y, bool Airborne) Position(MovementProbe combat)
        => (combat.PlayerPositionMm, combat.PlayerHeightMm, combat.IsAirborne);

    private static void Advance(MovementProbe combat, FakeTimeProvider clock, int milliseconds)
    {
        clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        combat.Update();
    }

    // 낙하 경계는 몬스터의 추적·피해와 분리해 같은 고정 목표에서 1ms 단위로 확인한다.
    private sealed class MovementProbe
    {
        private readonly FakeTimeProvider _clock;
        private readonly long _startedAt;
        private readonly HuntMovementState _movement = new();
        internal int PlayerPositionMm => _movement.X;
        internal int PlayerHeightMm => _movement.Y;
        internal bool IsAirborne => _movement.Airborne;
        internal bool AutoHunt => _movement.AutoHunt;
        private long NowMs => _clock.GetElapsedTime(_startedAt).Ticks / TimeSpan.TicksPerMillisecond;

        internal MovementProbe(FakeTimeProvider clock)
        {
            _clock = clock;
            _startedAt = clock.GetTimestamp();
            _movement.SetTarget(new(1, 2001, 3000), 0);
        }

        internal void Update() => _movement.AdvanceTo(NowMs);

        internal void ApplyControl(Common.Protocol.HuntControlInfo control)
        {
            Update();
            _movement.ApplyControl(control, NowMs);
        }
    }
}
