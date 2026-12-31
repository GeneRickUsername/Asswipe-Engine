using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Prototypes.Ground;
using Asswipe.Engine.Extensions;
using System.Numerics;
using Asswipe.Client.Graphics.Ocean;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Shared.Data.Ocean;
using Asswipe.Shared.Prototypes.Ocean;
using Silk.NET.Maths;
using Xunit;
using Xunit.Abstractions;

namespace Asswipe.IntegrationTests;

/// <summary>The waves of a sea and where it is drawn, without a graphics card.</summary>
public sealed class WaveSpectrumTests
{
    private static readonly WaveSettings Breeze = new(9f, 0.3f, 60_000f, 9.81f, 1, new Vector3(397f, 61f, 9.3f));
    private static readonly Lazy<WaveSpectrum> Sea = new(() => new WaveSpectrum(Breeze));

    /// <summary>The whole energy of a JONSWAP spectrum is about 0.305 α g² / ωp⁴.</summary>
    [Fact]
    public void WavesAreAsHighAsTheWindMakesThem()
    {
        const float g = 9.81f;
        float alpha = 0.076f * MathF.Pow(Breeze.WindSpeed * Breeze.WindSpeed / (Breeze.Fetch * g), 0.22f), peak = 22f * MathF.Cbrt(g * g / (Breeze.WindSpeed * Breeze.Fetch));
        float expected = 4f * MathF.Sqrt(0.305f * alpha) * g / (peak * peak);
        Assert.InRange(Sea.Value.SignificantHeight, expected * 0.85f, expected * 1.15f);
        Assert.True(new WaveSpectrum(Breeze with { WindSpeed = 15f }).SignificantHeight > Sea.Value.SignificantHeight * 1.4f);
    }

    [Fact]
    public void EveryoneHasTheSameWaves()
    {
        Assert.Equal(Sea.Value.Amplitudes, new WaveSpectrum(Breeze).Amplitudes);
        Assert.NotEqual(Sea.Value.Amplitudes, new WaveSpectrum(Breeze with { Seed = 2 }).Amplitudes);
    }

    [Fact]
    public void TheyBeginAnewAfterThePeriod()
    {
        var (now, later) = (Sea.Value.At(0, new Vector2(20, 30), 0.0), Sea.Value.At(0, new Vector2(20, 30), WaveSpectrum.Period - 1e-4));
        Assert.InRange(MathF.Abs(now.Height - later.Height), 0f, 0.002f);
        Assert.NotEqual(now.Height, Sea.Value.At(0, new Vector2(20, 30), 2.0).Height);
    }

    /// <summary>The grid has the same waves as the spectrum, which the graphics card is compared with too.</summary>
    [Fact]
    public void TheGridHasTheSameWaves()
    {
        var grid = new WaveGrid(Sea.Value);
        double time = 200 * WaveGrid.Step;
        grid.MoveTo(time);
        for (int cascade = 0; cascade < WaveGrid.Cascades; cascade++)
        for (int i = 0; i < 8; i++)
        {
            var place = new Vector2(i * 13 % WaveGrid.Size, i * 29 % WaveGrid.Size) * Sea.Value.Tile(cascade) / WaveGrid.Size;
            var (right, later) = (Sea.Value.At(cascade, place, time), Sea.Value.At(cascade, place, time + WaveGrid.Step));
            var (shift, speed) = grid.At(cascade, place);
            Assert.InRange(Vector3.Distance(shift, new Vector3(right.Shift.X, right.Height, right.Shift.Y)), 0f, 0.002f);
            Assert.InRange(MathF.Abs(speed.Y - (later.Height - right.Height) / (float)WaveGrid.Step), 0f, 0.02f);
        }
    }

