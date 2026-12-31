using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Systems.Body;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Builds each skinned mesh's palette (<see cref="SkinnedMeshComponent.FinalBoneMatrices"/>) once per frame, after
/// animation (Main) and IK (PostPhysics, Order 0), right before the renderer uploads it.
///
/// Bone matrices are accumulated top-down through the parent-child hierarchy below <see cref="SkeletonComponent.RootBone"/>
/// from each bone's <em>local</em> transform, so the palette never depends on whether TransformRecursionSystem has
/// propagated <see cref="TransformComponent.WorldMatrix"/> yet, and it is expressed in the mesh entity's space (the
/// renderer applies the mesh's world matrix on top). Per slot:
/// <code>final = inverseBind * boneModel * globalInverse</code>
/// (System.Numerics row-vector order). Slots without a live bone and non-finite results fall back to identity, so a
/// broken bone shows up as a bind-pose part instead of a mesh collapsing to the origin or exploding.
/// </summary>
public sealed class SkinningPaletteSystem : EntitySystem
{
    [Dependency] private AnimationEvaluationSystem _animation = default!;
    [Dependency] private Asswipe.Systems.Physics.RagdollSystem _ragdolls = default!;
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    /// <summary>After FABRIKSolverSystem (Order 0) so solved IK poses land in the same frame's palette.</summary>
    public override int Order => 100;

    private readonly QueryDescription _query = new QueryDescription()
        .WithAll<SkeletonComponent, SkinnedMeshComponent>();

    private sealed class WorkerScratch
    {
        public readonly Stack<(Entity Entity, Matrix4X4<double> ParentModel, int Depth)> Stack = new();
        public Matrix4X4<double>[] BoneModel = new Matrix4X4<double>[64];
        public bool[] Filled = new bool[64];

        public void EnsureCapacity(int count)
        {
            if (BoneModel.Length >= count) return;
            int size = Math.Max(count, BoneModel.Length * 2);
            BoneModel = new Matrix4X4<double>[size];
            Filled = new bool[size];
        }
    }

    private readonly WorkerScratch _mainScratch = new();
    private readonly List<Entity> _rebuildList = new();
    private readonly List<Entity> _smoothList = new();
    private readonly HashSet<Entity> _warned = new();
    private readonly object _warnLock = new();

    private static readonly Limb[] Limbs = Enum.GetValues<Limb>();

    public override void Update(float deltaTime)
    {
        _rebuildList.Clear();
        _smoothList.Clear();
        Core.World.Query(in _query, (Entity entity, ref SkeletonComponent skeleton, ref SkinnedMeshComponent skinned) =>
        {
            bool reuse = _animation.ReusePalette(entity) || _ragdolls.IsWritebackSkipped(entity);
            bool needRebuild = !skinned.PaletteValid || skinned.FinalBoneMatrices?.Length != skeleton.BoneCount || !reuse;
            if (needRebuild)
            {
                // Prepare structural/array fields on the main thread before parallel matrix accumulation.
                int count = skeleton.BoneCount;
                if (count > 0 && SkeletonHierarchy.IsAlive(skeleton.RootBone))
                {
                    if (skinned.FinalBoneMatrices == null || skinned.FinalBoneMatrices.Length != count)
                        skinned.FinalBoneMatrices = new Matrix4x4[count];
                    if (NeedsBoneTableRebuild(in skeleton))
                        SkeletonHierarchy.RebuildBoneTable(ref skeleton, out _);
                    _rebuildList.Add(entity);
                }
                else
                {
                    skinned.PaletteValid = false;
                }
            }
            if (skinned.PaletteValid && skinned.FinalBoneMatrices != null)
                _smoothList.Add(entity);
        });

        int rebuildCount = _rebuildList.Count;
        if (rebuildCount >= 6)
        {
            Parallel.For(0, rebuildCount,
                static () => new WorkerScratch(),
                (i, _, scratch) =>
                {
                    var entity = _rebuildList[i];
                    ref var skeleton = ref entity.Get<SkeletonComponent>();
                    ref var skinned = ref entity.Get<SkinnedMeshComponent>();
                    skinned.PaletteValid = BuildPalette(entity, ref skeleton, ref skinned, scratch);
                    return scratch;
                },
                static _ => { });
        }
        else
        {
            for (int i = 0; i < rebuildCount; i++)
            {
                var entity = _rebuildList[i];
                ref var skeleton = ref entity.Get<SkeletonComponent>();
                ref var skinned = ref entity.Get<SkinnedMeshComponent>();
                skinned.PaletteValid = BuildPalette(entity, ref skeleton, ref skinned, _mainScratch);
            }
        }

        // SmoothPalette only runs for near-camera rigs (<= 10 m) and mutates per-rig Cadence buffers.
        for (int i = 0; i < _smoothList.Count; i++)
        {
            var entity = _smoothList[i];
            ref var skinned = ref entity.Get<SkinnedMeshComponent>();
            if (skinned.PaletteValid && skinned.FinalBoneMatrices is { } palette)
                _animation.SmoothPalette(entity, palette, deltaTime);
        }
    }

