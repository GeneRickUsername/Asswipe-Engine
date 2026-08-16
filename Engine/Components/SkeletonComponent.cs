using System.Numerics;

namespace Asswipe.Engine.Components;

public class BoneInfo
{
    public int Id;
    public Matrix4x4 OffsetMatrix; // Inverse Bind Pose Matrix
}

public struct SkeletonComponent : IComponent
{
    public uint SkeletonMeshId;
    // World space transforms for each bone sent to GPU (usually up to 64 or 128 bones)
    public Matrix4x4[] BoneTransforms;
}
