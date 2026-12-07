using System.Numerics;

namespace Asswipe.Shared.Components.Bones;

/// <summary>
/// Attached to individual bone entities. A bone's place in the skeleton comes from its <see cref="ParentComponent"/>;
/// this component only says which palette slot it drives.
/// </summary>
public struct BoneComponent : IComponent
{
    /// <summary>Palette slot this bone drives, i.e. the value stored in vertex bone indices (0 .. BoneCount - 1).</summary>
    public uint BoneIndex;

    /// <summary>Inverse bind pose matrix from the model asset (mesh space -> bone space in bind pose).</summary>
    public Matrix4x4 InverseBindMatrix;

    /// <summary>Bone name as authored in the model; IK chains, poses and gaits look bones up by it.</summary>
    public string BoneName;
}
