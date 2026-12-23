using System.Numerics;
using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>
/// One fluid (<c>- type: fluid</c>): water, stomach acid, blood, cerebrospinal fluid and so on. Fluid containers
/// (<see cref="Asswipe.Shared.Components.Body.FluidContainersComponent"/>) hold litres of these by id, and those that
/// share a container react by the <see cref="Asswipe.Shared.Prototypes.Reactions.ReactionPrototype"/>s.
/// </summary>
public sealed class FluidPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Shown in readouts.</summary>
    public string Name = string.Empty;

    /// <summary>Liquid, gas or powder. A gas is counted in the litres it fills at normal pressure (101 kPa) and 15 C.</summary>
    public SubstanceState State = SubstanceState.Liquid;

    /// <summary>RGBA, for whoever draws it (spills, UI).</summary>
    public Vector4 Color = new(1f, 1f, 1f, 1f);

    /// <summary>kg per litre.</summary>
    public float Density = 1f;

    /// <summary>kJ that warm 1 kg by 1 degree, in a closed container. Most fluids of a body are nearly water.</summary>
    public float HeatCapacity = 4.19f;

    /// <summary>A liquid: what it turns into in the cold, and when it gets hot or loses its pressure. Null: it never does.</summary>
    public StateChange? Freezes;
    public StateChange? Boils;

    /// <summary>A liquid that dries into the vapor of another one (blood into water vapor). Null: into what it boils into.</summary>
    public DriesInto? Dries;

    /// <summary>A gas: litres of it that a litre of blood takes up from air holding it at normal pressure (101 kPa).</summary>
    public float Solubility;

    /// <summary>
    /// How thick (m) it lies on the ground: a puddle of it covers volume / thickness. Runny fluids spread thinner and
    /// wider (water), thick ones stay small (blood).
    /// </summary>
    public float FilmThickness = 0.003f;

    /// <summary>A powder that holds on to walls and ceilings (a crust of blood). Others fall off.</summary>
    public bool Sticks;

    /// <summary>A stomach (or any container with <c>absorbInto</c>) passes this fluid on into the bloodstream.</summary>
    public bool Absorbable;

    /// <summary>The liver filters this fluid out of the bloodstream (and, until there is a urinary system, spills it out of the body).</summary>
    public bool Toxin;

    /// <summary>The stomach breaks this fluid down into this one (nutrients), at the stomach's DigestRate. Empty: it doesn't.</summary>
    public string DigestsInto = string.Empty;

    /// <summary>Kinds of fluid it counts as, for reactions that take any of them (Blood).</summary>
    public List<string> Tags = new();

    /// <summary>
    /// What this fluid does to the living body that holds it (<see cref="EntityEffect"/>): on an entity with a
    /// <see cref="Asswipe.Shared.Components.Body.MetabolizerComponent"/>, BodyFluidSystem applies each one,
    /// every fluid tick, for each container the fluid is in, scaled by the tick's seconds. Use an <c>InContainer</c>
    /// condition to limit one to, say, the bloodstream. The effects use up the fluid themselves.
    /// </summary>
    public List<EntityEffect> Effects = new();
}


