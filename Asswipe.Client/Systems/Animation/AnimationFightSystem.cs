using System;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;

namespace Asswipe.Client.Systems.Animation;

public sealed partial class AnimationFightSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (!ev.RootEntity.Has<AnimationFightComponent>())
            return;

        ref var fight = ref ev.RootEntity.Get<AnimationFightComponent>();
        if (fight.Weight <= 0.0001f)
            return;

        string? actionPoseName = fight.ActiveActionPoseName;
        float weight = fight.Weight;
        float overshootPeak = fight.OvershootPeak;

        // Apply active strike/flinch pose with optional overshoot peak
        if (!string.IsNullOrEmpty(actionPoseName))
        {
            var actionPose = ev.Graph.Poses.Find(p =>
                string.Equals(p.Name, actionPoseName, StringComparison.OrdinalIgnoreCase));

            if (actionPose != null)
            {
                float effectiveWeight = weight * (1f + overshootPeak * MathF.Sin(weight * MathF.PI));
                PoseMath.BlendPoseIntoWorking(ev.WorkingBones, actionPose, effectiveWeight);
            }
        }

        // Apply stored temporary recovery snapshot (e.g., hit reaction / ragdoll exit)
        if (fight.TemporaryRecoveryPose != null)
            PoseMath.BlendPoseIntoWorking(ev.WorkingBones, fight.TemporaryRecoveryPose, weight);

        float decay = fight.DecayRate > 0f ? fight.DecayRate : 3.5f;
        fight.Weight = MathF.Max(0f, fight.Weight - decay * ev.DeltaTime);

        if (fight.Weight <= 0f)
            fight.TemporaryRecoveryPose = null;
    }
}