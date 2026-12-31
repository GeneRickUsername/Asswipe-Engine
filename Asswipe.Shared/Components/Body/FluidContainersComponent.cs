using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// Fluid containers (<c>- type: FluidContainers</c>): the stomach, the bloodstream, the spinal cavity, each holding litres
/// of <see cref="Asswipe.Shared.Prototypes.Body.FluidPrototype"/>s. FluidSystem (shared) ticks them once a second as
/// containers only: fluids in one container react, a container with <c>absorbInto</c> passes its absorbable fluids on, one
/// inside a damaged organ leaks, and fluids a container makes refill. What a body does with them is other components:
/// <see cref="BloodstreamComponent"/> (the blood) and <see cref="MetabolizerComponent"/> (the fluids' effects), handled by
/// BodyFluidSystem when FluidSystem raises <see cref="FluidTickEvent"/>.
/// </summary>
public struct FluidContainersComponent : IComponent
{
    public const string Stomach = "Stomach";
    public const string Bloodstream = "Bloodstream";
    public const string SpinalCavity = "SpinalCavity";
    public const string Bladder = "Bladder";

    public const string OxygenatedBlood = BloodstreamComponent.OxygenatedBlood;
    public const string DeoxygenatedBlood = BloodstreamComponent.DeoxygenatedBlood;
    public const string Water = "Water";
    public const string Nutrients = "Nutrients";

    public List<FluidContainerDefinition> Containers;

    [YamlIgnore] public List<FluidContainer>? Live;
    [YamlIgnore] public float TickTimer;

    public FluidContainersComponent()
    {
        Containers = new List<FluidContainerDefinition>();
        Live = null;
        TickTimer = 0f;
    }

    /// <summary>The live container called <paramref name="id"/>, or null.</summary>
    public readonly FluidContainer? Get(string id)
    {
        if (Live == null) return null;
        foreach (var c in Live) if (string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)) return c;
        return null;
    }
}


