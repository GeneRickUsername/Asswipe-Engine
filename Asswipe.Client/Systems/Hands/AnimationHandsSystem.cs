using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Hands;

public sealed class AnimationHandsSystem : EntitySystem
{
    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        var e = ev.RootEntity;
        if (!HandReachSystem.Busy(e)) return;
        var reach = e.Get<HandReachComponent>();
        var cfg = HandReachSystem.Config(e);
        float t = reach.Progress;
        float weight = t * t * (3f - 2f * t);
        var target = reach.Target + (Asswipe.Shared.Systems.Movement.CombatMovementSystem.UpOf(e) * (reach.Dropping ? cfg.DropHeight : 0f)).ToDouble();
        if (reach.Source == null && ev.Stage == PoseEvaluationStage.OverlayPose && ev.WorkingBones.TryGetValue(cfg.Hips, out var hips))
        {
            // Convert the vertical offset in metres into the hips parent's local units.
            var map = SkeletonHierarchy.BoneMap(e);
            if (!map.TryGetValue(cfg.Hips, out var bone) || !SkeletonHierarchy.TryGetParent(bone, out var parent)) return;
            var m = SkeletonHierarchy.ComputeWorldMatrix(parent);
            if (!Matrix4X4.Invert(m, out var inverse)) return;
            var down = Vector3D.TransformNormal((Asswipe.Shared.Systems.Movement.CombatMovementSystem.UpOf(e) * (-cfg.Crouch * weight)).ToDouble(), inverse);
            hips.Position += down.ToFloat();
            ev.WorkingBones[cfg.Hips] = hips;
        }
        if (ev.Stage != PoseEvaluationStage.IkPriority || !e.Has<FabrikChainSourceComponent>()) return;
        var chains = e.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        foreach (var hand in reach.Grips!)
        {
            if (!HandsSystem.Valid(hand) || !hand.Has<BoneComponent>()) continue;
            var name = hand.Get<BoneComponent>().BoneName;
            for (int i = 0; i < chains.Count; i++)
            {
                var spec = chains[i];
                if (spec.EndEffectorBone != name) continue;
                var from = SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation();
                spec.TargetPosition = from + (target - from) * weight;
                spec.HasTargetRotation = spec.TargetIsSocket = false;
                spec.Claimed = true;
                chains[i] = spec;
            }
        }
    }
}
