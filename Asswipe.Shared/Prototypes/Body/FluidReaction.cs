using System.Numerics;
using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>
/// A reaction between the fluid that lists it and <see cref="With"/>. Each second, <see cref="Rate"/> of the limiting
/// amount reacts: x litres of this fluid with x Ã— <see cref="Ratio"/> litres of <see cref="With"/>, and the reacted volume
/// (x + x Ã— Ratio) comes back out as <see cref="Products"/> (their shares are normalised, so the volume is kept).
/// </summary>
public sealed class FluidReaction
{
    /// <summary>The other fluid's id.</summary>
    public string With { get; set; } = string.Empty;
    /// <summary>Litres of <see cref="With"/> used per litre of this fluid.</summary>
    public float Ratio { get; set; } = 1f;
    /// <summary>Share (0..1) of the limiting amount that reacts each second.</summary>
    public float Rate { get; set; } = 0.1f;
    /// <summary>Fluid id â†’ share of the reacted volume. Empty: both are simply used up.</summary>
    public Dictionary<string, float> Products { get; set; } = new();
}

