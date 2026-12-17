using Arch.Core.Extensions;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Extensions;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Overlay layer: crouch pose driven by a damped spring, so a fast crouch drops slightly past the pose and settles
/// (non-linear by construction). The pose is a cached <c>PosePrototype</c> fetched through the event's pose cache.
/// </summary>
public sealed partial class AnimationSneakSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.OverlayPose || !ev.RootEntity.Has<AnimationSneakComponent>())
            return;

        ref var sneak = ref ev.RootEntity.Get<AnimationSneakComponent>();
        float target = sneak.IsSneaking ? 1.0f : 0.0f;
        float stiffness = sneak.Stiffness > 0f ? sneak.Stiffness : 140f;
        float damping = sneak.Damping > 0f ? sneak.Damping : 16f;

        // Damped spring naturally overshoots > 1.0 on fast crouch drops, then settles to 1.0
        float force = (target - sneak.Weight) * stiffness - sneak.Velocity * damping;
        sneak.Velocity += force * ev.DeltaTime;
        sneak.Weight += sneak.Velocity * ev.DeltaTime;

        if (!sneak.IsSneaking && MathF.Abs(sneak.Weight) < 0.001f && MathF.Abs(sneak.Velocity) < 0.001f)
        {
            sneak.Weight = 0f;
            sneak.Velocity = 0f;
            return;
        }

        if (ev.Lookup.TryGet(sneak.SneakPose, out var sneakPose))
            PoseMath.BlendPoseIntoWorking(ev.WorkingBones, sneakPose, sneak.Weight);
    }
}
