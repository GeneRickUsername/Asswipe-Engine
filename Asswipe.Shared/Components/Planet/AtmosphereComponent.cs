using System.Numerics;

namespace Asswipe.Shared.Components.Planet;

/// <summary>
/// The air of a planet (<c>- type: Atmosphere</c>, beside <see cref="PlanetComponent"/>). The one description everything
/// that cares about air reads: <see cref="Atmosphere.AirSystem.AirAt"/> for what is at a point, and the sky for how it
/// looks. A planet without it is airless. The defaults are Earth's.
/// </summary>
public struct AtmosphereComponent : IComponent
{
    /// <summary>Pressure at sea level (kPa).</summary>
    public float SurfacePressure = 101.325f;
    /// <summary>Thinning height (m): pressure falls by a factor of e for every this much climbed.</summary>
    public float ScaleHeight = 8500f;
    /// <summary>What the air is made of: gas (fluid id) to its part. What a gas does to a body is up to its own effects.</summary>
    public Dictionary<string, float> Gases = new() { ["Nitrogen"] = 0.79f, ["Oxygen"] = 0.21f };
    /// <summary>
    /// Air color: how much red, green and blue the gas scatters, looking straight up from sea level at Earth's pressure
    /// (optical depth). The thinning height does not change it, so a small world with a thin shell still has a full sky.
    /// </summary>
    public Vector3 AirColor = new(0.046f, 0.108f, 0.265f);
    /// <summary>Dust and droplets: the optical depth straight up from sea level. They give the glow round the sun.</summary>
    public float Dust = 0.01f;

    public AtmosphereComponent() { }
}
