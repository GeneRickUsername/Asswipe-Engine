using System.Numerics;
using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>
/// One fluid (<c>- type: fluid</c>): water, stomach acid, blood, cerebrospinal fluid and so on. Fluid containers
/// (<see cref="Asswipe.Shared.Components.Body.FluidContainersComponent"/>) hold litres of these by id, and FluidSystem
/// reacts the fluids that share a container once a second by the <see cref="Reactions"/> listed here.
/// </summary>
public sealed class FluidPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Shown in readouts.</summary>
    public string Name = string.Empty;

    /// <summary>RGBA, for whoever draws it (spills, UI).</summary>
    public Vector4 Color = new(1f, 1f, 1f, 1f);

    /// <summary>kg per litre.</summary>
    public float Density = 1f;

    /// <summary>
    /// How thick (m) it lies on the ground: a puddle of it covers volume / thickness. Runny fluids spread thinner and
    /// wider (water), thick ones stay small (blood).
    /// </summary>
    public float FilmThickness = 0.003f;

    /// <summary>A stomach (or any container with <c>absorbInto</c>) passes this fluid on into the bloodstream.</summary>
    public bool Absorbable;

    /// <summary>The liver filters this fluid out of the bloodstream (and, until there is a urinary system, spills it out of the body).</summary>
    public bool Toxin;

    /// <summary>The stomach breaks this fluid down into this one (nutrients), at the stomach's DigestRate. Empty: it doesn't.</summary>
    public string DigestsInto = string.Empty;

    /// <summary>What this fluid does when it shares a container with another.</summary>
    public List<FluidReaction> Reactions = new();

    /// <summary>
    /// What this fluid does to the living body that holds it (<see cref="EntityEffect"/>): on an entity with a
    /// <see cref="Asswipe.Shared.Components.Body.MetabolizerComponent"/>, BodyFluidSystem applies each one,
    /// every fluid tick, for each container the fluid is in, scaled by the tick's seconds. Use an <c>InContainer</c>
    /// condition to limit one to, say, the bloodstream. The effects use up the fluid themselves.
    /// </summary>
    public List<EntityEffect> Effects = new();
}

/// <summary>
/// A reaction between the fluid that lists it and <see cref="With"/>. Each second, <see cref="Rate"/> of the limiting
/// amount reacts: x litres of this fluid with x × <see cref="Ratio"/> litres of <see cref="With"/>, and the reacted volume
/// (x + x × Ratio) comes back out as <see cref="Products"/> (their shares are normalised, so the volume is kept).
/// </summary>
public sealed class FluidReaction
{
    /// <summary>The other fluid's id.</summary>
    public string With { get; set; } = string.Empty;
    /// <summary>Litres of <see cref="With"/> used per litre of this fluid.</summary>
    public float Ratio { get; set; } = 1f;
    /// <summary>Share (0..1) of the limiting amount that reacts each second.</summary>
    public float Rate { get; set; } = 0.1f;
    /// <summary>Fluid id → share of the reacted volume. Empty: both are simply used up.</summary>
    public Dictionary<string, float> Products { get; set; } = new();
}
