namespace Asswipe.Shared.Components.Body;

/// <summary>
/// The liver's job (<c>- type: Liver</c>, LiverSystem): it filters toxins (fluids marked <c>toxin</c>) out of the
/// bloodstream, as fast as the Liver organ works. Until the urinary system exists they are spilled out of the body
/// (<see cref="Asswipe.Shared.Events.Body.FluidSpillEvent"/>) like blood from a wound, with the fluid's own look.
/// </summary>
public struct LiverComponent : IComponent
{
    /// <summary>The fluid container it filters.</summary>
    public string Container;
    /// <summary>Share of each toxin filtered out per second at full efficiency.</summary>
    public float FilterRate;

    public LiverComponent()
    {
        Container = FluidContainersComponent.Bloodstream;
        FilterRate = 0.05f;
    }
}

