using Asswipe.Engine.Graphics.Buffers;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Managers;

public unsafe struct HostMappedBuffer
{
    public Buffer Buffer;
    public DeviceMemory Memory;
    public void* MappedPtr;
}

public unsafe class VulkanBuffer : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;

    public Buffer Handle { get; }
    public DeviceMemory Memory { get; }
    public ulong Size { get; }
    public void* MappedPtr { get; private set; }

    public VulkanBuffer(Vk vk, Device device, Buffer handle, DeviceMemory memory, ulong size, void* mappedPtr = null)
    {
        _vk = vk;
        _device = device;
        Handle = handle;
        Memory = memory;
        Size = size;
        MappedPtr = mappedPtr;
    }

    public void MapAndCopy<T>(ReadOnlySpan<T> data) where T : unmanaged
    {
        fixed (T* srcPtr = data)
        {
            ulong dataSize = (ulong)(sizeof(T) * data.Length);

            if (MappedPtr != null)
            {
                System.Buffer.MemoryCopy(srcPtr, MappedPtr, Size, dataSize);
            }
            else
            {
                void* mapPtr;
                _vk.MapMemory(_device, Memory, 0, dataSize, 0, &mapPtr);
                System.Buffer.MemoryCopy(srcPtr, mapPtr, Size, dataSize);
                _vk.UnmapMemory(_device, Memory);
            }
        }
    }

    public void Dispose()
    {
        if (MappedPtr != null)
        {
            _vk.UnmapMemory(_device, Memory);
            MappedPtr = null;
        }

        if (Handle.Handle != 0) _vk.DestroyBuffer(_device, Handle, null);
        if (Memory.Handle != 0) _vk.FreeMemory(_device, Memory, null);
    }
}

