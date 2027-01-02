using System.Numerics;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Data.Ocean;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Ocean;

/// <summary>All that a drawn sea keeps: its waves, how deep it is, and the set they are bound in.</summary>
public sealed unsafe class SeaSurface : IDisposable
{
    private readonly VulkanContext _vulkan;
    private readonly DescriptorSet _set;
    private readonly LayeredImage _depth, _flow;
    private bool _bindable;

    public OceanWaves Waves { get; }
    public DescriptorSet Set => _set;

    /// <param name="views">Where the <see cref="GpuSea"/>s are.</param>
    public SeaSurface(VulkanContext vulkan, VulkanBufferManager buffers, WaveSpectrum spectrum, Half[] depths, CurrentMap? currents, VulkanBuffer views, LocalFluidPass fluid, DescriptorSetLayout layout, Sampler repeats)
    {
        _vulkan = vulkan;
        Waves = new OceanWaves(vulkan, buffers, spectrum);
        _depth = SeaDepth.Upload(vulkan, buffers, depths);
        _flow = SeaFlow.Upload(vulkan, buffers, currents);
        DescriptorSetAllocateInfo alloc = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = vulkan.DescriptorPool, DescriptorSetCount = 1, PSetLayouts = &layout };
        if (vulkan.Vk.AllocateDescriptorSets(vulkan.Device, &alloc, out _set) != Result.Success) throw new Exception("[SeaSurface] Failed to allocate the descriptor set.");
        DescriptorBufferInfo buffer = new() { Buffer = views.Handle, Range = Vk.WholeSize };
        DescriptorBufferInfo fluidUbo = new() { Buffer = fluid.ParamsUbo.Handle, Offset = 0, Range = fluid.ParamsUbo.Size };
        var pictures = stackalloc DescriptorImageInfo[6];
        pictures[0] = new DescriptorImageInfo(repeats, Waves.Shift.View, ImageLayout.ShaderReadOnlyOptimal);
        pictures[1] = new DescriptorImageInfo(repeats, Waves.Slope.View, ImageLayout.ShaderReadOnlyOptimal);
        pictures[2] = new DescriptorImageInfo(repeats, _depth.View, ImageLayout.ShaderReadOnlyOptimal);
        pictures[3] = new DescriptorImageInfo(repeats, _flow.View, ImageLayout.ShaderReadOnlyOptimal);
        pictures[4] = new DescriptorImageInfo(fluid.SeaTexture.Sampler, fluid.SeaTexture.ImageView, ImageLayout.ShaderReadOnlyOptimal);
        pictures[5] = new DescriptorImageInfo(fluid.WindTexture.Sampler, fluid.WindTexture.ImageView, ImageLayout.ShaderReadOnlyOptimal);
        var writes = stackalloc WriteDescriptorSet[8];
        writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffer };
        for (uint i = 0; i < 6; i++)
            writes[i + 1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = i + 1, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &pictures[i] };
        writes[7] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.UniformBuffer, PBufferInfo = &fluidUbo };
        vulkan.Vk.UpdateDescriptorSets(vulkan.Device, 8, writes, 0, null);
    }

    /// <param name="near">Somebody is near enough to see waves.</param>
    public void Record(CommandBuffer cmd, double time, bool near)
    {
        if (near) Waves.Record(cmd, time);
        else if (!_bindable) Waves.Rest(cmd);
        _bindable = true;
    }

    public void Dispose()
    {
        var set = _set;
        _vulkan.Vk.FreeDescriptorSets(_vulkan.Device, _vulkan.DescriptorPool, 1, &set);
        Waves.Dispose();
        _depth.Dispose();
        _flow.Dispose();
    }

    /// <summary>Smooth between points and levels, and over again past the edge.</summary>
    public static Sampler Repeating(VulkanContext vulkan)
    {
        SamplerCreateInfo info = new()
        {
            SType = StructureType.SamplerCreateInfo, MagFilter = Filter.Linear, MinFilter = Filter.Linear, MipmapMode = SamplerMipmapMode.Linear, MaxLod = Vk.LodClampNone,
            AddressModeU = SamplerAddressMode.Repeat, AddressModeV = SamplerAddressMode.Repeat, AddressModeW = SamplerAddressMode.Repeat, AnisotropyEnable = true, MaxAnisotropy = 4f
        };
        if (vulkan.Vk.CreateSampler(vulkan.Device, &info, null, out var sampler) != Result.Success) throw new Exception("[SeaSurface] Failed to create the sampler.");
        return sampler;
    }
}
