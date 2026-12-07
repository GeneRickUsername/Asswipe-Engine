using Asswipe.Shared.Animation;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// Base pose layer evaluated by AnimationEvaluationSystem: holds <see cref="CurrentPose"/> and crossfades to
/// <see cref="TargetPose"/> along <see cref="TransitionBlend"/>. With a <see cref="Graph"/>, <see cref="PendingTrigger"/>
/// fires the matching transition of the current node. Poses are cached <see cref="PosePrototype"/>s.
/// </summary>
public struct AnimationComponent : IComponent
{
    /// <summary>Optional pose graph (triggers -> transitions). Empty = drive CurrentPose/TargetPose directly.</summary>
    public ProtoId<AnimationGraphPrototype> Graph;

    public ProtoId<PosePrototype> CurrentPose;
    public ProtoId<PosePrototype> TargetPose;

    /// <summary>How strongly the base pose replaces the rest pose (0..1).</summary>
    public float Weight;

    /// <summary>Curve used for transitions that do not carry their own override.</summary>
    public PoseBlendSettings TransitionBlend;

    [YamlDotNet.Serialization.YamlIgnore] public float BlendAlpha;      // raw progress 0 = CurrentPose, 1 = TargetPose
    [YamlDotNet.Serialization.YamlIgnore] public float BlendVelocity;   // spring state when the curve is Spring
    [YamlDotNet.Serialization.YamlIgnore] public float BlendDuration;   // seconds (clock-driven curves)
    [YamlDotNet.Serialization.YamlIgnore] public PoseBlendSettings ActiveBlend;
    [YamlDotNet.Serialization.YamlIgnore] public float Phase;           // seconds scaled by the node's PhaseSpeed
    public bool IsPlaying;
    public string? PendingTrigger;

    public AnimationComponent()
    {
        Graph = default;
        CurrentPose = default;
        TargetPose = default;
        Weight = 1f;
        TransitionBlend = new PoseBlendSettings(PoseBlendCurve.SmoothStep);
        ActiveBlend = TransitionBlend;
        BlendAlpha = 0f;
        BlendVelocity = 0f;
        BlendDuration = 0.15f;
        Phase = 0f;
        IsPlaying = true;
        PendingTrigger = null;
    }

    /// <summary>Starts a crossfade to <paramref name="pose"/> (no-op if it is already current or the target).</summary>
    public void Play(ProtoId<PosePrototype> pose, float duration, PoseBlendSettings? blend = null)
    {
        if (pose.Equals(TargetPose) || (!TargetPose.IsValid && pose.Equals(CurrentPose)))
            return;

        if (!CurrentPose.IsValid)
        {
            CurrentPose = pose;
            TargetPose = default;
            BlendAlpha = 0f;
            return;
        }

        TargetPose = pose;
        BlendDuration = MathF.Max(duration, 0.001f);
        ActiveBlend = blend ?? TransitionBlend;
        BlendAlpha = 0f;
        BlendVelocity = 0f;
        IsPlaying = true;
    }
}
