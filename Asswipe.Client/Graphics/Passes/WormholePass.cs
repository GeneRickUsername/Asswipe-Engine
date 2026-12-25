using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Wormholes;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>Six views from one point, and what lights what they show.</summary>
/// <param name="SkyUp">The sky straight up, at the horizon and below it.</param>
public readonly record struct WormholeViews(Vector3D<double> From, IReadOnlyList<FarLight> Lights, Vector3 Ambient, Vector3 SkyUp, Vector3 SkyLevel, Vector3 SkyDown)
{
    /// <summary>The light of the whole sky as one color, as <see cref="SkyLight.Radiance"/>.</summary>
    public Vector3 Sky => (SkyUp + SkyLevel) * 0.5f;
}

/// <summary>How a wormhole bends light around it (WormholeRulesPrototype).</summary>
public readonly record struct WormholeLens(float Bend, float Fall, float Radii, float FadeAfter, float Behind);

/// <summary>What is seen through a mouth this frame, or from inside a throat.</summary>
/// <param name="Hole">From the camera's side.</param>
/// <param name="Size">Pixels along one view.</param>
/// <param name="Inside">The camera is in the throat.</param>
/// <param name="Eye">Where in the throat the camera is, or where the throat's views are taken from when it is outside.</param>
/// <param name="Aside">From inside, how far to the left and to the right of the camera those views are taken from (m).</param>
/// <param name="Views">First from the far mouth's middle, or closer to where the camera would come out. Then the near side: from the camera, or
/// from inside the throat as for the far mouth. While someone is in the throat, that comes last: once from outside, and from inside from the
/// left and from the right, for light that comes back around to where it was.</param>
/// <param name="From">Where the camera is, in the space of the near mouth or the throat.</param>
/// <param name="Turn">From the camera's own space to that one: not the same when the camera is aboard a ship or a car.</param>
/// <param name="Aboard">The camera is in another space than the near mouth or the throat.</param>
public readonly record struct WormholeSight(Wormhole Hole, Vector3D<double> From, Quaternion Turn, bool Aboard, int Size, bool Inside, ThroatPlace Eye, double Aside, WormholeLens Lens, IReadOnlyList<WormholeViews> Views)
{
    /// <summary>Whose bounced light there is in one of the views. The near side, seen from the camera, has the camera's, unless that is aboard something. People in a throat have none.</summary>
    public ProbeSide SideOf(int view) => view switch { 0 => ProbeSide.Beyond, 1 => Inside || Aboard ? ProbeSide.Behind : ProbeSide.Camera, _ => ProbeSide.None };
}

