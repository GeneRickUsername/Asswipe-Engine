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
    public unsafe VulkanBuffer Record(
        CommandBuffer cmd,
        Buffer vertexBuffer,
        uint vertexCount,
        ulong vertexStride,
        Buffer indexBuffer,
        uint indexCount,
        VulkanBufferManager bufferManager)
    {
        // 1. Query Buffer Device Addresses
        ulong vertexAddress = GetBufferDeviceAddress(vertexBuffer);
        ulong indexAddress = GetBufferDeviceAddress(indexBuffer);

        // 2. Define Triangle Geometry
        AccelerationStructureGeometryKHR geometry = new()
        {
            SType = StructureType.AccelerationStructureGeometryKhr,
            GeometryType = GeometryTypeKHR.TrianglesKhr,
            Flags = GeometryFlagsKHR.OpaqueBitKhr, // Flag as Opaque for shadow ray query optimization
            Geometry = new AccelerationStructureGeometryDataKHR
            {
                Triangles = new AccelerationStructureGeometryTrianglesDataKHR
                {
                    SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr,
                    VertexFormat = Format.R32G32B32Sfloat, // Vec3 Position
                    VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = vertexAddress },
                    VertexStride = vertexStride,
                    MaxVertex = vertexCount,
                    IndexType = IndexType.Uint32,
                    IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = indexAddress },
                    TransformData = new DeviceOrHostAddressConstKHR { DeviceAddress = 0 }
                }
            }
        };

        // 3. Build Range Information
        uint primitiveCount = indexCount / 3;
        AccelerationStructureBuildGeometryInfoKHR buildInfo = new()
        {
            SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
            Type = AccelerationStructureTypeKHR.BottomLevelKhr,
            Flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr,
            Mode = BuildAccelerationStructureModeKHR.BuildKhr,
            GeometryCount = 1,
            PGeometries = &geometry
        };

        // 4. Query Scratch & BLAS Memory Sizes
        AccelerationStructureBuildSizesInfoKHR sizeInfo = new()
        {
            SType = StructureType.AccelerationStructureBuildSizesInfoKhr
        };

        _khrAccel.GetAccelerationStructureBuildSizes(
            _device,
            AccelerationStructureBuildTypeKHR.DeviceKhr,
            &buildInfo,
            &primitiveCount,
            &sizeInfo
        );

        // 5. Allocate Storage Buffer for BLAS
        BufferCreateInfo bufferCreateInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = sizeInfo.AccelerationStructureSize,
            Usage = BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit
        };

        if (_vk.CreateBuffer(_device, &bufferCreateInfo, null, out Buffer blasBuffer) != Result.Success)
            throw new Exception("[VulkanBLAS] Failed to create BLAS buffer.");

        Buffer = blasBuffer;

        // Allocate Device Memory
        Memory = bufferManager.AllocateBufferMemory(Buffer, MemoryPropertyFlags.DeviceLocalBit);

        // 6. Create Acceleration Structure Handle
        AccelerationStructureCreateInfoKHR createInfo = new()
        {
            SType = StructureType.AccelerationStructureCreateInfoKhr,
            Buffer = Buffer,
            Size = sizeInfo.AccelerationStructureSize,
            Type = AccelerationStructureTypeKHR.BottomLevelKhr
        };

        if (_khrAccel.CreateAccelerationStructure(_device, &createInfo, null, out AccelerationStructureKHR handle) != Result.Success)
            throw new Exception("[VulkanBLAS] Failed to create Acceleration Structure.");

        Handle = handle;

        // 7. Allocate Scratch Buffer & Record Build Command
        var scratch = bufferManager.CreateBuffer(sizeInfo.BuildScratchSize, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit);

        buildInfo.DstAccelerationStructure = Handle;
        buildInfo.ScratchData = new DeviceOrHostAddressKHR { DeviceAddress = GetBufferDeviceAddress(scratch.Handle) };

        AccelerationStructureBuildRangeInfoKHR rangeInfo = new()
        {
            PrimitiveCount = primitiveCount,
            PrimitiveOffset = 0,
            FirstVertex = 0,
            TransformOffset = 0
        };

        AccelerationStructureBuildRangeInfoKHR* pRangeInfo = &rangeInfo;

        _khrAccel.CmdBuildAccelerationStructures(cmd, 1, &buildInfo, &pRangeInfo);
        MemoryBarrier barrier = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr, DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr };
        _vk.CmdPipelineBarrier(cmd, PipelineStageFlags.AccelerationStructureBuildBitKhr,
            PipelineStageFlags.AccelerationStructureBuildBitKhr | PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, 0, 1, &barrier, 0, null, 0, null);

        // 8. Fetch Device Address for TLAS Instances
        AccelerationStructureDeviceAddressInfoKHR addressInfo = new()
        {
            SType = StructureType.AccelerationStructureDeviceAddressInfoKhr,
            AccelerationStructure = Handle
        };

        DeviceAddress = _khrAccel.GetAccelerationStructureDeviceAddress(_device, &addressInfo);
        return scratch;
    }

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
