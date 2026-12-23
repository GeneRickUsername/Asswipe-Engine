using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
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
    private Vk _vk => _vulkan.Vk;
    private Device _device => _vulkan.Device;
    private PhysicalDevice _physicalDevice => _vulkan.PhysicalDevice;

    public VulkanRenderTarget GBufferRT0 { get; private set; } = null!;
    public VulkanRenderTarget GBufferRT1 { get; private set; } = null!;
    public VulkanRenderTarget GBufferRT2 { get; private set; } = null!;
    public VulkanDepthTarget DepthTarget { get; private set; } = null!;
    /// <summary>The lit scene in linear HDR (pre-exposed), before the tonemapper writes it to the swapchain.</summary>
    public VulkanRenderTarget HdrTarget { get; private set; } = null!;
    public const Format HdrFormat = Format.R16G16B16A16Sfloat;

    /// <summary>Set 0 of the tonemap pass (Assets/Prototypes/DescriptorSets/hdrInput.yml): the HDR target.</summary>
    public DescriptorSetLayout TonemapSetLayout { get; private set; }
    public DescriptorSet TonemapSet { get; private set; }
    private DescriptorPool _tonemapPool;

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
        CreateTonemapSet();
        // Cleanup existing pool if re-initializing
        if (DescriptorPool.Handle != 0)
        {
            _vk.DestroyDescriptorPool(_device, DescriptorPool, null);
            DescriptorPool = default;
            DescriptorSet = default;
        }

        // 4 CombinedImageSamplers, 9 StorageBuffers (light probes, their table, places and trust, lights, clusters, sky), 2 UniformBuffers
        DescriptorPoolSize* poolSizes = stackalloc DescriptorPoolSize[3];
        poolSizes[0] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 4 };
        poolSizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 9 };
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

    private unsafe void CreateTonemapSet()
    {
        TonemapSetLayout = FoxPipelineFactory.CreateDescriptorSetLayout(_vk, _device,
            FoxPipelineFactory.Binding(0, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit));
        DescriptorPoolSize size = new() { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 1 };
        DescriptorPoolCreateInfo poolInfo = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 1, PPoolSizes = &size };
        if (_vk.CreateDescriptorPool(_device, &poolInfo, null, out _tonemapPool) != Result.Success)
            throw new Exception("Failed to create the tonemap descriptor pool!");
        DescriptorSetLayout setLayout = TonemapSetLayout;
        DescriptorSetAllocateInfo alloc = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _tonemapPool, DescriptorSetCount = 1, PSetLayouts = &setLayout };
        if (_vk.AllocateDescriptorSets(_device, &alloc, out var set) != Result.Success)
            throw new Exception("Failed to allocate the tonemap descriptor set!");
        TonemapSet = set;
    }

    public unsafe void ResizeTargets(Extent2D extent, Format depthFormat, Buffer lightBuffer, ulong lightBufferSize, Buffer countsBuffer, ulong countsBufferSize)
    {
        GBufferRT0?.Dispose();
        GBufferRT1?.Dispose();
        GBufferRT2?.Dispose();
        DepthTarget?.Dispose();
        HdrTarget?.Dispose();

        HdrTarget = new VulkanRenderTarget(_vk, _device, _physicalDevice, extent, HdrFormat);
        DescriptorImageInfo hdrInfo = new() { Sampler = GBufferSampler, ImageView = HdrTarget.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        WriteDescriptorSet hdrWrite = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = TonemapSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &hdrInfo
        };
        _vk.UpdateDescriptorSets(_device, 1, &hdrWrite, 0, null);

        DepthTarget = new VulkanDepthTarget(_vk, _device, _physicalDevice, extent, depthFormat);
        GBufferRT0 = new VulkanRenderTarget(_vk, _device, _physicalDevice, extent, Format.R8G8B8A8Unorm);
        GBufferRT1 = new VulkanRenderTarget(_vk, _device, _physicalDevice, extent, Format.R8G8B8A8Unorm);
        GBufferRT2 = new VulkanRenderTarget(_vk, _device, _physicalDevice, extent, Format.R8G8B8A8Unorm);

        UpdateDescriptors(lightBuffer, lightBufferSize, countsBuffer, countsBufferSize);
    }

    public unsafe void UpdateDescriptors(Buffer lightBuffer, ulong lightBufferSize, Buffer countsBuffer, ulong countsBufferSize = 0)
    {
        if (DescriptorSet.Handle == 0 || lightBuffer.Handle == 0 || lightBufferSize == 0)
            return;

        // 4 G-Buffer Image Samplers
        DescriptorImageInfo* imageInfos = stackalloc DescriptorImageInfo[4];
        imageInfos[0] = new DescriptorImageInfo { Sampler = GBufferSampler, ImageView = GBufferRT0.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        imageInfos[1] = new DescriptorImageInfo { Sampler = GBufferSampler, ImageView = GBufferRT1.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        imageInfos[2] = new DescriptorImageInfo { Sampler = GBufferSampler, ImageView = GBufferRT2.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        imageInfos[3] = new DescriptorImageInfo { Sampler = GBufferSampler, ImageView = DepthTarget.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

        // Buffer Information
        DescriptorBufferInfo probeBufferInfo = new() { Buffer = _bounce.Probes.Handle, Offset = 0, Range = Vk.WholeSize };
        DescriptorBufferInfo lightBufferInfo = new() { Buffer = lightBuffer, Offset = 0, Range = lightBufferSize };
        DescriptorBufferInfo countsBufferInfo = new() { Buffer = countsBuffer, Offset = 0, Range = countsBufferSize > 0 ? countsBufferSize : (ulong)sizeof(LightCounts) };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[15];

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

        _vk.UpdateDescriptorSets(_device, 15, writes, 0, null);
        _bounce.Watch(DepthTarget.ImageView, GBufferRT1.ImageView, GBufferSampler);
    }

    public unsafe void Dispose()
    {
        if (GBufferSampler.Handle != 0) _vk.DestroySampler(_device, GBufferSampler, null);
        if (DescriptorPool.Handle != 0) _vk.DestroyDescriptorPool(_device, DescriptorPool, null);
        if (_tonemapPool.Handle != 0) _vk.DestroyDescriptorPool(_device, _tonemapPool, null);
        if (TonemapSetLayout.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, TonemapSetLayout, null);
        HdrTarget?.Dispose();

        GBufferRT0?.Dispose();
        GBufferRT1?.Dispose();
        GBufferRT2?.Dispose();
        DepthTarget?.Dispose();
    }
}
