using Silk.NET.Vulkan;
using Silk.NET.Maths;

namespace Asswipe.Engine.Graphics.Vulkan;

public unsafe class VulkanShadowTarget : VulkanDepthTarget
{
    public uint Resolution { get; }

    public VulkanShadowTarget(
        Vk vk,
        Device device,
        PhysicalDevice physicalDevice,
        uint resolution = 2048,
        Format depthFormat = Format.D32Sfloat)
        : base(
            vk,
            device,
            physicalDevice,
            new Extent2D(resolution, resolution),
            depthFormat)
    {
        Resolution = resolution;
    }
}