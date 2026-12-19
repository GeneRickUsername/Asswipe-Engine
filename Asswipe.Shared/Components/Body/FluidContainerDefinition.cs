using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>One fluid container of a body plan, as authored (<see cref="FluidContainersComponent.Containers"/>).</summary>
public sealed class FluidContainerDefinition
{
    /// <summary>Its name: <see cref="FluidContainersComponent.Stomach"/>, <see cref="FluidContainersComponent.Bloodstream"/>, ...</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>Litres it can hold.</summary>
    public float Capacity { get; set; } = 1f;
    /// <summary>Fluid id â†’ litres it starts (and is restored) with.</summary>
    public Dictionary<string, float> Contents { get; set; } = new();
    /// <summary>
    /// The organ it lives in (<see cref="OrganKind.Other"/>: none). BodySystem attaches the container to that organ's
    /// entity when it spawns the organs (<see cref="FluidContainer.Attached"/>).
    /// </summary>
    public OrganKind Organ { get; set; } = OrganKind.Other;
    /// <summary>
    /// A breached container leaks: each second it loses <see cref="LeakRate"/> Ã— (1 âˆ’ <see cref="FluidContainer.Integrity"/>)
    /// of what it holds, into <see cref="LeakInto"/> (as far as there is room) or, with none, out of the body.
    /// </summary>
    public float LeakRate { get; set; } = 0.05f;
    public string LeakInto { get; set; } = string.Empty;
    /// <summary>Container its absorbable fluids pass into (the stomach into the bloodstream), and the share per second.</summary>
    public string AbsorbInto { get; set; } = string.Empty;
    public float AbsorbRate { get; set; } = 0.01f;
    /// <summary>Fluid id â†’ litres per second the body makes of it while the container is below its starting amount.</summary>
    public Dictionary<string, float> Produce { get; set; } = new();
}

