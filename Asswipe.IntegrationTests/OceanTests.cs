using System.Numerics;
using Asswipe.Client.Graphics.Ocean;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Shared.Data.Ocean;
using Silk.NET.Maths;
using Xunit;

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

    /// <summary>A place on the sea is as high as the water that was moved there.</summary>
    [Fact]
    public void TheHeightIsThatOfTheWaterThatIsThere()
    {
        const double radius = 3040;
        var from = Vector3D.Normalize(new Vector3D<double>(0.5, 0.6, 0.62));
        for (int time = 0; time < 5; time++)
        {
            var moved = SeaHeight.Moved(Sea.Value, from, radius, 50f, 1f, time * 7.0);
            var at = Vector3D.Normalize(from * radius + moved);
            Assert.InRange(SeaHeight.At(Sea.Value, at, radius, 50f, 1f, time * 7.0) - (from * radius + moved).Length + radius, -0.08, 0.08);
        }
        Assert.Equal(0f, SeaHeight.At(Sea.Value, from, radius, 0f, 1f, 3.0));
    }

    [Fact]
    public void OnlyALensThatCameOutOfTheWaterIsWet()
    {
        var lens = new WetLens();
        lens.Step(0.1f, 1f, 0, 2f);
        Assert.Equal(0f, lens.Wet);
        lens.Step(0.1f, -1f, 0.1, 2f);
        Assert.Equal(0f, lens.Wet);
        lens.Step(0.1f, 0.1f, 0.1, 2f);
        Assert.Equal(1f, lens.Wet);
        for (int i = 0; i < 10; i++) lens.Step(0.1f, 1f, 0, 2f);
        Assert.InRange(lens.Wet, 0.45f, 0.55f);
        for (int i = 0; i < 15; i++) lens.Step(0.1f, 1f, 0, 2f);
        Assert.Equal(0f, lens.Wet);
        lens.Step(0.1f, -1f, 0, 2f);
        lens.Step(0.1f, 50f, 500, 2f);
        Assert.Equal(0f, lens.Wet);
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

/// <summary>The sea of the Sky map in the running game.</summary>
public sealed class OceanTests(OceanRun fixture) : IClassFixture<OceanRun>
{
    [Fact] public void ThePlanetHasASea() => fixture.Run.Assert("ready");
    [Fact] public void TheGraphicsCardAddsTheWavesUpRight() => fixture.Run.Assert("waves");
    [Fact] public void ItIsSeenFromAbove() => fixture.Run.Assert("above");
    [Fact] public void ItsFloorIsRockAndNotPaint() => fixture.Run.Assert("floor");
    [Fact] public void ItIsSeenFromBelow() => fixture.Run.Assert("below");
    [Fact] public void UnderWaterTheViewIsMurky() => fixture.Run.Assert("murk");
    [Fact] public void DropsRunDownTheLensUntilItIsDry() => fixture.Run.Assert("drops");
    [Fact] public void FarAwayItIsOnlyAHeight() => fixture.Run.Assert("far");
}

public sealed class OceanRun
{
    public readonly ScenarioRun Run = new("ocean", ScenarioRun.Timeout(6));
}
