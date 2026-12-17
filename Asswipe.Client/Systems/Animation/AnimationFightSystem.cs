using Arch.Core.Extensions;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Overlay layer: strike/flinch poses with a follow-through overshoot, and the decay of the recovery snapshot's weight
/// (the snapshot itself is blended by AnimationEvaluationSystem after every OverlayPose layer). Poses come from
/// the shared <see cref="Asswipe.Shared.Animation.PoseCache"/> carried by the event; nothing is looked up by name per frame.
/// </summary>
public sealed partial class AnimationFightSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.OverlayPose || !ev.RootEntity.Has<AnimationFightComponent>())
            return;

        ref var fight = ref ev.RootEntity.Get<AnimationFightComponent>();
        if (fight.Weight <= 0.0001f)
            return;

        float weight = fight.Weight;

        // Active strike/flinch pose; the sine bump peaks mid-decay for follow-through past the pose, then settles.
        ev.Blend(fight.ActiveActionPose, weight * (1f + fight.OvershootPeak * MathF.Sin(weight * MathF.PI)));

        // The recovery snapshot (hit reaction / ragdoll exit) is blended by AnimationEvaluationSystem right after every
        // OverlayPose layer; this layer only decays its weight and drops it once spent.
        float decay = fight.DecayRate > 0f ? fight.DecayRate : 3.5f;
        fight.Weight = MathF.Max(0f, fight.Weight - decay * ev.DeltaTime);

        if (fight.Weight <= 0f)
            fight.TemporaryRecoveryPose = null;
    }
}
