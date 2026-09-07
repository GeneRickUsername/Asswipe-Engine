using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Managers;

public unsafe class VulkanBufferManager : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly CommandPool _commandPool;
    private readonly Queue _queue;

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

    public VulkanBufferManager(
        Vk vk,
        Device device,
        PhysicalDevice physicalDevice,
        CommandPool commandPool,
        Queue queue,
        int maxProbes = 256,
        int maxLights = 1024)
    {
        _vk = vk;
        _device = device;
        _physicalDevice = physicalDevice;
        _commandPool = commandPool;
        _queue = queue;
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

    public DeviceMemory AllocateBufferMemory(Buffer buffer, MemoryPropertyFlags properties)
    {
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
            PNext = &flagsInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = memoryTypeIndex
        };

        if (_vk.AllocateMemory(_device, &allocInfo, null, out DeviceMemory memory) != Result.Success)
            throw new Exception("[VulkanBufferManager] Failed to allocate buffer memory.");

        _vk.BindBufferMemory(_device, buffer, memory, 0);
        return memory;
    }

    public ulong CreateScratchBuffer(ulong size, out Buffer scratchBuffer, out DeviceMemory scratchMemory)
    {
        BufferCreateInfo bufferInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
            SharingMode = SharingMode.Exclusive
        };

        if (_vk.CreateBuffer(_device, &bufferInfo, null, out scratchBuffer) != Result.Success)
            throw new Exception("[VulkanBufferManager] Failed to create scratch buffer.");

        scratchMemory = AllocateBufferMemory(scratchBuffer, MemoryPropertyFlags.DeviceLocalBit);
        return GetBufferDeviceAddress(scratchBuffer);
    }

    public void FreeScratchBuffer(Buffer scratchBuffer, DeviceMemory scratchMemory)
    {
        if (scratchBuffer.Handle != 0) _vk.DestroyBuffer(_device, scratchBuffer, null);
        if (scratchMemory.Handle != 0) _vk.FreeMemory(_device, scratchMemory, null);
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