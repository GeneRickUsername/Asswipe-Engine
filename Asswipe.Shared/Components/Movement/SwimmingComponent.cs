using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Movement;

/// <summary>How a body does in deep water (<c>- type: Swimming</c>). One without this always stays up.</summary>
public struct SwimmingComponent : IComponent
{
    /// <summary>It failed to stay up: it goes down and flails.</summary>
    [YamlIgnore] public bool Sinking;
    /// <summary>How long it swam or sank since its last roll (s).</summary>
    [YamlIgnore] public float Since;
    /// <summary>The oxygen it takes now, as many times what walking does.</summary>
    [YamlIgnore] public float Effort;

    public SwimmingComponent() { }
}
