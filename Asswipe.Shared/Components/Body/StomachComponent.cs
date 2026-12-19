namespace Asswipe.Shared.Components.Body;

/// <summary>
/// The stomach's job (<c>- type: Stomach</c>, StomachSystem): chemicals in its fluid container are broken down into
/// nutrients (a fluid's <c>digestsInto</c>) and everything the body can take up (<c>absorbable</c> fluids, nutrients) is
/// pumped from the stomach into the bloodstream, both as fast as the Stomach organ works (its integrity less pain shock).
/// Hydrochloric acid and the other fluids that are not absorbable stay inside; they leave only through a breach (FluidSystem
/// leaks a hurt stomach into the blood). There is no eating yet: the stomach only works on what it holds.
/// </summary>
public struct StomachComponent : IComponent
{
    /// <summary>The fluid container that is the stomach.</summary>
    public string Container;
    /// <summary>The fluid container it pumps into.</summary>
    public string Into;
    /// <summary>Share of a digestible fluid broken down per second.</summary>
    public float DigestRate;
    /// <summary>Share of an absorbable fluid pumped into the blood per second.</summary>
    public float PumpRate;

    public StomachComponent()
    {
        Container = FluidContainersComponent.Stomach;
        Into = FluidContainersComponent.Bloodstream;
        DigestRate = 0.02f;
        PumpRate = 0.004f;
    }
}


