using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

/// <summary>A picture that compute shaders write and others read. Unless told otherwise it stays in the General layout.</summary>
public sealed unsafe class StorageImage(VulkanContext vulkan, Extent2D extent, Format format) : VulkanRenderTarget(vulkan.Vk, vulkan.Device, vulkan.PhysicalDevice, extent, format,
    ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit, ImageAspectFlags.ColorBit)
{
    /// <summary>Waits for prior graphics/compute/transfer work on this image and transitions its layout cleanly (without AllCommandsBit full-GPU stalls).</summary>
    public void Move(CommandBuffer cmd, ImageLayout from, ImageLayout to)
    {
        static (PipelineStageFlags Stage, AccessFlags Access) ForLayout(ImageLayout layout, bool isSrc) => layout switch
        {
            ImageLayout.Undefined => (PipelineStageFlags.TopOfPipeBit, 0),
            ImageLayout.ColorAttachmentOptimal => (PipelineStageFlags.ColorAttachmentOutputBit, AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit),
            ImageLayout.ShaderReadOnlyOptimal => (PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit),
            ImageLayout.TransferSrcOptimal => (PipelineStageFlags.TransferBit, AccessFlags.TransferReadBit),
            ImageLayout.TransferDstOptimal => (PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit),
            _ => (PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.TransferBit,
                  isSrc ? AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit : AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit)
        };
        var (srcStage, srcAccess) = ForLayout(from, isSrc: true);
        var (dstStage, dstAccess) = ForLayout(to, isSrc: false);
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier, SrcAccessMask = srcAccess, DstAccessMask = dstAccess, OldLayout = from, NewLayout = to,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored, Image = Image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        Vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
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
