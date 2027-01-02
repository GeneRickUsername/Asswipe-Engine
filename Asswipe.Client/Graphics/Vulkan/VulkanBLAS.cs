using Asswipe.Client.Managers;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Graphics.Vulkan;

public class VulkanBLAS : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly KhrAccelerationStructure _khrAccel;

    public AccelerationStructureKHR Handle { get; private set; }
    public Buffer Buffer { get; private set; }
    public DeviceMemory Memory { get; private set; }
    public ulong DeviceAddress { get; private set; }

    public VulkanBLAS(Vk vk, Device device, KhrAccelerationStructure khrAccel)
    {
        _vk = vk;
        _device = device;
        _khrAccel = khrAccel;
    }

    /// <summary>Builds it and waits until the graphics card is done.</summary>
    public void Build(PhysicalDevice physicalDevice, Buffer vertexBuffer, uint vertexCount, ulong vertexStride, Buffer indexBuffer, uint indexCount, VulkanBufferManager bufferManager)
    {
        CommandBuffer cmd = bufferManager.BeginSingleTimeCommands();
        var scratch = Record(cmd, vertexBuffer, vertexCount, vertexStride, indexBuffer, indexCount, bufferManager);
        bufferManager.EndSingleTimeCommands(cmd);
        scratch.Dispose();
    }

    /// <summary>Records the build, for what is recorded after it to use. Returns memory that is needed until the graphics card is done with it.</summary>
    public VulkanBuffer Record(CommandBuffer cmd, Buffer vertexBuffer, uint vertexCount, ulong vertexStride, Buffer indexBuffer, uint indexCount, VulkanBufferManager bufferManager)
    {
        var (size, scratchSize) = SizesOf(vertexBuffer, vertexCount, vertexStride, indexBuffer, indexCount);
        CreateBuffer(size);
        Memory = bufferManager.AllocateBufferMemory(Buffer, MemoryPropertyFlags.DeviceLocalBit);
        CreateHandle(size);
        var scratch = CreateScratch(scratchSize, bufferManager);
        Record(cmd, vertexBuffer, vertexCount, vertexStride, indexBuffer, indexCount, scratch);
        return scratch;
    }

    public static VulkanBuffer CreateScratch(ulong size, VulkanBufferManager bufferManager) =>
        bufferManager.CreateBuffer(size, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit);

    /// <summary>How much memory it needs for these triangles, and how much while it is built.</summary>
    public unsafe (ulong Size, ulong Scratch) SizesOf(Buffer vertexBuffer, uint vertexCount, ulong vertexStride, Buffer indexBuffer, uint indexCount)
    {
        var geometry = Triangles(vertexBuffer, vertexCount, vertexStride, indexBuffer);
        var buildInfo = BuildOf(&geometry);
        uint primitiveCount = indexCount / 3;
        AccelerationStructureBuildSizesInfoKHR sizeInfo = new() { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
        _khrAccel.GetAccelerationStructureBuildSizes(_device, AccelerationStructureBuildTypeKHR.DeviceKhr, &buildInfo, &primitiveCount, &sizeInfo);
        return (sizeInfo.AccelerationStructureSize, sizeInfo.BuildScratchSize);
    }

    /// <summary>Makes its buffer, which has no memory yet.</summary>
    public unsafe void CreateBuffer(ulong size)
    {
        BufferCreateInfo bufferCreateInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit
        };
        if (_vk.CreateBuffer(_device, &bufferCreateInfo, null, out Buffer buffer) != Result.Success)
            throw new Exception("[VulkanBLAS] Failed to create BLAS buffer.");
        Buffer = buffer;
    }

    /// <summary>Makes the structure in its buffer, once that has memory. It can be built, and built anew, from then on.</summary>
    public unsafe void CreateHandle(ulong size)
    {
        AccelerationStructureCreateInfoKHR createInfo = new()
        {
            SType = StructureType.AccelerationStructureCreateInfoKhr,
            Buffer = Buffer,
            Size = size,
            Type = AccelerationStructureTypeKHR.BottomLevelKhr
        };
        if (_khrAccel.CreateAccelerationStructure(_device, &createInfo, null, out AccelerationStructureKHR handle) != Result.Success)
            throw new Exception("[VulkanBLAS] Failed to create Acceleration Structure.");
        Handle = handle;

        // For the instances of the TLAS.
        AccelerationStructureDeviceAddressInfoKHR addressInfo = new() { SType = StructureType.AccelerationStructureDeviceAddressInfoKhr, AccelerationStructure = Handle };
        DeviceAddress = _khrAccel.GetAccelerationStructureDeviceAddress(_device, &addressInfo);
    }

    /// <summary>Records only the build. The next one may use the same scratch memory.</summary>
    public unsafe void Record(CommandBuffer cmd, Buffer vertexBuffer, uint vertexCount, ulong vertexStride, Buffer indexBuffer, uint indexCount, VulkanBuffer scratch)
    {
        var geometry = Triangles(vertexBuffer, vertexCount, vertexStride, indexBuffer);
        var buildInfo = BuildOf(&geometry);
        buildInfo.DstAccelerationStructure = Handle;
        buildInfo.ScratchData = new DeviceOrHostAddressKHR { DeviceAddress = GetBufferDeviceAddress(scratch.Handle) };
        AccelerationStructureBuildRangeInfoKHR rangeInfo = new() { PrimitiveCount = indexCount / 3 };
        AccelerationStructureBuildRangeInfoKHR* pRangeInfo = &rangeInfo;
        _khrAccel.CmdBuildAccelerationStructures(cmd, 1, &buildInfo, &pRangeInfo);

        const AccessFlags read = AccessFlags.AccelerationStructureReadBitKhr, write = AccessFlags.AccelerationStructureWriteBitKhr;
        const PipelineStageFlags build = PipelineStageFlags.AccelerationStructureBuildBitKhr;
        // Shaders only read it. Another build may also write over the scratch memory.
        MemoryBarrier* barriers = stackalloc MemoryBarrier[]
        {
            new() { SType = StructureType.MemoryBarrier, SrcAccessMask = read | write, DstAccessMask = read | write },
            new() { SType = StructureType.MemoryBarrier, SrcAccessMask = write, DstAccessMask = read }
        };
        _vk.CmdPipelineBarrier(cmd, build, build, 0, 1, barriers, 0, null, 0, null);
        _vk.CmdPipelineBarrier(cmd, build, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, 0, 1, barriers + 1, 0, null, 0, null);
    }

    private AccelerationStructureGeometryKHR Triangles(Buffer vertexBuffer, uint vertexCount, ulong vertexStride, Buffer indexBuffer) => new()
    {
        SType = StructureType.AccelerationStructureGeometryKhr,
        GeometryType = GeometryTypeKHR.TrianglesKhr,
        Flags = GeometryFlagsKHR.OpaqueBitKhr | GeometryFlagsKHR.NoDuplicateAnyHitInvocationBitKhr, // Opaque: shadow rays end there at once. No duplicates: each pane of glass colours a ray once
        Geometry = new AccelerationStructureGeometryDataKHR
        {
            Triangles = new AccelerationStructureGeometryTrianglesDataKHR
            {
                SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr,
                VertexFormat = Format.R32G32B32Sfloat, // Vec3 Position
                VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = GetBufferDeviceAddress(vertexBuffer) },
                VertexStride = vertexStride,
                MaxVertex = vertexCount > 0 ? vertexCount - 1 : 0,
                IndexType = IndexType.Uint32,
                IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = GetBufferDeviceAddress(indexBuffer) }
            }
        }
    };

    private static unsafe AccelerationStructureBuildGeometryInfoKHR BuildOf(AccelerationStructureGeometryKHR* geometry) => new()
    {
        SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
        Type = AccelerationStructureTypeKHR.BottomLevelKhr,
        Flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr,
        Mode = BuildAccelerationStructureModeKHR.BuildKhr,
        GeometryCount = 1,
        PGeometries = geometry
    };

    private unsafe ulong GetBufferDeviceAddress(Buffer buffer)
    {
        BufferDeviceAddressInfo info = new()
        {
            SType = StructureType.BufferDeviceAddressInfo,
            Buffer = buffer
        };
        return _vk.GetBufferDeviceAddress(_device, &info);
    }

    public unsafe void Dispose()
    {
        if (Handle.Handle != 0) _khrAccel.DestroyAccelerationStructure(_device, Handle, null);
        if (Buffer.Handle != 0) _vk.DestroyBuffer(_device, Buffer, null);
        if (Memory.Handle != 0) _vk.FreeMemory(_device, Memory, null);
    }
}
