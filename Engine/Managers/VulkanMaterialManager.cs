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

    private readonly uint _defaultAlbedoId;
    private readonly uint _defaultNormalId;
    private readonly uint _defaultDitherId;

    /// <summary>
    /// Fallback descriptor set used when an entity does not specify a material asset.
    /// </summary>
    public DescriptorSet DefaultMaterialDescriptorSet { get; private set; }

    public VulkanMaterialManager(VulkanContext vulkanContext, VulkanTextureManager textureManager, DescriptorSetLayout materialLayout)
    {
        _vk = vulkanContext.Vk;
        _device = vulkanContext.Device;
        _textureManager = textureManager;
        _descriptorPool = vulkanContext.DescriptorPool;
        _materialLayout = materialLayout;

        // Load default textures required for fallback/unbound states
        _defaultAlbedoId = _textureManager.GetOrLoad("Assets/Textures/default_white.png");
        _defaultNormalId = _textureManager.GetOrLoad("Assets/Textures/default_normal.jpg");
        _defaultDitherId = _textureManager.GetOrLoad("Assets/Textures/bayer_8x8.jpg");

        // Create the default fallback material asset & expose its descriptor set
        VulkanMaterialAsset defaultMaterial = LoadAsset(new MaterialKey("Assets/Textures/default_white.png", "Assets/Textures/default_normal.jpg"));
        DefaultMaterialDescriptorSet = defaultMaterial.MaterialDescriptorSet;
    }

    protected override unsafe VulkanMaterialAsset LoadAsset(MaterialKey key)
    {
        // 1. Get/Load underlying GPU textures
        uint albedoId = string.IsNullOrEmpty(key.AlbedoPath)
            ? _defaultAlbedoId
            : _textureManager.GetOrLoad(key.AlbedoPath);

        uint normalId = string.IsNullOrEmpty(key.NormalPath)
            ? _defaultNormalId
            : _textureManager.GetOrLoad(key.NormalPath);

        uint ditherId = _defaultDitherId;

        VulkanTextureAsset albedoTex = _textureManager.Get(albedoId)!;
        VulkanTextureAsset normalTex = _textureManager.Get(normalId)!;
        VulkanTextureAsset ditherTex = _textureManager.Get(ditherId)!;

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

        // 3. Write Texture Info safely using contiguous stack memory via stackalloc or fixed buffers
        DescriptorImageInfo* imageInfos = stackalloc DescriptorImageInfo[3];

        imageInfos[0] = new DescriptorImageInfo
        {
            ImageView = albedoTex.ImageView,
            Sampler = albedoTex.Sampler,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        imageInfos[1] = new DescriptorImageInfo
        {
            ImageView = normalTex.ImageView,
            Sampler = normalTex.Sampler,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        imageInfos[2] = new DescriptorImageInfo
        {
            ImageView = ditherTex.ImageView,
            Sampler = ditherTex.Sampler,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[3];

        // Binding 0: Albedo Texture
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = descriptorSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfos[0]
        };

        // Binding 1: Normal Map Texture
        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = descriptorSet,
            DstBinding = 1,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfos[1]
        };

        // Binding 2: Bayer Dither Texture
        writes[2] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = descriptorSet,
            DstBinding = 2,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfos[2]
        };

        _vk.UpdateDescriptorSets(_device, 3, writes, 0, null);

        return new VulkanMaterialAsset(descriptorSet, albedoId, normalId);
    }
}