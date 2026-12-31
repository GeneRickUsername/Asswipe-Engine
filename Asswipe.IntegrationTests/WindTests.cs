using Silk.NET.Maths;
using System.Numerics;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Wormholes;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Wind through openings: which way, how strong, and when it stops.</summary>
public sealed class WindTests
{
    /// <summary>A mouth of 3 m, with the air at a tenth of its real speed: the numbers of the design doc.</summary>
    [Theory, InlineData(5f, 7.2f), InlineData(10f, 1.8f), InlineData(20f, 0.45f), InlineData(2f, 20f)]
    public void AMouthDrawsAirInFromAllAround(float distance, float speed)
    {
        var mouth = new WindSource { Area = MathF.Tau * 9f, Speed = 20f, Density = 1.2f };
        Assert.True(Vector3.Distance(mouth.WindAt(new Vector3D<double>(distance, 0, 0)), new Vector3(-speed, 0, 0)) < 0.02f);
        mouth.Speed = -20f;
        Assert.True(Vector3.Distance(mouth.WindAt(new Vector3D<double>(0, 0, distance)), new Vector3(0, 0, speed)) < 0.02f);
    }

    [Fact]
    public void AHoleDrawsOnOneSideAndBlowsOnTheOther()
    {
        var hole = new WindSource { Way = Vector3.UnitX, Area = 1f, Speed = 20f, Density = 1.2f };
        Assert.True(Vector3.Distance(hole.WindAt(new Vector3D<double>(-0.01f, 0, 0)), Vector3.UnitX * 20f) < 0.1f);
        Assert.True(hole.WindAt(new Vector3D<double>(-1, 2, 0)) is { X: > 0, Y: < 0 }); // toward it
        Assert.True(hole.WindAt(new Vector3D<double>(1, 2, 0)) is { X: > 0, Y: > 0 }); // away from it
    }

    /// <summary>The design doc: 43 N on a person at 10 m/s, and 170 N at 20 m/s.</summary>
    [Fact]
    public void ThePushIsWhatItReallyIs()
    {
        WindField Field(float speed) => new([new WindSource { Way = Vector3.UnitX, Area = 1000f, Speed = speed, Density = 1.225f }], 0.7f / 80f, 0.3f);
        Assert.InRange(Field(10f).PushAt(Vector3D<double>.Zero, Vector3.Zero).X * 80f, 42f, 44f);
        Assert.InRange(Field(20f).PushAt(Vector3D<double>.Zero, Vector3.Zero).X * 80f, 168f, 175f);
        Assert.Equal(Vector3.Zero, Field(10f).PushAt(Vector3D<double>.Zero, Vector3.UnitX * 10f)); // carried along
        Assert.Equal(Vector3.Zero, Field(0.2f).PushAt(Vector3D<double>.Zero, Vector3.Zero));
        Assert.Equal(Vector3.Zero, WindField.Still.PushAt(Vector3D<double>.Zero, Vector3.UnitX));
    }

    [Fact]
    public void AHoleInAWallBlowsUntilTheRoomIsEmpty()
    {
        var grid = Blocks.Grid(Blocks.Box(4, 3, 4));
        var map = new AirMap(grid, Blocks.Catalog(), v => GasMix.Filling(Blocks.Substances, v, Blocks.Air.Breathable, 101.325, Blocks.Air.StandardPressure));
        var cell = new BlockCell(5, 2, 2); // in the east wall
        var before = grid[cell];
        grid[cell] = Block.Empty;
        var outside = new GasMix(Blocks.Substances);
        map.Changed(cell, before, _ => new GasMix(Blocks.Substances));
        AirFlow.Step(map, Blocks.Air, outside, 0.1);
        var hole = Assert.Single(map.Openings, o => o.B == AirMap.Outside);
        Assert.Equal(new Vector3(6f, 2.5f, 2.5f), hole.Middle);
        Assert.Equal(Vector3.UnitX, hole.Way);
        Assert.InRange(hole.Flow, 1.0, 21.0);
        Assert.All(map.Openings.Where(o => o != hole), o => Assert.InRange(o.Flow * o.Way.X, -1e-6, 1000.0)); // toward it everywhere
        for (int i = 0; i < 1200 && map.Openings.Count > 0; i++) AirFlow.Step(map, Blocks.Air, outside, 0.1);
        Assert.All(map.Openings, o => Assert.InRange(Math.Abs(o.Flow), 0.0, 0.3));
    }

    [Fact]
    public void AirGoesFromTheThickSideToTheThinOne()
    {
        Assert.Equal(20f, WormholeAirSystem.WindThrough(101f, 0f, Blocks.Air), 1e-3f);
        Assert.Equal(-20f, WormholeAirSystem.WindThrough(0f, 101f, Blocks.Air), 1e-3f);
        Assert.InRange(WormholeAirSystem.WindThrough(101f, 90f, Blocks.Air), 5f, 19f);
        Assert.Equal(0f, WormholeAirSystem.WindThrough(101f, 101f, Blocks.Air));
        Assert.Equal(0f, WormholeAirSystem.WindThrough(0f, 0f, Blocks.Air));
    }
}

/// <summary>Wind in the running game.</summary>
public sealed class WindPlayTests(WindRun fixture) : IClassFixture<WindRun>
{
    [Fact] public void AHoleBlowsUntilTheRoomIsEmpty() { fixture.Run.Assert("load"); fixture.Run.Assert("hole"); fixture.Run.Assert("still"); }

    [Fact] public void AMouthToSpaceDragsPeopleAlong() { fixture.Run.Assert("mouth"); fixture.Run.Assert("drag"); }

    [Fact] public void AMouthFillsAnEmptyRoom() => fixture.Run.Assert("fill");
}

public sealed class WindRun
{
    public readonly ScenarioRun Run = new("wind", ScenarioRun.Timeout(8));
}
