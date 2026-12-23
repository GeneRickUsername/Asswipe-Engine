using System.Diagnostics;
using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Prototypes.Ground;
using Silk.NET.Maths;
using Xunit;
using Xunit.Abstractions;

namespace Asswipe.IntegrationTests;

/// <summary>The ground of planets, small and as large as Earth.</summary>
public sealed class GroundTests(ITestOutputHelper output)
{
    private static readonly GroundRulesPrototype Rules = new();
    private static readonly Lazy<PlanetGround> Small = new(() => new PlanetGround(3000, 100, 0.3f, 12, 500, 25, Rules));
    private static readonly Lazy<PlanetGround> Large = new(() => new PlanetGround(6_371_000, 20_000, 0.5f, 24, 5000, 7, Rules));

    private static IEnumerable<Vector3D<double>> Around(int count, int seed = 1)
    {
        var random = new Random(seed);
        for (int i = 0; i < count; i++)
        {
            double y = random.NextDouble() * 2 - 1, turn = random.NextDouble() * Math.Tau, r = Math.Sqrt(1 - y * y);
            yield return new(r * Math.Cos(turn), y, r * Math.Sin(turn));
        }
    }

    [Fact]
    public void EveryDirectionHasOnePlaceOnTheCube()
    {
        foreach (var way in Around(2000))
        {
            var (side, x, y) = CubeSphere.Place(way);
            Assert.InRange(Math.Max(Math.Abs(x), Math.Abs(y)), 0, 1);
            Assert.True((CubeSphere.Direction(side, x, y) - way).Length < 1e-12);
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void HasLandAndSeaAndStaysInRange(bool large)
    {
        var ground = (large ? Large : Small).Value;
        float relief = large ? 20_000 : 100, sea = large ? 0.5f : 0.3f;
        var heights = Around(20000).Select(d => ground.At(d)).ToList();
        float land = heights.Count(h => h.Height > sea * relief) / (float)heights.Count;
        output.WriteLine($"land {land:0.00}, {heights.Min(h => h.Height):0} to {heights.Max(h => h.Height):0} m, middle {heights.Select(h => h.Height).Order().ElementAt(10000):0}, limits {ground.Lowest:0} {ground.Highest:0}");
        Assert.InRange(land, 0.15f, 0.9f);
        Assert.True(heights.Max(h => h.Height) - heights.Min(h => h.Height) > relief * 0.5f);
        Assert.All(heights, h => { Assert.InRange(h.Height, ground.Lowest, ground.Highest); Assert.InRange(h.Rain, 0, 1); Assert.InRange(h.Warmth, 0, 1); });
    }

    [Fact]
    public void TwoMachinesGetTheSameGround()
    {
        var other = new PlanetGround(3000, 100, 0.3f, 12, 500, 25, Rules);
        foreach (var way in Around(500)) Assert.Equal(Small.Value.At(way), other.At(way));
        var elsewhere = new PlanetGround(3000, 100, 0.3f, 12, 500, 26, Rules);
        Assert.Contains(Around(50), way => MathF.Abs(elsewhere.At(way).Height - Small.Value.At(way).Height) > 5);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void SlopesCanBeWalkedAndNothingJumps(bool large)
    {
        var ground = (large ? Large : Small).Value;
        double step = 1.0 / ground.Radius;
        var slopes = new List<double>();
        foreach (var way in Around(4000, 3))
        {
            var aside = Vector3D.Normalize(Vector3D.Cross(way, Math.Abs(way.Y) < 0.9 ? Vector3D<double>.UnitY : Vector3D<double>.UnitX));
            slopes.Add(Math.Abs(ground.At(Vector3D.Normalize(way + aside * step)).Height - ground.At(way).Height));
        }
        slopes.Sort();
        output.WriteLine($"slope half {slopes[2000]:0.000}, 95% {slopes[3800]:0.000}, most {slopes[^1]:0.00}");
        Assert.InRange(slopes[2000], 0.005, 0.35);
        Assert.True(slopes[3800] < 0.8);
        Assert.True(slopes[^1] < 3);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void ARayDownStopsAtTheGroundUnderfoot(bool large)
    {
        var ground = (large ? Large : Small).Value;
        foreach (var way in Around(300, 5))
        {
            double height = ground.Underfoot(way);
            Assert.True(ground.Ray(way * (ground.Radius + height + 1.5), -way, 3, out double distance, out var facing));
            Assert.InRange(distance, 1.499, 1.501);
            Assert.True(Vector3.Dot(facing, way.ToFloat()) > 0.2f);
            // The flat triangles stay close to the real shape.
            Assert.True(Math.Abs(ground.At(way).Height - height) < 0.15);
            Assert.False(ground.Ray(way * (ground.Radius + height + 1.5), way, 5000, out _, out _));
            Assert.False(ground.Ray(way * (ground.Radius + height - 0.5), -way, 3, out _, out _));
        }
    }

    [Fact]
    public void ItIsFastEnough()
    {
        var watch = Stopwatch.StartNew();
        _ = new PlanetGround(6_371_000, 20_000, 0.5f, 24, 5000, 8, Rules);
        double made = watch.Elapsed.TotalSeconds;
        var ways = Around(20000, 9).ToList();
        watch.Restart();
        foreach (var way in ways) Large.Value.At(way);
        double each = watch.Elapsed.TotalMicroseconds / ways.Count;
        output.WriteLine($"made in {made:0.0} s, {each:0.0} us a point");
        Assert.True(made < 30);
        Assert.True(each < 50);
    }
}

/// <summary>Standing and walking on a planet in the game.</summary>
public sealed class PlanetWalkTests : IClassFixture<PlanetRun>
{
    private readonly ScenarioRun _run;

    public PlanetWalkTests(PlanetRun fixture) => _run = fixture.Run;

    [Fact] public void TheGroundIsDrawnUnderfoot() { _run.Assert("load"); _run.Assert("drawn"); }

    [Fact] public void RaysAndPhysicsAndTheServerAgree() => _run.Assert("agree");

    [Fact] public void SomeoneCanWalkOnIt() { _run.Assert("stand"); _run.Assert("walk"); }

    [Fact] public void ThingsLieOnIt() => _run.Assert("lie");

    [Fact] public void AWormholeLeadsToAnotherPartOfIt() { _run.Assert("mouths"); _run.Assert("behind"); _run.Assert("through"); _run.Assert("back"); }

    [Fact] public void ScenarioRanWithoutErrors() => Assert.False(_run.Results.TryGetValue("script", out var r) && !r.Pass, _run.Results.TryGetValue("script", out var s) ? s.Detail : "");
}

/// <summary>One run of the planet scenario, shared by the tests of the class.</summary>
public sealed class PlanetRun
{
    public readonly ScenarioRun Run = new("planet", ScenarioRun.Timeout(8));
}
