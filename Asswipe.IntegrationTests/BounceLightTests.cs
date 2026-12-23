using System.Numerics;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Atmosphere;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What decides which bounced light is traced, and when.</summary>
public sealed class BounceLightTests
{
    private static LightKey Lamp(float x, float bright = 1f) => new(new Vector4(x, 0, 0, 1), new Vector4(0, -1, 0, 10), new Vector4(1, 1, 1, bright), default);

    private static LightKey Sun(float degrees)
    {
        float a = degrees * MathF.PI / 180f;
        return new(default, new Vector4(MathF.Cos(a), -MathF.Sin(a), 0, 1000), new Vector4(1, 1, 1, 2), default);
    }

    [Fact]
    public void ANewLampCountsOnceItHasStayedAsItIs()
    {
        var watch = new LightWatch(1f, 1f);
        watch.Look([Lamp(0)], 0);
        Assert.Equal([Lamp(0)], watch.Changed); // there from the start
        watch.Look([Lamp(5), Lamp(0)], 1);
        Assert.Empty(watch.Changed);
        Assert.Equal([1], watch.Steady);
        for (int i = 0; i < 20; i++)
        {
            watch.Look([Lamp(6 + i), Lamp(0)], 1.1 + i * 0.1); // carried about
            Assert.Empty(watch.Changed);
        }
        watch.Look([Lamp(25), Lamp(0)], 5);
        Assert.Equal([Lamp(25)], watch.Changed);
        Assert.Equal([0, 1], watch.Steady);
    }

    [Fact]
    public void ALampThatGoesOutTellsAtOnce()
    {
        var watch = new LightWatch(1f, 1f);
        watch.Look([Lamp(0), Lamp(5)], 0);
        watch.Look([Lamp(0)], 0.1);
        Assert.Equal([Lamp(5)], watch.Changed);
        watch.Look([Lamp(0, bright: 0.5f)], 0.2);
        Assert.Equal([Lamp(0)], watch.Changed);
        Assert.Empty(watch.Steady);
    }

    [Fact]
    public void TheSunCountsAgainAfterEveryStep()
    {
        var watch = new LightWatch(0f, 1f);
        int changes = 0;
        for (int i = 0; i <= 100; i++)
        {
            watch.Look([Sun(30 + i * 0.05f)], i * 0.1);
            changes += watch.Changed.Count(c => c.Way == new Vector3(Sun(30 + i * 0.05f).Direction.X, Sun(30 + i * 0.05f).Direction.Y, 0));
            Assert.Equal([0], watch.Steady);
        }
        Assert.InRange(changes, 4, 6);
    }

    [Fact]
    public void ABlockFitsRoundASpaceAndTracesTheNearestFirst()
    {
        var block = ProbeBlock.Around(new Vector3(-10, 0, -4), new Vector3(10, 4, 4), 1f, 65536, rounds: 2);
        Assert.Equal(1f, block.Spacing);
        Assert.True(block.Holds(new Vector3(-10, 0, -4), new Vector3(10, 4, 4)));
        Assert.False(block.Holds(new Vector3(-10, 0, -4), new Vector3(13, 4, 4)));
        Assert.Equal(block.Count, block.Waiting);

        var camera = new Vector3(8, 2, 0);
        var got = new uint[100];
        Assert.Equal(100, block.Take(camera, got));
        float furthest = got.Max(p => Vector3.Distance(block.At((int)p), camera));
        Assert.InRange(furthest, 0f, 5f);

        // Everything twice, and each probe once a round.
        int taken = 100;
        while (!block.Settled) taken += block.Take(camera, got);
        Assert.Equal(block.Count * 2, taken);
        Assert.Equal(0, block.Take(camera, got));

        block.Disturb(new Vector3(0, 2, 0), 2f);
        Assert.InRange(block.Waiting, 25, 40);
        block.Disturb(new Vector3(0, 2, 0), 2f);
        Assert.InRange(block.Waiting, 25, 40);
        block.Disturb(new Vector3(500, 2, 0), 2f);
        Assert.InRange(block.Waiting, 25, 40);
    }

    [Fact]
    public void ABigSpaceHasItsProbesFurtherApart()
    {
        var block = ProbeBlock.Around(new Vector3(-150, 0, -150), new Vector3(150, 30, 150), 1f, 65536, 1);
        Assert.InRange(block.Count, 20000, 65536);
        Assert.InRange(block.Spacing, 3f, 5f);
        Assert.True(block.Holds(new Vector3(-150, 0, -150), new Vector3(150, 30, 150)));
    }

