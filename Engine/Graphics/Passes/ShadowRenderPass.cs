using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics.Passes;

public class ShadowRenderPass : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly DescriptorPool _descriptorPool;

    public DescriptorSet ShadowDescriptorSet { get; private set; }
    public VulkanShadowTarget SpotShadowTarget { get; private set; } = null!;

    // Point Shadow Dummy Resources
    private Image _fallbackCubeImage;
    private DeviceMemory _fallbackCubeMemory;
    private ImageView _fallbackCubeImageView;

    public ShadowRenderPass(Vk vk, Device device, PhysicalDevice physicalDevice, DescriptorPool pool)
    {
        _vk = vk;
        _device = device;
        _physicalDevice = physicalDevice;
        _descriptorPool = pool;

        SpotShadowTarget = new VulkanShadowTarget(_vk, _device, _physicalDevice);

        CreateFallbackCubeMap();
    }

    private unsafe void CreateFallbackCubeMap()
    {
        // 1. Create a 1x1 depth image compatible with Cubemaps (6 array layers)
        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.D32Sfloat,
            Extent = new Extent3D { Width = 1, Height = 1, Depth = 1 },
            MipLevels = 1,
            ArrayLayers = 6,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.DepthStencilAttachmentBit,
            Flags = ImageCreateFlags.CreateCubeCompatibleBit
        };

        if (_vk.CreateImage(_device, &imageInfo, null, out _fallbackCubeImage) != Result.Success)
            throw new Exception("[ShadowRenderPass] Failed to create fallback cube image.");

        // 2. Allocate & Bind Memory
        _vk.GetImageMemoryRequirements(_device, _fallbackCubeImage, out var memReqs);
        uint memoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = memoryTypeIndex
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out _fallbackCubeMemory) != Result.Success)
            throw new Exception("[ShadowRenderPass] Failed to allocate fallback cube memory.");

        _vk.BindImageMemory(_device, _fallbackCubeImage, _fallbackCubeMemory, 0);

        // 3. Create Cubemap Image View (TypeCube)
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _fallbackCubeImage,
            ViewType = ImageViewType.TypeCube, // Satisfies samplerCube SPIR-V type requirement
            Format = Format.D32Sfloat,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = ImageAspectFlags.DepthBit,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = 0,
                LayerCount = 6
            }
        };

        if (_vk.CreateImageView(_device, &viewInfo, null, out _fallbackCubeImageView) != Result.Success)
            throw new Exception("[ShadowRenderPass] Failed to create fallback cube image view.");
    }

    public unsafe void TransitionFallbackCubeMap(CommandBuffer cmd)
    {
        VulkanBarrierHelper.TransitionImageLayout(
            _vk,
            cmd,
            _fallbackCubeImage,
            ImageLayout.Undefined,
            ImageLayout.ShaderReadOnlyOptimal,
            ImageAspectFlags.DepthBit,
            layerCount: 6
        );
    }

    public unsafe void InitializeDescriptors(DescriptorSetLayout shadowSet1Layout)
    {
        DescriptorSetLayout layout = shadowSet1Layout;
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        if (_vk.AllocateDescriptorSets(_device, &allocInfo, out var descriptorSet) != Result.Success)
        {
            throw new Exception("[ShadowRenderPass] Failed to allocate shadow map descriptor set.");
        }

        ShadowDescriptorSet = descriptorSet;
        UpdateDescriptorSet();
    }

    public unsafe void UpdateDescriptorSet()
    {
        if (ShadowDescriptorSet.Handle == 0) return;

        // Binding 0: 2D Spot / Directional Shadow Map
        DescriptorImageInfo spotShadowInfo = new()
        {
            Sampler = SpotShadowTarget.ShadowSampler,
            ImageView = SpotShadowTarget.ImageView,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        // Binding 1: Cubemap Point Shadow Map (using valid TypeCube ImageView)
        DescriptorImageInfo pointShadowInfo = new()
        {
            Sampler = SpotShadowTarget.ShadowSampler,
            ImageView = _fallbackCubeImageView,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[2];

        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = ShadowDescriptorSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &spotShadowInfo
        };

        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = ShadowDescriptorSet,
            DstBinding = 1,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &pointShadowInfo
        };

        _vk.UpdateDescriptorSets(_device, 2, writes, 0, null);
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out var memProperties);
        for (int i = 0; i < memProperties.MemoryTypeCount; i++)
        {
            if ((typeFilter & (1 << i)) != 0 && (memProperties.MemoryTypes[i].PropertyFlags & properties) == properties)
            {
                return (uint)i;
            }
        }
        throw new Exception("[ShadowRenderPass] Failed to find suitable memory type!");
    }

    public unsafe void Dispose()
    {
        SpotShadowTarget?.Dispose();

        if (_fallbackCubeImageView.Handle != 0) _vk.DestroyImageView(_device, _fallbackCubeImageView, null);
        if (_fallbackCubeImage.Handle != 0) _vk.DestroyImage(_device, _fallbackCubeImage, null);
        if (_fallbackCubeMemory.Handle != 0) _vk.FreeMemory(_device, _fallbackCubeMemory, null);
    }
}