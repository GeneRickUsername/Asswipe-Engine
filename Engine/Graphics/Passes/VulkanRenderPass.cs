using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Asswipe.Engine.Prototypes;
using Asswipe.Engine.YAML;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Graphics.Passes;

public sealed partial class VulkanRenderPass : EngineClass, IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly VulkanBufferManager _bufferManager;

    [Dependency] private PrototypeManager _proto = default!;

    // Dynamic Render Targets & Depth
    public List<VulkanRenderTarget> ColorTargets { get; private set; } = new();
    public VulkanDepthTarget? DepthTarget { get; private set; }
    public Sampler TargetSampler { get; private set; }

    // Unified Global Buffers
    public VulkanBuffer InstanceSsbo { get; private set; } = null!;
    public VulkanBuffer GlobalBoneSsbo { get; private set; } = null!;

    // Descriptor Management (Exactly one descriptor set per prototype ID)
    private DescriptorPool _descriptorPool;
    private readonly Dictionary<ProtoId<DescriptorSetPrototype>, DescriptorSet> _descriptorSets = new();
    private readonly Dictionary<ProtoId<DescriptorSetPrototype>, Dictionary<int, object>> _objects = new();

    public unsafe VulkanRenderPass(
        Vk vk,
        Device device,
        PhysicalDevice physicalDevice,
        VulkanBufferManager bufferManager)
    {
        _vk = vk;
        _device = device;
        _physicalDevice = physicalDevice;
        _bufferManager = bufferManager;

        CreateSampler();
        CreateDefaultBuffers();
    }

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
            throw new Exception("[VulkanRenderPass] Failed to create target sampler!");

        TargetSampler = sampler;
    }

    private void CreateDefaultBuffers()
    {
        InstanceSsbo = _bufferManager.CreateBuffer(
            size: 4096 * (ulong)Marshal.SizeOf<InstanceData>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        GlobalBoneSsbo = _bufferManager.CreateBuffer(
            size: 10000 * (ulong)Marshal.SizeOf<Matrix4x4>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );
    }

    /// <summary>
    /// Binds or updates a resource object for a given descriptor set prototype and binding index.
    /// </summary>
    public void SetResource(ProtoId<DescriptorSetPrototype> protoId, int bindingIndex, object resource)
    {
        if (!_objects.TryGetValue(protoId, out var bindingMap))
        {
            bindingMap = new Dictionary<int, object>();
            _objects[protoId] = bindingMap;
        }
        bindingMap[bindingIndex] = resource;
    }

    /// <summary>
    /// Automatically queries _proto._dataPrototypes for DescriptorSetPrototypes, 
    /// compiles their layouts, creates the pool, and allocates exactly one set per prototype.
    /// </summary>
    public unsafe void InitializePoolAndAllocateSets(Device device, Dictionary<ProtoId<DescriptorSetPrototype>, DescriptorSetLayout> layoutMap)
    {
        if (!_proto._dataPrototypes.TryGetValue(typeof(DescriptorSetPrototype), out var dict))
        {
            return;
        }

        // Setup generalized pool sizes based on prototype counts
        DescriptorPoolSize* poolSizes = stackalloc DescriptorPoolSize[4];
        poolSizes[0] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 64 };
        poolSizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 32 };
        poolSizes[2] = new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, DescriptorCount = 16 };
        poolSizes[3] = new DescriptorPoolSize { Type = DescriptorType.AccelerationStructureKhr, DescriptorCount = 8 };

        DescriptorPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit,
            MaxSets = (uint)dict.Count,
            PoolSizeCount = 4,
            PPoolSizes = poolSizes
        };

        if (_vk.CreateDescriptorPool(device, &poolInfo, null, out var pool) != Result.Success)
            throw new Exception("[VulkanRenderPass] Failed to create unified descriptor pool!");

        _descriptorPool = pool;

        foreach (var (protoId, protoObj) in dict)
        {
            if (protoObj is not DescriptorSetPrototype proto) continue;
            if (!layoutMap.TryGetValue(protoId, out var layout)) continue;

            DescriptorSetLayout currentLayout = layout;
            DescriptorSetAllocateInfo allocInfo = new()
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = _descriptorPool,
                DescriptorSetCount = 1,
                PSetLayouts = &currentLayout
            };

            if (_vk.AllocateDescriptorSets(device, &allocInfo, out var set) != Result.Success)
                throw new Exception($"[VulkanRenderPass] Failed to allocate descriptor set for prototype '{protoId}'!");

            _descriptorSets[protoId] = set;
        }
    }

    public DescriptorSet GetDescriptorSet(ProtoId<DescriptorSetPrototype> protoId)
    {
        if (_descriptorSets.TryGetValue(protoId, out var set))
            return set;

        throw new KeyNotFoundException($"[VulkanRenderPass] Descriptor set for prototype '{protoId}' not found.");
    }

    /// <summary>
    /// Iterates over all DescriptorSetPrototypes from data prototypes, reads bound resources 
    /// from `_objects`, and pushes updates to Vulkan.
    /// </summary>
    public unsafe void UpdateAllDescriptors()
    {
        if (!_proto._dataPrototypes.TryGetValue(typeof(DescriptorSetPrototype), out var dict))
            return;

        foreach (var (protoId, protoObj) in dict)
        {
            if (protoObj is not DescriptorSetPrototype proto) continue;

            var targetSet = GetDescriptorSet(protoId);
            if (targetSet.Handle == 0 || !_objects.TryGetValue(protoId, out var bindingMap))
                continue;

            var bindings = proto.Bindings;
            int count = bindings.Count;

            // Allocate stack arrays to safely hold handles and structures for pointer addressing
            WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[count];
            DescriptorImageInfo* imageInfos = stackalloc DescriptorImageInfo[count];
            DescriptorBufferInfo* bufferInfos = stackalloc DescriptorBufferInfo[count];
            WriteDescriptorSetAccelerationStructureKHR* accelInfos = stackalloc WriteDescriptorSetAccelerationStructureKHR[count];

            int validWriteCount = 0;

            for (int i = 0; i < count; i++)
            {
                var bindingCfg = bindings[i];
                if (!bindingMap.TryGetValue((int)bindingCfg.Binding, out var resource))
                    continue;

                DescriptorType vkType = Enum.Parse<DescriptorType>(bindingCfg.DescriptorType, true);

                writes[validWriteCount] = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = targetSet,
                    DstBinding = bindingCfg.Binding,
                    DescriptorCount = bindingCfg.Count,
                    DescriptorType = vkType
                };

                if (vkType == DescriptorType.CombinedImageSampler && resource is (ImageView imageView, Sampler sampler, ImageLayout layout))
                {
                    imageInfos[validWriteCount] = new DescriptorImageInfo
                    {
                        ImageView = imageView,
                        Sampler = sampler,
                        ImageLayout = layout
                    };
                    writes[validWriteCount].PImageInfo = &imageInfos[validWriteCount];
                    validWriteCount++;
                }
                else if (vkType == DescriptorType.StorageBuffer || vkType == DescriptorType.UniformBuffer)
                {
                    Buffer buf = default;
                    ulong range = Vk.WholeSize;

                    if (resource is VulkanBuffer vBuf)
                    {
                        buf = vBuf.Handle;
                    }
                    else if (resource is Buffer rawBuf)
                    {
                        buf = rawBuf;
                    }
                    else if (resource is (Buffer rawBuffer, ulong customRange))
                    {
                        buf = rawBuffer;
                        range = customRange;
                    }

                    bufferInfos[validWriteCount] = new DescriptorBufferInfo
                    {
                        Buffer = buf,
                        Offset = 0,
                        Range = range
                    };
                    writes[validWriteCount].PBufferInfo = &bufferInfos[validWriteCount];
                    validWriteCount++;
                }
                else if (vkType == DescriptorType.AccelerationStructureKhr && resource is VulkanTLAS tlas)
                {
                    var accelHandle = tlas.Handle;
                    accelInfos[validWriteCount] = new WriteDescriptorSetAccelerationStructureKHR
                    {
                        SType = StructureType.WriteDescriptorSetAccelerationStructureKhr,
                        AccelerationStructureCount = 1,
                        PAccelerationStructures = &accelHandle
                    };
                    writes[validWriteCount].PNext = &accelInfos[validWriteCount];
                    validWriteCount++;
                }
            }

            if (validWriteCount > 0)
            {
                _vk.UpdateDescriptorSets(_device, (uint)validWriteCount, writes, 0, null);
            }
        }
    }

    /// <summary>
    /// Dedicated function specifically for handling swapchain / framebuffer resizes.
    /// Re-allocates render targets and depth buffers to match the new screen dimensions.
    /// </summary>
    public unsafe void ResizeScreenTargets(Extent2D extent, Format depthFormat, Buffer probeBuffer, Buffer lightBuffer, ulong lightBufferSize, Buffer countsBuffer, ulong countsBufferSize)
    {
        foreach (var target in ColorTargets) target.Dispose();
        ColorTargets.Clear();
        DepthTarget?.Dispose();

        if (depthFormat != Format.Undefined)
        {
            DepthTarget = new VulkanDepthTarget(_vk, _device, _physicalDevice, extent, depthFormat);
        }

        foreach (var format in colorFormats)
        {
            ColorTargets.Add(new VulkanRenderTarget(_vk, _device, _physicalDevice, extent, format));
        }
    }

    public unsafe void Dispose()
    {
        if (TargetSampler.Handle != 0) _vk.DestroySampler(_device, TargetSampler, null);
        if (_descriptorPool.Handle != 0) _vk.DestroyDescriptorPool(_device, _descriptorPool, null);

        foreach (var target in ColorTargets) target.Dispose();
        DepthTarget?.Dispose();

        InstanceSsbo?.Dispose();
        GlobalBoneSsbo?.Dispose();
    }
}