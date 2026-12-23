using System.Numerics;
using Asswipe.Shared.Data.Gravity;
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
        while (map.Free() is var slot && slot > 0) map.Set(slot, Vector3.Zero);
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

    [Fact]
    public void AWorldOnlyPullsInItsOwnSpace()
    {
        var map = new SpaceMap(Apart);
        map.Set(1, -Vector3.UnitY);
        map.Set(2, Vector3.Zero);
        var field = new GravityField { Spaces = map };
        // Its middle is far below its ground, among the other spaces.
        var ground = map.Middle(1);
        field.Set([new GravityPlanet(ground - new Vector3D<double>(0, 6_371_000, 0), 0.5f, double.PositiveInfinity, 1)], []);
        Assert.Equal(-0.5f, field.At(ground).Y, 3);
        Assert.Equal(-1f, field.At(default).Y, 3);
        Assert.Equal(Vector3.Zero, field.At(map.Middle(2)));
        Assert.True(field.OnWorld(ground));
        Assert.False(field.OnWorld(default));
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
