using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Vulkan;

public class ShadowRenderPass : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly DescriptorPool _descriptorPool;

    public DescriptorSet[] ShadowDescriptorSets { get; private set; } = null!;

    public ShadowRenderPass(Vk vk, Device device, DescriptorPool descriptorPool)
    {
        _vk = vk;
        _device = device;
        _descriptorPool = descriptorPool;
    }

    public unsafe void InitializeDescriptors(DescriptorSetLayout shadowSet1Layout, uint maxFramesInFlight)
    {
        ShadowDescriptorSets = new DescriptorSet[maxFramesInFlight];

        var layouts = stackalloc DescriptorSetLayout[(int)maxFramesInFlight];
        for (int i = 0; i < maxFramesInFlight; i++) layouts[i] = shadowSet1Layout;

        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = maxFramesInFlight,
            PSetLayouts = layouts
        };

        fixed (DescriptorSet* pSets = ShadowDescriptorSets)
        {
            if (_vk.AllocateDescriptorSets(_device, &allocInfo, pSets) != Result.Success)
                throw new Exception("[ShadowRenderPass] Failed to allocate raycast descriptor set.");
        }
    }

    public unsafe void UpdateDescriptorSet(VulkanTLAS tlas, uint frameIndex)
    {
        var currentSet = ShadowDescriptorSets[frameIndex];
        if (currentSet.Handle == 0 || tlas == null || tlas.Handle.Handle == 0) return;

        AccelerationStructureKHR accelStructHandle = tlas.Handle;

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
            DstSet = currentSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.AccelerationStructureKhr
        };

        _vk.UpdateDescriptorSets(_device, 1, &write, 0, null);
    }

    public void Dispose()
    {
        if (ShadowDescriptorSets.Length > 0 && _descriptorPool.Handle != 0)
        {
            unsafe
            {
                fixed (DescriptorSet* pSets = ShadowDescriptorSets)
                {
                    _vk.FreeDescriptorSets(_device, _descriptorPool, (uint)ShadowDescriptorSets.Length, pSets);
                }
            }
            ShadowDescriptorSets = Array.Empty<DescriptorSet>();
        }
    }
}