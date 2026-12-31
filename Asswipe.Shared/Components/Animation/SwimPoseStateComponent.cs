using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Animation;

/// <summary>A rig's swimming pose at runtime (SwimAnimationSystem).</summary>
public struct SwimPoseStateComponent : IComponent
{
    /// <summary>How much of the pose is swimming (0..1), how much of that is a stroke and not treading water, and how much the body lies on its
    /// side (1 is the right, -1 the left). Each with its rate.</summary>
    [YamlIgnore] public Vector2 Weight, Stroking, Aside;
    /// <summary>How far under the horizon the stroke points (radians), with its rate.</summary>
    [YamlIgnore] public Vector2 Down;
    /// <summary>How much it flails, with its rate.</summary>
    [YamlIgnore] public Vector2 Flailing;
    /// <summary>How far round (0..1) treading water, the stroke and the flailing are.</summary>
    [YamlIgnore] public float Tread, Stroke, Flail;
    /// <summary>0 = surface swimming (with breath lift), 1 = fully submerged underwater dive.</summary>
    [YamlIgnore] public float Submerged;
    /// <summary>When true (Procedural Editor / capture harness), external preview controls SwimPoseState directly.</summary>
    [YamlIgnore] public bool PreviewOverride;

    public SwimPoseStateComponent() { }
}
