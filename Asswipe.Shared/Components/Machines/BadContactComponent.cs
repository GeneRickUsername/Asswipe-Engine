using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>A hook of a harmed machine that carries nothing for a moment. Only whoever runs its board knows. See MachineHarmSystem.</summary>
[NotReplicated]
public struct BadContactComponent : IComponent
{
    [YamlIgnore] public string Net;
    /// <summary>Seconds until it is good again.</summary>
    [YamlIgnore] public float Left;
}
