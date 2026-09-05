using Asswipe.Engine.Managers;
using Asswipe.Engine.YAML;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Components.Context;

public class EngineContext
{
    public Vk Vk { get; init; } = null!;
    public PrototypeManager PrototypeManager { get; init; } = null!;
    public ComponentRegistry ComponentRegistry { get; init; } = null!;
    public VulkanMeshManager MeshManager { get; init; } = null!;
    public VulkanMaterialManager MaterialManager { get; init; } = null!;
    public VulkanTextureManager TextureManager { get; init; } = null!;
    public DescriptorSetLayout MaterialSetLayout { get; set; }
    public uint DefaultMaterialId { get; set; }
};