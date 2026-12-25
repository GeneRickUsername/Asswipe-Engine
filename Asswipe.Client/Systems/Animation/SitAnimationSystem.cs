using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Furniture;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// The pose of someone in a chair, with the hips on its seat however high that is. ManeuverAnimationSystem calls it, and leaves its
/// other layers out while it says true.
/// </summary>
public sealed class SitAnimationSystem : EntitySystem
{
    [Dependency] private RigGroundingSystem _grounding = default!;

    public bool PoseSit(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<SitPoseConfigComponent>() || !rig.Has<SitPoseStateComponent>()) return false;
        ref readonly var cfg = ref rig.Get<SitPoseConfigComponent>();
        ref var state = ref rig.Get<SitPoseStateComponent>();
        bool sits = move.Mode == MovementMode.Sit;
        if (!sits && state.Weight < 1e-3f) { state = default; return false; }
        // The chair may not have arrived yet.
        if (sits && rig.Has<SeatedComponent>() && rig.Get<SeatedComponent>().Chair is var chair && Chairs.IsChair(chair)) state.Seat = chair.Get<ChairComponent>().Seat.Y;
        else if (state.Seat <= 0f) state.Seat = new ChairComponent().Seat.Y;
        SpringDamper.Step(ref state.Weight, ref state.Rate, sits ? 1f : 0f, cfg.Frequency, 1f, MathF.Max(0f, ev.DeltaTime));
        float weight = Math.Clamp(state.Weight, 0f, 1f);
        ev.Blend(cfg.Pose, weight);

        var root = _grounding.RootBone(rig);
        if (root != Entity.Null)
        {
            float over = state.Seat + cfg.HipsOver - _grounding.HipHeight(rig, ev.WorkingBones);
            RigPoseMath.TransformRoot(rig, root, ev.WorkingBones, Quaternion.Identity, Vector3.Zero, Vector3.UnitY * (over * weight));
        }
        return sits;
    }
}
