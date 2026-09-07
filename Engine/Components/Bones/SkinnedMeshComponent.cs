using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

/// <summary>
/// Attached to the Mesh Entity (the root object with RenderMeshComponent).
/// </summary>
public struct SkinnedMeshComponent
{
    /// <summary>
    /// References to bone entities forming the skeleton palette.
    /// Array ordering MUST match BoneIndex in the shader.
    /// </summary>
    public Entity[] BoneEntities;

    /// <summary>
    /// Vulkan SSBO containing mat4 bones[] for Descriptor Set 1.
    /// </summary>
    public Buffer BoneBuffer;
    public DeviceMemory BoneBufferMemory;
    public DescriptorSet SkinningDescriptorSet; // Descriptor Set 1
}