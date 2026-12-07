using System.Numerics;

namespace Asswipe.Shared.Components.Bones;

/// <summary>
/// Attached to the mesh entity (the one with RenderMeshComponent) next to <see cref="SkeletonComponent"/>.
/// SkinningPaletteSystem fills <see cref="FinalBoneMatrices"/> every frame after animation and IK; the renderer
/// copies it into the per-frame bone SSBO and records where it went in <see cref="BoneMatrixOffset"/>.
/// </summary>
public struct SkinnedMeshComponent : IComponent
{
    /// <summary>
    /// First slot of this mesh's palette in the global bone SSBO for the frame being recorded. Slot 0 of every frame
    /// region is a reserved identity matrix, so 0 means "not skinned this frame" (the mesh draws in bind pose).
    /// </summary>
    public uint BoneMatrixOffset;

    /// <summary>Mesh-space skinning matrices, one per palette slot (System.Numerics row-vector convention).</summary>
    public Matrix4x4[] FinalBoneMatrices;

    /// <summary>True when <see cref="FinalBoneMatrices"/> was fully rebuilt this frame and contains only finite values.</summary>
    public bool PaletteValid;
}
