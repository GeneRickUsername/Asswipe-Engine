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

    private readonly record struct WritebackJob(
        Entity Rig,
        RagdollSystem.RagdollInstance Instance,
        float Weight,
        Matrix4X4<double> ParentWorld,
        Entity Parent,
        bool AtRest);

    private readonly List<WritebackJob> _jobs = new();
    private int _frame;

    public override void Update(float deltaTime)
    {
        _frame++;
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        var camFwd = Asswipe.Client.Context.RenderFrameContext.CameraForward;
        bool crowd = _ragdolls.Instances.Count > 40;
        _jobs.Clear();

        foreach (var (rig, instance) in _ragdolls.Instances)
        {
            instance.WritebackSkipped = false;
            if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<RagdollComponent>()) continue;
            var ragdoll = rig.Get<RagdollComponent>();
            float weight = Math.Clamp(ragdoll.PhysicsWeight, 0f, 1f);
            if (weight <= 0f) continue;

            // A sleeping body is where it was, so its bones are too, unless something else moved them.
            if (!ragdoll.AtRest) instance.Written.Forget();
            else
            {
                Matrix4X4<double> rigWorld = SkeletonHierarchy.TryGetParent(rig, out _)
                    ? SkeletonHierarchy.ComputeWorldMatrix(rig)
                    : rig.Get<TransformComponent>().LocalMatrix;
                if (instance.Written.Holds(rigWorld))
                {
                    instance.WritebackSkipped = true;
                    continue;
                }
            }

            // Distance & frustum-tiered cadence for crowd Verlet ragdolls (hero Bepu ragdolls always update at 60 Hz;
            // first writeback and transition to AtRest always execute immediately).
            if (instance.Verlet != null && instance.HasWrittenOnce && !ragdoll.AtRest)
            {
                var pos = ragdoll.HasRootBody ? ragdoll.RootBodyPosition : instance.Verlet.RootWorldPosition;
                var delta = pos - eye;
                double d2 = delta.LengthSquared;
                bool behind = Vector3.Dot(new Vector3((float)delta.X, (float)delta.Y, (float)delta.Z), camFwd) < -2.0f;
                int stride = behind
                    ? 8
                    : (crowd
                        ? (d2 <= 5.0 * 5.0 ? 1 : (d2 <= 10.0 * 10.0 ? 2 : (d2 <= 18.0 * 18.0 ? 4 : 6)))
                        : (d2 <= 6.0 * 6.0 ? 1 : (d2 <= 14.0 * 14.0 ? 2 : (d2 <= 24.0 * 24.0 ? 4 : 6))));
                if (stride > 1 && ((rig.Id + _frame) % stride) != 0)
                {
                    instance.WritebackSkipped = true;
                    continue;
                }
            }

            if (instance.Verlet == null && !instance.Slots.Exists(Simulated)) continue;
            Matrix4X4<double> parentWorld = SkeletonHierarchy.TryGetParent(rig, out Entity parent)
                ? SkeletonHierarchy.ComputeWorldMatrix(parent)
                : Matrix4X4<double>.Identity;
            _jobs.Add(new WritebackJob(rig, instance, weight, parentWorld, parent, ragdoll.AtRest));
        }

        // Each ragdoll's bone subtree is disjoint, so writeback & matrix propagation parallelize cleanly across CPU cores.
        int count = _jobs.Count;
        if (count >= 4)
        {
            Parallel.For(0, count, i => RunJob(_jobs[i]));
        }
        else
        {
            for (int i = 0; i < count; i++) RunJob(_jobs[i]);
        }
    }

    private void RunJob(in WritebackJob job)
    {
        var inst = job.Instance;
        float weight = job.Weight;
        SkeletonHierarchy.PropagateWorldMatrices(job.Rig, job.ParentWorld, (Entity bone, in Matrix4X4<double> pw, ref TransformComponent t) =>
            PoseBone(inst, weight, bone, in pw, ref t));
        inst.HasWrittenOnce = true;
        inst.WritebackVersion++;
        if (job.AtRest)
        {
            Matrix4X4<double> rigWorld = job.Parent != Entity.Null
                ? SkeletonHierarchy.ComputeWorldMatrix(job.Rig)
                : job.Rig.Get<TransformComponent>().LocalMatrix;
            inst.Written.Remember(rigWorld, inst.Slots);
        }
    }

    private static bool Simulated(RagdollSystem.BodySlot slot) => slot.Exists && !slot.Body.Kinematic;

    private void PoseBone(RagdollSystem.RagdollInstance posing, float weight, Entity bone, in Matrix4X4<double> parentWorld, ref TransformComponent transform)
    {
        if (!posing.SlotByEntity.TryGetValue(bone, out int index)) return;
        var slot = posing.Slots[index];

        Vector3D<double> head;
        Quaternion rotation;
        if (posing.Verlet is { } verlet)
        {
            if (!verlet.TryGetBonePose(index, out head, out rotation)) return;
            if (!double.IsFinite(head.X) || !float.IsFinite(rotation.W)) return;
        }
        else
        {
            if (!Simulated(slot)) return;
            var pose = _bepu.GetPose(slot.Body.Handle);
            if (!double.IsFinite(pose.Position.X) || !float.IsFinite(pose.Orientation.W)) return;
            BoneColliderMath.BoneFromColliderPose(new ColliderPose(pose.Position, pose.Orientation), slot.Def,
                out head, out rotation);
        }

        if (weight < 1f)
        {
            BoneColliderMath.BoneFromColliderPose(slot.Animated, slot.Def, out var animHead, out var animRot);
            head = animHead + (head - animHead) * weight;
            rotation = Quaternion.Slerp(animRot, rotation, weight);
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
