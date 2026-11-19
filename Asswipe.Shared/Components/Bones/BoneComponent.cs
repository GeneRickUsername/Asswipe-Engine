using System.Numerics;

namespace Asswipe.Shared.Components.Bones;

/// <summary>
/// Attached to individual Bone Entities.
/// </summary>
public struct BoneComponent : IComponent
{
    /// <summary>
    /// Index corresponding to 'inBoneIndices' in the vertex shader (0 to MaxBones - 1).
    /// </summary>
    public uint BoneIndex;

    /// <summary>
    /// Inverse Bind Pose Matrix loaded from model asset (Mesh-to-Bone local space offset).
    /// </summary>
    public Matrix4x4 InverseBindMatrix;

    /// <summary>
    /// Bone Name
    /// </summary>
    public string BoneName;
}
