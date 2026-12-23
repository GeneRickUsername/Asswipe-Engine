using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// On an item: a control or lamp that can be fitted into a <see cref="MachineShellComponent"/> (<c>- type: DoodadItem</c>).
/// The entity it becomes is placed as if the hole were at the origin and faced +Z.
/// </summary>
[NotReplicated]
public struct DoodadItemComponent : IComponent
{
    /// <summary>The item's own prototype, to get it back.</summary>
    public string Id = string.Empty;
    /// <summary>What is spawned on the machine: has a <see cref="MachineControlComponent"/> or a <see cref="MachineIndicatorComponent"/>.</summary>
    public string Fits = string.Empty;

    public DoodadItemComponent() { }
}
