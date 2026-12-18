using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// Ties one of the entity's fluid containers (<see cref="FluidContainersComponent"/>) to its blood (<c>- type: Bloodstream</c>).
/// Each fluid tick BodyFluidSystem keeps the container in step with <see cref="CirculationComponent.Blood"/> (bleeding takes
/// the same share of everything in it, a refill comes in oxygenated), makes blood back from the body's reserves at
/// <see cref="ReserveBloodRegen"/>, and splits the blood into oxygenated and deoxygenated by
/// <see cref="CirculationComponent.Oxygen"/>. Fluids add blood with a <c>RegenerateBlood</c> effect, handled here too.
/// </summary>
public struct BloodstreamComponent : IComponent
{
    public const string OxygenatedBlood = "OxygenatedBlood";
    public const string DeoxygenatedBlood = "DeoxygenatedBlood";

    /// <summary>The fluid container that holds the blood.</summary>
    public string Container;

    /// <summary>Litres of blood the body makes per second from its own reserves while it is short, fed or not.</summary>
    public float ReserveBloodRegen;

    /// <summary>The bloodstream grows to hold the circulation's blood times this (room for the plasma around it).</summary>
    public float CapacityPerBlood;

    /// <summary>
    /// Overpressure: litres over the bloodstream's capacity that are still harmless, and from which they do their worst. In
    /// between the damage ramps up smoothly, so a little is fine and a litre or two is not.
    /// </summary>
    public float PressureTolerance;
    public float PressureSevere;
    /// <summary>Organ health and limb damage (points per second) lost at the worst, times each organ's pressure sensitivity.</summary>
    public float PressureRate;

    /// <summary>Litres over capacity as of the last tick (tests, readout).</summary>
    [YamlIgnore] public float Overfill;

    /// <summary>Blood made in the last tick, reserves and fluids together (litres; tests, readout).</summary>
    [YamlIgnore] public float LastRegen;

    public BloodstreamComponent()
    {
        Container = FluidContainersComponent.Bloodstream;
        ReserveBloodRegen = 0.0005f;
        CapacityPerBlood = 1.4f;
        PressureTolerance = 0.3f;
        PressureSevere = 1.5f;
        PressureRate = 2f;
        LastRegen = 0f;
    }
}

/// <summary>
/// Lets the fluids an entity holds act on it (<c>- type: Metabolizer</c>): each fluid tick, while it is alive,
/// BodyFluidSystem applies every fluid's <see cref="Asswipe.Shared.Prototypes.Body.FluidPrototype.Effects"/> to it, once
/// per container the fluid is in. Without this component a fluid container is only a container.
/// </summary>
public struct MetabolizerComponent : IComponent
{
    /// <summary>Only these containers' fluids act (empty: all of them).</summary>
    public List<string> Containers;

    /// <summary>Damage the fluids' effects healed in the last tick (tests, readout).</summary>
    [YamlIgnore] public float LastHealed;

    public MetabolizerComponent()
    {
        Containers = new List<string>();
        LastHealed = 0f;
    }
}
