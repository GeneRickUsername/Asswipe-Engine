using System.Numerics;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Components.Planet;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The air of a planet: the design doc's pressure table, vacuum outside, and the light the sky is drawn with.</summary>
public sealed class AtmosphereTests
{
    private static readonly PlanetComponent Earth = new(6_371_000f) { MaxElevationInMeters = 8848f, WaterLevelRatio = 0f };
    private static readonly AtmosphereComponent Air = new();

    private static Air Above(double height) =>
        AirModel.At(Earth, Air, Vector3D<double>.Zero, new Vector3D<double>(Earth.Radius + height, 0, 0));

    [Theory]
    [InlineData(0, 101)]
    [InlineData(2_400, 76)]
    [InlineData(5_000, 56)]
    [InlineData(8_800, 36)]
    [InlineData(12_000, 25)]
    [InlineData(50_000, 0.29)]
    public void PressureFollowsTheTable(double height, double kilopascals) =>
        Assert.InRange(Above(height).Pressure, kilopascals * 0.95, kilopascals * 1.05);

    [Fact]
    public void AboveTheAirIsVacuum() => Assert.True(Above(200_000).IsVacuum);

    [Fact]
    public void SeaLevelAirHasEarthsGas()
    {
        Air air = Above(0);
        Assert.Equal(21.3f, air.PressureOf("Oxygen"), 0.1f);
        Assert.Equal(0f, air.PressureOf("CarbonDioxide"));
        Assert.InRange(air.Density, 1.1f, 1.3f);
        Assert.InRange(air.Temperature, 40f, 45f); // the climate map's equator: 110 F
    }

    [Fact]
    public void ItIsColderUpHighAndAtThePoles()
    {
        float pole = AirModel.At(Earth, Air, Vector3D<double>.Zero, new Vector3D<double>(0, Earth.Radius, 0)).Temperature;
        Assert.True(pole < Above(0).Temperature);
        Assert.True(Above(5_000).Temperature < Above(0).Temperature);
    }

    [Fact]
    public void TheSunReddensAsItSinks()
    {
        var optics = AtmosphereOptics.Of(Earth, Air);
        Vector3 noon = optics.Transmittance(optics.Ground + 2f, 1f);
        Vector3 low = optics.Transmittance(optics.Ground + 2f, 0.02f);
        Assert.InRange(noon.Z, 0.7f, 0.8f); // exp(-(0.265 + 0.01)) = 0.76
        Assert.True(low.X > 4f * low.Z, $"red {low.X} should far outlast blue {low.Z} at sunset");
    }

    [Fact]
    public void ASmallWorldKeepsItsColorInAThinShell()
    {
        var planet = new PlanetComponent(3000f) { MaxElevationInMeters = 100f, WaterLevelRatio = 0.3f };
        var optics = AtmosphereOptics.Of(planet, new AtmosphereComponent { ScaleHeight = 100f });
        Assert.Equal(3030f, optics.Ground, 1);
        Assert.Equal(4230f, optics.Top, 1);
        Assert.InRange(optics.Transmittance(optics.Ground, 1f).Z, 0.7f, 0.8f); // as thick straight up as Earth's
    }
}