    /// <summary>However time went there, a time has the same waves: those worked out ahead, after a jump, or when the shared clock goes back a little.</summary>
    [Fact]
    public void ATimeHasTheSameWavesHoweverItIsReached()
    {
        var grid = new WaveGrid(Sea.Value);
        foreach (double step in new[] { 10, 10.4, 11, 12, 13, 12, 13, 15, 16, 19, 18, 40, 41.7, 3, 4 })
        {
            double time = step * WaveGrid.Step + 0.001;
            grid.MoveTo(time);
            var fresh = new WaveGrid(Sea.Value);
            fresh.MoveTo(time);
            for (int cascade = 0; cascade < WaveGrid.Cascades; cascade++) Assert.Equal(fresh.At(cascade, new Vector2(12.3f, 45.6f)), grid.At(cascade, new Vector2(12.3f, 45.6f)));
        }
    }

    /// <summary>A place on the sea is as high as the water that was moved there.</summary>
    [Fact]
    public void TheHeightIsThatOfTheWaterThatIsThere()
    {
        const double radius = 3040;
        var grid = new WaveGrid(Sea.Value);
        var from = Vector3D.Normalize(new Vector3D<double>(0.5, 0.6, 0.62));
        for (int time = 0; time < 5; time++)
        {
            grid.MoveTo(time * 7.0);
            var at = from * radius + SeaHeight.Moved(grid, from, radius, 50f, 1f).Shift;
            Assert.InRange(SeaHeight.At(grid, Vector3D.Normalize(at), radius, 50f, 1f, out _) - at.Length + radius, -0.08, 0.08);
        }
        Assert.Equal(0f, SeaHeight.At(grid, from, radius, 0f, 1f, out _));
    }

    /// <summary>Something floats as deep as it is heavy, and what is heavier than water sinks slower than it falls.</summary>
    [Theory, InlineData(100f), InlineData(500f), InlineData(900f), InlineData(3000f)]
    public void ThingsFloatAsDeepAsTheyAreHeavy(float density)
    {
        var rules = new BuoyancyRulesPrototype();
        const float dt = 1f / 60f, reach = 0.1f, volume = 0.008f;
        var pull = new Vector3(0, -9.81f, 0);
        float mass = density * volume, over = 0.5f, speed = 0f, fastest = 0f;
        for (int i = 0; i < 60 * 20; i++)
        {
            speed += pull.Y * dt + Buoyancy.Push(rules, over, new Vector3(0, speed, 0), pull, mass, volume, reach, dt).Y / mass;
            over += speed * dt;
            if (over < -reach) fastest = MathF.Max(fastest, -speed);
        }
        if (density > rules.Water) Assert.True(over < -5f && fastest < 5f, $"{over} m, {fastest} m/s");
        else Assert.InRange(0.5f - over / (2 * reach), density / rules.Water - 0.02f, density / rules.Water + 0.02f);
    }

    [Fact]
    public void WavesTipWhoStandsDeepButNotWhoWades()
    {
        var rules = new BuoyancyRulesPrototype();
        float Tips(float deep, float speed) => Buoyancy.Shove(rules, deep, new Vector3(speed, 0, 0), new Vector3(speed, 0, 0), 9.81f, 80f).Tips;
        Assert.InRange(Tips(0.3f, 1.5f), 0f, 0.5f);
        Assert.InRange(Tips(1f, 0.3f), 0f, 0.5f);
        Assert.True(Tips(1f, 2f) > 1f);
        Assert.True(Tips(1.4f, 1.5f) > 1f);
        Assert.Equal(0f, Tips(3f, 2f)); // swims
        // Running through still water is hard, but nobody falls over.
        var runs = Buoyancy.Shove(rules, 1f, Vector3.Zero, new Vector3(-3f, 0, 0), 9.81f, 80f);
        Assert.True(runs.Push.X < 0f && runs.Tips == 0f);
    }

