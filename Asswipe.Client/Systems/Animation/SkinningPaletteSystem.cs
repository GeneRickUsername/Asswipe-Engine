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
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;

    /// <summary>After FABRIKSolverSystem (Order 0) so solved IK poses land in the same frame's palette.</summary>
    public override int Order => 100;

    private readonly QueryDescription _query = new QueryDescription()
        .WithAll<SkeletonComponent, SkinnedMeshComponent>();

    private readonly Stack<(Entity Entity, Matrix4X4<double> ParentModel, int Depth)> _stack = new();
    private Matrix4X4<double>[] _boneModel = new Matrix4X4<double>[64];
    private bool[] _filled = new bool[64];
    private readonly HashSet<Entity> _warned = new();

    private static readonly Limb[] Limbs = Enum.GetValues<Limb>();

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _query, (Entity entity, ref SkeletonComponent skeleton, ref SkinnedMeshComponent skinned) =>
        {
            skinned.PaletteValid = BuildPalette(entity, ref skeleton, ref skinned);
        });
    }

    private bool BuildPalette(Entity entity, ref SkeletonComponent skeleton, ref SkinnedMeshComponent skinned)
    {
        int count = skeleton.BoneCount;
        if (count == 0 || !SkeletonHierarchy.IsAlive(skeleton.RootBone))
            return false;

        if (skinned.FinalBoneMatrices == null || skinned.FinalBoneMatrices.Length != count)
            skinned.FinalBoneMatrices = new Matrix4x4[count];

        if (NeedsBoneTableRebuild(in skeleton))
            SkeletonHierarchy.RebuildBoneTable(ref skeleton, out _);

        EnsureCapacity(count);
        Array.Clear(_filled, 0, count);

        // Walk the hierarchy: model(bone) = local(bone) * model(parent), starting below the mesh entity.
        _stack.Clear();
        _stack.Push((skeleton.RootBone, Matrix4X4<double>.Identity, 0));

        while (_stack.Count > 0)
        {
            var (node, parentModel, depth) = _stack.Pop();
            if (!SkeletonHierarchy.IsAlive(node) || depth > SkeletonHierarchy.MaxDepth)
                continue;

            Matrix4X4<double> model = node.Has<TransformComponent>()
                ? FastMatrix.Multiply(node.Get<TransformComponent>().LocalMatrix, parentModel)
                : parentModel;

            if (node.Has<BoneComponent>())
            {
                uint index = node.Get<BoneComponent>().BoneIndex;
                if (index < (uint)count && !_filled[index])
                {
                    _boneModel[index] = model;
                    _filled[index] = true;
                }
            }

            if (!node.Has<ChildrenComponent>()) continue;
            var children = node.Get<ChildrenComponent>().Entities;
            if (children == null) continue;

            for (int i = children.Count - 1; i >= 0; i--)
                _stack.Push((children[i], model, depth + 1));
        }

        int missing = 0, nonFinite = 0;
        Matrix4x4 globalInverse = SkeletonHierarchy.IsFinite(skeleton.GlobalInverseTransform) && !skeleton.GlobalInverseTransform.Equals(default)
            ? skeleton.GlobalInverseTransform
            : Matrix4x4.Identity;

        foreach (var limb in Limbs) HideLost(entity, limb);
        for (int i = 0; i < count; i++)
        {
            if (!_filled[i])
            {
                skinned.FinalBoneMatrices[i] = Matrix4x4.Identity;
                missing++;
                continue;
            }

            Matrix4x4 final = skeleton.InverseBindPoses[i] * _boneModel[i].ToFloat() * globalInverse;
            if (!SkeletonHierarchy.IsFinite(final))
            {
                final = Matrix4x4.Identity;
                nonFinite++;
            }

            skinned.FinalBoneMatrices[i] = final;
        }

        if ((missing > 0 || nonFinite > 0) && _warned.Add(entity))
            LogWarning($"Entity #{entity.Id}: {missing} palette slots without a live bone and {nonFinite} non-finite bone matrices (using identity).");

        return true;
    }

    /// <summary>An arm or leg that is gone shrinks to a point at its shoulder or hip.</summary>
    private void HideLost(Entity rig, Limb limb)
    {
        if (LimbSystem.StateOf(rig, limb) != LimbState.Gone) return;
        var bones = SkeletonHierarchy.BoneMap(rig);
        if (!bones.TryGetValue(LimbConditionComponent.RootOf(limb), out var shoulder) || !Filled(shoulder, out uint at)) return;
        var stump = Matrix4X4.CreateScale(1e-4) * _boneModel[at];
        foreach (var (name, bone) in bones)
            if (LimbConditionComponent.LimbOf(name) == limb && Filled(bone, out uint index)) _boneModel[index] = stump;
    }

    private bool Filled(Entity bone, out uint index)
    {
        index = SkeletonHierarchy.IsAlive(bone) && bone.Has<BoneComponent>() ? bone.Get<BoneComponent>().BoneIndex : uint.MaxValue;
        return index < _filled.Length && _filled[index];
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

    private void EnsureCapacity(int count)
    {
        if (_boneModel.Length >= count) return;
        int size = Math.Max(count, _boneModel.Length * 2);
        _boneModel = new Matrix4X4<double>[size];
        _filled = new bool[size];
    }
}
