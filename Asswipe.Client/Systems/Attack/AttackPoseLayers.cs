using Asswipe.Client.Systems.Animation;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Attack;

/// <summary>Shared authored pose layers for attack playback, targeting and the combat editor.</summary>
internal static class AttackPoseLayers
{
    /// <summary>Blends a pose graph node over the working pose: its pose on the upper body, its leg pose on the legs.</summary>
    internal static void BlendNode(Dictionary<string, BonePoseSample> working, PoseLookup poses, AttackDefinition node, float weight)
    {
        if (weight <= 0f) return;
        if (node.Pose.IsValid && poses.TryGet(node.Pose, out var top)) RigPoseMath.BlendMasked(working, top, weight, node.HasLegs ? (Func<string, bool>)RigPoseMath.IsUpperBody : RigPoseMath.IsUpperBodyAndHips);
        if (node.HasLegs && poses.TryGet(node.LegsPose, out var legs)) RigPoseMath.BlendMasked(working, legs, weight, RigPoseMath.IsLegsLayer);
    }
    private static Func<string, bool> MaskOf(AttackBody body) => body switch
    {
        AttackBody.Upper => RigPoseMath.IsUpperBodyAndHips,
        AttackBody.Lower => RigPoseMath.IsLegsLayer,
        _ => FullBody,
    };

    private static readonly Func<string, bool> FullBody = RigPoseMath.IsFullBody;

    internal static void BlendChain(Dictionary<string, BonePoseSample> working, PoseLookup poses, AttackDefinition attack, int from, int to, float w)
    {
        var steps = attack.Steps;
        if (to >= 0)
        {
            if (from >= 0) BlendStep(working, poses, steps[from], 1f);
            BlendStep(working, poses, steps[to], w);
        }
        else if (from >= 0)
        {
            BlendStep(working, poses, steps[from], 1f - w);
        }
    }

    private static void BlendStep(Dictionary<string, BonePoseSample> working, PoseLookup poses, AttackPoseStep step, float weight)
    {
        if (weight <= 0f) return;
        if (step.Legs.IsValid)
        {
            if (step.Pose.IsValid && poses.TryGet(step.Pose, out var top)) RigPoseMath.BlendMasked(working, top, weight * step.Weight, RigPoseMath.IsUpperBody);
            if (poses.TryGet(step.Legs, out var legs)) RigPoseMath.BlendMasked(working, legs, weight * step.Weight, RigPoseMath.IsLegsLayer);
            return;
        }
        if (step.Pose.IsValid && poses.TryGet(step.Pose, out var pose)) RigPoseMath.BlendMasked(working, pose, weight * step.Weight, MaskOf(step.Body));
    }
}