    /// <summary>However fast someone falls in, the water takes some metres to stop them.</summary>
    [Theory, InlineData(10f, 0.4f, 2f), InlineData(27f, 3f, 6f), InlineData(50f, 10f, 18f)]
    public void WaterStopsAFallOverSomeDepth(float speed, float least, float most)
    {
        var rules = new BuoyancyRulesPrototype();
        const float dt = 1f / 60f, mass = 40f;
        float over = 0.2f, falls = -speed, hardest = 0f;
        for (int i = 0; i < 60 * 3 && falls < -1f; i++)
        {
            float change = Buoyancy.Push(rules, over, new Vector3(0, falls, 0), new Vector3(0, -9.81f, 0), mass, mass / rules.Body, 0.2f, dt).Y / mass;
            falls += change - 9.81f * dt;
            over += falls * dt;
            hardest = MathF.Max(hardest, change / dt);
        }
        Assert.InRange(-over, least, most);
        Assert.InRange(hardest, 0f, 170f);
        Assert.True(Buoyancy.Bears(rules, 1f) > Buoyancy.Bears(rules, 0f) * 1.5f);
    }

    [Fact]
    public void OnlyALensThatCameOutOfTheWaterIsWet()
    {
        var lens = new WetLens();
        lens.Step(0.1f, 1f, 0, 2f, Vector2.UnitY, 1.5f);
        Assert.Equal(0f, lens.Wet);
        lens.Step(0.1f, -1f, 0.1, 2f, Vector2.UnitY, 1.5f);
        Assert.Equal(0f, lens.Wet);
        lens.Step(0.1f, 0.1f, 0.1, 2f, Vector2.UnitY, 1.5f);
        Assert.Equal(1f, lens.Wet);
        for (int i = 0; i < 10; i++) lens.Step(0.1f, 1f, 0, 2f, Vector2.UnitY, 1.5f);
        Assert.InRange(lens.Wet, 0.45f, 0.55f);
        for (int i = 0; i < 15; i++) lens.Step(0.1f, 1f, 0, 2f, Vector2.UnitY, 1.5f);
        Assert.Equal(0f, lens.Wet);
        lens.Step(0.1f, -1f, 0, 2f, Vector2.UnitY, 1.5f);
        lens.Step(0.1f, 50f, 500, 2f, Vector2.UnitY, 1.5f);
        Assert.Equal(0f, lens.Wet);
    }

