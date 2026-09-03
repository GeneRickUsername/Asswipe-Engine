using System;
using Asswipe.Engine.Managers;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Asswipe.Engine.Graphics.Vulkan;

public class VulkanTLAS : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly KhrAccelerationStructure _khrAccel;

    public AccelerationStructureKHR Handle { get; private set; }
    public VulkanBuffer StructureBuffer { get; private set; } = null!;
    public VulkanBuffer InstanceBuffer { get; private set; } = null!;
    public ulong DeviceAddress { get; private set; }

    public VulkanTLAS(Vk vk, Device device, PhysicalDevice physicalDevice, KhrAccelerationStructure khrAccel)
    {
        _vk = vk;
        _device = device;
        _physicalDevice = physicalDevice;
        _khrAccel = khrAccel;
    }

    public unsafe void Build(
        CommandBuffer cmd,
        ReadOnlySpan<AccelerationStructureInstanceKHR> instances,
        VulkanBufferManager bufferManager)
    {
        // 1. Create and upload Instance Buffer
        uint instanceCount = (uint)instances.Length;
        ulong instanceBufferSize = (ulong)(sizeof(AccelerationStructureInstanceKHR) * instanceCount);

        InstanceBuffer = bufferManager.CreateBuffer(
            instanceBufferSize,
            BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        InstanceBuffer.MapAndCopy(instances);

        ulong instanceDataAddress = bufferManager.GetBufferDeviceAddress(InstanceBuffer.Handle);

        // 2. Wrap instance buffer address into geometry data
        AccelerationStructureGeometryInstancesDataKHR geometryInstances = new()
        {
            SType = StructureType.AccelerationStructureGeometryInstancesDataKhr,
            ArrayOfPointers = false,
            Data = new DeviceOrHostAddressConstKHR { DeviceAddress = instanceDataAddress }
        };

        AccelerationStructureGeometryKHR geometry = new()
        {
            SType = StructureType.AccelerationStructureGeometryKhr,
            GeometryType = GeometryTypeKHR.InstancesKhr,
            Geometry = new AccelerationStructureGeometryDataKHR { Instances = geometryInstances },
            Flags = GeometryFlagsKHR.OpaqueBitKhr
        };

        // 3. Define Build Geometry Info
        AccelerationStructureBuildGeometryInfoKHR buildInfo = new()
        {
            SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
            Type = AccelerationStructureTypeKHR.TopLevelKhr,
            Flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr,
            Mode = BuildAccelerationStructureModeKHR.BuildKhr,
            GeometryCount = 1,
            PGeometries = &geometry
        };

        // 4. Query Size Requirements for Output and Scratch Buffers
        AccelerationStructureBuildSizesInfoKHR sizeInfo = new()
        {
            SType = StructureType.AccelerationStructureBuildSizesInfoKhr
        };

        _khrAccel.GetAccelerationStructureBuildSizes(
            _device,
            AccelerationStructureBuildTypeKHR.DeviceKhr,
            &buildInfo,
            &instanceCount,
            &sizeInfo
        );

        // 5. Allocate TLAS Output Buffer
        StructureBuffer = bufferManager.CreateBuffer(
            sizeInfo.AccelerationStructureSize,
            BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
            MemoryPropertyFlags.DeviceLocalBit
        );

        // 6. Create TLAS Handle
        AccelerationStructureCreateInfoKHR createInfo = new()
        {
            SType = StructureType.AccelerationStructureCreateInfoKhr,
            Buffer = StructureBuffer.Handle,
            Size = sizeInfo.AccelerationStructureSize,
            Type = AccelerationStructureTypeKHR.TopLevelKhr
        };

        if (_khrAccel.CreateAccelerationStructure(_device, &createInfo, null, out var tlasHandle) != Result.Success)
            throw new Exception("[VulkanTLAS] Failed to create Top-Level Acceleration Structure.");

        Handle = tlasHandle;
        buildInfo.DstAccelerationStructure = Handle;

        // 7. Allocate Temporary Scratch Buffer
        using var scratchBuffer = bufferManager.CreateBuffer(
            sizeInfo.BuildScratchSize,
            BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
            MemoryPropertyFlags.DeviceLocalBit
        );

        buildInfo.ScratchData = new DeviceOrHostAddressKHR
        {
            DeviceAddress = bufferManager.GetBufferDeviceAddress(scratchBuffer.Handle)
        };

        // 8. Record Build Command
        AccelerationStructureBuildRangeInfoKHR rangeInfo = new()
        {
            PrimitiveCount = instanceCount,
            PrimitiveOffset = 0,
            FirstVertex = 0,
            TransformOffset = 0
        };

        AccelerationStructureBuildRangeInfoKHR* pRangeInfo = &rangeInfo;
        _khrAccel.CmdBuildAccelerationStructures(cmd, 1, &buildInfo, &pRangeInfo);

        // 9. Pipeline Barrier to ensure TLAS is built before use in shaders
        MemoryBarrier barrier = new()
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr,
            DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr
        };

        _vk.CmdPipelineBarrier(
            cmd,
            PipelineStageFlags.AccelerationStructureBuildBitKhr,
            PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.RayTracingShaderBitKhr,
            0,
            1, &barrier,
            0, null,
            0, null
        );

        // 10. Query TLAS Device Address
        AccelerationStructureDeviceAddressInfoKHR addressInfo = new()
        {
            SType = StructureType.AccelerationStructureDeviceAddressInfoKhr,
            AccelerationStructure = Handle
        };
        DeviceAddress = _khrAccel.GetAccelerationStructureDeviceAddress(_device, &addressInfo);
    }

    public unsafe void Dispose()
    {
        if (Handle.Handle != 0) _khrAccel.DestroyAccelerationStructure(_device, Handle, null);
        StructureBuffer?.Dispose();
        InstanceBuffer?.Dispose();
    }
}