/// <summary>
/// Shows the other side of a wormhole (wormhole_light.frag, wormhole_view.frag): the far space is drawn into six views around a
/// point in the far mouth, which get lit, and then every pixel of the near mouth follows its ray through into them. The near side is
/// drawn so too, for the light that the mouth bends into the picture from outside of it.
/// </summary>
public sealed unsafe class WormholePass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private VulkanPipelineManager _pipelines = default!;
    [Dependency] private DeferredRenderPass _deferred = default!;
    [Dependency] private ShadowRenderPass _shadow = default!;
    [Dependency] private BounceLightPass _bounce = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;

    public const int Faces = 6, MostViews = 4, MostSize = 512, MostLights = 16;
    private const float Near = 0.05f, Far = 5000f;
    private const string MarkShader = "Assets/Shaders/wormhole_mark.comp";
    /// <summary>Pixels of the views that ask for bounced light together, along one side. As in wormhole_mark.comp, eight times.</summary>
    private const int MarkGroup = 64;
    /// <summary>A little wider than a right angle, so that the views overlap.</summary>
    private const float Wide = 1.02f;

    // As FaceOf in wormhole.glsl.
    private static readonly (Vector3 Forward, Vector3 Up)[] Ways =
        [(Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitX, Vector3.UnitY), (Vector3.UnitY, Vector3.UnitZ), (-Vector3.UnitY, Vector3.UnitZ), (Vector3.UnitZ, Vector3.UnitY), (-Vector3.UnitZ, Vector3.UnitY)];

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuLight
    {
        public Vector4 Place, Direction, Color, Cone;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuViews
    {
        public fixed float ToFace[Faces * 16];
        public fixed float FromFace[Faces * 16];
        public Vector4 Capture, SkyUp, SkyLevel, SkyDown, Ambient;
        public fixed float Lights[MostLights * 16];
    }

    [System.Runtime.CompilerServices.InlineArray(MostViews)]
    private struct GpuAllViews
    {
        private GpuViews _first;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuHole
    {
        public GpuAllViews Views;
        public Vector4 Near, NearFacing, FarFacing, Far, NearFrom, Forward, Right, Up, Throat, Eye, Lens;
    }

    private VulkanRenderTarget? _rt0, _rt1, _rt2, _lit;
    private VulkanDepthTarget? _depth;
    private StorageImage? _before;
    private VulkanBuffer _holes = null!;
    private ComputeProgram _marker = null!;
    private int _marked;
    private Sampler _smooth;
    private DescriptorPool _pool;
    private DescriptorSet _set;
    private ImageView _sceneDepth;
    private uint _regions = 1;

    /// <summary>What to show this frame, set by WormholeViewSystem. Null when no mouth is in sight.</summary>
    public WormholeSight? Sight { get; set; }
    /// <summary>How many pieces of glass light gets through.</summary>
    public int GlassPasses { get; set; } = GraphicsSettings.UsualGlassPasses;
    /// <summary>Frames in which a mouth was seen through (tests).</summary>
    public long FramesShown { get; private set; }

    public void Initialize(uint framesInFlight)
    {
        _regions = Math.Max(1u, framesInFlight);
        _holes = _buffers.CreateBuffer(_regions * (ulong)sizeof(GpuHole), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        const DescriptorType storage = DescriptorType.StorageBuffer, image = DescriptorType.CombinedImageSampler;
        _marker = new ComputeProgram(_vulkan, 1, (uint)sizeof(Vector4D<int>), storage, storage, storage, storage, storage, image, image, storage);
        VulkanBuffer[] read = [_bounce.Probes, _bounce.Entries, _bounce.Places, _bounce.Trust, _bounce.Asking];
        for (uint i = 0; i < read.Length; i++) _marker.Bind(i, read[i].Handle);
        _marker.Bind(7, _holes.Handle);
        _marker.Load(MarkShader);
    }

    /// <summary>The far space as the camera of a view sees it, for places measured from the point the views are taken from.</summary>
    public static Matrix4X4<double> View(int face)
    {
        var (forward, up) = Ways[face];
        var projection = Matrix4X4.CreatePerspectiveFieldOfView(2.0 * Math.Atan(Wide), 1.0, (double)Near, (double)Far);
        projection.M22 *= -1; // as CameraSystem
        projection = Asswipe.Client.Systems.CameraSystem.ReverseDepth(projection);
        return Matrix4X4.CreateLookAt(default, forward.ToDouble(), up.ToDouble()) * projection;
    }

    /// <summary>Draws the views and lights them. Outside any rendering pass, before the main one; <paramref name="draw"/> draws what
    /// one of the sight's views show into the g-buffer that is bound.</summary>
    public void Record(CommandBuffer cmd, uint frame, bool shadows, float exposure, Action<WormholeViews, Matrix4X4<double>> draw)
    {
        if (Sight is not { } sight || !Prepare()) return;
        var vk = _vulkan.Vk;
        Write(sight, frame, shadows, exposure);

        var depthAspect = FoxPipelineFactory.GetDepthAspectFlags(_depth!.Format);
        VulkanRenderTarget[] colors = [_rt0!, _rt1!, _rt2!];
        foreach (var target in colors) VulkanBarrierHelper.TransitionImageLayout(vk, cmd, target.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _depth.Image, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal, depthAspect);

        var area = new Rect2D { Extent = new Extent2D((uint)sight.Size * 3, (uint)(sight.Size * 2 * sight.Views.Count)) };
        RenderingAttachmentInfo* attachments = stackalloc RenderingAttachmentInfo[3];
        for (int i = 0; i < 3; i++) attachments[i] = Attachment(colors[i].ImageView, ImageLayout.ColorAttachmentOptimal);
        var depth = Attachment(_depth.ImageView, ImageLayout.DepthStencilAttachmentOptimal);
        RenderingInfo info = new() { SType = StructureType.RenderingInfo, RenderArea = area, LayerCount = 1, ColorAttachmentCount = 3, PColorAttachments = attachments, PDepthAttachment = &depth };
        vk.CmdBeginRendering(cmd, &info);
        for (int i = 0; i < sight.Views.Count; i++)
            for (int face = 0; face < Faces; face++)
            {
                Look(cmd, face % 3 * sight.Size, (face / 3 + i * 2) * sight.Size, (uint)sight.Size, (uint)sight.Size);
                draw(sight.Views[i], View(face));
            }
        vk.CmdEndRendering(cmd);

        foreach (var target in colors) VulkanBarrierHelper.TransitionImageLayout(vk, cmd, target.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _depth.Image, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, depthAspect);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _lit!.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        Look(cmd, 0, 0, area.Extent.Width, area.Extent.Height);
        var lit = Attachment(_lit.ImageView, ImageLayout.ColorAttachmentOptimal);
        info = new() { SType = StructureType.RenderingInfo, RenderArea = area, LayerCount = 1, ColorAttachmentCount = 1, PColorAttachments = &lit };
        Fill(cmd, info, "wormhole_light", frame, withScene: true);
        if (_bounce.Enabled) Mark(cmd, frame, sight.Size);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _lit.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);

        var whole = _vulkan.PrimaryTarget.Swapchain.Extent;
        Look(cmd, 0, 0, whole.Width, whole.Height);
    }

    /// <summary>Asks for the bounced light that the views need, which is there a few frames later.</summary>
    private void Mark(CommandBuffer cmd, uint frame, int size)
    {
        var (at, room) = _bounce.AskBeyond(frame);
        static uint Groups(int pixels) => (uint)(pixels + MarkGroup - 1) / MarkGroup;
        _marker.Run(cmd, 0, MarkShader, new Vector4D<int>((int)(frame % _regions), at, room, _marked++), Groups(size * 3), Groups(size * 4));
        MemoryBarrier barrier = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.HostReadBit };
        _vulkan.Vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.HostBit, 0, 1, &barrier, 0, null, 0, null);
    }

    /// <summary>Fills the near mouth in the lit picture, where nothing is in front of it, and bends what is around it. Outside any rendering pass, while the picture can be
    /// drawn to and the depth be read.</summary>
    public void Show(CommandBuffer cmd, uint frame)
    {
        if (Sight == null || _set.Handle == 0) return;
        var picture = Attachment(_deferred.HdrTarget.ImageView, ImageLayout.ColorAttachmentOptimal) with { LoadOp = AttachmentLoadOp.Load };
        // The picture as it was before, to bend.
        var before = _before!;
        _deferred.HdrTarget.Move(cmd, ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferSrcOptimal);
        before.Move(cmd, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
        ImageSubresourceLayers layer = new(ImageAspectFlags.ColorBit, 0, 0, 1);
        ImageCopy copy = new() { SrcSubresource = layer, DstSubresource = layer, Extent = new Extent3D(before.Width, before.Height, 1) };
        _vulkan.Vk.CmdCopyImage(cmd, _deferred.HdrTarget.Image, ImageLayout.TransferSrcOptimal, before.Image, ImageLayout.TransferDstOptimal, 1, &copy);
        before.Move(cmd, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
        _deferred.HdrTarget.Move(cmd, ImageLayout.TransferSrcOptimal, ImageLayout.ColorAttachmentOptimal);
        RenderingInfo info = new()
        {
            SType = StructureType.RenderingInfo, RenderArea = new Rect2D { Extent = _vulkan.PrimaryTarget.Swapchain.Extent }, LayerCount = 1, ColorAttachmentCount = 1, PColorAttachments = &picture
        };
        Fill(cmd, info, "wormhole_view", frame, withScene: false);
        FramesShown++;
    }

    private void Fill(CommandBuffer cmd, RenderingInfo info, string shader, uint frame, bool withScene)
    {
        var vk = _vulkan.Vk;
        var pipeline = _pipelines.GetPipeline(shader);
        DescriptorSet* sets = stackalloc DescriptorSet[2];
        sets[0] = _set;
        if (withScene) sets[1] = _shadow.ShadowDescriptorSets[_vulkan.PrimaryTarget.Swapchain.CurrentFrame];
        var push = new Vector4D<int>((int)(frame % _regions), 0, 0, 0);
        vk.CmdBeginRendering(cmd, &info);
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, withScene ? 2u : 1u, sets, 0, null);
        vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, 16, &push);
        vk.CmdDraw(cmd, 3, 1, 0, 0);
        vk.CmdEndRendering(cmd);
    }

    private void Look(CommandBuffer cmd, int x, int y, uint width, uint height)
    {
        Viewport viewport = new() { X = x, Y = y, Width = width, Height = height, MinDepth = 0f, MaxDepth = 1f };
        Rect2D scissor = new() { Offset = new Offset2D(x, y), Extent = new Extent2D(width, height) };
        _vulkan.Vk.CmdSetViewport(cmd, 0, 1, &viewport);
        _vulkan.Vk.CmdSetScissor(cmd, 0, 1, &scissor);
    }

    // Cleared to nothing, which is also as far as reversed depth goes.
    private static RenderingAttachmentInfo Attachment(ImageView view, ImageLayout layout) =>
        new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store };

    private void Write(in WormholeSight sight, uint frame, bool shadows, float exposure)
    {
        static Vector4 Turned(Quaternion q) => new(q.X, q.Y, q.Z, q.W);
        var hole = sight.Hole;
        GpuHole gpu = default;
        for (int i = 0; i < sight.Views.Count; i++) gpu.Views[i] = Of(sight.Views[i], sight.SideOf(i), sight.Size, shadows, GlassPasses);
        float high = MathF.Tan(RenderFrameContext.CameraFovY / 2f);
        gpu.Near = new Vector4((hole.Near.Center - sight.From).ToFloat(), (float)hole.Radius);
        gpu.Far = new Vector4((hole.Far.Center - sight.Views[0].From).ToFloat(), sight.Lens.Behind);
        gpu.NearFrom = new Vector4((hole.Near.Center - sight.Views[1].From).ToFloat(), (float)WormholeThroat.Sunk(hole));
        (gpu.NearFacing, gpu.FarFacing) = (Turned(hole.Near.Facing), Turned(hole.Far.Facing));
        gpu.Forward = new Vector4(Vector3.Transform(RenderFrameContext.CameraForward, sight.Turn), RenderFrameContext.CameraNear);
        gpu.Right = new Vector4(Vector3.Transform(RenderFrameContext.CameraRight, sight.Turn) * high * RenderFrameContext.CameraAspect, RenderFrameContext.CameraFar);
        gpu.Up = new Vector4(Vector3.Transform(RenderFrameContext.CameraUp, sight.Turn) * high, exposure);
        gpu.Throat = new Vector4((float)hole.Length, sight.Inside ? 1f : 0f, sight.Views.Count > 2 ? (float)WormholeThroat.Sunk(hole) : -1f, (float)sight.Aside);
        gpu.Eye = new Vector4((float)sight.Eye.Side, (float)sight.Eye.Up, (float)sight.Eye.Depth, hole.Flipped ? -1f : 1f);
        gpu.Lens = new Vector4(sight.Lens.Bend, sight.Lens.Fall, sight.Lens.Radii, sight.Lens.FadeAfter);
        _holes.GetMappedSpan<GpuHole>()[(int)(frame % _regions)] = gpu;
    }

    private static GpuViews Of(in WormholeViews views, ProbeSide side, int size, bool shadows, int glassPasses)
    {
        GpuViews gpu = default;
        for (int face = 0; face < Faces; face++)
        {
            var here = View(face).ToFloat();
            Matrix4x4.Invert(here, out var back);
            ((Matrix4x4*)gpu.ToFace)[face] = here;
            ((Matrix4x4*)gpu.FromFace)[face] = back;
        }
        gpu.Capture = new Vector4(views.From.ToFloat(), size);
        int lights = Math.Min(views.Lights.Count, MostLights);
        gpu.SkyUp = new Vector4(views.SkyUp, lights);
        gpu.SkyLevel = new Vector4(views.SkyLevel, glassPasses);
        gpu.SkyDown = new Vector4(views.SkyDown, (float)side);
        gpu.Ambient = new Vector4(views.Ambient, shadows ? 1f : 0f);
        for (int i = 0; i < lights; i++)
        {
            var light = views.Lights[i];
            ((GpuLight*)gpu.Lights)[i] = new GpuLight
            {
                Place = new Vector4(light.Place, light.Kind), Direction = new Vector4(light.Direction, light.Range), Color = new Vector4(light.Color, 0f), Cone = new Vector4(light.Inner, light.Outer, 0f, 0f)
            };
        }
        return gpu;
    }

    /// <summary>Makes what only a wormhole needs the first time there is one.</summary>
    private bool Prepare()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        if (_set.Handle == 0)
        {
            if (!_pipelines.DescriptorSetLayouts.TryGetValue("wormhole", out var layout)) return false;
            var size = new Extent2D(MostSize * 3, MostSize * 2 * MostViews);
            VulkanRenderTarget Target(Format format) => new(vk, device, _vulkan.PhysicalDevice, size, format);
            (_rt0, _rt1, _rt2, _lit) = (Target(Format.R8G8B8A8Unorm), Target(Format.R8G8B8A8Unorm), Target(Format.R8G8B8A8Unorm), Target(DeferredRenderPass.HdrFormat));
            _depth = new VulkanDepthTarget(vk, device, _vulkan.PhysicalDevice, size, _vulkan.FindDepthFormat());
            SamplerCreateInfo smooth = new()
            {
                SType = StructureType.SamplerCreateInfo, MagFilter = Filter.Linear, MinFilter = Filter.Linear, MipmapMode = SamplerMipmapMode.Nearest,
                AddressModeU = SamplerAddressMode.ClampToEdge, AddressModeV = SamplerAddressMode.ClampToEdge, AddressModeW = SamplerAddressMode.ClampToEdge
            };
            if (vk.CreateSampler(device, &smooth, null, out _smooth) != Result.Success) throw new Exception("[WormholePass] Failed to create the sampler.");
            DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[2];
            sizes[0] = new() { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 8 };
            sizes[1] = new() { Type = DescriptorType.StorageBuffer, DescriptorCount = 7 };
            DescriptorPoolCreateInfo pool = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 2, PPoolSizes = sizes };
            if (vk.CreateDescriptorPool(device, &pool, null, out _pool) != Result.Success) throw new Exception("[WormholePass] Failed to create the descriptor pool.");
            DescriptorSetAllocateInfo alloc = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = 1, PSetLayouts = &layout };
            if (vk.AllocateDescriptorSets(device, &alloc, out _set) != Result.Success) throw new Exception("[WormholePass] Failed to allocate the descriptor set.");
            ImageView[] views = [_rt0.ImageView, _rt1.ImageView, _rt2.ImageView, _depth.ImageView, _lit.ImageView, _lit.ImageView];
            for (uint i = 0; i < views.Length; i++) Bind(i, views[i], i == 4 ? _smooth : _deferred.GBufferSampler);
            Bind(7, _holes);
            Bind(9, _ray.Hits.Buffer);
            VulkanBuffer[] light = [_bounce.Probes, _bounce.Entries, _bounce.Places, _bounce.Trust];
            for (uint i = 0; i < light.Length; i++) Bind(10 + i, light[i]);
            Bind(14, _bounce.Mouths);
            _marker.Bind(5, _depth.ImageView, _deferred.GBufferSampler);
            _marker.Bind(6, _rt1.ImageView, _deferred.GBufferSampler);
        }
        if (_sceneDepth.Handle != _deferred.DepthTarget.ImageView.Handle)
        {
            // The window has another size now. Nothing that was drawn with the old one is still under way.
            vk.DeviceWaitIdle(device);
            Bind(6, _sceneDepth = _deferred.DepthTarget.ImageView, _deferred.GBufferSampler);
            _before?.Dispose();
            _before = new StorageImage(_vulkan, _deferred.HdrTarget.Extent, DeferredRenderPass.HdrFormat);
            Bind(8, _before.ImageView, _smooth);
        }
        return true;
    }

    private void Bind(uint binding, ImageView view, Sampler sampler)
    {
        DescriptorImageInfo image = new() { Sampler = sampler, ImageView = view, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        WriteDescriptorSet write = new() { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = binding, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &image };
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);
    }

    private void Bind(uint binding, VulkanBuffer buffer)
    {
        DescriptorBufferInfo info = new() { Buffer = buffer.Handle, Offset = 0, Range = Vk.WholeSize };
        WriteDescriptorSet write = new() { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = binding, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &info };
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);
    }

    public void Dispose()
    {
        _marker?.Dispose();
        foreach (var target in (VulkanRenderTarget?[])[_rt0, _rt1, _rt2, _lit, _depth, _before]) target?.Dispose();
        if (_smooth.Handle != 0) _vulkan.Vk.DestroySampler(_vulkan.Device, _smooth, null);
        if (_pool.Handle != 0) _vulkan.Vk.DestroyDescriptorPool(_vulkan.Device, _pool, null);
        _holes?.Dispose();
    }
}
