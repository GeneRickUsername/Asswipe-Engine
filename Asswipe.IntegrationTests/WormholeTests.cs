using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Sight;
using Asswipe.Shared.Data.Wormholes;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Where things come out of a wormhole, how they are turned, and how far away what is behind it seems.</summary>
public sealed class WormholeTests
{
    private static Quaternion Around(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180f);

    /// <summary>One mouth at the origin, the other far off, turned and on a slope.</summary>
    private static Wormhole Tilted() => new(new WormholeEnd(default, Around(Vector3.UnitY, 30f)),
        new WormholeEnd(new Vector3D<double>(8000, 20, -16000), Quaternion.Normalize(Around(Vector3.UnitX, 25f) * Around(Vector3.UnitY, -110f))), 3.0);

    private static Wormhole Level() => new(new WormholeEnd(default, Quaternion.Identity), new WormholeEnd(new Vector3D<double>(100, 0, 0), Quaternion.Identity), 3.0);

    private static void Same(Vector3 expected, Vector3 actual, float within = 1e-3f) => Assert.True(Vector3.Distance(expected, actual) < within, $"{actual} instead of {expected}");

    [Fact]
    public void ThereAndBackIsTheSamePlaceTurnedTheSameWay()
    {
        var hole = Tilted();
        var random = new Random(3);
        for (int i = 0; i < 200; i++)
        {
            var point = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f)) * (1.5f + random.NextSingle() * 3f);
            var there = hole.Across(point.ToDouble(), out var turn);
            // As deep in one as it is out of the other.
            Assert.Equal(6.0 - point.Length(), (there - hole.Far.Center).Length, 1e-4);
            var back = hole.Back.Across(there, out var again);
            Same(point, back.ToFloat());
            Same(new Vector3(1, 2, 3), Vector3.Transform(new Vector3(1, 2, 3), again * turn), 2e-3f);
        }
    }

    /// <summary>The surfaces are the same surface: small steps along it turn as bodies do, so no one becomes their mirror image.</summary>
    [Fact]
    public void NoOneIsMirrored()
    {
        var hole = Tilted();
        Vector3 on = Vector3.Normalize(new Vector3(1f, 0.4f, -2f)) * 3f;
        var there = hole.Across(on.ToDouble(), out var turn);
        foreach (var way in (Vector3[])[Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ])
        {
            var step = way * 0.01f;
            // Going in is going out, so the way toward the middle turns with it as well.
            Same(Vector3.Transform(step, turn), (hole.Across((on + step).ToDouble(), out _) - there).ToFloat(), 2e-4f);
        }
    }

    [Fact]
    public void StraightInIsStraightOutAndLevelStaysLevel()
    {
        var hole = Level();
        var out1 = hole.Across(new Vector3D<double>(0, 0, 3), out var turn);
        Same(new Vector3(100, 0, -3), out1.ToFloat());
        Same(-Vector3.UnitZ, Vector3.Transform(-Vector3.UnitZ, turn));
        Same(Vector3.UnitY, Vector3.Transform(Vector3.UnitY, turn));
        for (int angle = 0; angle < 360; angle += 20)
        {
            hole.Across(new Vector3D<double>(3 * Math.Sin(angle), 0, 3 * Math.Cos(angle)), out turn);
            Same(Vector3.UnitY, Vector3.Transform(Vector3.UnitY, turn));
        }
        // 15 degrees above the middle tips a body by 30.
        hole.Across(new Vector3D<double>(0, 3 * Math.Sin(Math.PI / 12), 3 * Math.Cos(Math.PI / 12)), out turn);
        Assert.Equal(MathF.Cos(MathF.PI / 6f), Vector3.Transform(Vector3.UnitY, turn).Y, 1e-3f);
    }

    /// <summary>A whole ball stands over the floor, between two places on a round world where up is not the same way.</summary>
    [Fact]
    public void ARaisedMouthJoinsTheFloorsAndKeepsPeopleUpright()
    {
        var over = Around(Vector3.UnitZ, -76f);
        Vector3 up = Vector3.Transform(Vector3.UnitY, over);
        var floor = new Vector3D<double>(3000, -2300, 0);
        var hole = new Wormhole(new WormholeEnd(new(0, 1, 0), Around(Vector3.UnitY, 40f)), new WormholeEnd(floor + up.ToDouble(), over), 1.5, 1.0);
        for (int angle = 0; angle < 360; angle += 20)
        {
            var way = new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle));
            Assert.False(hole.Takes((way * 1.51f).ToDouble()));
            Assert.True(hole.Takes((way * 1.49f).ToDouble()));
            var feet = hole.Carry((way * 1.49f).ToDouble(), out var turn);
            Same(up, Vector3.Transform(Vector3.UnitY, turn));
            Assert.Equal(0.0, Vector3D.Dot(feet - floor, up.ToDouble()), 1e-3);
            Assert.Equal(1.51, (feet - floor).Length, 1e-3);
            Assert.False(hole.Back.Takes(feet));
            Same(way * 1.49f, hole.Back.Carry(feet, out _).ToFloat(), 2e-3f);
        }
    }

    [Fact]
    public void AMouthMakesWhatIsBehindItLookSmaller()
    {
        var hole = Level();
        Assert.Equal(87, hole.Seems(10, 10), 0.5);
        Assert.Equal(2000, hole.Reach(2000, 0), 1e-6);
        Assert.Equal(350, hole.Reach(2000, 7), 2.0);
        Assert.Equal(60, hole.Reach(2000, 47), 1.0);
        Assert.Equal(2000, hole.Seems(47, hole.Reach(2000, 47)), 1e-6);
    }

    [Fact]
    public void ALineGoesThroughAndLeavesTheMouthForGood()
    {
        var hole = Level();
        var pieces = Wormhole.Along([hole, hole.Back], new Vector3D<double>(0, 0, 10), -Vector3.UnitZ, 50f, most: 4);
        Assert.Equal(2, pieces.Count);
        Assert.Equal((7f, 43f, 7f), (pieces[0].Length, pieces[1].Length, pieces[1].Before));
        Same(new Vector3(100, 0, -3), pieces[1].Origin.ToFloat());
        Same(-Vector3.UnitZ, pieces[1].Direction);
        // Two mouths that face each other would go on forever.
        var facing = new Wormhole(new WormholeEnd(default, Quaternion.Identity), new WormholeEnd(new Vector3D<double>(0, 0, 20), Quaternion.Identity), 3.0);
        pieces = Wormhole.Along([facing, facing.Back], new Vector3D<double>(0, 0, 10), -Vector3.UnitZ, 1000f, most: 4);
        Assert.Equal(5, pieces.Count);
        Assert.Equal(1000f, pieces.Sum(p => p.Length), 0.01f);
        Assert.Single(Wormhole.Along([hole], new Vector3D<double>(4, 0, 10), -Vector3.UnitZ, 50f, most: 4));
    }

    [Fact]
    public void SomethingSoundsAsFarAwayAsItLooks()
    {
        var hole = new Wormhole(new WormholeEnd(default, Quaternion.Identity), new WormholeEnd(new Vector3D<double>(8000, 0, 0), Quaternion.Identity), 3.0);
        Wormhole[] holes = [hole, hole.Back];
        // The design doc: 7 m before a mouth, 20 m past it.
        Assert.Equal(27 + 2 * 7 * 20 / 3.0, Wormhole.Apparent(holes, new(0, 0, 10), new(8000, 0, 23), out var through), 1e-6);
        Assert.Equal(hole, through);
        Assert.Equal(5.0, Wormhole.Apparent(holes, new(0, 0, 10), new(0, 0, 15), out through), 1e-6);
        Assert.Null(through);
        // Walking through changes nothing.
        double before = Wormhole.Apparent(holes, new(0, 0, 3.001), new(8000, 0, -23), out _);
        double after = Wormhole.Apparent(holes, hole.Across(new Vector3D<double>(0, 0, 2.999), out _), new(8000, 0, -23), out _);
        Assert.InRange(Math.Abs(before - after), 0.0, 0.05);
    }

    [Fact]
    public void AnEyeBehindAMouthSeesLessFar()
    {
        var grid = new SightGrid<string>((64, 300), (512, 5000));
        grid.Add(SightLevel.Small, new Vector3D<double>(50, 0, 0), "near item");
        grid.Add(SightLevel.Small, new Vector3D<double>(200, 0, 0), "item");
        grid.Add(SightLevel.Large, new Vector3D<double>(200, 0, 0), "person");
        grid.Add(SightLevel.Large, new Vector3D<double>(900, 0, 0), "far person");
        var seen = new List<string>();
        grid.Around(default, 100, 350, seen.Add);
        Assert.Equal(["near item", "person"], seen);
    }
}

/// <summary>Walks, falls, shoots and throws through a wormhole between two spaces.</summary>
public sealed class WormholePlayTests(WormholeRun fixture) : IClassFixture<WormholeRun>
{
    [Fact] public void PowerOnBothMachinesOpensIt() { fixture.Run.Assert("load"); fixture.Run.Assert("open"); fixture.Run.Assert("close"); }

    [Fact] public void TheOtherSideIsSeenWhereRaysEnd() => fixture.Run.Assert("seen");

    [Fact] public void SomeoneWalksThrough() { fixture.Run.Assert("walk"); fixture.Run.Assert("camera"); }

    [Fact] public void AFallingBodyGoesThroughWhole() => fixture.Run.Assert("fall");

    [Fact] public void ShotsAndThrowsGoThrough() { fixture.Run.Assert("shot"); fixture.Run.Assert("throw"); }
}

public sealed class WormholeRun
{
    public readonly ScenarioRun Run = new("wormhole", ScenarioRun.Timeout(8));
}
