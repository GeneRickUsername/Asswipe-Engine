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
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;
    [Dependency] private BounceLightPass _light = default!;
    [Dependency] private AtmospherePass _atmosphere = default!;
    [Dependency] private SurfaceLightingLut _lut = default!;
    [Dependency] private EffectViewBuffer _view = default!;
    [Dependency] private DeferredRenderPass _deferred = default!;

    private const string LookShader = "Assets/Shaders/glass.comp", ShowShader = "Assets/Shaders/glass_show.comp";

    private ComputeProgram? _program;
    private VulkanRenderTarget? _normal, _color;
    private VulkanDepthTarget? _depth;
    private StorageImage? _seen;
    private ImageView _sceneDepth;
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
        _program!.Bind(set, 0, _ray.Tlas.Handle);
        _program.Run(cmd, set, LookShader, default(Vector4D<int>), across, down);
        _program.Run(cmd, set, ShowShader, default(Vector4D<int>), across, down);
    }

    /// <summary>Makes what only glass needs the first time there is some, and pictures of another size when the window has one.</summary>
    private void Prepare(CommandBuffer cmd)
    {
        if (_program == null) MakeProgram();
        if (_sceneDepth.Handle == _deferred.DepthTarget.ImageView.Handle) return;
        // Nothing that was drawn with the old ones may still be under way.
        _vulkan.Vk.DeviceWaitIdle(_vulkan.Device);
        DropPictures();
        _sceneDepth = _deferred.DepthTarget.ImageView;
        var size = _deferred.HdrTarget.Extent;
        _normal = new VulkanRenderTarget(_vulkan.Vk, _vulkan.Device, _vulkan.PhysicalDevice, size, Format.R16G16B16A16Sfloat);
        _color = new VulkanRenderTarget(_vulkan.Vk, _vulkan.Device, _vulkan.PhysicalDevice, size, Format.R8G8B8A8Unorm);
        _depth = new VulkanDepthTarget(_vulkan.Vk, _vulkan.Device, _vulkan.PhysicalDevice, size, _vulkan.FindDepthFormat());
        _seen = new StorageImage(_vulkan, size, DeferredRenderPass.HdrFormat);
        _seen.Clear(cmd);
        (uint Binding, ImageView View)[] read =
        [
            (8, _sceneDepth), (9, _deferred.GBufferRT0.ImageView), (10, _deferred.GBufferRT1.ImageView), (11, _deferred.GBufferRT2.ImageView),
            (20, _normal.ImageView), (21, _color.ImageView), (22, _depth.ImageView)
        ];
        foreach (var (binding, view) in read) _program!.Bind(binding, view, _deferred.GBufferSampler);
        for (uint set = 0; set < _frames; set++)
        {
            _program!.Bind(set, 14, _deferred.HdrTarget);
            _program.Bind(set, 15, _seen, _deferred.GBufferSampler);
            _program.Bind(set, 16, _seen);
        }
    }

    /// <summary>The first 20 bindings are those of <see cref="ReflectionPass"/>.</summary>
    private void MakeProgram()
    {
        const DescriptorType storage = DescriptorType.StorageBuffer, uniform = DescriptorType.UniformBuffer, read = DescriptorType.CombinedImageSampler, write = DescriptorType.StorageImage;
        _program = new ComputeProgram(_vulkan, _frames, (uint)sizeof(Vector4D<int>), DescriptorType.AccelerationStructureKhr, storage, uniform, storage, storage, storage, storage, storage,
            read, read, read, read, uniform, storage, write, read, write, storage, storage, storage, read, read, read);
        _program.Bind(1, _buffers.LightBuffer, _buffers.LightBufferSize);
        _program.Bind(2, _buffers.CountsBuffer, _buffers.CountsBufferSize > 0 ? _buffers.CountsBufferSize : (ulong)sizeof(LightCounts));
        VulkanBuffer[] rest = [_light.Probes, _light.Entries, _light.Places, _light.Trust, _ray.Hits.Buffer];
        for (uint i = 0; i < rest.Length; i++) _program.Bind(3 + i, rest[i].Handle);
        _program.Bind(12, _lut.Buffer.Handle, SurfaceLightingLut.Size);
        _program.Bind(13, _view.Buffer.Handle);
        _program.Bind(17, _atmosphere.Params.Handle);
        _program.Bind(18, _atmosphere.Transmittance.Handle);
        _program.Bind(19, _atmosphere.Sky.Handle);
    }

    private void DropPictures()
    {
        foreach (var target in (VulkanRenderTarget?[])[_normal, _color, _depth, _seen]) target?.Dispose();
    }

    public void Dispose()
    {
        _program?.Dispose();
        DropPictures();
    }
}
