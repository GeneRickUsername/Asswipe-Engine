using System.Numerics;

using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Bones;

/// <summary>
/// Attached to the Mesh Entity (the root object with RenderMeshComponent).
/// </summary>
public struct SkinnedMeshComponent : IComponent
{
    public uint BoneTexelOffset;
    public Matrix4x4[] FinalBoneMatrices; // Uploaded per frame to Vulkan texture
}
