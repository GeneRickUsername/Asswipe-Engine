using System.Diagnostics;
using System.Numerics;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Ground;
using Asswipe.Client.Systems;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Prototypes.Audio;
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

    /// <summary>The finest patches are 32 m wide and their hills may be hundreds of metres up: standing on one, it is in view.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void GroundUnderfootIsInView(bool large)
    {
        var ground = (large ? Large : Small).Value;
        float highest = 0f;
        foreach (var way in Around(60))
        {
            var (side, x, y) = CubeSphere.Place(way);
            int across = 1 << ground.Levels;
            var patch = new GroundPatch(side, ground.Levels, Math.Min((int)((x + 1) / 2 * across), across - 1), Math.Min((int)((y + 1) / 2 * across), across - 1));
            var vertices = GroundMesher.Build(ground, patch, 100);
            var (middle, radius) = GroundMesher.Ball(vertices);
            Assert.All(vertices, v => Assert.True(Vector3.Distance(v.Position, middle) <= radius * 1.0001f));
            // It is no bigger than it needs to be either, so that something gets skipped.
            float widest = vertices.Max(v => Vector3.Distance(v.Position, vertices[0].Position));
            Assert.InRange(radius, widest / 2, widest);

            // Two metres over the ground, looking level.
            var up = way.ToFloat();
            var ahead = Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            float height = ground.Underfoot(way);
            var eye = way * (ground.Radius + height + 2);
            var view = Matrix4X4.CreateLookAt(default, ahead.ToDouble(), up.ToDouble()) * CameraSystem.ReverseDepth(Matrix4X4.CreatePerspectiveFieldOfView(1.0, 16.0 / 9.0, 0.1, 5000.0));
            Assert.True(new ViewBounds(view.ToFloat()).Shows((GroundMesher.Middle(ground, patch) - eye).ToFloat() + middle, radius));
            highest = MathF.Max(highest, MathF.Abs(height));
        }
        output.WriteLine($"up to {highest:0} m over or under the radius");
        Assert.True(highest > 48f); // the height from which such patches went missing
    }

    /// <summary>What a view from one mouth of a wormhole leaves out of the ground round the other never rises over the horizon.</summary>
    [Fact]
    public void OnlyGroundBehindTheHorizonIsHidden()
    {
        var ground = Small.Value;
        int hidden = 0, shown = 0;
        foreach (var way in Around(30))
        {
            var eye = way * (ground.Radius + ground.Underfoot(way) + 2);
            var horizon = new GroundHorizon(ground, eye);
            foreach (var other in Around(100, 2))
            {
                var (side, x, y) = CubeSphere.Place(other);
                const int level = 4, across = 1 << level;
                var patch = new GroundPatch(side, level, Math.Min((int)((x + 1) / 2 * across), across - 1), Math.Min((int)((y + 1) / 2 * across), across - 1));
                if (!horizon.Hides(GroundMesher.Middle(ground, patch), ground.Radius * Math.PI / 2 / across)) { shown++; continue; }
                hidden++;
                // The line from the eye to the ground there goes deeper than any ground is.
                var there = other * (ground.Radius + ground.Underfoot(other));
                var line = there - eye;
                double along = Math.Clamp(-Vector3D.Dot(eye, line) / line.LengthSquared, 0, 1);
                Assert.True((eye + line * along).Length < ground.Radius + ground.Lowest);
            }
        }
        output.WriteLine($"{hidden} hidden, {shown} not");
        Assert.True(hidden > 1000 && shown > 0);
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

    [Theory, InlineData(false), InlineData(true)]
    public void ARayAlongTheGroundStopsWhereItFirstMeetsIt(bool large)
    {
        var ground = (large ? Large : Small).Value;
        var random = new Random(8);
        int same = 0, met = 0, count = 0;
        foreach (var up in Around(200, 6))
        {
            var from = up * (ground.Radius + ground.Underfoot(up) + 1.7);
            var aside = Vector3D.Normalize(Vector3D.Cross(up, Math.Abs(up.Y) < 0.9 ? Vector3D<double>.UnitY : Vector3D<double>.UnitX));
            var way = Vector3D.Normalize(aside + up * (random.NextDouble() * 0.3 - 0.2));
            double expected = 150;
            for (double at = 0; at < 150; at += 0.1)
            {
                var p = from + way * at;
                if (p.Length - ground.Radius >= ground.Underfoot(Vector3D.Normalize(p))) continue;
                expected = at;
                break;
            }
            bool hit = ground.Ray(from, way, 150, out double distance, out _);
            count++;
            if (hit) met++;
            if (Math.Abs((hit ? distance : 150) - expected) < 0.15) same++;
        }
        output.WriteLine($"{same} of {count} as expected, {met} met the ground");
        Assert.InRange(met, count / 4, count);
        Assert.True(same >= count * 0.98, $"{same} of {count}"); // it may miss a crest thinner than its step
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

    /// <summary>A ray that starts low asks only the points someone walked over, and finds what it found before anyone did.</summary>
    [Fact]
    public void ARayFindsTheSameWhereSomeoneWalked()
    {
        var ground = Small.Value;
        var random = new Random(11);
        for (int i = 0; i < 400; i++)
        {
            var up = Vector3D.Normalize(new Vector3D<double>(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5));
            var side = Vector3D.Normalize(Vector3D.Cross(up, new Vector3D<double>(0.3, 0.2, 1)));
            var way = Vector3D.Normalize(side - up * (random.NextDouble() * 1.4 - 0.2));
            var from = up * (ground.Radius + ground.Underfoot(up) + 0.1 + random.NextDouble() * 12);
            var fresh = new PlanetGroundRay(ground.Ray(from, way, 20, out double far, out var facing), far, facing);
            for (int step = 0; step <= 40; step++) ground.Underfoot(Vector3D.Normalize(from + way * (step * 0.5)));
            Assert.Equal(fresh, new PlanetGroundRay(ground.Ray(from, way, 20, out far, out facing), far, facing));
        }
    }

    private record struct PlanetGroundRay(bool Hit, double Distance, System.Numerics.Vector3 Facing);
}

/// <summary>The sound rays of a listener on a planet.</summary>
public sealed class PlanetSoundTests(ITestOutputHelper output)
{
    /// <summary>Bare ground, measured from a point on it with +Y up there.</summary>
    private sealed class GroundScene(PlanetGround ground, Vector3D<double> up) : IAcousticScene
    {
        private static readonly AcousticMaterialPrototype Soil = new() { Absorption = new Vector3(0.15f, 0.4f, 0.65f), Scattering = 0.7f };
        private readonly PlanetFrame _frame = new(new Vector3D<double>(0, -ground.Radius - ground.Underfoot(up), 0), QuaternionExtensions.CreateFromTwoVectors(up.ToFloat(), Vector3.UnitY));
        public int Rays;

        public float HeightOf(Vector3 at) => (float)(_frame.In(at.ToDouble()) is var p ? p.Length - ground.Radius - ground.Underfoot(Vector3D.Normalize(p)) : 0);

        public bool Trace(Vector3 origin, Vector3 direction, float maxDistance, out AcousticHit hit)
        {
            Rays++;
            bool met = ground.Ray(_frame.In(origin.ToDouble()), Vector3D.Normalize(_frame.InWay(direction.ToDouble())), maxDistance, out double distance, out var facing);
            hit = new AcousticHit { Distance = (float)distance, Normal = _frame.OutWay(facing.ToDouble()).ToFloat(), Material = Soil, Surface = -1 };
            return met;
        }
    }

    [Fact]
    public void ManySoundsOnAPlanetAreCheap()
    {
        var ground = new PlanetGround(3000, 100, 0.3f, 12, 500, 25, new GroundRulesPrototype());
        var scene = new GroundScene(ground, Vector3D.Normalize(new Vector3D<double>(0.3, 0.7, 0.6)));
        var settings = new AcousticsPrototype();
        var (fan, solver) = (new ListenerFan(settings), new AcousticSolver(settings));
        var sounds = Enumerable.Range(0, 6).Select(i => (At: new Vector3(MathF.Cos(i) * (5 + i * 8), 0, MathF.Sin(i) * (5 + i * 8)), Heard: new SourceAcoustics())).ToList();
        for (int i = 0; i < sounds.Count; i++) sounds[i] = sounds[i] with { At = sounds[i].At with { Y = 1f - scene.HeightOf(sounds[i].At) } };

        // Someone runs, and the sounds are traced as often as in the game.
        double Run(int frames, float from)
        {
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < frames; i++)
            {
                var ear = new Vector3(from + i * 0.08f, 0, 0);
                ear.Y = 1.7f - scene.HeightOf(ear);
                fan.Update(scene, ear);
                var sound = sounds[i % sounds.Count];
                solver.Solve(scene, fan, ear, sound.At, 1f, 0.1f, sound.Heard);
            }
            return watch.Elapsed.TotalMilliseconds / frames;
        }
        double first = Run(60, 0);
        scene.Rays = 0;
        double later = Run(240, 5);
        output.WriteLine($"{first:0.00} ms a frame at first, {later:0.00} later, {scene.Rays / 240} rays a frame, {later * 240000 / scene.Rays:0.0} us a ray");
        Assert.True(later < 5, $"{later:0.0} ms a frame");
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
