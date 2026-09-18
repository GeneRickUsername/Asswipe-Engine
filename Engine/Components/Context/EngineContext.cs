using Asswipe.Engine.Managers;
using Asswipe.Engine.YAML;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Components.Context;

public struct EngineContext
{
    public EngineApp Engine;
    public Vk Vk;
    public PrototypeManager PrototypeManager;
    public ComponentRegistry ComponentRegistry;
    public VulkanMeshManager MeshManager;
    public VulkanMaterialManager MaterialManager;
    public VulkanTextureManager TextureManager;
    public DescriptorSetLayout MaterialSetLayout;
    public uint DefaultMaterialId;
};