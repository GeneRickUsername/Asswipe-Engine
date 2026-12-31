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

    /// <summary>Copies the g-buffer, which is being drawn to. Outside any rendering pass.</summary>
    public void Keep(CommandBuffer cmd)
    {
        Prepare();
        const ImageLayout drawn = ImageLayout.ColorAttachmentOptimal, from = ImageLayout.TransferSrcOptimal, to = ImageLayout.TransferDstOptimal, read = ImageLayout.ShaderReadOnlyOptimal;
        const ImageLayout depthDrawn = ImageLayout.DepthStencilAttachmentOptimal;
        var aspect = FoxPipelineFactory.GetDepthAspectFlags(_depth!.Format);
        (VulkanRenderTarget From, VulkanRenderTarget To)[] colors = [(_deferred.GBufferRT0, _color!), (_deferred.GBufferRT1, _normal!)];
        foreach (var (source, copy) in colors)
        {
            Move(cmd, source, drawn, from, ImageAspectFlags.ColorBit);
            Move(cmd, copy, ImageLayout.Undefined, to, ImageAspectFlags.ColorBit);
            Copy(cmd, source, copy, ImageAspectFlags.ColorBit);
            Move(cmd, copy, to, read, ImageAspectFlags.ColorBit);
            Move(cmd, source, from, drawn, ImageAspectFlags.ColorBit);
        }
        Move(cmd, _deferred.DepthTarget, depthDrawn, from, aspect);
        Move(cmd, _depth, ImageLayout.Undefined, to, aspect);
        Copy(cmd, _deferred.DepthTarget, _depth, ImageAspectFlags.DepthBit);
        Move(cmd, _depth, to, read, aspect);
        Move(cmd, _deferred.DepthTarget, from, depthDrawn, aspect);
    }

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
