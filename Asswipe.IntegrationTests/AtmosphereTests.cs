using Asswipe.Shared.Atmosphere;
using Asswipe.Shared.Components.Planet;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The air of a planet: the design doc's pressure table, vacuum outside.</summary>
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
        Assert.Equal(0.21f, air.Oxygen);
        Assert.Equal(0f, air.Poison);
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
}
