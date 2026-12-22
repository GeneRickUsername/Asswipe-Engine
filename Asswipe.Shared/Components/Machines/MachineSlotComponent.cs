using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

/// <summary>On an item: what a machine's reader takes it for (<c>- type: Token</c>).</summary>
public struct TokenComponent : IComponent
{
    public string Kind;
}

/// <summary>
/// On a button control (<c>- type: MachineSlot</c>): a reader. Pressing it while holding an item of the accepted
/// <see cref="TokenComponent.Kind"/> puts a short pulse on a net of the board. The item is kept.
/// </summary>
[NotReplicated]
public struct MachineSlotComponent : IComponent
{
    public string Accepts;
    public string Pin;
    /// <summary>Time left (s) on the pulse.</summary>
    [YamlDotNet.Serialization.YamlIgnore] public float Remaining { get; set; }
}
