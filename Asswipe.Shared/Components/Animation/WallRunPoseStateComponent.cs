using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// A rig's wall-run pose at runtime (WallRunAnimationSystem): the lean spring (with the wall it leans off and how far its
/// face is), the distance run on the wall (the feet's wheel) and the in-plane pitch spring along the run.
/// </summary>
public struct WallRunPoseStateComponent : IComponent
{
    [YamlIgnore] public bool LeanActive;
    [YamlIgnore] public float Weight;
    [YamlIgnore] public float Velocity;
    [YamlIgnore] public Vector3 Normal;
    [YamlIgnore] public float Distance;
    [YamlIgnore] public float Travel;

    [YamlIgnore] public bool PitchActive;
    [YamlIgnore] public float PitchAngle;
    [YamlIgnore] public float PitchVelocity;
    [YamlIgnore] public Vector3 PitchNormal;

    public WallRunPoseStateComponent() { }
}
