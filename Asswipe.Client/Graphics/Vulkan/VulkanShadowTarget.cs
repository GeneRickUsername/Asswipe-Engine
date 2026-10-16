using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

public unsafe class VulkanShadowTarget : VulkanDepthTarget
{
    public Sampler ShadowSampler { get; private set; }

    public VulkanShadowTarget(
        Vk vk,
        Device device,
        PhysicalDevice physicalDevice,
        uint resolution = 2048,
        Format depthFormat = Format.D32Sfloat)
        : base(vk, device, physicalDevice, new Extent2D(resolution, resolution), depthFormat)
    {
        CreateShadowSampler();
    }

    private void CreateShadowSampler()
    {
        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            AddressModeU = SamplerAddressMode.ClampToBorder,
            AddressModeV = SamplerAddressMode.ClampToBorder,
            AddressModeW = SamplerAddressMode.ClampToBorder,
            BorderColor = BorderColor.FloatOpaqueWhite, // Outside shadow map = unshadowed (1.0 depth)
            CompareEnable = true,                      // Enable HW PCF comparison
            CompareOp = CompareOp.LessOrEqual
        };

        Sampler sampler;
        if (Vk.CreateSampler(Device, &samplerInfo, null, &sampler) != Result.Success)
            throw new Exception($"[{GetType().Name}] Failed to create Shadow Sampler!");

        ShadowSampler = sampler;
    }

    public override void Dispose()
    {
        if (ShadowSampler.Handle != 0) Vk.DestroySampler(Device, ShadowSampler, null);
        base.Dispose();
    }
}
