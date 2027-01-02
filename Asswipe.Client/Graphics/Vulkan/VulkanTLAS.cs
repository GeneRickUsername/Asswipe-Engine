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

    private const int BufferedFrames = 3;

    public AccelerationStructureKHR Handle => _handles[_slot];
    public VulkanBuffer StructureBuffer => _structureBuffers[_slot]!;
    public VulkanBuffer InstanceBuffer => _instanceBuffers[_slot]!;
    public VulkanBuffer ScratchBuffer => _scratchBuffers[_slot]!;

    // Per-frame-in-flight TLAS handles, structure buffers, instance buffers, and scratch buffers so frame N's TLAS
    // build never stalls waiting for frame N-1's fragment/compute ray queries to finish.
    private readonly AccelerationStructureKHR[] _handles = new AccelerationStructureKHR[BufferedFrames];
    private readonly VulkanBuffer?[] _structureBuffers = new VulkanBuffer?[BufferedFrames];
    private readonly VulkanBuffer?[] _instanceBuffers = new VulkanBuffer?[BufferedFrames];
    private readonly VulkanBuffer?[] _scratchBuffers = new VulkanBuffer?[BufferedFrames];
    private int _slot;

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

        _slot = (_slot + 1) % BufferedFrames;
        if (_instanceBuffers[_slot] == null || _instanceBuffers[_slot]!.Size < instanceBufferSize)
        {
            if (_instanceBuffers[_slot] != null) _vk.DeviceWaitIdle(_device);
            _instanceBuffers[_slot]?.Dispose();
            _instanceBuffers[_slot] = bufferManager.CreateBuffer(
                instanceBufferSize * 3 / 2 + (ulong)sizeof(AccelerationStructureInstanceKHR) * 16,
                BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
            );
        }

        InstanceBuffer.MapAndCopy(instances);
        ulong instanceDataAddress = bufferManager.GetBufferDeviceAddress(InstanceBuffer);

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

        // Always build the TLAS with PreferFastTraceBitKhr: 2M+ shadow/GI/reflection rays traverse it every frame,
        // so high BVH trace quality saves far more GPU time (~2-3 ms) than PreferFastBuild/Update saves on build!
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

        // Resize this frame-slot's TLAS Structure Buffer if needed (grow with headroom to avoid frequent resizes).
        if (_structureBuffers[_slot] == null || _structureBuffers[_slot]!.Size < sizeInfo.AccelerationStructureSize)
        {
            if (_handles[_slot].Handle != 0 || _structureBuffers[_slot] != null) _vk.DeviceWaitIdle(_device);
            if (_handles[_slot].Handle != 0)
            {
                _khrAccel.DestroyAccelerationStructure(_device, _handles[_slot], null);
                _handles[_slot] = default;
            }

            _structureBuffers[_slot]?.Dispose();
            ulong allocSize = sizeInfo.AccelerationStructureSize * 3 / 2 + 4096;
            _structureBuffers[_slot] = bufferManager.CreateBuffer(
                allocSize,
                BufferUsageFlags.AccelerationStructureStorageBitKhr | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.DeviceLocalBit
            );

            AccelerationStructureCreateInfoKHR createInfo = new()
            {
                SType = StructureType.AccelerationStructureCreateInfoKhr,
                Buffer = _structureBuffers[_slot]!.Handle,
                Size = allocSize,
                Type = AccelerationStructureTypeKHR.TopLevelKhr
            };

            if (_khrAccel.CreateAccelerationStructure(_device, &createInfo, null, out var tlasHandle) != Result.Success)
                throw new Exception("[VulkanTLAS] Failed to create Top-Level Acceleration Structure.");

            _handles[_slot] = tlasHandle;
        }

        buildInfo.DstAccelerationStructure = _handles[_slot];

        // Resize this frame-slot's persistent Scratch Buffer if needed.
        if (_scratchBuffers[_slot] == null || _scratchBuffers[_slot]!.Size < sizeInfo.BuildScratchSize)
        {
            if (_scratchBuffers[_slot] != null) _vk.DeviceWaitIdle(_device);
            _scratchBuffers[_slot]?.Dispose();
            _scratchBuffers[_slot] = bufferManager.CreateBuffer(
                sizeInfo.BuildScratchSize * 3 / 2 + 4096,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
                MemoryPropertyFlags.DeviceLocalBit
            );
        }

        buildInfo.ScratchData = new DeviceOrHostAddressKHR
        {
            DeviceAddress = bufferManager.GetBufferDeviceAddress(_scratchBuffers[_slot]!)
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

        // Make this frame's TLAS visible to ray queries in fragment/compute passes that follow.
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
        for (int i = 0; i < BufferedFrames; i++)
        {
            if (_handles[i].Handle != 0) _khrAccel.DestroyAccelerationStructure(_device, _handles[i], null);
            _structureBuffers[i]?.Dispose();
            _instanceBuffers[i]?.Dispose();
            _scratchBuffers[i]?.Dispose();
        }
    }
}
