using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Managers;

public record MaterialKey(string AlbedoPath, string NormalPath);

public class VulkanMaterialManager : ResourceManager<MaterialKey, VulkanMaterialAsset>
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly VulkanTextureManager _textureManager;
    private readonly DescriptorPool _descriptorPool;
    private readonly DescriptorSetLayout _materialLayout;
    private readonly uint _defaultTextureId;

    public VulkanMaterialManager(VulkanContext vulkanContext, VulkanTextureManager textureManager, DescriptorSetLayout materialLayout)
    {
        _vk = vulkanContext.Vk; _device = vulkanContext.Device;
        _textureManager = textureManager;
        _descriptorPool = vulkanContext.DescriptorPool;
        _materialLayout = materialLayout;
        _defaultTextureId = _textureManager.GetOrLoad("Assets/Textures/default_white.png");
    }

    protected override unsafe VulkanMaterialAsset LoadAsset(MaterialKey key)
    {
        // 1. Get/Load underlying GPU textures
        uint albedoId = string.IsNullOrEmpty(key.AlbedoPath)
            ? _defaultTextureId
            : _textureManager.GetOrLoad(key.AlbedoPath);

        uint normalId = string.IsNullOrEmpty(key.NormalPath)
            ? _defaultTextureId
            : _textureManager.GetOrLoad(key.NormalPath);

        VulkanTextureAsset albedoTex = _textureManager.Get(albedoId)!;
        VulkanTextureAsset normalTex = _textureManager.Get(normalId)!;

        // 2. Allocate Set 1 Descriptor Set
        DescriptorSetLayout layout = _materialLayout;
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        _vk.AllocateDescriptorSets(_device, &allocInfo, out DescriptorSet descriptorSet);

        // 3. Write Texture Info to Descriptor Set
        DescriptorImageInfo albedoInfo = new() { ImageView = albedoTex.ImageView, Sampler = albedoTex.Sampler, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        DescriptorImageInfo normalInfo = new() { ImageView = normalTex.ImageView, Sampler = normalTex.Sampler, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

        WriteDescriptorSet[] writes = new WriteDescriptorSet[2];

        // Binding 0: Albedo Texture
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = descriptorSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &albedoInfo
        };

        // Binding 1: Normal Map Texture
        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = descriptorSet,
            DstBinding = 1,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &normalInfo
        };

        fixed (WriteDescriptorSet* pWrites = writes)
        {
            _vk.UpdateDescriptorSets(_device, 2, pWrites, 0, null);
        }

        return new VulkanMaterialAsset(descriptorSet, albedoId, normalId);
    }
}