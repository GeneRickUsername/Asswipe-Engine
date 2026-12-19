using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Animation;

/// <summary>A rig's ledge pose at runtime (LedgeAnimationSystem): the spring on the hang key.</summary>
public struct LedgePoseStateComponent : IComponent
{
    [YamlIgnore] public bool Active;
    [YamlIgnore] public float Weight;
    [YamlIgnore] public float Velocity;

    public LedgePoseStateComponent() { }
}
