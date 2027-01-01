using System.Globalization;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Maps;

/// <summary>What a patch of a planet is like to build on.</summary>
/// <param name="Slope">The steepest way (degrees) from its middle to its edge.</param>
/// <param name="Water">How deep (m) its deepest part is under water. Nothing or less is dry.</param>
public readonly record struct GroundSite(double Slope, double Water)
{
    private const int Around = 8;

    /// <summary>Looks at the middle of a patch and at eight places <paramref name="half"/> metres from it. Hills smaller than <paramref name="smallest"/> are left out.</summary>
    public static GroundSite Of(PlanetGround ground, in Vector3D<double> way, double half, double smallest = 0.0)
    {
        double middle = ground.At(way, smallest).Height, slope = 0.0, water = Depth(ground, way, middle);
        for (int i = 0; i < Around; i++)
        {
            var beside = Beside(way, half / ground.Radius, i * Math.Tau / Around);
            double high = ground.At(beside, smallest).Height;
            slope = Math.Max(slope, Math.Abs(high - middle));
            water = Math.Max(water, Depth(ground, beside, high));
        }
        return new(Math.Atan2(slope, half) * 180.0 / Math.PI, water);
    }

    /// <summary>What is wrong with it, or nothing.</summary>
    public string? Wrong(double steepest) =>
        Water > 0.0 ? string.Create(CultureInfo.InvariantCulture, $"{Water:0.#} m under water")
        : Slope > steepest ? string.Create(CultureInfo.InvariantCulture, $"too steep: {Slope:0} deg") : null;

    /// <summary>The direction an angle (radians) away from another, clockwise from north.</summary>
    public static Vector3D<double> Beside(in Vector3D<double> way, double angle, double bearing)
    {
        var (latitude, longitude) = SolarSystem.Coordinates(way);
        var level = SolarSystem.Level(latitude, longitude);
        return Vector3D.Transform(new Vector3D<double>(Math.Sin(bearing) * Math.Sin(angle), Math.Cos(angle), -Math.Cos(bearing) * Math.Sin(angle)), level);
    }

    public static double Depth(PlanetGround ground, in Vector3D<double> way, double land) =>
        ground.WaterLevelAt(way) is var level && float.IsNaN(level) ? double.NegativeInfinity : level - land;
}
