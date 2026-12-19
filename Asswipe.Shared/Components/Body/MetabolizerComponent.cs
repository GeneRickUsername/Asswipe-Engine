using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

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

