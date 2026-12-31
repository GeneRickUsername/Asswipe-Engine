using System;

namespace Asswipe.Shared.Weapons;

/// <summary>
/// Analytic quadratic aerodynamic and hydrodynamic drag for projectiles traveling through vacuum,
/// planetary atmosphere (<see cref="Asswipe.Shared.Systems.Atmosphere.AirSystem"/>), or water
/// (<see cref="Asswipe.Shared.Systems.Ocean.SeaSystem"/>).
/// </summary>
public static class ProjectileMedium
{
    public const float SeaLevelPressureKpa = 101.325f;
    public const float SeaLevelAirDensity = 1.225f; // kg/m^3
    public const float WaterDensity = 998.0f;       // kg/m^3

    /// <summary>Converts ambient air pressure (kPa) to density (kg/m^3). Vacuum (0 kPa) yields 0 drag.</summary>
    public static float AirDensity(float pressureKpa) =>
        MathF.Max(0f, pressureKpa / SeaLevelPressureKpa) * SeaLevelAirDensity;

    /// <summary>
    /// Exact analytic step of dv/dt = -k * v^2 where k = (0.5 * rho * Cd * A) / m.
    /// Unconditionally stable at any dt and medium density (including 800x denser water).
    /// </summary>
    public static float StepSpeed(float speedMps, float massKg, float diameterMm, float dragCoeff, float densityKgM3, float dt)
    {
        if (speedMps <= 0f || dt <= 0f || densityKgM3 <= 1e-6f || dragCoeff <= 0f) return MathF.Max(0f, speedMps);
        float radiusM = MathF.Max(0.0005f, diameterMm * 0.0005f);
        float area = MathF.PI * radiusM * radiusM;
        float mass = MathF.Max(0.0001f, massKg);
        float k = 0.5f * densityKgM3 * dragCoeff * area / mass;
        return speedMps / (1f + k * speedMps * dt);
    }
}
