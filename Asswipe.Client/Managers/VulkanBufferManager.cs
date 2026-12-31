using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Managers;

public unsafe class VulkanBufferManager : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    private Vk _vk => _vulkan.Vk;
    private Device _device => _vulkan.Device;
    private PhysicalDevice _physicalDevice => _vulkan.PhysicalDevice;
    private CommandPool _commandPool => _vulkan.CommandPool;
    private Queue _queue => _vulkan.GraphicsQueue;
    // Fixed Engine Buffers

    public Buffer LightBuffer { get; private set; }
    public DeviceMemory LightMemory { get; private set; }
    public GpuLightData* HostLightsPtr { get; private set; }
    public ulong LightBufferSize { get; private set; }

    public Buffer CountsBuffer { get; private set; }
    public DeviceMemory CountsMemory { get; private set; }
    public LightCounts* HostCountsPtr { get; private set; }
    public ulong CountsBufferSize { get; private set; }

    public int MaxLights { get; }

    public VulkanBufferManager(
        int maxProbes = 256,
        int maxLights = 1024)
    {
        MaxLights = maxLights;

        InitializeBuffers();
    }

    private void InitializeBuffers()
    {
        // 1. Create Light Buffer
        LightBufferSize = (ulong)(sizeof(GpuLightData) * MaxLights);
        var lightAlloc = CreateHostMappedBuffer(LightBufferSize, BufferUsageFlags.StorageBufferBit);
        LightBuffer = lightAlloc.Buffer;
        LightMemory = lightAlloc.Memory;
        HostLightsPtr = (GpuLightData*)lightAlloc.MappedPtr;

        // 2. Create Light Counts Buffer
        CountsBufferSize = (ulong)sizeof(LightCounts);
        var countsAlloc = CreateHostMappedBuffer(CountsBufferSize, BufferUsageFlags.UniformBufferBit);
        CountsBuffer = countsAlloc.Buffer;
        CountsMemory = countsAlloc.Memory;
        HostCountsPtr = (LightCounts*)countsAlloc.MappedPtr;
    }

    public void UpdateCounts(uint activeLights)
    {
        if (HostCountsPtr != null)
        {
            HostCountsPtr->ActiveLightCount = activeLights;
        }
    }

    public DeviceMemory AllocateBufferMemory(Buffer buffer, MemoryPropertyFlags properties)
    {
        var (memory, _) = AllocateMemoryFor(buffer, properties, 1);
        _vk.BindBufferMemory(_device, buffer, memory, 0);
        return memory;
    }

    /// <summary>Memory for so many buffers like this one, and how many bytes apart they go in it. None is bound to it yet.</summary>
    public (DeviceMemory Memory, ulong Step) AllocateMemoryFor(Buffer buffer, MemoryPropertyFlags properties, int count)
    {
        _vk.GetBufferMemoryRequirements(_device, buffer, out MemoryRequirements memReqs);
        ulong step = (memReqs.Size + memReqs.Alignment - 1) / memReqs.Alignment * memReqs.Alignment;

        uint memoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, properties);

        MemoryAllocateFlagsInfo flagsInfo = new()
        {
            SType = StructureType.MemoryAllocateFlagsInfo,
            Flags = MemoryAllocateFlags.DeviceAddressBit
        };

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            PNext = &flagsInfo,
            AllocationSize = step * (ulong)(count - 1) + memReqs.Size,
            MemoryTypeIndex = memoryTypeIndex
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out DeviceMemory memory) != Result.Success)
            throw new Exception("[VulkanBufferManager] Failed to allocate buffer memory.");

        return (memory, step);
    }

    public CommandBuffer BeginSingleTimeCommands()
    {
        CommandBufferAllocateInfo allocInfo = new()
        {
            SType = StructureType.CommandBufferAllocateInfo,
            Level = CommandBufferLevel.Primary,
            CommandPool = _commandPool,
            CommandBufferCount = 1
        };

        _vk.AllocateCommandBuffers(_device, &allocInfo, out CommandBuffer commandBuffer);

        CommandBufferBeginInfo beginInfo = new()
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };

        _vk.BeginCommandBuffer(commandBuffer, &beginInfo);
        return commandBuffer;
    }

    public void EndSingleTimeCommands(CommandBuffer commandBuffer)
    {
        _vk.EndCommandBuffer(commandBuffer);

        SubmitInfo submitInfo = new()
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &commandBuffer
        };

        _vk.QueueSubmit(_queue, 1, &submitInfo, default);
        _vk.QueueWaitIdle(_queue);

        _vk.FreeCommandBuffers(_device, _commandPool, 1, &commandBuffer);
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

        DeviceMemory memory = AllocateBufferMemory(buffer, properties);

        void* mappedPtr = null;
        if (properties.HasFlag(MemoryPropertyFlags.HostVisibleBit))
        {
            _vk.MapMemory(_device, memory, 0, size, 0, &mappedPtr);
        }

        return new VulkanBuffer(_vk, _device, buffer, memory, size, mappedPtr);
    }

    /// <summary>For what the graphics card tells the CPU. The first memory that both can reach is usually made for the other way, and the CPU reads that slowly.</summary>
    public VulkanBuffer CreateReadBuffer(ulong size, BufferUsageFlags usage)
    {
        const MemoryPropertyFlags both = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, cached = both | MemoryPropertyFlags.HostCachedBit;
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out PhysicalDeviceMemoryProperties memory);
        bool has = false;
        for (int i = 0; i < memory.MemoryTypeCount; i++) has |= (memory.MemoryTypes[i].PropertyFlags & cached) == cached;
        return CreateBuffer(size, usage, has ? cached : both);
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

    public ulong GetBufferDeviceAddress(VulkanBuffer buffer)
    {
        if (buffer.DeviceAddress != 0) return buffer.DeviceAddress;
        buffer.DeviceAddress = GetBufferDeviceAddress(buffer.Handle);
        return buffer.DeviceAddress;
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
        DeviceMemory memory = AllocateBufferMemory(buffer, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        void* mappedPtr;
        _vk.MapMemory(_device, memory, 0, size, 0, &mappedPtr);

        return new HostMappedBuffer
        {
            Buffer = buffer,
            Memory = memory,
            MappedPtr = mappedPtr
        };
    }


    public void CopyBufferToImage(Buffer buffer, Image image, uint width, uint height)
    {
        CommandBuffer cmd = BeginSingleTimeCommands();

        // 1. Transition Image Layout: Undefined -> TransferDstOptimal
        ImageMemoryBarrier barrierToTransfer = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = ImageLayout.Undefined,
            NewLayout = ImageLayout.TransferDstOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            SrcAccessMask = AccessFlags.None,
            DstAccessMask = AccessFlags.TransferWriteBit
        };

        _vk.CmdPipelineBarrier(
            cmd,
            PipelineStageFlags.TopOfPipeBit,
            PipelineStageFlags.TransferBit,
            0,
            0, null,
            0, null,
            1, &barrierToTransfer
        );

        // 2. Define the Buffer-to-Image Copy Region
        BufferImageCopy region = new()
        {
            BufferOffset = 0,
            BufferRowLength = 0,
            BufferImageHeight = 0,
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageOffset = new Offset3D(0, 0, 0),
            ImageExtent = new Extent3D(width, height, 1)
        };

        _vk.CmdCopyBufferToImage(cmd, buffer, image, ImageLayout.TransferDstOptimal, 1, &region);

        // 3. Transition Image Layout: TransferDstOptimal -> ShaderReadOnlyOptimal
        ImageMemoryBarrier barrierToShader = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = ImageLayout.TransferDstOptimal,
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            SrcAccessMask = AccessFlags.TransferWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit
        };

        _vk.CmdPipelineBarrier(
            cmd,
            PipelineStageFlags.TransferBit,
            PipelineStageFlags.FragmentShaderBit,
            0,
            0, null,
            0, null,
            1, &barrierToShader
        );

        EndSingleTimeCommands(cmd);
    }

    public uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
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
        if (HostLightsPtr != null) { _vk.UnmapMemory(_device, LightMemory); HostLightsPtr = null; }
        if (HostCountsPtr != null) { _vk.UnmapMemory(_device, CountsMemory); HostCountsPtr = null; }

        if (LightBuffer.Handle != 0) _vk.DestroyBuffer(_device, LightBuffer, null);
        if (LightMemory.Handle != 0) _vk.FreeMemory(_device, LightMemory, null);

        if (CountsBuffer.Handle != 0) _vk.DestroyBuffer(_device, CountsBuffer, null);
        if (CountsMemory.Handle != 0) _vk.FreeMemory(_device, CountsMemory, null);
    }
}
