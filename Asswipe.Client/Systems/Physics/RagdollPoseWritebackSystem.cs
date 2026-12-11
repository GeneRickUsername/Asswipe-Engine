using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Copies simulated ragdoll bodies back into their bones, blended with the animated pose by
/// <see cref="RagdollComponent.PhysicsWeight"/>. Bones without a simulated body keep their animated <em>local</em> transform,
/// so fingers, a hand on a simulated forearm or the head on a simulated chest simply ride along.
///
/// Order: PostPhysics / 10, after FABRIKSolverSystem (0) so IK cannot pull simulated limbs back, and before
/// SkinningPaletteSystem (100) so the palette shows the simulated pose the same frame.
/// </summary>
public sealed class RagdollPoseWritebackSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 10;

    /// <summary>
    /// Non-root bones take only their body's rotation and keep their local offset (bone length), so a stretched joint never
    /// shows as a limb shifted off its socket. Off: every bone goes exactly where its body is.
    /// </summary>
    public bool KeepBonesAttached { get; set; } = true;

    public override void Update(float deltaTime)
    {
        foreach (var (rig, instance) in _ragdolls.Instances)
        {
            if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<RagdollComponent>()) continue;
            float weight = Math.Clamp(rig.Get<RagdollComponent>().PhysicsWeight, 0f, 1f);
            if (weight <= 0f) continue;

            bool wrote = false;
            foreach (var slot in instance.Slots) // parents first
            {
                if (!slot.Exists || slot.Body.Kinematic || !SkeletonHierarchy.IsAlive(slot.Bone)) continue;

                var pose = _bepu.GetPose(slot.Body.Handle);
                if (!float.IsFinite(pose.Position.X) || !float.IsFinite(pose.Orientation.W)) continue;

                BoneColliderMath.BoneFromColliderPose(new ColliderPose(pose.Position.ToDouble(), pose.Orientation), slot.Def,
                    out Vector3D<double> head, out Quaternion rotation);

                if (weight < 1f)
                {
                    BoneColliderMath.BoneFromColliderPose(slot.Animated, slot.Def, out var animHead, out var animRot);
                    head = animHead + (head - animHead) * weight;
                    rotation = Quaternion.Slerp(animRot, rotation, weight);
                }

                // A jointed body only lends its bone a rotation: the bone keeps its own offset from its parent (its length),
                // so the drawn skeleton stays in one piece even while the solver lets a socket stretch under a hard hit.
                // Only the root body places the rig.
                WriteBoneWorld(slot.Bone, head, rotation, keepLocalPosition: slot.Parent >= 0 && KeepBonesAttached);
                wrote = true;
            }

            if (!wrote) continue;
            Matrix4X4<double> parentWorld = SkeletonHierarchy.TryGetParent(rig, out Entity parent)
                ? SkeletonHierarchy.ComputeWorldMatrix(parent)
                : Matrix4X4<double>.Identity;
            SkeletonHierarchy.PropagateWorldMatrices(rig, parentWorld);
        }
    }

    /// <summary>
    /// Sets a bone's local transform so its world head/rotation become the given ones (its local scale is kept). With
    /// <paramref name="keepLocalPosition"/> only the rotation is set and the bone stays where its parent puts it.
    /// </summary>
    public static void WriteBoneWorld(Entity bone, Vector3D<double> worldHead, Quaternion worldRotation, bool keepLocalPosition = false)
    {
        ref var transform = ref bone.Get<TransformComponent>();
        Matrix4X4<double> parentWorld = SkeletonHierarchy.TryGetParent(bone, out Entity parent)
            ? SkeletonHierarchy.ComputeWorldMatrix(parent)
            : Matrix4X4<double>.Identity;

        // World scale of the bone as it is now (unit conversion nodes above it), re-applied to the new rotation.
        var current = SkeletonHierarchy.ComputeWorldMatrix(bone);
        var scale = new Vector3D<double>(
            new Vector3D<double>(current.M11, current.M12, current.M13).Length,
            new Vector3D<double>(current.M21, current.M22, current.M23).Length,
            new Vector3D<double>(current.M31, current.M32, current.M33).Length);

        var q = Quaternion.Normalize(worldRotation);
        Matrix4X4<double> desired = Matrix4X4.CreateScale(scale)
            * Matrix4X4.CreateFromQuaternion(new Quaternion<double>(q.X, q.Y, q.Z, q.W))
            * Matrix4X4.CreateTranslation(worldHead);

        if (!Matrix4X4.Invert(parentWorld, out Matrix4X4<double> invParent)) return;
        Matrix4X4<double> local = desired * invParent;

        Quaternion localRot = BoneColliderMath.ExtractRotation(local);
        if (!float.IsFinite(localRot.W)) return;
        if (!keepLocalPosition) transform.Position = local.GetTranslation();
        transform.Rotation = localRot;
    }
}