    /// <summary>Drops run where gravity pulls across the picture, whichever way the camera is turned.</summary>
    [Theory, InlineData(0f, 0f, 0f, 1f), InlineData(90f, 0f, 1f, 0f), InlineData(-90f, 0f, -1f, 0f), InlineData(180f, 0f, 0f, -1f), InlineData(0f, 60f, 0f, 0.5f)]
    public void DropsOnTheLensRunWithGravity(float roll, float looksDown, float right, float down)
    {
        // It rolls to its left, so that what pulls down on it goes to the right of the picture.
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitX, float.DegreesToRadians(-looksDown)) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, float.DegreesToRadians(roll));
        var pull = LensDrops.Across(-Vector3.UnitY, Vector3.Transform(Vector3.UnitX, turned), Vector3.Transform(Vector3.UnitY, turned));
        Assert.InRange(Vector2.Distance(pull, new Vector2(-right, down)), 0f, 0.01f);
        var drops = new LensDrops();
        drops.Soak(1.5f);
        var before = Enumerable.Range(0, LensDrops.Most).Select(i => drops[i]).ToList();
        for (int i = 0; i < 6; i++) drops.Step(1f / 60f, pull, 1f, 1.5f);
        var went = Enumerable.Range(0, LensDrops.Most).Select(i => new Vector2(drops[i].X - before[i].X, drops[i].Y - before[i].Y)).Where(w => w.Length() < 0.1f).Aggregate((a, b) => a + b);
        Assert.True(Vector2.Dot(Vector2.Normalize(went), Vector2.Normalize(pull)) > 0.95f, $"{went}");
        Assert.True(drops.Sheet < 1f && Vector2.Distance(drops.Way, Vector2.Normalize(pull)) < 0.01f);
    }

    [Fact]
    public void WithoutGravityDropsStayWhereTheyAreUntilTheyDry()
    {
        var drops = new LensDrops();
        drops.Soak(1.5f);
        var before = drops[3];
        for (int i = 0; i < 60; i++) drops.Step(1f / 60f, Vector2.Zero, 1f, 1.5f);
        Assert.Equal(before, drops[3]);
        drops.Step(1f / 60f, Vector2.Zero, 0f, 1.5f);
        Assert.True(drops[3].X < -5f && drops.Sheet == 0f);
    }

    [Fact]
    public void NoWaveIsInTwoTiles()
    {
        var sea = Sea.Value;
        float before = 0f;
        for (int cascade = 0; cascade < WaveSpectrum.Cascades; cascade++)
        {
            int first = cascade * WaveSpectrum.Size * WaveSpectrum.Size;
            var numbers = Enumerable.Range(first, WaveSpectrum.Size * WaveSpectrum.Size).Where(i => sea.Amplitudes[i] != Vector4.Zero).Select(i => new Vector2(sea.Waves[i].X, sea.Waves[i].Y).Length()).ToList();
            Assert.True(numbers.Min() >= before);
            before = numbers.Max();
        }
    }

    [Fact]
    public void TheSeaIsDrawnToTheHorizon()
    {
        const double radius = 3040, floor = 2980;
        Assert.InRange(GpuSea.Reach(radius + 1.7, radius, floor, 1) * radius, 100, 300);
        Assert.InRange(GpuSea.Reach(radius * 1000, radius, floor, 1), Math.PI / 2 - 0.01, Math.PI / 2 + 0.1);
        Assert.InRange(GpuSea.Reach(radius - 10, radius, floor, 1), 0.2, 1);
    }

    /// <summary>The way a cube map is read by the Vulkan specification: the longest axis picks the side.</summary>
    [Fact]
    public void DepthsAreLookedUpWhereTheyWereMade()
    {
        for (int side = 0; side < 6; side++)
        {
            var way = SeaDepth.Way(side, 100, 300);
            var (x, y, z) = (way.X, way.Y, way.Z);
            var (s, t, along) = side switch { 0 => (-z, -y, x), 1 => (z, -y, -x), 2 => (x, z, y), 3 => (x, -z, -y), 4 => (x, -y, z), _ => (-x, -y, -z) };
            Assert.True(along >= Math.Max(Math.Abs(s), Math.Abs(t)));
            Assert.Equal(100.5, (s / along + 1) / 2 * SeaDepth.Size, 6);
            Assert.Equal(300.5, (t / along + 1) / 2 * SeaDepth.Size, 6);
        }
    }
}

/// <summary>The currents of a sea.</summary>
public sealed class CurrentMapTests(ITestOutputHelper output)
{
    private static readonly CurrentSettings Usual = new(1.2f, 0.08f, 0.35f, 1);
    /// <summary>A round planet with one sea, 120 degrees wide, that ends 60 degrees from the equator.</summary>
    private const double Half = Math.PI / 3;
    private static double East(Vector3D<double> way) => Math.Atan2(-way.Z, way.X);
    private static float Basin(Vector3D<double> way) => Math.Abs(East(way)) < Half && Math.Abs(Math.Asin(way.Y)) < Half ? 50f : -20f;
    private static Vector3D<double> At(double east, double north) => new(Math.Cos(north) * Math.Cos(east), Math.Sin(north), -Math.Cos(north) * Math.Sin(east));
    private static double Eastward(CurrentMap map, double east, double north) => Vector3D.Dot(map.At(At(east, north)).ToDouble(), new Vector3D<double>(-Math.Sin(east), 0, -Math.Cos(east)));
    private static double Northward(CurrentMap map, double east, double north) => Vector3D.Dot(map.At(At(east, north)).ToDouble(), new Vector3D<double>(-Math.Sin(north) * Math.Cos(east), Math.Cos(north), Math.Sin(north) * Math.Sin(east)));

