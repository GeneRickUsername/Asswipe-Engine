using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Spills;

/// <summary>Which way a scoop is being used. Decided when a stroke starts and kept until the next one.</summary>
[NotReplicated]
public struct ScoopingComponent : IComponent
{
    [YamlIgnore] public bool Pours;
}
