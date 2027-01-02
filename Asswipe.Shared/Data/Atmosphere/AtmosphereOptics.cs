using System.Numerics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ground;

namespace Asswipe.Shared.Data.Atmosphere;

/// <summary>
/// How a planet's air treats light (Hillaire, "A Scalable and Production Ready Sky and Atmosphere Rendering
/// Technique"): what the sky shaders are given, and the same transmittance worked out in C# to check them against.
/// Radii are from the planet centre, in metres; coefficients are per metre at sea level.
/// </summary>
public readonly record struct AtmosphereOptics(float Ground, float Top, Vector3 Rayleigh, float RayleighHeight,
    float MieScattering, float MieExtinction, float MieHeight, float MieG)
{
    /// <summary>Dust settles lower than the gas: its thinning height as a share of the gas's (Earth: 1.2 of 8.5 km).</summary>
    public const float DustHeightShare = 0.14f;
    /// <summary>Share of the light dust stops that it scatters; the rest it swallows.</summary>
    public const float DustAlbedo = 0.48f;
    private const float EarthPressure = 101.325f;

    /// <summary>Base terrain radius. Sea level sets gas density, but dry terrain can be lower.</summary>
    public float SurfaceRadius { get; init; }

    public static AtmosphereOptics Of(in PlanetComponent planet, in AtmosphereComponent air, PlanetGround? planetGround = null)
    {
        float scale = MathF.Max(air.ScaleHeight, 1f);
        float dustHeight = scale * DustHeightShare;
        // Thickness is set looking straight up, at Earth's pressure; less gas scatters less.
        float amount = MathF.Max(air.SurfacePressure, 0f) / EarthPressure;
        float dust = MathF.Max(air.Dust, 0f) * amount / dustHeight;
        // Use the planet's actual volumetric sea level (and deepest dry sub-sea floor for SurfaceRadius) when loaded!
        float seaR = planetGround != null
            ? (float)(planetGround.Climate.HasWater ? planetGround.Radius + planetGround.SeaLevelMeters : planetGround.Radius)
            : (float)AirModel.SeaRadius(planet);
        float surfR = seaR;
        return new AtmosphereOptics(seaR, seaR + AirModel.TopInScaleHeights * scale, air.AirColor * (amount / scale), scale,
            dust * DustAlbedo, dust, dustHeight, 0.8f) { SurfaceRadius = surfR };
    }

    /// <summary>Share of the light left along the ray from radius <paramref name="r"/> out of the air, at
    /// <paramref name="mu"/> = cosine of its angle from straight up. Ignores the ground.</summary>
    public Vector3 Transmittance(float r, float mu, int steps = 500)
    {
        double toTop = -r * (double)mu + Math.Sqrt(Math.Max(0.0, (double)r * r * ((double)mu * mu - 1.0) + (double)Top * Top));
        double dt = Math.Max(0.0, toTop) / steps;
        Vector3 depth = Vector3.Zero;
        for (int i = 0; i < steps; i++)
        {
            double t = (i + 0.5) * dt;
            float h = (float)Math.Max(0.0, Math.Sqrt((double)r * r + t * t + 2.0 * r * mu * t) - Ground);
            depth += (Rayleigh * MathF.Exp(-h / RayleighHeight) + new Vector3(MieExtinction * MathF.Exp(-h / MieHeight))) * (float)dt;
        }
        return new Vector3(MathF.Exp(-depth.X), MathF.Exp(-depth.Y), MathF.Exp(-depth.Z));
    }
}
