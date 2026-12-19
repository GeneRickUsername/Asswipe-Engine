using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// A rig's climb pose at runtime (ClimbAnimationSystem): the spring on the climb key, which way the body climbs in
/// character space, and how far the wall face is. <see cref="Active"/> is false when no climb pose is owed.
/// </summary>
public struct ClimbPoseStateComponent : IComponent
{
    [YamlIgnore] public bool Active;
    [YamlIgnore] public float Weight;
    [YamlIgnore] public float Velocity;
    [YamlIgnore] public Vector2 Direction;
    [YamlIgnore] public float Distance;

    public ClimbPoseStateComponent() { Direction = new Vector2(0f, 1f); }
}
