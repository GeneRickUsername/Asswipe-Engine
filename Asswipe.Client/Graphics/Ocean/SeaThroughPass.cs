using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Ocean;

/// <summary>
/// Lets the sea be seen through (sea.comp). The g-buffer holds only one surface, so it is copied before the sea is drawn over it. Once the picture is lit,
/// what is under water is lit from the copy, less all that the water takes of its light, and added where the sea is.
/// </summary>
public sealed unsafe class SeaThroughPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;
    [Dependency] private DeferredRenderPass _deferred = default!;
    [Dependency] private LitScene _scene = default!;

    private const string Shader = "Assets/Shaders/sea.comp";

    private ComputeProgram? _program;
    private StorageImage? _color, _normal;
    private VulkanDepthTarget? _depth;
    private ulong _targetsVersion;
    private uint _frames;

    /// <summary>Whether what is behind the sea can be lit this frame.</summary>
    public bool Ready => _ray.HasSceneThisFrame && _ray.Tlas.Handle.Handle != 0;

    public void Initialize(uint framesInFlight) => _frames = Math.Max(1u, framesInFlight);

    /// <summary>Copies the g-buffer, which is being drawn to. Outside any rendering pass (batched into 2 pipeline barriers instead of 12).</summary>
    public void Keep(CommandBuffer cmd)
    {
        Prepare();
        var aspect = FoxPipelineFactory.GetDepthAspectFlags(_depth!.Format);
        var colorRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        var depthRange = new ImageSubresourceRange(aspect, 0, 1, 0, 1);

        // 1. Single batched pre-copy barrier for all 3 source targets + 3 copy targets (waits on prior frame's sea.comp reads!)
        ImageMemoryBarrier* pre = stackalloc ImageMemoryBarrier[6];
        pre[0] = Barrier(_deferred.GBufferRT0.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferSrcOptimal, AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit, colorRange);
        pre[1] = Barrier(_deferred.GBufferRT1.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferSrcOptimal, AccessFlags.ColorAttachmentWriteBit, AccessFlags.TransferReadBit, colorRange);
        pre[2] = Barrier(_deferred.DepthTarget.Image, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.TransferSrcOptimal, AccessFlags.DepthStencilAttachmentWriteBit, AccessFlags.TransferReadBit, depthRange);
        pre[3] = Barrier(_color!.Image, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, AccessFlags.ShaderReadBit, AccessFlags.TransferWriteBit, colorRange);
        pre[4] = Barrier(_normal!.Image, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, AccessFlags.ShaderReadBit, AccessFlags.TransferWriteBit, colorRange);
        pre[5] = Barrier(_depth.Image, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, AccessFlags.ShaderReadBit, AccessFlags.TransferWriteBit, depthRange);
        _vulkan.Vk.CmdPipelineBarrier(cmd,
            PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit | PipelineStageFlags.ComputeShaderBit,
            PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 6, pre);

        Copy(cmd, _deferred.GBufferRT0, _color, ImageAspectFlags.ColorBit);
        Copy(cmd, _deferred.GBufferRT1, _normal, ImageAspectFlags.ColorBit);
        Copy(cmd, _deferred.DepthTarget, _depth, ImageAspectFlags.DepthBit);

        // 2. Single batched post-copy barrier: copies -> ShaderReadOnly, sources -> back to Color/DepthAttachment
        ImageMemoryBarrier* post = stackalloc ImageMemoryBarrier[6];
        post[0] = Barrier(_color.Image, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit, colorRange);
        post[1] = Barrier(_normal.Image, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit, colorRange);
        post[2] = Barrier(_depth.Image, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit, depthRange);
        post[3] = Barrier(_deferred.GBufferRT0.Image, ImageLayout.TransferSrcOptimal, ImageLayout.ColorAttachmentOptimal, AccessFlags.TransferReadBit, AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit, colorRange);
        post[4] = Barrier(_deferred.GBufferRT1.Image, ImageLayout.TransferSrcOptimal, ImageLayout.ColorAttachmentOptimal, AccessFlags.TransferReadBit, AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit, colorRange);
        post[5] = Barrier(_deferred.DepthTarget.Image, ImageLayout.TransferSrcOptimal, ImageLayout.DepthStencilAttachmentOptimal, AccessFlags.TransferReadBit, AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit, depthRange);
        _vulkan.Vk.CmdPipelineBarrier(cmd,
            PipelineStageFlags.TransferBit,
            PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit,
            0, 0, null, 0, null, 6, post);
    }

    private static ImageMemoryBarrier Barrier(Image img, ImageLayout oldLayout, ImageLayout newLayout, AccessFlags srcAccess, AccessFlags dstAccess, ImageSubresourceRange range) => new()
    {
        SType = StructureType.ImageMemoryBarrier,
        OldLayout = oldLayout,
        NewLayout = newLayout,
        SrcAccessMask = srcAccess,
        DstAccessMask = dstAccess,
        SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
        DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
        Image = img,
        SubresourceRange = range
    };

    /// <summary>Adds what is behind the sea to the lit picture, which has to be in the General layout, while the g-buffer can be read. After <see cref="Keep"/>,
    /// outside any rendering pass.</summary>
    public void Record(CommandBuffer cmd, uint frame)
    {
        uint set = frame % _frames;
        _program!.Bind(set, 0, _ray.Tlas.Handle);
        _program.Run(cmd, set, Shader, default(Vector4D<int>), (_color!.Width + 7) / 8, (_color.Height + 7) / 8);
    }

    /// <summary>Invalidates resolution-dependent images on swapchain resize (called while device is idle).</summary>
    public void Resize()
    {
        DropPictures();
        _targetsVersion = 0;
    }

    /// <summary>Makes what only the sea needs the first time there is one, and pictures of another size when the window has one.</summary>
    private void Prepare()
    {
        _program ??= _scene.Program(_frames, DescriptorType.CombinedImageSampler, DescriptorType.CombinedImageSampler, DescriptorType.CombinedImageSampler);
        if (_targetsVersion == _deferred.TargetsVersion && _color != null && _color.Width == _deferred.HdrTarget.Width && _color.Height == _deferred.HdrTarget.Height) return;
        // Nothing that was drawn with the old ones may still be under way.
        if (_color != null) _vulkan.Vk.DeviceWaitIdle(_vulkan.Device);
        DropPictures();
        _targetsVersion = _deferred.TargetsVersion;
        var size = _deferred.HdrTarget.Extent;
        _color = new StorageImage(_vulkan, size, _deferred.GBufferRT0.Format);
        _normal = new StorageImage(_vulkan, size, _deferred.GBufferRT1.Format);
        _depth = new VulkanDepthTarget(_vulkan.Vk, _vulkan.Device, _vulkan.PhysicalDevice, size, _deferred.DepthTarget.Format);
        LitScene.Watch(_program, _deferred);
        VulkanRenderTarget[] kept = [_color, _normal, _depth];
        for (uint i = 0; i < kept.Length; i++) _program.Bind(20 + i, kept[i].ImageView, _deferred.GBufferSampler);
        for (uint set = 0; set < _frames; set++)
        {
            // The two after the picture are for steps that this has none of.
            _program.Bind(set, 14, _deferred.HdrTarget);
            _program.Bind(set, 15, _deferred.HdrTarget, _deferred.GBufferSampler);
            _program.Bind(set, 16, _deferred.HdrTarget);
        }
    }

    private void Copy(CommandBuffer cmd, VulkanRenderTarget from, VulkanRenderTarget to, ImageAspectFlags aspect)
    {
        ImageSubresourceLayers layers = new(aspect, 0, 0, 1);
        ImageCopy all = new() { SrcSubresource = layers, DstSubresource = layers, Extent = new Extent3D(from.Width, from.Height, 1) };
        _vulkan.Vk.CmdCopyImage(cmd, from.Image, ImageLayout.TransferSrcOptimal, to.Image, ImageLayout.TransferDstOptimal, 1, &all);
    }

    private void Move(CommandBuffer cmd, VulkanRenderTarget target, ImageLayout from, ImageLayout to, ImageAspectFlags aspect)
    {
        static (PipelineStageFlags Stage, AccessFlags Access) MaskFor(ImageLayout layout, bool isSrc, ImageAspectFlags asp) => layout switch
        {
            ImageLayout.Undefined                    => (PipelineStageFlags.TopOfPipeBit, AccessFlags.None),
            ImageLayout.ColorAttachmentOptimal       => (PipelineStageFlags.ColorAttachmentOutputBit, isSrc ? AccessFlags.ColorAttachmentWriteBit : AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit),
            ImageLayout.DepthStencilAttachmentOptimal => (PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit, isSrc ? AccessFlags.DepthStencilAttachmentWriteBit : AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit),
            ImageLayout.TransferSrcOptimal           => (PipelineStageFlags.TransferBit, AccessFlags.TransferReadBit),
            ImageLayout.TransferDstOptimal           => (PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit),
            ImageLayout.ShaderReadOnlyOptimal        => (PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit),
            ImageLayout.General                      => (PipelineStageFlags.ComputeShaderBit, isSrc ? AccessFlags.ShaderWriteBit : AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit),
            _                                        => (PipelineStageFlags.AllCommandsBit, AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit)
        };
        var (srcStage, srcAccess) = MaskFor(from, isSrc: true, aspect);
        var (dstStage, dstAccess) = MaskFor(to, isSrc: false, aspect);
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier, SrcAccessMask = srcAccess, DstAccessMask = dstAccess, OldLayout = from, NewLayout = to,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored, Image = target.Image, SubresourceRange = new ImageSubresourceRange(aspect, 0, 1, 0, 1)
        };
        _vulkan.Vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
    }

    private void DropPictures()
    {
        foreach (var target in (VulkanRenderTarget?[])[_color, _normal, _depth]) target?.Dispose();
        _color = _normal = null;
        _depth = null;
    }

    public void Dispose()
    {
        _program?.Dispose();
        DropPictures();
    }
}
