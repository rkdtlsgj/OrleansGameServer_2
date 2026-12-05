using OrleansGameServer.Grains;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class HuntMovementTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlayerJump_KeepsHeightAndLandsInSevenHundredMilliseconds(bool automatic)
    {
        var movement = new HuntMovementState();
        movement.SetTarget(new(1, 2001, 3000), 0);
        movement.AdvanceTo(1000);

        if (automatic)
            movement.SetTarget(new(2, 2001, 3000) { HeightMm = 1800 }, 1000);
        else
            movement.ApplyControl(new(1, 0, true, false, false), 1000);

        movement.AdvanceTo(1525);
        Assert.Equal((2000, 2025, true), (movement.X, movement.Y, movement.Airborne));
        movement.AdvanceTo(1699);
        Assert.True(movement.Airborne);
        movement.AdvanceTo(1700);
        Assert.Equal((2000, 1800, false), (movement.X, movement.Y, movement.Airborne));
    }

    [Fact]
    public void PlayerJump_WithoutUpperPlatform_KeepsNineHundredMillimeterHeight()
    {
        var movement = new HuntMovementState();
        movement.ApplyControl(new(1, 0, true, false, false), 0);
        movement.AdvanceTo(350);
        Assert.Equal((0, 900, true), (movement.X, movement.Y, movement.Airborne));
        movement.AdvanceTo(700);
        Assert.Equal((0, 0, false), (movement.X, movement.Y, movement.Airborne));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlayerDrop_AcceleratesAndLandsInFourHundredMilliseconds(bool automatic)
    {
        var movement = new HuntMovementState();
        movement.SetTarget(new(1, 2001, 3000), 0);
        movement.AdvanceTo(1000);
        movement.ApplyControl(new(1, 0, true, false, false), 1000);
        movement.AdvanceTo(2000);

        if (automatic)
            movement.ApplyControl(new(2, 0, false, false, true), 2000);
        else
            movement.ApplyControl(new(2, 0, false, true, false), 2000);

        movement.AdvanceTo(2200);
        Assert.Equal((2000, 1350, true), (movement.X, movement.Y, movement.Airborne));
        movement.AdvanceTo(2399);
        Assert.True(movement.Airborne);
        movement.AdvanceTo(2400);
        Assert.Equal((2000, 0, false), (movement.X, movement.Y, movement.Airborne));
    }

    [Fact]
    public void PlayerJump_HorizontalInputContinuesAfterLandingUntilItsOriginalExpiry()
    {
        var movement = new HuntMovementState();
        movement.SetTarget(new(1, 2001, 3000), 0);
        movement.AdvanceTo(1000);
        movement.ApplyControl(new(1, 1, true, false, false), 1000);
        movement.AdvanceTo(1700);
        Assert.Equal((3400, 1800, false), (movement.X, movement.Y, movement.Airborne));
        movement.AdvanceTo(1750);
        Assert.Equal((3500, 1800, false), (movement.X, movement.Y, movement.Airborne));
        movement.AdvanceTo(3000);
        Assert.Equal((3500, 1800, false), (movement.X, movement.Y, movement.Airborne));
    }

    [Fact]
    public void PlayerWalkOff_UsesTheSameFallTimeAsDropThrough()
    {
        var movement = new HuntMovementState();
        movement.SetTarget(new(1, 2001, 3000), 0);
        movement.AdvanceTo(1000);
        movement.ApplyControl(new(1, 0, true, false, false), 1000);
        movement.AdvanceTo(2000);
        movement.ApplyControl(new(2, -1, false, false, false), 2000);
        movement.AdvanceTo(2001);
        Assert.Equal((1998, 1800, true), (movement.X, movement.Y, movement.Airborne));
        movement.AdvanceTo(2201);
        Assert.Equal((1598, 1350, true), (movement.X, movement.Y, movement.Airborne));
        movement.AdvanceTo(2400);
        Assert.True(movement.Airborne);
        movement.AdvanceTo(2401);
        Assert.Equal((1198, 0, false), (movement.X, movement.Y, movement.Airborne));
    }

    [Fact]
    public void SpawnedWave_HasDistinctPositionsOnPlatformsAndRoomForTheBoss()
    {
        var monsters = MonsterEncounter.SpawnMonsters(2001, 1, 20);
        var boss = Assert.Single(MonsterEncounter.SpawnMonsters(2003, 21, 1));
        Assert.Equal(21, boss.Slot);
        Assert.Equal(3600, boss.HeightMm);

        foreach (var layer in monsters.Append(boss).GroupBy(monster => monster.HeightMm))
        {
            var platform = Assert.Single(HuntMovement.Platforms, platform => platform.HeightMm == layer.Key);
            int[] positions = layer.Select(monster => monster.PositionMm).Order().ToArray();
            Assert.All(positions, x => Assert.InRange(x, platform.LeftMm, platform.RightMm));
            Assert.All(positions.Zip(positions.Skip(1)), pair => Assert.True(pair.Second - pair.First >= 1000));
        }
    }

    [Fact]
    public void Jump_RisesAboveTheLandingPlatformThenWalksIntoRange()
    {
        var movement = new HuntMovement(2000, 0, new(2, 2001, 5000) { HeightMm = 1800 });
        Assert.Equal((2000, 0, true), movement.PositionAt(0));
        Assert.InRange(movement.PositionAt(750).Y, 1801, 2400);
        Assert.Equal((2000, 1800, false), movement.PositionAt(1000));
        Assert.Equal((3000, 1800, false), movement.PositionAt(1500));
        Assert.Equal((4000, 1800, false), movement.PositionAt(2000));
        Assert.Equal(2000, movement.DurationMs);
    }

    [Fact]
    public void Drop_PassesThroughCurrentPlatformThenWalksLeft()
    {
        var movement = new HuntMovement(4000, 1800, new(3, 2001, 1000));
        Assert.Equal((4000, 1350, true), movement.PositionAt(300));
        Assert.Equal((4000, 0, false), movement.PositionAt(600));
        Assert.Equal((3000, 0, false), movement.PositionAt(1100));
        Assert.Equal((2000, 0, false), movement.PositionAt(1600));
        Assert.Equal(movement.PositionAt(1600), movement.PositionAt(60000));
    }

    [Fact]
    public void UpperPlatform_UsesTwoJumpsAtOverlappingEdges()
    {
        var movement = new HuntMovement(0, 0, new(5, 2001, 9000) { HeightMm = 3600 });
        Assert.Equal((2000, 0, true), movement.PositionAt(1000));
        Assert.Equal((2000, 1800, false), movement.PositionAt(2000));
        Assert.Equal((4000, 1800, true), movement.PositionAt(3000));
        Assert.Equal((4000, 3600, false), movement.PositionAt(4000));
        Assert.Equal((8000, 3600, false), movement.PositionAt(6000));
    }

    [Theory]
    [InlineData(-1, 0, 0, null)]
    [InlineData(999, 1998, 0, null)]
    [InlineData(1000, 2000, 1800, 2000L)]
    [InlineData(1999, 2000, 1800, 2000L)]
    [InlineData(2000, 2000, 1800, null)]
    [InlineData(2999, 3998, 1800, null)]
    [InlineData(3000, 4000, 3600, 4000L)]
    [InlineData(3999, 4000, 3600, 4000L)]
    [InlineData(4000, 4000, 3600, null)]
    [InlineData(5999, 7998, 3600, null)]
    [InlineData(6000, 8000, 3600, null)]
    [InlineData(60000, 8000, 3600, null)]
    public void Navigation_UsesLandingDestinationOnlyDuringEachJump(long elapsedMs, int x, int height, long? landingMs)
    {
        var movement = new HuntMovement(0, 0, new(5, 2001, 9000) { HeightMm = 3600 });

        Assert.Equal((x, height), movement.NavigationPositionAt(elapsedMs));
        Assert.Equal(landingMs, movement.LandingAfter(elapsedMs));
    }

    [Theory]
    [InlineData(-1, 4000, 600L)]
    [InlineData(599, 4000, 600L)]
    [InlineData(600, 4000, null)]
    [InlineData(1599, 2002, null)]
    [InlineData(1600, 2000, null)]
    public void Navigation_UsesLowerLandingBeforeResumingWalking(long elapsedMs, int x, long? landingMs)
    {
        var movement = new HuntMovement(4000, 1800, new(3, 2001, 1000));

        Assert.Equal((x, 0), movement.NavigationPositionAt(elapsedMs));
        Assert.Equal(landingMs, movement.LandingAfter(elapsedMs));
    }

    [Fact]
    public void Navigation_AtAnAlreadyReachedTarget_HasNoLanding()
    {
        var movement = new HuntMovement(2000, 0, new(1, 2001, 3000));

        Assert.Equal((2000, 0), movement.NavigationPositionAt(0));
        Assert.Null(movement.LandingAfter(0));
    }

    [Fact]
    public void MovementQueries_DoNotAllocateDuringRepeatedTicks()
    {
        var movement = new HuntMovement(0, 0, new(5, 2001, 9000) { HeightMm = 3600 });

        for (int i = 0; i < 1000; i++)
        {
            movement.LandingAfter(i);
            movement.NavigationPositionAt(i);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        long checksum = 0;

        for (int i = 0; i < 1000; i++)
        {
            checksum += movement.LandingAfter(i * 7) ?? 0;
            checksum += movement.NavigationPositionAt(i * 7).X;
        }

        long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(checksum > 0);
        Assert.Equal(0, allocatedBytes);
    }

    [Theory]
    [InlineData(-1, 0, 3000, 0)]
    [InlineData(0, 0, 13000, 3600)]
    [InlineData(0, 500, 3000, 0)]
    [InlineData(0, 0, 3000, 999)]
    public void InvalidPlatformPosition_IsRejected(int x, int y, int targetX, int targetY)
    {
        Assert.Throws<InvalidDataException>(() => new HuntMovement(x, y, new PlayerHuntMonsterSnapshot(1, 2001, targetX) { HeightMm = targetY }));
    }
}
