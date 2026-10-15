using System.Numerics;

namespace Asswipe.Engine.Components.Bones;

/// <summary>
/// Attached to the Mesh Entity (the root object with RenderMeshComponent).
/// </summary>
public struct SkinnedMeshComponent : IComponent
{
    public uint BoneTexelOffset;
    public Matrix4x4[] FinalBoneMatrices; // Uploaded per frame to Vulkan texture
}