    [Fact]
    public void GridsMoveWithTheCameraAndTraceTheNewCellsFirst()
    {
        var grids = new ProbeClipmap();
        var jobs = new uint[2048];
        grids.Follow(new Vector3(0.5f, 0.5f, 0.5f));
        Assert.Equal((-16, -8, -16), grids.Base(0));
        Assert.Equal(8f, ProbeClipmap.Spacing(ProbeClipmap.Levels - 1));
        Assert.Equal(ProbeClipmap.Levels * ProbeClipmap.PerLevel, grids.Waiting);

        // The inner grid first, from the camera out.
        Assert.Equal(2048, grids.Take(jobs));
        Assert.All(jobs, j => Assert.Equal(0u, j >> 16));
        Assert.All(jobs, j => Assert.InRange(ProbeClipmap.Centre(0, grids.Cell(0, (int)(j & 0xFFFF))).Length(), 0f, 12f));

        while (grids.Waiting > 0) grids.Take(jobs);
        // Then all of them in turn, half of the frame for the inner grid.
        Assert.Equal(2047, grids.Take(jobs));
        Assert.Equal(1024, jobs.Take(2047).Count(j => j >> 16 == 0));

        // One cell along: only the slab that came into range is new.
        grids.Follow(new Vector3(1.5f, 0.5f, 0.5f));
        Assert.Equal(ProbeClipmap.Y * ProbeClipmap.Z, grids.Waiting);
        grids.Take(jobs);
        Assert.All(jobs.Take(ProbeClipmap.Y * ProbeClipmap.Z), j => Assert.Equal(16, grids.Cell(0, (int)(j & 0xFFFF)).X));

        grids.Clear();
        grids.Follow(new Vector3(1.5f, 0.5f, 0.5f));
        Assert.Equal(ProbeClipmap.Levels * ProbeClipmap.PerLevel, grids.Waiting);
    }

    [Fact]
    public void TheSkyIsBlueByDayRedderAtDuskAndDarkAtNight()
    {
        var optics = AtmosphereOptics.Of(new PlanetComponent { Radius = 6_371_000 }, new AtmosphereComponent());
        SkyLight At(float degrees)
        {
            float a = degrees * MathF.PI / 180f;
            return SkyLight.Of(new SkyView(optics, default, new Vector3(0, optics.Ground + 10f, 0), new Vector3(MathF.Cos(a), MathF.Sin(a), 0), new Vector3(2.5f * MathF.PI)), null);
        }
        var (noon, dusk, night) = (At(60), At(1), At(-15));
        Assert.True(noon.Radiance.Z > noon.Radiance.X * 1.3f, $"{noon}");
        Assert.InRange(noon.Radiance.Y, 0.15f, 1f);
        Assert.InRange(dusk.Radiance.Y, noon.Radiance.Y * 0.05f, noon.Radiance.Y * 0.7f);
        Assert.True(dusk.SunShare.X > dusk.SunShare.Z * 3f, $"{dusk}");
        Assert.InRange(night.Radiance.Y, 0.0005f, 0.01f);
        Assert.Equal(Vector3.Zero, night.SunShare);
        Assert.Equal(SkyLight.Plain, SkyLight.Of(null, null));
    }
}

/// <summary>Kept light in the running game.</summary>
public sealed class BounceLightPlayTests(BounceLightRun fixture) : IClassFixture<BounceLightRun>
{
    [Fact] public void AClosedRoomHasNoSkyAndLampsLightIt() { fixture.Run.Assert("load"); fixture.Run.Assert("room"); }

    [Fact] public void TheCheaperSettingDrawsAndEveryPartIsTimed() => fixture.Run.Assert("timers");

    [Fact] public void AHoleLetsTheSkyIn() => fixture.Run.Assert("hole");

    [Fact] public void ALampThatGoesOutTakesItsLightAlong() => fixture.Run.Assert("lamp");

    [Fact] public void TheLiveGridsReachFarPastTheStation() => fixture.Run.Assert("grids");
}

public sealed class BounceLightRun
{
    public readonly ScenarioRun Run = new("light", ScenarioRun.Timeout(4));
}
