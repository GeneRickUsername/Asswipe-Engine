using Asswipe.Engine;
using Asswipe.Shared.Graphics.Vulkan;
using Asswipe.Shared.Managers;
using Silk.NET.Vulkan;

public class ShadowRenderPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;
    private Vk _vk => _vulkan.Vk;
    private Device _device => _vulkan.Device;
    private DescriptorPool _descriptorPool => _vulkan.DescriptorPool;

    public DescriptorSet[] ShadowDescriptorSets { get; private set; } = null!;

    public ShadowRenderPass() { }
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

    public unsafe void UpdateDescriptorSet(uint frameIndex)
    {
        var currentSet = ShadowDescriptorSets[frameIndex];
        if (currentSet.Handle == 0 || _ray.Tlas == null || _ray.Tlas.Handle.Handle == 0) return;

        AccelerationStructureKHR accelStructHandle = _ray.Tlas.Handle;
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
