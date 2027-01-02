using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Graphics.Passes;

public sealed class DeferredRenderPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private SurfaceLightingLut _lut = default!;
    [Dependency] private LightClusterGrid _clusters = default!;
    [Dependency] private BounceLightPass _bounce = default!;
    [Dependency] private AtmospherePass _atmosphere = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;
    private Vk _vk => _vulkan.Vk;
    private Device _device => _vulkan.Device;
    private PhysicalDevice _physicalDevice => _vulkan.PhysicalDevice;

    public VulkanRenderTarget GBufferRT0 { get; private set; } = null!;
    public VulkanRenderTarget GBufferRT1 { get; private set; } = null!;
    public VulkanRenderTarget GBufferRT2 { get; private set; } = null!;
    public VulkanDepthTarget DepthTarget { get; private set; } = null!;
    /// <summary>The lit scene in linear HDR (pre-exposed), before PictureEffectsPass takes it to the swapchain.</summary>
    public StorageImage HdrTarget { get; private set; } = null!;
    /// <summary>Monotonically incremented every time G-buffer/depth/HDR targets are recreated (avoids VkImageView handle reuse bugs on resize).</summary>
    public ulong TargetsVersion { get; private set; }
    public const Format HdrFormat = Format.R16G16B16A16Sfloat;

    public DescriptorPool DescriptorPool { get; private set; }
    public DescriptorSet DescriptorSet { get; private set; }
    public Sampler GBufferSampler { get; private set; }

    public DeferredRenderPass() { }

    private unsafe void CreateSampler()
    {
        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Nearest,
            MinFilter = Filter.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MipmapMode = SamplerMipmapMode.Nearest
        };

        if (_vk.CreateSampler(_device, &samplerInfo, null, out var sampler) != Result.Success)
            throw new Exception("Failed to create G-Buffer Sampler!");

        GBufferSampler = sampler;
    }

    public unsafe void Initialize(DescriptorSetLayout layout)
    {
        CreateSampler();
        // Cleanup existing pool if re-initializing
        if (DescriptorPool.Handle != 0)
        {
            _vk.DestroyDescriptorPool(_device, DescriptorPool, null);
            DescriptorPool = default;
            DescriptorSet = default;
        }

        // 6 CombinedImageSamplers (4 G-buffer + 2 planet SPOM maps), 11 StorageBuffers, 2 UniformBuffers
        DescriptorPoolSize* poolSizes = stackalloc DescriptorPoolSize[3];
        poolSizes[0] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 6 };
        poolSizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 11 };
        poolSizes[2] = new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, DescriptorCount = 2 }; // light counts + surface lighting LUT

        DescriptorPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit, // Allow reset/freeing if needed
            MaxSets = 1,
            PoolSizeCount = 3,
            PPoolSizes = poolSizes
        };

        if (_vk.CreateDescriptorPool(_device, &poolInfo, null, out var pool) != Result.Success)
            throw new Exception("Failed to create Deferred Pass Descriptor Pool!");

        DescriptorPool = pool;

        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = DescriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        if (_vk.AllocateDescriptorSets(_device, &allocInfo, out var set) != Result.Success)
            throw new Exception("Failed to allocate Deferred Pass Descriptor Set!");

        DescriptorSet = set;
    }

    public unsafe void ResizeTargets(Extent2D extent, Format depthFormat, Buffer lightBuffer, ulong lightBufferSize, Buffer countsBuffer, ulong countsBufferSize)
    {
        GBufferRT0?.Dispose();
        GBufferRT1?.Dispose();
        GBufferRT2?.Dispose();
        DepthTarget?.Dispose();
        HdrTarget?.Dispose();

        HdrTarget = new StorageImage(_vulkan, extent, HdrFormat);
        DepthTarget = new VulkanDepthTarget(_vk, _device, _physicalDevice, extent, depthFormat);
        GBufferRT0 = new VulkanRenderTarget(_vk, _device, _physicalDevice, extent, Format.R8G8B8A8Unorm);
        GBufferRT1 = new VulkanRenderTarget(_vk, _device, _physicalDevice, extent, Format.R8G8B8A8Unorm);
        GBufferRT2 = new VulkanRenderTarget(_vk, _device, _physicalDevice, extent, Format.R8G8B8A8Unorm);
        TargetsVersion++;

        UpdateDescriptors(lightBuffer, lightBufferSize, countsBuffer, countsBufferSize);
    }

    public unsafe void UpdateDescriptors(Buffer lightBuffer, ulong lightBufferSize, Buffer countsBuffer, ulong countsBufferSize = 0)
    {
        if (DescriptorSet.Handle == 0 || lightBuffer.Handle == 0 || lightBufferSize == 0)
            return;

        // 4 G-Buffer Image Samplers + 2 Planet SPOM Fallback Maps
        DescriptorImageInfo* imageInfos = stackalloc DescriptorImageInfo[6];
        imageInfos[0] = new DescriptorImageInfo { Sampler = GBufferSampler, ImageView = GBufferRT0.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        imageInfos[1] = new DescriptorImageInfo { Sampler = GBufferSampler, ImageView = GBufferRT1.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        imageInfos[2] = new DescriptorImageInfo { Sampler = GBufferSampler, ImageView = GBufferRT2.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        imageInfos[3] = new DescriptorImageInfo { Sampler = GBufferSampler, ImageView = DepthTarget.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        imageInfos[4] = new DescriptorImageInfo { Sampler = _atmosphere.SpomSampler, ImageView = _atmosphere.SpomAlbedoMap.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        imageInfos[5] = new DescriptorImageInfo { Sampler = _atmosphere.SpomSampler, ImageView = _atmosphere.SpomHeightMap.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

        // Buffer Information
        DescriptorBufferInfo probeBufferInfo = new() { Buffer = _bounce.Probes.Handle, Offset = 0, Range = Vk.WholeSize };
        DescriptorBufferInfo lightBufferInfo = new() { Buffer = lightBuffer, Offset = 0, Range = lightBufferSize };
        DescriptorBufferInfo countsBufferInfo = new() { Buffer = countsBuffer, Offset = 0, Range = countsBufferSize > 0 ? countsBufferSize : (ulong)sizeof(LightCounts) };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[19];

        // Bindings 0-3: G-Buffer & Depth
        for (uint i = 0; i < 4; i++)
        {
            writes[i] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSet,
                DstBinding = i,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imageInfos[i]
            };
        }

        // Binding 4: the light probes
        writes[4] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = DescriptorSet,
            DstBinding = 4,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &probeBufferInfo
        };

        // Binding 5: Light Storage Buffer
        writes[5] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = DescriptorSet,
            DstBinding = 5,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &lightBufferInfo
        };

        // Binding 6: Uniform Counts Buffer
        writes[6] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = DescriptorSet,
            DstBinding = 6,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &countsBufferInfo
        };

        // Binding 7: material-ID lighting LUT (SurfaceLightingLut)
        DescriptorBufferInfo lutInfo = new() { Buffer = _lut.Buffer.Handle, Offset = 0, Range = SurfaceLightingLut.Size };
        writes[7] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = DescriptorSet,
            DstBinding = 7,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &lutInfo
        };

        // Binding 8: light clusters (every frame region; the push constants say which one), 9 / 10: which chunks of light probes there are, and the spaces they are in
        DescriptorBufferInfo* extra = stackalloc DescriptorBufferInfo[3];
        extra[0] = new DescriptorBufferInfo { Buffer = _clusters.Buffer.Handle, Offset = 0, Range = Vk.WholeSize };
        extra[1] = new DescriptorBufferInfo { Buffer = _bounce.Entries.Handle, Offset = 0, Range = Vk.WholeSize };
        extra[2] = new DescriptorBufferInfo { Buffer = _bounce.Places.Handle, Offset = 0, Range = Vk.WholeSize };
        for (int b = 0; b < 3; b++)
        {
            writes[8 + b] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSet,
                DstBinding = (uint)(8 + b),
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &extra[b]
            };
        }

        // Bindings 11-13: the sky (parameters, transmittance, sky view)
        DescriptorBufferInfo* sky = stackalloc DescriptorBufferInfo[3];
        sky[0] = new DescriptorBufferInfo { Buffer = _atmosphere.Params.Handle, Offset = 0, Range = Vk.WholeSize };
        sky[1] = new DescriptorBufferInfo { Buffer = _atmosphere.Transmittance.Handle, Offset = 0, Range = Vk.WholeSize };
        sky[2] = new DescriptorBufferInfo { Buffer = _atmosphere.Sky.Handle, Offset = 0, Range = Vk.WholeSize };
        for (int b = 0; b < 3; b++)
        {
            writes[11 + b] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSet,
                DstBinding = (uint)(11 + b),
                DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer,
                PBufferInfo = &sky[b]
            };
        }

        // Binding 14: how far each chunk is shown yet
        DescriptorBufferInfo placedInfo = new() { Buffer = _bounce.Trust.Handle, Offset = 0, Range = Vk.WholeSize };
        writes[14] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = DescriptorSet,
            DstBinding = 14,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &placedInfo
        };

        // Binding 15: what a ray has hit
        DescriptorBufferInfo hitsInfo = new() { Buffer = _ray.Hits.Buffer.Handle, Offset = 0, Range = Vk.WholeSize };
        writes[15] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = DescriptorSet,
            DstBinding = 15,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &hitsInfo
        };

        // Binding 16: wormholes near the camera, and the lamps behind them
        DescriptorBufferInfo mouthsInfo = new() { Buffer = _bounce.Mouths.Handle, Offset = 0, Range = Vk.WholeSize };
        writes[16] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = DescriptorSet,
            DstBinding = 16,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &mouthsInfo
        };

        // Bindings 17-18: planet SPOM equirectangular albedo+roughness & height+water+slope maps
        for (uint i = 0; i < 2; i++)
        {
            writes[17 + i] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSet,
                DstBinding = 17 + i,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = &imageInfos[4 + i]
            };
        }

        _vk.UpdateDescriptorSets(_device, 19, writes, 0, null);
        _bounce.Watch(DepthTarget.ImageView, GBufferRT1.ImageView, GBufferSampler);
    }

    public unsafe void Dispose()
    {
        if (GBufferSampler.Handle != 0) _vk.DestroySampler(_device, GBufferSampler, null);
        if (DescriptorPool.Handle != 0) _vk.DestroyDescriptorPool(_device, DescriptorPool, null);
        HdrTarget?.Dispose();

        GBufferRT0?.Dispose();
        GBufferRT1?.Dispose();
        GBufferRT2?.Dispose();
        DepthTarget?.Dispose();
    }
}