    private bool BuildPalette(Entity entity, ref SkeletonComponent skeleton, ref SkinnedMeshComponent skinned, WorkerScratch scratch)
    {
        int count = skeleton.BoneCount;
        if (count == 0 || !SkeletonHierarchy.IsAlive(skeleton.RootBone))
            return false;

        scratch.EnsureCapacity(count);
        var filled = scratch.Filled;
        var boneModel = scratch.BoneModel;
        var stack = scratch.Stack;
        Array.Clear(filled, 0, count);

        // Walk the hierarchy: model(bone) = local(bone) * model(parent), starting below the mesh entity.
        stack.Clear();
        stack.Push((skeleton.RootBone, Matrix4X4<double>.Identity, 0));

        while (stack.Count > 0)
        {
            var (node, parentModel, depth) = stack.Pop();
            if (!SkeletonHierarchy.IsAlive(node) || depth > SkeletonHierarchy.MaxDepth)
                continue;

            Matrix4X4<double> model = node.Has<TransformComponent>()
                ? FastMatrix.Multiply(node.Get<TransformComponent>().LocalMatrix, parentModel)
                : parentModel;

            if (node != skeleton.RootBone && node.Has<SkeletonComponent>()) continue;
            if (node.Has<BoneComponent>())
            {
                uint index = node.Get<BoneComponent>().BoneIndex;
                if (index < (uint)count && !filled[index])
                {
                    boneModel[index] = model;
                    filled[index] = true;
                }
            }

            if (!node.Has<ChildrenComponent>()) continue;
            var children = node.Get<ChildrenComponent>().Entities;
            if (children == null) continue;

            for (int i = children.Count - 1; i >= 0; i--)
                stack.Push((children[i], model, depth + 1));
        }

        int missing = 0, nonFinite = 0;
        Matrix4x4 globalInverse = SkeletonHierarchy.IsFinite(skeleton.GlobalInverseTransform) && !skeleton.GlobalInverseTransform.Equals(default)
            ? skeleton.GlobalInverseTransform
            : Matrix4x4.Identity;

        if (entity.Has<LimbsComponent>())
            foreach (var limb in Limbs) HideLost(entity, limb, boneModel, filled);
        var finalMatrices = skinned.FinalBoneMatrices!;
        var invBinds = skeleton.InverseBindPoses;
        for (int i = 0; i < count; i++)
        {
            if (!filled[i])
            {
                finalMatrices[i] = Matrix4x4.Identity;
                missing++;
                continue;
            }

            Matrix4x4 final = invBinds[i] * boneModel[i].ToFloat() * globalInverse;
            if (!SkeletonHierarchy.IsFinite(final))
            {
                final = Matrix4x4.Identity;
                nonFinite++;
            }

            finalMatrices[i] = final;
        }

        if (missing > 0 || nonFinite > 0)
        {
            bool warn;
            lock (_warnLock) warn = _warned.Add(entity);
            if (warn)
                LogWarning($"Entity #{entity.Id}: {missing} palette slots without a live bone and {nonFinite} non-finite bone matrices (using identity).");
        }

        return true;
    }

    /// <summary>An arm or leg that is gone shrinks to a point at its shoulder or hip.</summary>
    private static void HideLost(Entity rig, Limb limb, Matrix4X4<double>[] boneModel, bool[] filled)
    {
        if (LimbSystem.StateOf(rig, limb) != LimbState.Gone) return;
        var bones = SkeletonHierarchy.BoneMap(rig);
        if (!bones.TryGetValue(LimbConditionComponent.RootOf(limb), out var shoulder) || !Filled(shoulder, filled, out uint at)) return;
        var stump = Matrix4X4.CreateScale(1e-4) * boneModel[at];
        foreach (var (name, bone) in bones)
            if (LimbConditionComponent.LimbOf(name) == limb && Filled(bone, filled, out uint index)) boneModel[index] = stump;
    }

    private static bool Filled(Entity bone, bool[] filled, out uint index)
    {
        index = SkeletonHierarchy.IsAlive(bone) && bone.Has<BoneComponent>() ? bone.Get<BoneComponent>().BoneIndex : uint.MaxValue;
        return index < filled.Length && filled[index];
    }

    private static bool NeedsBoneTableRebuild(in SkeletonComponent skeleton)
    {
        var table = skeleton.BoneEntities;
        if (table == null || table.Length != skeleton.BoneCount) return true;

        for (int i = 0; i < table.Length; i++)
        {
            Entity bone = table[i];
            if (bone != Entity.Null && (!bone.IsAlive() || !bone.Has<BoneComponent>() || bone.Get<BoneComponent>().BoneIndex != i))
                return true;
        }

        return false;
    }
}
