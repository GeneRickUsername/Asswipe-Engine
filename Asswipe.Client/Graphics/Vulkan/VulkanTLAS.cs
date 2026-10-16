using System;

using Asswipe.Shared.Managers;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

public class VulkanTLAS : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly KhrAccelerationStructure _khrAccel;

    public AccelerationStructureKHR Handle { get; private set; }
    public VulkanBuffer StructureBuffer { get; private set; } = null!;
    public VulkanBuffer InstanceBuffer { get; private set; } = null!;
    public VulkanBuffer ScratchBuffer { get; private set; } = null!;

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
        uint instanceCount = (uint)instances.Length;

        if (instanceCount == 0)
        {
            var dummyInstance = new AccelerationStructureInstanceKHR();
            instances = new ReadOnlySpan<AccelerationStructureInstanceKHR>(ref dummyInstance);
            instanceCount = 1;
        }   

        ulong instanceBufferSize = (ulong)(sizeof(AccelerationStructureInstanceKHR) * instanceCount);

        // Reuse InstanceBuffer instead of reallocating every frame
        if (InstanceBuffer == null || InstanceBuffer.Size < instanceBufferSize)
        {
            InstanceBuffer?.Dispose();
            InstanceBuffer = bufferManager.CreateBuffer(
                instanceBufferSize,
                BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
            );
        }

        InstanceBuffer.MapAndCopy(instances);
        ulong instanceDataAddress = bufferManager.GetBufferDeviceAddress(InstanceBuffer.Handle);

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

        AccelerationStructureBuildGeometryInfoKHR buildInfo = new()
        {
            SType = StructureType.AccelerationStructureBuildGeometryInfoKhr,
            Type = AccelerationStructureTypeKHR.TopLevelKhr,
            Flags = BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr,
            Mode = BuildAccelerationStructureModeKHR.BuildKhr,
            GeometryCount = 1,
            PGeometries = &geometry
        };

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

        // Resize TLAS Structure Buffer if needed
        if (StructureBuffer == null || StructureBuffer.Size < sizeInfo.AccelerationStructureSize)
        {
            if (Handle.Handle != 0)
            {
                _khrAccel.DestroyAccelerationStructure(_device, Handle, null);
                Handle = default;
            }

            StructureBuffer?.Dispose();
            StructureBuffer = bufferManager.CreateBuffer(
                sizeInfo.AccelerationStructureSize,
                BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.DeviceLocalBit
            );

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
        }

        buildInfo.DstAccelerationStructure = Handle;

        // Resize persistent Scratch Buffer if needed (Do not use auto-dispose using blocks on active GPU memory!)
        if (ScratchBuffer == null || ScratchBuffer.Size < sizeInfo.BuildScratchSize)
        {
            ScratchBuffer?.Dispose();
            ScratchBuffer = bufferManager.CreateBuffer(
                sizeInfo.BuildScratchSize,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.DeviceLocalBit
            );
        }

        buildInfo.ScratchData = new DeviceOrHostAddressKHR
        {
            DeviceAddress = bufferManager.GetBufferDeviceAddress(ScratchBuffer.Handle)
        };

        AccelerationStructureBuildRangeInfoKHR rangeInfo = new()
        {
            PrimitiveCount = instanceCount,
            PrimitiveOffset = 0,
            FirstVertex = 0,
            TransformOffset = 0
        };

        AccelerationStructureBuildRangeInfoKHR* pRangeInfo = &rangeInfo;
        _khrAccel.CmdBuildAccelerationStructures(cmd, 1, &buildInfo, &pRangeInfo);

        // Fixed Pipeline Stage Barriers (Removed RayTracingShaderBitKhr)
        MemoryBarrier barrier = new()
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.AccelerationStructureWriteBitKhr,
            DstAccessMask = AccessFlags.AccelerationStructureReadBitKhr
        };

        _vk.CmdPipelineBarrier(
            cmd,
            PipelineStageFlags.AccelerationStructureBuildBitKhr,
            PipelineStageFlags.FragmentShaderBit,
            0,
            1, &barrier,
            0, null,
            0, null
        );
    }

    public unsafe void Dispose()
    {
        if (Handle.Handle != 0) _khrAccel.DestroyAccelerationStructure(_device, Handle, null);
        StructureBuffer?.Dispose();
        InstanceBuffer?.Dispose();
        ScratchBuffer?.Dispose();
    }
}