    [Fact]
    public void WaterGoesRoundInRingsThatAreFastInTheWest()
    {
        var map = new CurrentMap(Basin, 100f, Usual with { Eddies = 0f });
        const double north = Math.PI / 7;
        double west = Enumerable.Range(1, 20).Max(i => Northward(map, -Half + i * 0.02, north)), east = Enumerable.Range(1, 20).Min(i => Northward(map, Half - i * 0.02, north));
        output.WriteLine($"{west} m/s north along the west side, {east} along the east side");
        Assert.True(east < 0 && west > -3 * east, $"{west}, {east}");
        // West with the trade winds and back east farther from the equator. The south is its mirror image.
        Assert.True(Eastward(map, 0, 0.1) < 0 && Eastward(map, 0, 0.75) > 0);
        Assert.Equal(Northward(map, -Half + 0.1, north), -Northward(map, -Half + 0.1, -north), 0.02);
    }

    [Fact]
    public void WaterStaysInTheSea()
    {
        var map = new CurrentMap(Basin, 100f, Usual);
        // All that comes into any stretch of the sea leaves it again.
        for (double from = -0.8; from < 0.8; from += 0.2)
        {
            const int steps = 200;
            double through = 0, passes = 0;
            for (int i = 0; i < steps; i++)
            {
                double flow = Eastward(map, from, -Half - 0.03 + (i + 0.5) * (2 * Half + 0.06) / steps);
                (through, passes) = (through + flow, passes + Math.Abs(flow));
            }
            Assert.True(Math.Abs(through) < passes * 0.05, $"{through} of {passes} at {from}");
        }
        Assert.Equal(Vector3.Zero, map.At(At(2.5, 0.2)));
    }

    [Fact]
    public void EveryoneHasTheSameCurrentsAndNoneAreTooFast()
    {
        var ground = new PlanetGround(3000, 100, 0.4f, 12, 500, 24, new GroundRulesPrototype());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var map = new CurrentMap(ground, 40, 100, Usual);
        output.WriteLine($"made in {watch.ElapsedMilliseconds} ms");
        Assert.Equal(map.Flows.ToArray(), new CurrentMap(ground, 40, 100, Usual).Flows.ToArray());
        var speeds = map.Flows.ToArray().Select(f => f.Length()).ToList();
        Assert.InRange(speeds.Max(), 1.2f, 2.41f);
        Assert.InRange(speeds.Where(s => s > 0f).Average(), 0.15f, 0.8f);
    }
}

/// <summary>The sea of the Sky map in the running game.</summary>
public sealed class OceanTests(OceanRun fixture) : IClassFixture<OceanRun>
{
    [Fact] public void ThePlanetHasASea() => fixture.Run.Assert("ready");
    [Fact] public void TheGraphicsCardAddsTheWavesUpRight() => fixture.Run.Assert("waves");
    [Fact] public void ItIsSeenFromAbove() => fixture.Run.Assert("above");
    [Fact] public void ItsFloorIsRockAndNotPaint() => fixture.Run.Assert("floor");
    [Fact] public void LightLosesItsRedOnTheWayDown() => fixture.Run.Assert("sunken");
    [Fact] public void TheSkyIsSeenFromBelow() => fixture.Run.Assert("window");
    [Fact] public void TheBottomIsSeenThroughShallowWater() => fixture.Run.Assert("clear");
    [Fact] public void ItIsSeenFromBelow() => fixture.Run.Assert("below");
    [Fact] public void UnderWaterTheViewIsMurky() => fixture.Run.Assert("murk");
    [Fact] public void DropsRunDownTheLensUntilItIsDry() => fixture.Run.Assert("drops");
    [Fact] public void FarAwayItIsOnlyAHeight() => fixture.Run.Assert("far");
}

public sealed class OceanRun
{
    public readonly ScenarioRun Run = new("ocean", ScenarioRun.Timeout(6));
}

