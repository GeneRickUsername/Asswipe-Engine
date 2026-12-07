using System.Numerics;
using Arch.Core;

namespace Asswipe.Shared.Components.Bones;

/// <summary>
/// Attached to the skinned mesh entity. The skeleton itself lives in the entity hierarchy: <see cref="RootBone"/> is a
/// child of the mesh entity (via <see cref="ParentComponent"/> / <see cref="ChildrenComponent"/>) and every bone hangs
/// below it the same way, mirroring the imported node tree. Everything else here is derived from that hierarchy by
/// <see cref="Asswipe.Shared.Engine.SkeletonHierarchy"/> and can be rebuilt from it at any time.
/// </summary>
public struct SkeletonComponent : IComponent
{
    /// <summary>Top node of the imported hierarchy (the model's scene root), a direct child of the mesh entity.</summary>
    public Entity RootBone;

    /// <summary>
    /// Palette slot -> bone entity, i.e. the slot that vertex bone indices address. A cache rebuilt by walking the
    /// hierarchy below <see cref="RootBone"/> and reading each bone's <see cref="BoneComponent.BoneIndex"/>; slots with
    /// no bone are <see cref="Entity.Null"/>.
    /// </summary>
    public Entity[] BoneEntities;

    /// <summary>Palette slot -> inverse bind matrix (mesh space -> bone space), copied from the bone at import.</summary>
    public Matrix4x4[] InverseBindPoses;

    /// <summary>
    /// Inverse of <see cref="RootBone"/>'s imported local transform (Assimp's "global inverse"). Skinning matrices are
    /// <c>inverseBind * boneModel * GlobalInverseTransform</c>, so a model whose root node carries a unit/axis
    /// conversion still renders in the mesh entity's own space.
    /// </summary>
    public Matrix4x4 GlobalInverseTransform;

    /// <summary>Number of palette slots (= bones the mesh's vertices can reference).</summary>
    public readonly int BoneCount => InverseBindPoses?.Length ?? 0;
}
