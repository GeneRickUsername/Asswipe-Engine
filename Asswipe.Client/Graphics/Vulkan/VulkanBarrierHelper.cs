using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Vulkan;

public static class VulkanBarrierHelper
{
    public static unsafe void TransitionImageLayout(
        Vk vk, CommandBuffer cmd, Image image,
        ImageLayout oldLayout, ImageLayout newLayout,
        ImageAspectFlags aspectMask = ImageAspectFlags.ColorBit,
        uint layerCount = 1)
    {
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange
            {
                AspectMask = aspectMask,
                BaseMipLevel = 0,
                LevelCount = 1,
                BaseArrayLayer = 0,
                LayerCount = layerCount
            }
        };

        PipelineStageFlags sourceStage;
        PipelineStageFlags destinationStage;

        // 1. Undefined -> Color Attachment (Wait on prior frame's fragment/compute/color reads & writes so single-buffered G-buffer/HDR targets never clear while Frame N-1 still reads them!)
        if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.ColorAttachmentOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit | AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit;
            barrier.DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit;
            sourceStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.TransferBit;
            destinationStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        // 2. Color Attachment -> Shader Read
        else if (oldLayout == ImageLayout.ColorAttachmentOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            sourceStage = PipelineStageFlags.ColorAttachmentOutputBit;
            destinationStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
        }
        // 3. Depth/Stencil Attachment -> Shader Read
        else if (oldLayout == ImageLayout.DepthStencilAttachmentOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            sourceStage = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
            destinationStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
        }
        // 4. Undefined -> Shader Read (Fixes Depth Buffer or Texture Initialization Error)
        else if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.None;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            sourceStage = PipelineStageFlags.TopOfPipeBit;
            destinationStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
        }
        // 5. Undefined -> Depth/Stencil Attachment (Wait on prior frame's depth reads in deferred/compute passes so reversed-Z depth never clears mid-frame!)
        else if (oldLayout == ImageLayout.Undefined &&
                (newLayout == ImageLayout.DepthAttachmentOptimal || newLayout == ImageLayout.DepthStencilAttachmentOptimal))
        {
            barrier.SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit | AccessFlags.TransferReadBit;
            barrier.DstAccessMask = AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit;
            sourceStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit | PipelineStageFlags.TransferBit;
            destinationStage = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
        }
        // 6. Color Attachment -> Present
        else if (oldLayout == ImageLayout.ColorAttachmentOptimal && newLayout == ImageLayout.PresentSrcKhr)
        {
            barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.None;
            sourceStage = PipelineStageFlags.ColorAttachmentOutputBit;
            destinationStage = PipelineStageFlags.BottomOfPipeBit;
        }
        // 7. General Depth/Stencil Transitions
        else if (newLayout == ImageLayout.DepthAttachmentOptimal || newLayout == ImageLayout.DepthStencilAttachmentOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit;
            sourceStage = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
            destinationStage = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
        }
        // 8. Undefined -> General (For Storage Images / Compute Shaders)
        else if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.General)
        {
            barrier.SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.ColorAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;
            sourceStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.ColorAttachmentOutputBit;
            destinationStage = PipelineStageFlags.ComputeShaderBit;
        }
        // 9. General -> Shader Read (For sampling compute output in fragment/graphics pipeline)
        else if (oldLayout == ImageLayout.General && newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.ShaderWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            sourceStage = PipelineStageFlags.ComputeShaderBit;
            destinationStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
        }
        // 10. Shader Read -> General (For updating persistent storage images in compute shaders)
        else if (oldLayout == ImageLayout.ShaderReadOnlyOptimal && newLayout == ImageLayout.General)
        {
            barrier.SrcAccessMask = AccessFlags.ShaderReadBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;
            sourceStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
            destinationStage = PipelineStageFlags.ComputeShaderBit;
        }
        // 11. Undefined -> Transfer Dst (For clearing or staging-buffer uploads)
        else if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.TransferDstOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.None;
            barrier.DstAccessMask = AccessFlags.TransferWriteBit;
            sourceStage = PipelineStageFlags.TopOfPipeBit;
            destinationStage = PipelineStageFlags.TransferBit;
        }
        // 12. Shader Read -> Transfer Dst (For re-uploading streaming snapshots)
        else if (oldLayout == ImageLayout.ShaderReadOnlyOptimal && newLayout == ImageLayout.TransferDstOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.ShaderReadBit;
            barrier.DstAccessMask = AccessFlags.TransferWriteBit;
            sourceStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
            destinationStage = PipelineStageFlags.TransferBit;
        }
        // 13. Transfer Dst -> Shader Read (After clearing or staging-buffer uploads)
        else if (oldLayout == ImageLayout.TransferDstOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            sourceStage = PipelineStageFlags.TransferBit;
            destinationStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
        }
        // PresentSrcKhr -> ColorAttachmentOptimal
        else if (oldLayout == ImageLayout.PresentSrcKhr && newLayout == ImageLayout.ColorAttachmentOptimal)
        {
            barrier.SrcAccessMask = AccessFlags.ColorAttachmentWriteBit;
            barrier.DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit;
            sourceStage = PipelineStageFlags.ColorAttachmentOutputBit;
            destinationStage = PipelineStageFlags.ColorAttachmentOutputBit;
        }
        else
        {
            throw new InvalidOperationException($"[Vulkan] Unsupported layout transition: {oldLayout} -> {newLayout}");
        }

        vk.CmdPipelineBarrier(cmd, sourceStage, destinationStage, 0, 0, null, 0, null, 1, &barrier);
    }
}
