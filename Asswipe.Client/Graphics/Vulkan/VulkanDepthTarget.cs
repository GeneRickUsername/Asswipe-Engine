using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

public unsafe class VulkanDepthTarget : VulkanRenderTarget
{
    public Format DepthFormat => Format;

    public VulkanDepthTarget(Vk vk, Device device, PhysicalDevice physicalDevice, Extent2D extent, Format depthFormat)
        : base(
            vk,
            device,
            physicalDevice,
            extent,
            depthFormat,
            ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit,
            ImageAspectFlags.DepthBit)
    {
    }
}