public unsafe class VulkanBufferManager : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;

    // Fixed Engine Buffers
    public Buffer ProbeBuffer { get; private set; }
    public DeviceMemory ProbeMemory { get; private set; }
    public GpuLightProbeData* HostProbesPtr { get; private set; }
    public ulong ProbeBufferSize { get; private set; }

    public Buffer LightBuffer { get; private set; }
    public DeviceMemory LightMemory { get; private set; }
    public GpuLightData* HostLightsPtr { get; private set; }
    public ulong LightBufferSize { get; private set; }

    public Buffer CountsBuffer { get; private set; }
    public DeviceMemory CountsMemory { get; private set; }
    public LightCounts* HostCountsPtr { get; private set; }
    public ulong CountsBufferSize { get; private set; }

    public int MaxProbes { get; }
    public int MaxLights { get; }

    public VulkanBufferManager(Vk vk, Device device, PhysicalDevice physicalDevice, int maxProbes = 256, int maxLights = 1024)
    {
        _vk = vk;
        _device = device;
        _physicalDevice = physicalDevice;
        MaxProbes = maxProbes;
        MaxLights = maxLights;

        InitializeBuffers();
    }

    private void InitializeBuffers()
    {
        // 1. Create Probe Buffer
        ProbeBufferSize = (ulong)(sizeof(GpuLightProbeData) * MaxProbes);
        var probeAlloc = CreateHostMappedBuffer(ProbeBufferSize, BufferUsageFlags.StorageBufferBit);
        ProbeBuffer = probeAlloc.Buffer;
        ProbeMemory = probeAlloc.Memory;
        HostProbesPtr = (GpuLightProbeData*)probeAlloc.MappedPtr;

        // 2. Create Light Buffer
        LightBufferSize = (ulong)(sizeof(GpuLightData) * MaxLights);
        var lightAlloc = CreateHostMappedBuffer(LightBufferSize, BufferUsageFlags.StorageBufferBit);
        LightBuffer = lightAlloc.Buffer;
        LightMemory = lightAlloc.Memory;
        HostLightsPtr = (GpuLightData*)lightAlloc.MappedPtr;

        // 3. Create Light Counts Buffer
        CountsBufferSize = (ulong)sizeof(LightCounts);
        var countsAlloc = CreateHostMappedBuffer(CountsBufferSize, BufferUsageFlags.UniformBufferBit);
        CountsBuffer = countsAlloc.Buffer;
        CountsMemory = countsAlloc.Memory;
        HostCountsPtr = (LightCounts*)countsAlloc.MappedPtr;
    }

    public void UpdateCounts(uint activeProbes, uint activeLights)
    {
        if (HostCountsPtr != null)
        {
            HostCountsPtr->ActiveProbeCount = activeProbes;
            HostCountsPtr->ActiveLightCount = activeLights;
        }
    }

    public VulkanBuffer CreateBuffer(ulong size, BufferUsageFlags usage, MemoryPropertyFlags properties)
    {
        BufferCreateInfo bufferInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = usage,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateBuffer(_device, &bufferInfo, null, out Buffer buffer) != Result.Success)
            throw new Exception("[VulkanBufferManager] Failed to create buffer.");

        _vk.GetBufferMemoryRequirements(_device, buffer, out MemoryRequirements memReqs);

        uint memoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, properties);

        MemoryAllocateFlagsInfo flagsInfo = new()
        {
            SType = StructureType.MemoryAllocateFlagsInfo,
            Flags = MemoryAllocateFlags.DeviceAddressBit
        };

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            PNext = usage.HasFlag(BufferUsageFlags.ShaderDeviceAddressBit) ? &flagsInfo : null,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = memoryTypeIndex
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out DeviceMemory memory) != Result.Success)
            throw new Exception("[VulkanBufferManager] Failed to allocate buffer memory.");

        _vk.BindBufferMemory(_device, buffer, memory, 0);

        void* mappedPtr = null;
        if (properties.HasFlag(MemoryPropertyFlags.HostVisibleBit))
        {
            _vk.MapMemory(_device, memory, 0, size, 0, &mappedPtr);
        }

        return new VulkanBuffer(_vk, _device, buffer, memory, size, mappedPtr);
    }

    public ulong GetBufferDeviceAddress(Buffer buffer)
    {
        BufferDeviceAddressInfo addressInfo = new()
        {
            SType = StructureType.BufferDeviceAddressInfo,
            Buffer = buffer
        };

        return _vk.GetBufferDeviceAddress(_device, &addressInfo);
    }

    private HostMappedBuffer CreateHostMappedBuffer(ulong size, BufferUsageFlags usage)
    {
        BufferCreateInfo bufferInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = usage,
            SharingMode = SharingMode.Exclusive
        };

        _vk.CreateBuffer(_device, &bufferInfo, null, out Buffer buffer);
        _vk.GetBufferMemoryRequirements(_device, buffer, out MemoryRequirements memReqs);

        uint memoryTypeIndex = FindMemoryType(
            memReqs.MemoryTypeBits,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = memoryTypeIndex
        };

        _vk.AllocateMemory(_device, &allocInfo, null, out DeviceMemory memory);
        _vk.BindBufferMemory(_device, buffer, memory, 0);

        void* mappedPtr;
        _vk.MapMemory(_device, memory, 0, size, 0, &mappedPtr);

        return new HostMappedBuffer
        {
            Buffer = buffer,
            Memory = memory,
            MappedPtr = mappedPtr
        };
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out PhysicalDeviceMemoryProperties memProperties);

        for (int i = 0; i < memProperties.MemoryTypeCount; i++)
        {
            if ((typeFilter & (1 << i)) != 0 && (memProperties.MemoryTypes[i].PropertyFlags & properties) == properties)
            {
                return (uint)i;
            }
        }

        throw new Exception("[VulkanBufferManager] Failed to find suitable memory type.");
    }

    public void Dispose()
    {
        if (HostProbesPtr != null) { _vk.UnmapMemory(_device, ProbeMemory); HostProbesPtr = null; }
        if (HostLightsPtr != null) { _vk.UnmapMemory(_device, LightMemory); HostLightsPtr = null; }
        if (HostCountsPtr != null) { _vk.UnmapMemory(_device, CountsMemory); HostCountsPtr = null; }

        if (ProbeBuffer.Handle != 0) _vk.DestroyBuffer(_device, ProbeBuffer, null);
        if (ProbeMemory.Handle != 0) _vk.FreeMemory(_device, ProbeMemory, null);

        if (LightBuffer.Handle != 0) _vk.DestroyBuffer(_device, LightBuffer, null);
        if (LightMemory.Handle != 0) _vk.FreeMemory(_device, LightMemory, null);

        if (CountsBuffer.Handle != 0) _vk.DestroyBuffer(_device, CountsBuffer, null);
        if (CountsMemory.Handle != 0) _vk.FreeMemory(_device, CountsMemory, null);
    }
}