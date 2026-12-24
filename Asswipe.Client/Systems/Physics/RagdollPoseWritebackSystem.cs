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

    private RagdollSystem.RagdollInstance _posing = null!;
    private float _weight;
    private SkeletonHierarchy.LocalPoser? _pose;

    public override void Update(float deltaTime)
    {
        _pose ??= PoseBone;
        foreach (var (rig, instance) in _ragdolls.Instances)
        {
            if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<RagdollComponent>()) continue;
            var ragdoll = rig.Get<RagdollComponent>();
            _weight = Math.Clamp(ragdoll.PhysicsWeight, 0f, 1f);
            if (_weight <= 0f) continue;

            // A sleeping body is where it was, so its bones are too, unless something else moved them.
            if (!ragdoll.AtRest) instance.Written.Forget();
            else if (instance.Written.Holds(SkeletonHierarchy.ComputeWorldMatrix(rig))) continue;

            if (!instance.Slots.Exists(Simulated)) continue;
            Matrix4X4<double> parentWorld = SkeletonHierarchy.TryGetParent(rig, out Entity parent)
                ? SkeletonHierarchy.ComputeWorldMatrix(parent)
                : Matrix4X4<double>.Identity;
            // One walk down the skeleton: every bone finds its parent already posed.
            _posing = instance;
            SkeletonHierarchy.PropagateWorldMatrices(rig, parentWorld, _pose);
            if (ragdoll.AtRest) instance.Written.Remember(SkeletonHierarchy.ComputeWorldMatrix(rig), instance.Slots);
        }
    }

    private static bool Simulated(RagdollSystem.BodySlot slot) => slot.Exists && !slot.Body.Kinematic;

    private void PoseBone(Entity bone, in Matrix4X4<double> parentWorld, ref TransformComponent transform)
    {
        if (!_posing.SlotByEntity.TryGetValue(bone, out int index)) return;
        var slot = _posing.Slots[index];
        if (!Simulated(slot)) return;

        var pose = _bepu.GetPose(slot.Body.Handle);
        if (!double.IsFinite(pose.Position.X) || !float.IsFinite(pose.Orientation.W)) return;

        BoneColliderMath.BoneFromColliderPose(new ColliderPose(pose.Position, pose.Orientation), slot.Def,
            out Vector3D<double> head, out Quaternion rotation);

        if (_weight < 1f)
        {
            BoneColliderMath.BoneFromColliderPose(slot.Animated, slot.Def, out var animHead, out var animRot);
            head = animHead + (head - animHead) * _weight;
            rotation = Quaternion.Slerp(animRot, rotation, _weight);
        }

        PlaceBone(ref transform, parentWorld, head, rotation);
    }

    /// <summary>Sets a bone's local transform so its world head/rotation become the given ones (its local scale is kept).</summary>
    public static void WriteBoneWorld(Entity bone, Vector3D<double> worldHead, Quaternion worldRotation)
    {
        ref var transform = ref bone.Get<TransformComponent>();
        Matrix4X4<double> parentWorld = SkeletonHierarchy.TryGetParent(bone, out Entity parent)
            ? SkeletonHierarchy.ComputeWorldMatrix(parent)
            : Matrix4X4<double>.Identity;

        PlaceBone(ref transform, parentWorld, worldHead, worldRotation);
    }

    private static void PlaceBone(ref TransformComponent transform, in Matrix4X4<double> parentWorld, Vector3D<double> worldHead, Quaternion worldRotation)
    {
        // World scale of the bone as it is now (unit conversion nodes above it), re-applied to the new rotation.
        var current = transform.LocalMatrix * parentWorld;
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
        transform.Position = local.GetTranslation();
        transform.Rotation = localRot;
    }
}
