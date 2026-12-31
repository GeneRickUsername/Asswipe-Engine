using Arch.Core.Extensions;
using Silk.NET.Maths;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Systems.Movement;

namespace Asswipe.Client.Systems.Body;

/// <summary>Gravity pulls unsupported hands toward a relaxed hang as the limbs lose strength.</summary>
public sealed class AnimationWeaknessSystem : EntitySystem
{
    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        var rig = ev.RootEntity;
        if (ev.Stage is not (PoseEvaluationStage.OverlayAdditive or PoseEvaluationStage.IkPriority) || !rig.Has<LimbConditionComponent>() ||
            !rig.Has<CombatMovementComponent>() || !rig.Has<FabrikChainSourceComponent>() ||
            !rig.Has<TransformComponent>() || rig.Has<DeadComponent>()) return;
        ref readonly var c = ref rig.Get<LimbConditionComponent>();
        if (c.Weakness <= 0f) return;
        ref readonly var move = ref rig.Get<CombatMovementComponent>();
        if (!move.Grounded || move.GettingUp || move.Mode is not (MovementMode.Lane or MovementMode.Free)) return;
        // Sink the pelvis over planted feet without feeding the crouch speed or sprint rules.
        if (ev.Stage == PoseEvaluationStage.OverlayAdditive)
        {
            if (!ev.WorkingBones.TryGetValue("hips", out var hips) ||
                !SkeletonHierarchy.BoneMap(rig).TryGetValue("hips", out var bone) ||
                !SkeletonHierarchy.TryGetParent(bone, out var parent) ||
                !Matrix4X4.Invert(SkeletonHierarchy.ComputeWorldMatrix(parent), out var inverse)) return;
            float dip = MathF.Max(0f, MathF.Sin(1.7f * c.SwayPhase));
            float sag = c.Weakness * (0.14f + 0.10f * c.Weakness * dip * dip);
            hips.Position += Vector3D.TransformNormal((CombatMovementSystem.UpOf(rig) * -sag).ToDouble(), inverse).ToFloat();
            ev.WorkingBones["hips"] = hips;
            return;
        }
        var chains = rig.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        var bones = SkeletonHierarchy.BoneMap(rig);
        var down = -CombatMovementSystem.UpOf(rig).ToDouble();
        for (int i = 0; i < chains.Count; i++)
        {
            var spec = chains[i];
            string name = spec.EndEffectorBone;
            if (spec.Claimed || name is not ("hand.L" or "hand.R")) continue;
            bool left = name == "hand.L";
            if (!bones.TryGetValue(name, out var hand) ||
                !bones.TryGetValue(left ? "upper_arm.L" : "upper_arm.R", out var shoulder) ||
                !bones.TryGetValue(left ? "forearm.L" : "forearm.R", out var elbow)) continue;

            var root = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, shoulder, ev.WorkingBones));
            var mid = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, elbow, ev.WorkingBones));
            var from = RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, hand, ev.WorkingBones));
            double length = (mid - root).Length + (from - mid).Length;
            float pulse = MathF.Sin(c.SwayPhase * 2.3f + (left ? 0f : 1.6f));
            float weight = c.Weakness * (0.72f + 0.12f * pulse);
            spec.TargetPosition = from + (root + down * (length * 0.94) - from) * weight;
            spec.HasTargetRotation = spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
        }
    }
}
