using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// A rig's wall-run pose at runtime (WallRunAnimationSystem): the lean spring (with the wall it leans off and how far its
/// face is) and the distance run on the wall (the feet's wheel).
/// </summary>
public struct WallRunPoseStateComponent : IComponent
{
    [YamlIgnore] public bool LeanActive;
    [YamlIgnore] public float Weight;
    [YamlIgnore] public float Velocity;
    [YamlIgnore] public Vector3 Normal;
    [YamlIgnore] public float Distance;
    [YamlIgnore] public float Travel;
    /// <summary>Getting on: which foot steps onto the wall first, and whether both are on yet.</summary>
    [YamlIgnore] public bool LeadRight;
    [YamlIgnore] public bool BothFeetOn;

    public WallRunPoseStateComponent() { }
}
