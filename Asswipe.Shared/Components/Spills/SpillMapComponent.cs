using Asswipe.Shared.Network;
using Asswipe.Shared.Data.Spills;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Spills;

/// <summary>What is spilled in a block grid. Added by SpillSystem with the first spill, on whoever runs the world.</summary>
[NotReplicated]
public struct SpillMapComponent : IComponent
{
    [YamlIgnore] public SpillMap Map;
}