/// <summary>Things and people in the sea of the Sky map.</summary>
public sealed class BuoyancyTests(BuoyancyRun fixture) : IClassFixture<BuoyancyRun>
{
    [Fact] public void ALightCrateRidesTheWaves() => fixture.Run.Assert("floats");
    [Fact] public void TheCurrentCarriesItAlong() => fixture.Run.Assert("drifts");
    [Fact] public void AHeavyOneSinks() => fixture.Run.Assert("sinks");
    [Fact] public void OnDryLandNobodyWorksOutWaves() => fixture.Run.Assert("dry");
    [Fact] public void WhoWadesStaysOnTheirFeet() => fixture.Run.Assert("wades");
    [Fact] public void BigWavesKnockSomeoneOver() => fixture.Run.Assert("knocks");
}

public sealed class BuoyancyRun
{
    public readonly ScenarioRun Run = new("buoyancy", ScenarioRun.Timeout(4));
}

/// <summary>Someone who falls into the sea of the Sky map.</summary>
public sealed class WaterFallRun
{
    public readonly ScenarioRun Run = new("water-falls", ScenarioRun.Timeout(4));
}

[Trait("Category", "Integration")]
public sealed class WaterFallTests(WaterFallRun fixture) : IClassFixture<WaterFallRun>
{
    [Fact] public void AFallFromAHighCliffDoesNotHurt() { fixture.Run.Assert("deep-10"); fixture.Run.Assert("deep-20"); }
    [Fact] public void AVeryFastOneDoes() => fixture.Run.Assert("deep-45");
    [Fact] public void ShallowWaterDoesNotHideTheBottom() => fixture.Run.Assert("shallow");
}

/// <summary>Someone who swims in the sea of the Sky map.</summary>
public sealed class SwimTests(SwimRun fixture) : IClassFixture<SwimRun>
{
    [Fact] public void ThePosesReachWhatTheyReachFor() => fixture.Run.Assert("poses");
    [Fact] public void TheyTreadWaterWithTheirHeadOut() => fixture.Run.Assert("treads");
    [Fact] public void AheadIsABreaststroke() => fixture.Run.Assert("breast");
    [Fact] public void SidewaysIsASidestroke() => fixture.Run.Assert("side");
    [Fact] public void LookingDownDives() => fixture.Run.Assert("dives");
    [Fact] public void TheyComeUpAgain() => fixture.Run.Assert("rises");
    [Fact] public void AJumpLeavesTheWater() => fixture.Run.Assert("leaps");
    [Fact] public void TheSkillDecidesWhoStaysUp() => fixture.Run.Assert("skill");
    [Fact] public void WhatTheyWearWeighsThemDown() => fixture.Run.Assert("weighs");
    [Fact] public void StrokesAreHeard() => fixture.Run.Assert("strokes-heard");
    [Fact] public void TheOpenSeaIsHeard() => fixture.Run.Assert("open-sea");
    [Fact] public void WhatFallsInSplashes() => fixture.Run.Assert("splashes");
    [Fact] public void UnderWaterThereAreBubblesAndThenAGasp() => fixture.Run.Assert("breath-heard");
    [Fact] public void StepsInShallowsSplash() => fixture.Run.Assert("wades");
    [Fact] public void WavesBreakOnTheShore() => fixture.Run.Assert("surf");
    [Fact] public void WhoGoesUnderFlails() => fixture.Run.Assert("sinks");
    [Fact] public void UnderWaterTheyHoldTheirBreath() => fixture.Run.Assert("holds");
    [Fact] public void OutOfBreathTheyDrown() => fixture.Run.Assert("drowns");
    [Fact] public void BackUpTheyBreathe() => fixture.Run.Assert("breathes");
    [Fact] public void InShallowWaterTheyStand() => fixture.Run.Assert("stands");
}

public sealed class SwimRun
{
    public readonly ScenarioRun Run = new("swim", ScenarioRun.Timeout(4));
}
