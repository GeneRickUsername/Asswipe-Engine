using System.Numerics;
using Asswipe.Engine;

using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Bones;

public struct SkeletonComponent : IComponent
{
    public Entity RootBone;
    public Entity[] BoneEntities;      // Flat index array matching bone palette slots (0..N-1)
    public Matrix4x4[] InverseBindPoses; // Static offset matrices from mesh import
    public Matrix4x4[] FinalSkinningPalette; // Uploaded to SSBO each frame
}
