using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// On a chip's mind (<c>- type: Chip</c>), beside the components that hold its data. It stays the same entity whether the
/// chip is on a board or loose, so its data goes where the chip goes. It only knows its pins (<see cref="Systems.Machines.ChipSystem"/>).
/// </summary>
[NotReplicated]
public struct ChipComponent : IComponent
{
    /// <summary>A <see cref="Prototypes.Machines.ChipPrototype"/>.</summary>
    public string Kind = string.Empty;
    [YamlIgnore] public bool Powered { get; set; }
    /// <summary>The numbers on its pins.</summary>
    [YamlIgnore] public Dictionary<string, float> In { get; set; } = new();
    [YamlIgnore] public Dictionary<string, float> Out { get; set; } = new();

    public ChipComponent() { }
}
