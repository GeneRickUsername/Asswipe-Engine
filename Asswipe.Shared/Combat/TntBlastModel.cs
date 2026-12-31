using System;

namespace Asswipe.Shared.Combat;

/// <summary>
/// Hopkinson-Cranz cube-root scaling and Sadovskiy TNT-equivalent blast physics.
/// All outputs scale strictly from <c>tntKg</c> (kg of TNT equivalent) and standoff distance (m).
/// </summary>
public static class TntBlastModel
{
    /// <summary>Minimum overpressure (kPa) below which blast effects are negligible (~10 kPa).</summary>
    public const float CutoffKpa = 10f;

    /// <summary>Cube-root yield scaling factor W^(1/3) (kg^(1/3)).</summary>
    public static float CubeRootYield(float tntKg) => MathF.Cbrt(MathF.Max(0.001f, tntKg));

    /// <summary>Effective blast radius (m) where peak overpressure drops to ~10 kPa (10.5 * W^(1/3)).</summary>
    public static float BlastRadius(float tntKg) => MathF.Max(1.5f, 10.5f * CubeRootYield(tntKg));

    /// <summary>
    /// Peak incident blast overpressure (kPa) at <paramref name="distanceMeters"/> from <paramref name="tntKg"/> of TNT
    /// using the Sadovskiy relation: dP = 84/Z + 270/Z^2 + 700/Z^3 where Z = R / W^(1/3).
    /// </summary>
    public static float OverpressureKpa(float tntKg, float distanceMeters)
    {
        float w13 = CubeRootYield(tntKg);
        float z = MathF.Max(0.25f, MathF.Max(0.05f, distanceMeters) / w13);
        return 84f / z + 270f / (z * z) + 700f / (z * z * z);
    }

    /// <summary>
    /// Blast impulse (N*s) delivered to a body of cross-section <paramref name="areaM2"/> at <paramref name="distanceMeters"/>.
    /// Uses positive-phase duration scaling t+ ~ 0.0022 * W^(1/3) * sqrt(Z).
    /// </summary>
    public static float ImpulseNs(float tntKg, float distanceMeters, float areaM2 = 0.72f)
    {
        float w13 = CubeRootYield(tntKg);
        float z = MathF.Max(0.25f, MathF.Max(0.05f, distanceMeters) / w13);
        float pressurePa = OverpressureKpa(tntKg, distanceMeters) * 1000f;
        float durationS = 0.0022f * w13 * MathF.Sqrt(z);
        // Triangular Friedlander impulse ~ 0.5 * P_peak * t+ * A, capped for ragdoll stability.
        return MathF.Min(2800f, 0.5f * pressurePa * durationS * MathF.Max(0.05f, areaM2));
    }

    /// <summary>Converts peak overpressure (kPa) into concussive body damage.</summary>
    public static float BlastDamage(float overpressureKpa)
    {
        if (overpressureKpa < CutoffKpa) return 0f;
        return MathF.Min(450f, (overpressureKpa - CutoffKpa) * 0.42f);
    }

    /// <summary>Scaled audio pitch for TNT yield: larger charges rumble deeper.</summary>
    public static float SoundPitch(float tntKg) =>
        Math.Clamp(1.15f - 0.18f * MathF.Log10(MathF.Max(0.05f, tntKg) / 0.25f + 0.2f), 0.55f, 1.35f);
}
