using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>On a fighter whose hand is on its way to take hold of an opponent (ClinchSystem).</summary>
[NotReplicated]
public struct GrabReachComponent : IComponent
{
    [YamlIgnore] public Entity Hand, Target;
    [YamlIgnore] public ClinchSocket Socket;
    [YamlIgnore] public float Time;
}
