using System.Numerics;

namespace Asswipe.Client.Graphics;

public struct SkinnedVertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vector2 UV;

    // Bone influences (Max 4 bones per vertex)
    public Vector4 BoneIndices; // Or Rgba32 / Int4 (e.g. x: 0, y: 3, z: 5, w: 0)
    public Vector4 BoneWeights; // Sum should equal 1.0 (e.g. x: 0.7, y: 0.3, z: 0, w: 0)
}
