using Asswipe.Client.Managers;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Asswipe.Client.Graphics.Vulkan;

public class VulkanTLAS : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly KhrAccelerationStructure _khrAccel;

    public AccelerationStructureKHR Handle { get; private set; }
    public VulkanBuffer StructureBuffer { get; private set; } = null!;
    public VulkanBuffer InstanceBuffer => _instanceBuffers[_instanceSlot]!;
    // One host-written instance buffer per frame that can be in flight: frame N writes its instances while frame N-1's
    // build may still be reading its own.
    private readonly VulkanBuffer?[] _instanceBuffers = new VulkanBuffer?[3];
    private int _instanceSlot;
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

        // Reuse the instance buffers instead of reallocating every frame; grow with headroom. Anything replaced may still
        // be in use by a frame in flight, so the device is idled first (rare: only when the scene outgrows the buffers).
        _instanceSlot = (_instanceSlot + 1) % _instanceBuffers.Length;
        if (_instanceBuffers[_instanceSlot] == null || _instanceBuffers[_instanceSlot]!.Size < instanceBufferSize)
        {
            if (_instanceBuffers[_instanceSlot] != null) _vk.DeviceWaitIdle(_device);
            _instanceBuffers[_instanceSlot]?.Dispose();
            _instanceBuffers[_instanceSlot] = bufferManager.CreateBuffer(
                instanceBufferSize * 3 / 2 + (ulong)sizeof(AccelerationStructureInstanceKHR) * 16,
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
            // The old TLAS may still be traced by a frame in flight: wait before destroying it.
            if (Handle.Handle != 0 || StructureBuffer != null) _vk.DeviceWaitIdle(_device);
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
            if (ScratchBuffer != null) _vk.DeviceWaitIdle(_device);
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

        // The previous frame's ray queries (lighting, radiance cascades) read this same TLAS and its build used the same
        // scratch: finish those before rebuilding over them.
        MemoryBarrier before = new()
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.AccelerationStructureReadBitKhr | AccessFlags.AccelerationStructureWriteBitKhr | AccessFlags.ShaderReadBit,
            DstAccessMask = AccessFlags.AccelerationStructureWriteBitKhr | AccessFlags.AccelerationStructureReadBitKhr
        };
        _vk.CmdPipelineBarrier(cmd,
            PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.AccelerationStructureBuildBitKhr,
            PipelineStageFlags.AccelerationStructureBuildBitKhr, 0, 1, &before, 0, null, 0, null);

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
            PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit,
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
        foreach (var b in _instanceBuffers) b?.Dispose();
        ScratchBuffer?.Dispose();
    }
}
