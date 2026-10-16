using System.Numerics;
using System.Runtime.CompilerServices;
using Asswipe.Client.Graphics.Vulkan;
using Silk.NET.Vulkan;
using Dependency = Asswipe.Engine.DependencyAttribute;

namespace Asswipe.Client.Managers;

public record MaterialKey(string AlbedoPath, string NormalPath);

public class VulkanMaterialManager : ResourceManager<MaterialKey, VulkanMaterialAsset>
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanTextureManager _texture = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    private Vk _vk => _vulkan.Vk;
    private Device _device => _vulkan.Device;
    private DescriptorPool _descriptorPool => _vulkan.DescriptorPool;
    private readonly DescriptorSetLayout _materialLayout;
    private readonly DescriptorSetLayout _boneLayout;

    private readonly uint _defaultAlbedoId;
    private readonly uint _defaultNormalId;
    private readonly uint _defaultDitherId;

    // Buffer objects backing the dummy bone SSBO
    private VulkanBuffer _dummyBoneBuffer;

    /// <summary>
    /// Fallback descriptor set used when an entity does not specify a material asset.
    /// </summary>
    public DescriptorSet DefaultMaterialDescriptorSet { get; private set; }

    /// <summary>
    /// Fallback descriptor set for Set 1 (Bone SSBO) used for unskinned meshes.
    /// </summary>
    public DescriptorSet DefaultBoneDescriptorSet { get; private set; }

    public VulkanMaterialManager(
        DescriptorSetLayout materialLayout,
        DescriptorSetLayout boneLayout)
    {
        _materialLayout = materialLayout;
        _boneLayout = boneLayout;

        // Load default textures required for fallback/unbound states
        _defaultAlbedoId = _texture.GetOrLoad("Assets/Textures/default_white.png");
        _defaultNormalId = _texture.GetOrLoad("Assets/Textures/default_normal.jpg");
        _defaultDitherId = _texture.GetOrLoad("Assets/Textures/bayer_8x8.jpg");

        // Create the default fallback material asset & expose its descriptor set
        VulkanMaterialAsset defaultMaterial = LoadAsset(new MaterialKey("Assets/Textures/default_white.png", "Assets/Textures/default_normal.jpg"));
        DefaultMaterialDescriptorSet = defaultMaterial.MaterialDescriptorSet;

        // Create default dummy bone SSBO and Descriptor Set 1
        InitializeDefaultBoneDescriptorSet(_buffer);
    }

    private unsafe void InitializeDefaultBoneDescriptorSet(VulkanBufferManager vulkanBuffer)
    {
        uint bufferSize = (uint)sizeof(Matrix4x4);

        // 1. Create Host-Coherent SSBO Buffer
        _dummyBoneBuffer = vulkanBuffer.CreateBuffer(
            bufferSize,
            BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        // 2. Write Identity Matrix to the buffer
        // Check if your VulkanBuffer struct exposes a pre-mapped pointer (e.g., MappedPointer)
        void* mappedPtr = _dummyBoneBuffer.MappedPtr;

        if (mappedPtr == null)
        {
            _vk.MapMemory(_device, _dummyBoneBuffer.Memory, 0, bufferSize, 0, &mappedPtr);
            Matrix4x4 identity = Matrix4x4.Identity;
            Unsafe.CopyBlock(mappedPtr, &identity, bufferSize);
            _vk.UnmapMemory(_device, _dummyBoneBuffer.Memory);
        }
        else
        {
            Matrix4x4 identity = Matrix4x4.Identity;
            Unsafe.CopyBlock(mappedPtr, &identity, bufferSize);
        }

        // 3. Allocate Set 1 Descriptor Set
        DescriptorSetLayout layout = _boneLayout;
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        _vk.AllocateDescriptorSets(_device, &allocInfo, out DescriptorSet dummySet);
        DefaultBoneDescriptorSet = dummySet;

        // 4. Bind the buffer to Descriptor Set 1 (Binding 0)
        DescriptorBufferInfo bufferInfo = new()
        {
            Buffer = _dummyBoneBuffer.Handle,
            Offset = 0,
            Range = bufferSize
        };

        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = DefaultBoneDescriptorSet,
            DstBinding = 0,
            DstArrayElement = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &bufferInfo
        };

        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
    }

    protected override unsafe VulkanMaterialAsset LoadAsset(MaterialKey key)
    {
        // 1. Get/Load underlying GPU textures
        uint albedoId = string.IsNullOrEmpty(key.AlbedoPath)
            ? _defaultAlbedoId
            : _texture.GetOrLoad(key.AlbedoPath);

        uint normalId = string.IsNullOrEmpty(key.NormalPath)
            ? _defaultNormalId
            : _texture.GetOrLoad(key.NormalPath);
        uint ditherId = _defaultDitherId;

        VulkanTextureAsset albedoTex = _texture.Get(albedoId)!;
        VulkanTextureAsset normalTex = _texture.Get(normalId)!;
        VulkanTextureAsset ditherTex = _texture.Get(ditherId)!;

        // 2. Allocate Set 0 Descriptor Set
        DescriptorSetLayout layout = _materialLayout;
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        _vk.AllocateDescriptorSets(_device, &allocInfo, out DescriptorSet descriptorSet);

        // 3. Write Texture Info safely using contiguous stack memory via stackalloc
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

        return new VulkanMaterialAsset(_vk, _device, _descriptorPool, descriptorSet, albedoId, normalId);
    }
}
