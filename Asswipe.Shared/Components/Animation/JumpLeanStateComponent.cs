using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Animation;

/// <summary>A rig's jump lean at runtime (JumpLeanAnimationSystem): the spring on the lean angle.</summary>
public struct JumpLeanStateComponent : IComponent
{
    [YamlIgnore] public bool Active;
    [YamlIgnore] public float Angle;
    [YamlIgnore] public float Velocity;

    public JumpLeanStateComponent() { }
}
