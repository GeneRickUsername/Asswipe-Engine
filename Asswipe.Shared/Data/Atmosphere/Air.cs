using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Atmosphere;

/// <summary>The air at one point. The default value is vacuum.</summary>
/// <param name="Pressure">kPa.</param>
/// <param name="Density">kg/m^3.</param>
/// <param name="Temperature">Degrees Celsius; meaningless in vacuum.</param>
/// <param name="Gases">What it is made of: gas (fluid id) to its part. Only their proportions matter.</param>
public readonly record struct Air(float Pressure, float Density, float Temperature, IReadOnlyDictionary<string, float>? Gases)
{
    public static Air Vacuum => default;
    public bool IsVacuum => Pressure <= 0f;

    /// <summary>What one gas adds to the pressure (kPa): how much of it a breath gets.</summary>
    public float PressureOf(string gas)
    {
        if (IsVacuum || Gases == null || !Gases.TryGetValue(gas, out float part)) return 0f;
        float all = 0f;
        foreach (float p in Gases.Values) all += p;
        return all > 0f ? Pressure * part / all : 0f;
    }

    /// <summary>Air of this pressure (kPa), temperature (C) and make-up; its density follows.</summary>
    public static Air Of(float pressure, float temperature, IReadOnlyDictionary<string, float> gases) =>
        pressure <= 0f ? Vacuum : new Air(pressure, pressure * 1000f / (AirModel.GasConstant * (temperature + 273.15f)), temperature, gases);
}

/// <summary>The rules of a planet's air: a pure function of the planet and the point, so every machine agrees.</summary>
public static class AirModel
{
    /// <summary>The air ends this many thinning heights above sea level (Earth: about 100 km).</summary>
    public const float TopInScaleHeights = 12f;
    /// <summary>J / (kg K) for air.</summary>
    internal const float GasConstant = 287.05f;

    public static double SeaRadius(in PlanetComponent planet) => planet.Radius + planet.WaterLevelRatio * planet.MaxElevationInMeters;

    public static float PressureAt(in AtmosphereComponent air, double height)
    {
        float scale = MathF.Max(air.ScaleHeight, 1f);
        if (air.SurfacePressure <= 0f || height > TopInScaleHeights * scale) return 0f;
        // Below sea level the pressure keeps rising, but no deeper than one thinning height (a shaft, not the core).
        return air.SurfacePressure * MathF.Exp(-(float)Math.Max(height, -scale) / scale);
    }

    /// <summary>
    /// The climate map's rule (ErosionFilter.glsl, which only exists on the graphics card): 110 F at the equator to
    /// -110 F at the poles (+Y), 100 F colder for every whole terrain height range above sea level, within +-150 F.
    /// </summary>
    public static float TemperatureAt(in PlanetComponent planet, Vector3D<double> fromCentre)
    {
        double distance = fromCentre.Length;
        double latitude = distance > 0 ? Math.Abs(Math.Asin(Math.Clamp(fromCentre.Y / distance, -1.0, 1.0))) / (Math.PI / 2) : 0;
        double baseF = 110.0 - 220.0 * Math.Pow(latitude, 1.25);
        double climb = Math.Max(0.0, distance - SeaRadius(planet)) / Math.Max(planet.MaxElevationInMeters, 1f);
        double fahrenheit = Math.Clamp(baseF - 100.0 * climb, -150.0, 150.0);
        return (float)((fahrenheit - 32.0) / 1.8);
    }

    public static Air At(in PlanetComponent planet, in AtmosphereComponent air, Vector3D<double> centre, Vector3D<double> point)
    {
        Vector3D<double> fromCentre = point - centre;
        float pressure = PressureAt(air, fromCentre.Length - SeaRadius(planet));
        if (pressure <= 0f) return Air.Vacuum;
        return Air.Of(pressure, TemperatureAt(planet, fromCentre), air.Gases);
    }

    /// <summary>Uses the planet's deterministic space-derived <see cref="PlanetClimate"/> when loaded, falling back to <see cref="TemperatureAt"/>.</summary>
    public static Air At(in PlanetComponent planet, in AtmosphereComponent air, PlanetGround? ground, in PlanetFrame frame, Vector3D<double> point)
    {
        Vector3D<double> local = frame.In(point);
        double dist = local.Length;
        float pressure = PressureAt(air, dist - SeaRadius(planet));
        if (pressure <= 0f) return Air.Vacuum;
        if (ground != null && dist > 1.0)
        {
            var dir = local / dist;
            float tempC = ground.TemperatureCelsiusAt(dir, (float)(dist - ground.Radius));
            return Air.Of(pressure, tempC, air.Gases);
        }
        return Air.Of(pressure, TemperatureAt(planet, local), air.Gases);
    }
}
