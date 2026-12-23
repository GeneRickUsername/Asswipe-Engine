using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

/// <summary>A picture that compute shaders write and others read. Unless told otherwise it stays in the General layout.</summary>
public sealed unsafe class StorageImage(VulkanContext vulkan, Extent2D extent, Format format) : VulkanRenderTarget(vulkan.Vk, vulkan.Device, vulkan.PhysicalDevice, extent, format,
    ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit, ImageAspectFlags.ColorBit)
{
    /// <summary>Waits for all that was done with the picture so far, and gets it ready for all that follows.</summary>
    public void Move(CommandBuffer cmd, ImageLayout from, ImageLayout to)
    {
        const AccessFlags all = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier, SrcAccessMask = all, DstAccessMask = all, OldLayout = from, NewLayout = to,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored, Image = Image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        Vk.CmdPipelineBarrier(cmd, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.AllCommandsBit, 0, 0, null, 0, null, 1, &barrier);
    }

    /// <summary>Makes it black, in the General layout.</summary>
    /// <param name="fresh">Nothing was ever done with it.</param>
    public void Clear(CommandBuffer cmd, bool fresh = true)
    {
        Move(cmd, fresh ? ImageLayout.Undefined : ImageLayout.General, ImageLayout.General);
        ClearColorValue black = default;
        ImageSubresourceRange all = new(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        Vk.CmdClearColorImage(cmd, Image, ImageLayout.General, &black, 1, &all);
        Move(cmd, ImageLayout.General, ImageLayout.General);
    }
}

public static class Samplers
{
    /// <summary>Smooth between pixels, and past the edge as at the edge.</summary>
    public static unsafe Sampler Linear(VulkanContext vulkan)
    {
        SamplerCreateInfo info = new()
        {
            SType = StructureType.SamplerCreateInfo, MagFilter = Filter.Linear, MinFilter = Filter.Linear, MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge, AddressModeV = SamplerAddressMode.ClampToEdge, AddressModeW = SamplerAddressMode.ClampToEdge
        };
        if (vulkan.Vk.CreateSampler(vulkan.Device, &info, null, out var sampler) != Result.Success) throw new Exception("[Vulkan] Failed to create a sampler.");
        return sampler;
    }
}
