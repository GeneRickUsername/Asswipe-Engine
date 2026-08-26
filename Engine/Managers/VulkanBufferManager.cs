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

public unsafe class VulkanBufferManager : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;

    // Buffer references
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
        // 1. Create Probe Buffer (Storage Buffer)
        ProbeBufferSize = (ulong)(sizeof(GpuLightProbeData) * MaxProbes);
        var probeAlloc = CreateHostMappedBuffer(ProbeBufferSize, BufferUsageFlags.StorageBufferBit);
        ProbeBuffer = probeAlloc.Buffer;
        ProbeMemory = probeAlloc.Memory;
        HostProbesPtr = (GpuLightProbeData*)probeAlloc.MappedPtr;

        // 2. Create Light Buffer (Storage Buffer)
        LightBufferSize = (ulong)(sizeof(GpuLightData) * MaxLights);
        var lightAlloc = CreateHostMappedBuffer(LightBufferSize, BufferUsageFlags.StorageBufferBit);
        LightBuffer = lightAlloc.Buffer;
        LightMemory = lightAlloc.Memory;
        HostLightsPtr = (GpuLightData*)lightAlloc.MappedPtr;

        // 3. Create Light Counts Buffer (Uniform Buffer)
        CountsBufferSize = (ulong)sizeof(LightCounts);
        var countsAlloc = CreateHostMappedBuffer(CountsBufferSize, BufferUsageFlags.UniformBufferBit);
        CountsBuffer = countsAlloc.Buffer;
        CountsMemory = countsAlloc.Memory;
        HostCountsPtr = (LightCounts*)countsAlloc.MappedPtr;
    }

    /// <summary>
    /// Flushes the active count numbers to the host-mapped uniform buffer.
    /// </summary>
    public void UpdateCounts(uint activeProbes, uint activeLights)
    {
        if (HostCountsPtr != null)
        {
            HostCountsPtr->ActiveProbeCount = activeProbes;
            HostCountsPtr->ActiveLightCount = activeLights;
        }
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

        throw new Exception("Failed to find suitable memory type for buffer allocation.");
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