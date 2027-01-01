using System.Numerics;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Prototypes.Ground;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Spaces lie apart, and a point belongs to one of them.</summary>
public sealed class SpaceMapTests
{
    private const double Apart = 8000;

    [Fact]
    public void AloneTheMapIsEverywhere()
    {
        var map = new SpaceMap(Apart);
        Assert.Equal(0, map.SlotAt(new Vector3D<double>(1e7, 0, -5)));
        Assert.Equal(default, map.Middle(0));
    }

    [Fact]
    public void EveryPlaceIsItsOwnAndCloseEnoughForFloats()
    {
        var map = new SpaceMap(Apart);
        while (map.Free() is var slot && slot > 0) map.Add(slot);
        var middles = map.Open.Select(map.Middle).ToList();
        Assert.Equal(SpaceMap.Most, middles.Distinct().Count());
        Assert.Equal(SpaceMap.Most, middles.Count);
        foreach (int slot in map.Open)
        {
            var edge = map.Middle(slot) + new Vector3D<double>(2000, -2000, 2000);
            Assert.Equal(slot, map.SlotAt(edge));
            Assert.True(MathF.BitIncrement((float)Math.Abs(edge.X)) - (float)Math.Abs(edge.X) < 0.002f);
        }
        map.Close(5);
        Assert.Equal(5, map.Free());
    }

    /// <summary>Home and the real sizes, with the ground at the origin, and a planet whose middle is there.</summary>
    [Theory]
    [InlineData(60_000, -60_800, 1800, 49)]
    [InlineData(6_371_000, -6_371_000, 8848, 49)]
    [InlineData(3_389_500, -3_389_500, 14_000, 49)]
    [InlineData(6_371_000, 0, 8848, 300)]
    public void ABigPlanetLeavesRoomInItsRock(double radius, double y, float relief, int least)
    {
        var map = new SpaceMap(Apart);
        Vector3D<double> middle = new(0, y, 0);
        map.Hold(0, middle, radius * 1.15, radius - SolarBodySystem.Deepest(relief));
        int found = 0;
        while (map.Free() is var slot && slot > 0) { map.Add(slot); found++; }
        Assert.True(found >= least, $"{found} places");
        foreach (int slot in map.Open.Where(s => s != 0))
        {
            Assert.Equal(slot, map.SlotAt(map.Middle(slot) + new Vector3D<double>(2000, -2000, 2000)));
            double far = (map.Middle(slot) - middle).Length;
            Assert.True(far > radius * 1.15 + 3999 || far < radius - relief - 3999);
        }
        // All ground and sky are still the planet's.
        foreach (double over in new[] { -relief, 0.0, relief, radius * 0.14 }) Assert.Equal(0, map.SlotAt(middle + new Vector3D<double>(0, radius + over, 0)));
    }

    /// <summary>A moon doesn't fit between ships. It gets a place where no part of it is in the planet or in another moon.</summary>
    [Theory]
    [InlineData(60_000, -60_800, 10_000)]
    [InlineData(6_371_000, -6_371_000, 1_737_400)]
    public void AMoonHasItsOwnPlace(double radius, double y, double moon)
    {
        var map = new SpaceMap(Apart);
        map.Hold(0, new(0, y, 0), radius * 1.15);
        var slots = new List<int>();
        for (int i = 0; i < 2; i++)
        {
            int slot = map.FreeFor(moon * 1.15);
            Assert.True(slot >= SpaceMap.Most);
            map.Add(slot);
            map.Hold(slot, map.Middle(slot), moon * 1.15);
            slots.Add(slot);
        }
        foreach (int slot in slots)
        foreach (var way in new Vector3D<double>[] { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) })
            Assert.Equal(slot, map.SlotAt(map.Middle(slot) + way * (moon * 1.1)));
        Assert.Equal(0, map.SlotAt(default));
    }

    /// <summary>The room that is left free in the rock is below the lowest ground there can be.</summary>
    [Theory]
    [InlineData(60_000, 1800)]
    [InlineData(6_371_000, 8848)]
    [InlineData(3_389_500, 14_000)]
    public void NoGroundIsAsDeepAsTheRock(double radius, float relief) =>
        Assert.True(new PlanetGround(radius, relief, 0.4f, 8, 100, 1, new GroundRulesPrototype { MapWidth = 1024 }).Lowest > -SolarBodySystem.Deepest(relief));

    [Fact]
    public void AWorldOnlyPullsInItsOwnSpace()
    {
        var map = new SpaceMap(Apart);
        map.Add(1);
        map.Add(2);
        var field = new GravityField { Spaces = map };
        // Its middle is far below its ground, among the other spaces.
        var ground = map.Middle(1);
        field.Set([new GravityPlanet(ground - new Vector3D<double>(0, 6_371_000, 0), 0.5f, double.PositiveInfinity, 1)], []);
        Assert.Equal(-0.5f, field.At(ground).Y, 3);
        Assert.Equal(Vector3.Zero, field.At(default));
        Assert.Equal(Vector3.Zero, field.At(map.Middle(2)));
    }
}

/// <summary>Two maps at once, and going from one to the other.</summary>
public sealed class SpaceTests : IClassFixture<SpaceRun>
{
    private readonly ScenarioRun _run;

    public SpaceTests(SpaceRun fixture) => _run = fixture.Run;

    [Fact] public void ASecondMapOpensBesideTheFirst() { _run.Assert("load"); _run.Assert("open"); _run.Assert("air"); _run.Assert("gravity"); }

    [Fact] public void SomeoneCanGoThere() { _run.Assert("cross.stands"); _run.Assert("cross.turns"); _run.Assert("cross.camera"); }

    [Fact] public void FallingOutBringsThemBackInTheSameSpace() => _run.Assert("fall");

    [Fact] public void ASpaceOnlyClosesWhenEmpty() { _run.Assert("close.refused"); _run.Assert("close"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}
