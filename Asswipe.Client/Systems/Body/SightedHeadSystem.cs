using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Systems.IK;

namespace Asswipe.Client.Systems.Body;

/// <summary>Pose the visible head against the same body-relative anchor as the camera, after stock fit.</summary>
public sealed class SightedHeadSystem : EntitySystem
{
    private static readonly QueryDescription Rigs = new QueryDescription().WithAll<CharacterRigComponent, AimComponent, TransformComponent>();
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => -1; // use this frame’s sight line before the hips-to-head FABRIK solve

    public override void Update(float deltaTime)
    {
        Core.World.Query(in Rigs, (Entity owner) =>
        {
            ref readonly var rig = ref owner.Get<CharacterRigComponent>();
            ref readonly var aim = ref owner.Get<AimComponent>();
            float weight = MathF.Max(rig.FirstBlend, aim.Zoom) * (1f - rig.MachineBlend);
            if (owner.Has<RagdollComponent>() && owner.Get<RagdollComponent>() is
                { Mode: RagdollMode.Active or RagdollMode.Limp } ragdoll)
                weight *= 1f - Math.Clamp(ragdoll.PhysicsWeight, 0f, 1f);
            if (weight <= 0f || !aim.Initialized || owner.Has<NerveComponent>() && owner.Get<NerveComponent>().Unconscious ||
                !owner.Has<FabrikChainSourceComponent>() || owner.Get<FabrikChainSourceComponent>().Chains is not { } chains ||
                !BodySenses.TrySightEye(owner, out var eye)) return;
            var bones = SkeletonHierarchy.BoneMap(owner);
            if (!bones.TryGetValue(eye.Bone, out var head) || !SkeletonHierarchy.IsAlive(head)) return;
            var body = owner.Get<TransformComponent>();
            var up = Vector3.Transform(Vector3.UnitY, body.Rotation);
            var look = CharacterRigSystem.AimRotation(up, aim.Yaw, aim.Pitch);
            var target = Combat.SightedGripSystem.HeadTarget(owner, rig, up, look);
            if (aim.Aiming || aim.Zoom > 0f)
            {
                var line = Combat.SightedGripSystem.AimLine(aim, target, Vector3.Transform(Vector3.UnitZ, look));
                look = Combat.FirearmViewSystem.LookRotation(line, up);
            }
            var eyeTurn = eye.Rotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(eye.Rotation) : Quaternion.Identity;
            // The sighting eye is the contact point on the head chain.
            var desired = Quaternion.Normalize(look * Quaternion.Inverse(eyeTurn));
            weight = weight * weight * (3f - 2f * weight);
            for (int i = 0; i < chains.Count; i++)
            {
                var chain = chains[i];
                if (chain.EndEffectorBone != eye.Bone) continue;
                var current = FABRIKSolverSystem.ComputeWorldRotation(head);
                var start = SkeletonHierarchy.ComputeWorldMatrix(head).GetTranslation() + Vector3.Transform(eye.Offset, current).ToDouble();
                chain.TargetPosition = start + (target - start) * weight;
                var socket = chain.HasEffectorSocket ? Quaternion.Normalize(chain.EffectorSocketRotation) : Quaternion.Identity;
                chain.TargetRotation = Quaternion.Slerp(current, desired, weight) * socket;
                chain.HasTargetRotation = true;
                chain.TargetIsSocket = true;
                chain.ContactOffset = eye.Offset;
                chain.Claimed = true;
                chains[i] = chain;
                break;
            }
        });
    }
}
