using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

public sealed class GBufferRenderPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    private Vk _vk => _vulkan.Vk;
    private Device _device => _vulkan.Device;

    public VulkanBuffer InstanceSsbo { get; private set; }
    public VulkanBuffer GlobalBoneSsbo { get; private set; }
    public VulkanBuffer TerrainInstanceSsbo { get; private set; }
    public VulkanBuffer GlobalBiomeSsbo { get; private set; }
    public DescriptorPool SsboDescriptorPool { get; private set; }
    public DescriptorSet SkinningDescriptorSet { get; private set; }

    public GBufferRenderPass() { }

    public unsafe void Initialize(DescriptorSetLayout skinningLayout) // Accept a single combined layout
    {
        // 1. Create SSBO Buffers
        InstanceSsbo = _buffer.CreateBuffer(
            size: 4096 * (ulong)Marshal.SizeOf<InstanceData>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        GlobalBoneSsbo = _buffer.CreateBuffer(
            size: 10000 * (ulong)Marshal.SizeOf<Matrix4x4>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        TerrainInstanceSsbo = _buffer.CreateBuffer(
            size: 4096 * (ulong)Marshal.SizeOf<TerrainInstanceData>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        GlobalBiomeSsbo = _buffer.CreateBuffer(
            size: 100 * (ulong)Marshal.SizeOf<GpuBiomeData>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        // 2. Create Descriptor Pool for SSBOs (1 Set containing 2 Storage Buffers)
        DescriptorPoolSize poolSize = new()
        {
            Type = DescriptorType.StorageBuffer,
            DescriptorCount = 2 // 2 descriptors in total within 1 set
        };

        DescriptorPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit,
            MaxSets = 1, // Only 1 descriptor set needed now
            PoolSizeCount = 1,
            PPoolSizes = &poolSize
        };

        if (_vk.CreateDescriptorPool(_device, &poolInfo, null, out var pool) != Result.Success)
            throw new Exception("[GBufferRenderPass] Failed to create SSBO descriptor pool.");

        SsboDescriptorPool = pool;

        // 3. Allocate 1 Combined Descriptor Set
        DescriptorSetLayout layout = skinningLayout;

        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = SsboDescriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        DescriptorSet allocatedSet;
        if (_vk.AllocateDescriptorSets(_device, &allocInfo, &allocatedSet) != Result.Success)
            throw new Exception("[GBufferRenderPass] Failed to allocate skinning descriptor set.");

        SkinningDescriptorSet = allocatedSet;

        // 4. Update Descriptor Set (Binding 0: Instance SSBO, Binding 1: Global Bone SSBO)
        DescriptorBufferInfo instanceBufferInfo = new()
        {
            Buffer = InstanceSsbo.Handle,
            Offset = 0,
            Range = Vk.WholeSize
        };

        WriteDescriptorSet instanceWrite = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = SkinningDescriptorSet,
            DstBinding = 0, // Binding 0
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &instanceBufferInfo
        };

        DescriptorBufferInfo boneBufferInfo = new()
        {
            Buffer = GlobalBoneSsbo.Handle,
            Offset = 0,
            Range = Vk.WholeSize
        };

        WriteDescriptorSet boneWrite = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = SkinningDescriptorSet,
            DstBinding = 1, // Binding 1
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &boneBufferInfo
        };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[2] { instanceWrite, boneWrite };
        _vk.UpdateDescriptorSets(_device, 2, writes, 0, null);
    }

    public unsafe void Dispose()
    {
        if (SsboDescriptorPool.Handle != 0)
            _vk.DestroyDescriptorPool(_device, SsboDescriptorPool, null);

        InstanceSsbo?.Dispose();
        GlobalBoneSsbo?.Dispose();
        TerrainInstanceSsbo?.Dispose();
        GlobalBiomeSsbo?.Dispose();
    }
}
