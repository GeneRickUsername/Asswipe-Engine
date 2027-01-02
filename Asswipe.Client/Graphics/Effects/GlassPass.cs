using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Effects;

/// <summary>
/// Glass, after everything solid is lit. The nearest pane at each pixel goes into a small buffer of its own (glass.frag), since the g-buffer holds
/// only one surface and that is the one behind it. From there rays find what is seen through it, further panes included (glass.comp).
/// </summary>
public sealed unsafe class GlassPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;
    [Dependency] private LitScene _scene = default!;
    [Dependency] private DeferredRenderPass _deferred = default!;

    private const string GlassShader = "Assets/Shaders/glass.comp";

    private ComputeProgram? _program;
    private VulkanRenderTarget? _normal, _color;
    private VulkanDepthTarget? _depth;
    private StorageImage? _seen;
    private ulong _targetsVersion;
    private uint _frames;

    /// <summary>What is seen in and through glass, alpha 1 where there is some (tests). Null until there is any.</summary>
    public StorageImage? Shown => _seen;

    public void Initialize(uint framesInFlight) => _frames = Math.Max(1u, framesInFlight);

    /// <summary>Puts glass into the lit picture, which has to be in the General layout, while the g-buffer can be read. Outside any rendering pass.</summary>
    /// <param name="draw">Draws the glass into the buffer that is bound.</param>
    public void Record(CommandBuffer cmd, uint frame, Action draw)
    {
        if (_ray.Tlas.Handle.Handle == 0) return;
        Prepare(cmd);
        var vk = _vulkan.Vk;
        var aspect = FoxPipelineFactory.GetDepthAspectFlags(_depth!.Format);
        VulkanRenderTarget[] colors = [_normal!, _color!];
        foreach (var target in colors) VulkanBarrierHelper.TransitionImageLayout(vk, cmd, target.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _depth.Image, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal, aspect);

        // Cleared to nothing, which is also as far as reversed depth goes.
        static RenderingAttachmentInfo Attachment(ImageView view, ImageLayout layout) =>
            new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store };
        RenderingAttachmentInfo* attachments = stackalloc RenderingAttachmentInfo[2];
        for (int i = 0; i < 2; i++) attachments[i] = Attachment(colors[i].ImageView, ImageLayout.ColorAttachmentOptimal);
        var depth = Attachment(_depth.ImageView, ImageLayout.DepthStencilAttachmentOptimal);
        RenderingInfo info = new()
        {
            SType = StructureType.RenderingInfo, RenderArea = new Rect2D { Extent = _seen!.Extent }, LayerCount = 1, ColorAttachmentCount = 2, PColorAttachments = attachments, PDepthAttachment = &depth
        };
        vk.CmdBeginRendering(cmd, &info);
        draw();
        vk.CmdEndRendering(cmd);
        foreach (var target in colors) VulkanBarrierHelper.TransitionImageLayout(vk, cmd, target.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _depth.Image, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, aspect);

        uint set = frame % _frames, across = (_seen.Width + 7) / 8, down = (_seen.Height + 7) / 8;
        // Fast Compute -> Transfer clear on _seen so non-glass pixels (~98% of screen) do zero VRAM writes in glass.comp!
        MemoryBarrier preClear = new()
        {
            SType = StructureType.MemoryBarrier,
            SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit,
            DstAccessMask = AccessFlags.TransferWriteBit
        };
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.TransferBit, 0, 1, &preClear, 0, null, 0, null);
        ClearColorValue clearZero = default;
        ImageSubresourceRange seenRange = new(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        vk.CmdClearColorImage(cmd, _seen.Image, ImageLayout.General, &clearZero, 1, &seenRange);

        _program!.Bind(set, 0, _ray.Tlas.Handle);
        // Single unified pass: early-exits ~98% non-glass pixels after 1 texelFetch; bends, shades & composites glass directly!
        _program.Run(cmd, set, GlassShader, default(Vector4D<int>), across, down);
    }

    /// <summary>Invalidates resolution-dependent images on swapchain resize (called while device is idle).</summary>
    public void Resize()
    {
        DropPictures();
        _targetsVersion = 0;
    }

    /// <summary>Makes what only glass needs the first time there is some, and pictures of another size when the window has one.</summary>
    private void Prepare(CommandBuffer cmd)
    {
        _program ??= _scene.Program(_frames,
            DescriptorType.CombinedImageSampler, DescriptorType.CombinedImageSampler, DescriptorType.CombinedImageSampler); // 20..22: glass normal/color/depth
        if (_targetsVersion == _deferred.TargetsVersion && _seen != null && _seen.Width == _deferred.HdrTarget.Width && _seen.Height == _deferred.HdrTarget.Height) return;
        // Nothing that was drawn with the old ones may still be under way.
        if (_seen != null) _vulkan.Vk.DeviceWaitIdle(_vulkan.Device);
        DropPictures();
        _targetsVersion = _deferred.TargetsVersion;
        var size = _deferred.HdrTarget.Extent;
        _normal = new VulkanRenderTarget(_vulkan.Vk, _vulkan.Device, _vulkan.PhysicalDevice, size, Format.R16G16B16A16Sfloat);
        _color = new VulkanRenderTarget(_vulkan.Vk, _vulkan.Device, _vulkan.PhysicalDevice, size, Format.R8G8B8A8Unorm);
        _depth = new VulkanDepthTarget(_vulkan.Vk, _vulkan.Device, _vulkan.PhysicalDevice, size, _vulkan.FindDepthFormat());
        _seen = new StorageImage(_vulkan, size, DeferredRenderPass.HdrFormat);
        _seen.Clear(cmd);
        LitScene.Watch(_program, _deferred);
        (uint Binding, ImageView View)[] read = [(20, _normal.ImageView), (21, _color.ImageView), (22, _depth.ImageView)];
        foreach (var (binding, view) in read) _program!.Bind(binding, view, _deferred.GBufferSampler);
        for (uint set = 0; set < _frames; set++)
        {
            _program!.Bind(set, 14, _deferred.HdrTarget);
            _program.Bind(set, 15, _seen, _deferred.GBufferSampler);
            _program.Bind(set, 16, _seen);
        }
    }

    private void DropPictures()
    {
        foreach (var target in (VulkanRenderTarget?[])[_normal, _color, _depth, _seen]) target?.Dispose();
        _normal = _color = null;
        _depth = null;
        _seen = null;
    }

    public void Dispose()
    {
        _program?.Dispose();
        DropPictures();
    }
}
