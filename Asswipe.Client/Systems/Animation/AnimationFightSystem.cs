using Arch.Core.Extensions;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Overlay layer: strike/flinch poses with a follow-through overshoot, plus temporary recovery snapshots. Poses come from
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
        if (ev.Lookup.TryGet(fight.ActiveActionPose, out var actionPose))
        {
            float effectiveWeight = weight * (1f + fight.OvershootPeak * MathF.Sin(weight * MathF.PI));
            PoseMath.BlendPoseIntoWorking(ev.WorkingBones, actionPose, effectiveWeight);
        }

        // Stored temporary recovery snapshot (e.g., hit reaction / ragdoll exit)
        // Characters that move (CombatMovement) get it from ManeuverAnimationSystem instead, on top of everything that
        // turns or drops the body, so a ragdoll's get-up starts exactly from where it lies.
        if (fight.TemporaryRecoveryPose != null && !ev.RootEntity.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>())
            PoseMath.BlendPoseIntoWorking(ev.WorkingBones, fight.TemporaryRecoveryPose, weight);

        float decay = fight.DecayRate > 0f ? fight.DecayRate : 3.5f;
        fight.Weight = MathF.Max(0f, fight.Weight - decay * ev.DeltaTime);

        if (fight.Weight <= 0f)
            fight.TemporaryRecoveryPose = null;
    }
}
