using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics.Passes;

public class ShadowRenderPass : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly DescriptorPool _descriptorPool;

    public DescriptorSet ShadowDescriptorSet { get; private set; }
    public VulkanShadowTarget SpotShadowTarget { get; private set; } = null!;

    public ShadowRenderPass(Vk vk, Device device, PhysicalDevice physicalDevice, DescriptorPool pool)
    {
        _vk = vk;
        _device = device;
        _physicalDevice = physicalDevice;
        _descriptorPool = pool;

        SpotShadowTarget = new VulkanShadowTarget(_vk, _device, _physicalDevice);
    }

    public unsafe void InitializeDescriptors(DescriptorSetLayout shadowSet1Layout)
    {
        DescriptorSetLayout layout = shadowSet1Layout;
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };

        if (_vk.AllocateDescriptorSets(_device, &allocInfo, out var descriptorSet) != Result.Success)
        {
            throw new Exception("[ShadowRenderPass] Failed to allocate raycast descriptor set.");
        }

        ShadowDescriptorSet = descriptorSet;
        UpdateDescriptorSet();
    }

    public unsafe void UpdateDescriptorSet(AccelerationStructureKHR accelStruct)
    {
        if (ShadowDescriptorSet.Handle == 0 || accelStruct.Handle == 0) return;

        // 1. Point to the Acceleration Structure handle
        AccelerationStructureKHR accelStructHandle = accelStruct;

        WriteDescriptorSetAccelerationStructureKHR accelInfo = new()
        {
            SType = StructureType.WriteDescriptorSetAccelerationStructureKhr,
            AccelerationStructureCount = 1,
            PAccelerationStructures = &accelStructHandle
        };

        WriteDescriptorSet write = new()
        {
            SType = StructureType.WriteDescriptorSet,
            PNext = &accelInfo,
            DstSet = ShadowDescriptorSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.AccelerationStructureKhr
        };

        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
    }

    public void Dispose()
    {
        SpotShadowTarget?.Dispose();
    }
}