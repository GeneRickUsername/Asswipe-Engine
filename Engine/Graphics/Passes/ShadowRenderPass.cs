using System.Numerics;
using Asswipe.Engine.Graphics.Vulkan;
using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics.Passes;

public sealed class ShadowRenderPass : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;

    public VulkanShadowTarget ShadowTarget { get; private set; }
    public Matrix4x4 LightSpaceMatrix { get; set; }

    public ShadowRenderPass(Vk vk, Device device, PhysicalDevice physicalDevice, uint resolution = 2048)
    {
        _vk = vk;
        _device = device;
        _physicalDevice = physicalDevice;

        Format depthFormat = Format.D32Sfloat; // Select hardware depth format via VulkanContext
        ShadowTarget = new VulkanShadowTarget(_vk, _device, _physicalDevice, resolution, depthFormat);
    }

    public unsafe void BeginPass(CommandBuffer cmd)
    {
        // 1. Transition image to depth attachment
        VulkanBarrierHelper.TransitionImageLayout(
            _vk, cmd, ShadowTarget.Image,
            ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal,
            ImageAspectFlags.DepthBit);

        // 2. Setup dynamic rendering depth attachment
        RenderingAttachmentInfo depthAttachment = new()
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = ShadowTarget.ImageView,
            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1.0f, 0) }
        };

        RenderingInfo passInfo = new()
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D { Extent = ShadowTarget.Extent },
            LayerCount = 1,
            ColorAttachmentCount = 0,
            PDepthAttachment = &depthAttachment
        };

        _vk.CmdBeginRendering(cmd, &passInfo);

        // Set viewport and scissor to match shadow map dimensions
        Viewport viewport = new()
        {
            Width = ShadowTarget.Extent.Width,
            Height = ShadowTarget.Extent.Height,
            MinDepth = 0.0f,
            MaxDepth = 1.0f
        };
        Rect2D scissor = new() { Extent = ShadowTarget.Extent };

        _vk.CmdSetViewport(cmd, 0, 1, &viewport);
        _vk.CmdSetScissor(cmd, 0, 1, &scissor);
    }

    public unsafe void EndPass(CommandBuffer cmd)
    {
        _vk.CmdEndRendering(cmd);

        // Transition image to shader read optimal for reading in Deferred Lighting Pass
        VulkanBarrierHelper.TransitionImageLayout(
            _vk, cmd, ShadowTarget.Image,
            ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal,
            ImageAspectFlags.DepthBit);
    }

    public void Dispose()
    {
        ShadowTarget?.Dispose();
    }
}