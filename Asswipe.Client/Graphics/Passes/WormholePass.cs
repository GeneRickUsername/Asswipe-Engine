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

/// <summary>Lighting and sky data around one side of a wormhole.</summary>
/// <param name="SkyUp">The sky straight up, at the horizon and below it.</param>
/// <param name="SkyAxis">Planet radial up unit vector for this side's horizon (or +Y in space).</param>
public readonly record struct WormholeViews(Vector3D<double> From, IReadOnlyList<FarLight> Lights, Vector3 Ambient, Vector3 SkyUp, Vector3 SkyLevel, Vector3 SkyDown, Vector3 SkyAxis)
{
    /// <summary>The light of the whole sky as one color, as <see cref="SkyLight.Radiance"/>.</summary>
    public Vector3 Sky => (SkyUp + SkyLevel) * 0.5f;
}

/// <summary>How a wormhole bends light around it (WormholeRulesPrototype).</summary>
public readonly record struct WormholeLens(float Bend, float Fall, float Radii, float FadeAfter, float Behind);

/// <summary>What is seen through a mouth this frame, or from inside a throat.</summary>
/// <param name="Hole">From the camera's side.</param>
/// <param name="Size">Approximate screen-coverage metric (used by BounceLightSystem for probe density).</param>
/// <param name="Inside">The camera is in the throat.</param>
/// <param name="Eye">Where in the throat the camera is.</param>
/// <param name="Aside">Throat circumference quarter-offset (kept for signature compatibility).</param>
/// <param name="Views">Index 0: Far universe lighting; Index 1: Near universe lighting; optional Index 2+: throat ambient.</param>
/// <param name="From">Where the camera is, in the space of the near mouth or the throat.</param>
/// <param name="Turn">From the camera's own space to that one: not the same when the camera is aboard a ship or a car.</param>
/// <param name="Aboard">The camera is in another space than the near mouth or the throat.</param>
public readonly record struct WormholeSight(Wormhole Hole, Vector3D<double> From, Quaternion Turn, bool Aboard, int Size, bool Inside, ThroatPlace Eye, double Aside, WormholeLens Lens, IReadOnlyList<WormholeViews> Views)
{
    /// <summary>Whose bounced light there is in one of the sides.</summary>
    public ProbeSide SideOf(int view) => view switch { 0 => ProbeSide.Beyond, 1 => Inside || Aboard ? ProbeSide.Behind : ProbeSide.Camera, _ => ProbeSide.None };
}

/// <summary>
/// True 4D Curved-Space Morris-Thorne / Ellis TLAS Ray-Traced Wormhole pass (<c>wormhole_view.frag</c>, <see cref="Wormhole4D"/>).
/// Zero cubemaps and zero extra G-buffer scene renders: uploads the 4D metric + lighting parameters in O(1) and integrates exact
/// 4D curved geodesics directly against the live Vulkan hardware TLAS (<c>u_Scene</c>) across Near space, the curved 4D throat's
/// local-origin space, and Far space.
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

    public const int MostSize = 512, MostLights = 16;

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuLight
    {
        public Vector4 Place, Direction, Color, Cone;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuSideLighting
    {
        public Vector4 SkyUp, SkyLevel, SkyDown, Ambient, SkyAxis;
        public fixed float Lights[MostLights * 16];
    }

    [System.Runtime.CompilerServices.InlineArray(2)]
    private struct GpuTwoSides
    {
        private GpuSideLighting _first;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuHole
    {
        public GpuTwoSides Sides;
        public Vector4 NearCenter, FarCenter, ThroatCenter, NearFacing, FarFacing;
        public Vector4 CameraWorld, Forward, Right, Up, Throat, Eye, Lens, ThroatAmbient;
    }

    private StorageImage? _before;
    private StorageImage? _halfColor;
    private VulkanBuffer _holes = null!;
    private Sampler _smooth;
    private DescriptorPool _pool;
    private DescriptorSet _set;
    private DescriptorSet _upsampleSet;
    private ulong _targetsVersion;
    private uint _regions = 1;

    /// <summary>What to show this frame, set by WormholeSightSystem. Null when no mouth is in sight.</summary>
    public WormholeSight? Sight { get; set; }
    /// <summary>How many pieces of glass light gets through.</summary>
    public int GlassPasses { get; set; } = GraphicsSettings.UsualGlassPasses;
    /// <summary>Frames in which a mouth was seen through (tests).</summary>
    public long FramesShown { get; private set; }

    public void Initialize(uint framesInFlight)
    {
        _regions = Math.Max(1u, framesInFlight);
        _holes = _buffers.CreateBuffer(_regions * (ulong)sizeof(GpuHole), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
    }

    /// <summary>Uploads the 4D wormhole metric &amp; lighting SSBO for this frame (zero cubemaps, zero extra scene draws!).</summary>
    public void Record(CommandBuffer cmd, uint frame, bool shadows, float exposure)
    {
        if (Sight is not { } sight || !Prepare()) return;
        Write(sight, frame, shadows, exposure);
    }

    /// <summary>
    /// Integrates 4D curved-space geodesics through the wormhole against the live Vulkan TLAS (<c>u_Scene</c>) and blends
    /// into the HDR picture. Uses tight screen-space scissor culling when distant, and adaptive half-resolution RT +
    /// full-resolution depth-aware upsampling when close to or inside the throat (4x fewer rays with razor-sharp foreground edges).
    /// </summary>
    public void Show(CommandBuffer cmd, uint frame)
    {
        if (Sight is not { } sight || _set.Handle == 0) return;
        if (_before == null || _before.Width != _deferred.HdrTarget.Width || _before.Height != _deferred.HdrTarget.Height) return;

        var fullExtent = _deferred.HdrTarget.Extent;
        var fullRect = ComputeScreenRect(sight, fullExtent);
        if (fullRect.Extent.Width == 0 || fullRect.Extent.Height == 0) return;

        // Snapshot HDR picture before wormhole for seamless outer lensing halo blend & near-side sky reuse.
        var before = _before!;
        _deferred.HdrTarget.Move(cmd, ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferSrcOptimal);
        before.Move(cmd, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
        ImageSubresourceLayers layer = new(ImageAspectFlags.ColorBit, 0, 0, 1);
        ImageCopy copy = new() { SrcSubresource = layer, DstSubresource = layer, Extent = new Extent3D(before.Width, before.Height, 1) };
        _vulkan.Vk.CmdCopyImage(cmd, _deferred.HdrTarget.Image, ImageLayout.TransferSrcOptimal, before.Image, ImageLayout.TransferDstOptimal, 1, &copy);
        before.Move(cmd, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
        _deferred.HdrTarget.Move(cmd, ImageLayout.TransferSrcOptimal, ImageLayout.ColorAttachmentOptimal);

        float coverage = (float)((double)fullRect.Extent.Width * fullRect.Extent.Height / Math.Max(1.0, (double)fullExtent.Width * fullExtent.Height));
        VulkanPipelineBuilder? upsamplePipeline = null;
        bool useHalf = _halfColor != null && _upsampleSet.Handle != 0
            && (sight.Inside || coverage >= 0.22f)
            && _pipelines.TryGetPipeline("wormhole_upsample", out upsamplePipeline);

        var vk = _vulkan.Vk;
        var pipeline = _pipelines.GetPipeline("wormhole_view");
        DescriptorSet* sets = stackalloc DescriptorSet[2];
        sets[0] = _set;
        sets[1] = _shadow.ShadowDescriptorSets[_vulkan.PrimaryTarget.Swapchain.CurrentFrame];

        Viewport fullViewport = new(0f, 0f, fullExtent.Width, fullExtent.Height, 0f, 1f);
        Rect2D wholeScreen = new(default, fullExtent);

        if (useHalf)
        {
            var half = _halfColor!;
            var halfExtent = half.Extent;
            int hx0 = Math.Clamp((fullRect.Offset.X / 2) - 1, 0, (int)halfExtent.Width);
            int hy0 = Math.Clamp((fullRect.Offset.Y / 2) - 1, 0, (int)halfExtent.Height);
            int hx1 = Math.Clamp(((fullRect.Offset.X + (int)fullRect.Extent.Width + 1) / 2) + 1, hx0, (int)halfExtent.Width);
            int hy1 = Math.Clamp(((fullRect.Offset.Y + (int)fullRect.Extent.Height + 1) / 2) + 1, hy0, (int)halfExtent.Height);
            Rect2D halfRect = new(new Offset2D(hx0, hy0), new Extent2D((uint)Math.Max(1, hx1 - hx0), (uint)Math.Max(1, hy1 - hy0)));
            Viewport halfViewport = new(0f, 0f, halfExtent.Width, halfExtent.Height, 0f, 1f);

            // 1. Trace 4D curved geodesics at half resolution (4x fewer rays!) into premultiplied _halfColor.
            half.Move(cmd, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
            var halfAttach = Attachment(half.ImageView, ImageLayout.ColorAttachmentOptimal);
            RenderingInfo halfInfo = new()
            {
                SType = StructureType.RenderingInfo,
                RenderArea = halfRect,
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &halfAttach
            };
            var halfPush = new Vector4D<int>((int)(frame % _regions), 1, 0, 0);
            vk.CmdBeginRendering(cmd, &halfInfo);
            vk.CmdSetViewport(cmd, 0, 1, &halfViewport);
            vk.CmdSetScissor(cmd, 0, 1, &halfRect);
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);
            vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 2u, sets, 0, null);
            vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, 16, &halfPush);
            vk.CmdDraw(cmd, 3, 1, 0, 0);
            vk.CmdEndRendering(cmd);
            half.Move(cmd, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);

            // 2. Full-resolution depth-aware composite onto HDR target (keeps foreground hands/guns/characters razor-sharp!).
            var picture = Attachment(_deferred.HdrTarget.ImageView, ImageLayout.ColorAttachmentOptimal) with { LoadOp = AttachmentLoadOp.Load };
            RenderingInfo upInfo = new()
            {
                SType = StructureType.RenderingInfo,
                RenderArea = fullRect,
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &picture
            };
            DescriptorSet upSet = _upsampleSet;
            var upPush = new Vector4D<int>((int)(frame % _regions), 0, 0, 0);
            vk.CmdBeginRendering(cmd, &upInfo);
            vk.CmdSetViewport(cmd, 0, 1, &fullViewport);
            vk.CmdSetScissor(cmd, 0, 1, &fullRect);
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, upsamplePipeline.Pipeline);
            vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, upsamplePipeline.PipelineLayout, 0, 1u, &upSet, 0, null);
            vk.CmdPushConstants(cmd, upsamplePipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, 16, &upPush);
            vk.CmdDraw(cmd, 3, 1, 0, 0);
            vk.CmdEndRendering(cmd);
        }
        else
        {
            var picture = Attachment(_deferred.HdrTarget.ImageView, ImageLayout.ColorAttachmentOptimal) with { LoadOp = AttachmentLoadOp.Load };
            RenderingInfo info = new()
            {
                SType = StructureType.RenderingInfo,
                RenderArea = fullRect,
                LayerCount = 1,
                ColorAttachmentCount = 1,
                PColorAttachments = &picture
            };
            var push = new Vector4D<int>((int)(frame % _regions), 0, 0, 0);
            vk.CmdBeginRendering(cmd, &info);
            vk.CmdSetViewport(cmd, 0, 1, &fullViewport);
            vk.CmdSetScissor(cmd, 0, 1, &fullRect);
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);
            vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 2u, sets, 0, null);
            vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, 16, &push);
            vk.CmdDraw(cmd, 3, 1, 0, 0);
            vk.CmdEndRendering(cmd);
        }

        // Restore full-screen viewport & scissor so downstream passes never inherit a cropped rect.
        vk.CmdSetViewport(cmd, 0, 1, &fullViewport);
        vk.CmdSetScissor(cmd, 0, 1, &wholeScreen);
        FramesShown++;
    }

    private static Rect2D ComputeScreenRect(in WormholeSight sight, Extent2D extent)
    {
        if (extent.Width == 0 || extent.Height == 0) return default;
        if (sight.Inside) return new Rect2D(default, extent);

        float a = (float)sight.Hole.Radius;
        float lensMaxR = a * Math.Clamp(sight.Lens.Radii, 3.0f, 3.8f) * 1.04f;
        Vector3 toMouth = (sight.Hole.Near.Center - sight.From).ToFloat();
        float camDist = toMouth.Length();
        if (camDist <= lensMaxR * 1.02f) return new Rect2D(default, extent);

        Vector3 fwd = Vector3.Transform(RenderFrameContext.CameraForward, sight.Turn);
        Vector3 right = Vector3.Transform(RenderFrameContext.CameraRight, sight.Turn);
        Vector3 up = Vector3.Transform(RenderFrameContext.CameraUp, sight.Turn);
        float cz = Vector3.Dot(toMouth, fwd);
        if (cz + lensMaxR <= 0.01f) return default;

        float cx = Vector3.Dot(toMouth, right);
        float cy = Vector3.Dot(toMouth, up);
        float tanY = MathF.Max(1e-4f, MathF.Tan(RenderFrameContext.CameraFovY * 0.5f));
        float tanX = MathF.Max(1e-4f, tanY * RenderFrameContext.CameraAspect);

        static void ProjectAxis(float c, float z, float r, float tanHalf, out float ndcMin, out float ndcMax)
        {
            float dist = MathF.Sqrt(c * c + z * z);
            if (dist <= r * 1.001f) { ndcMin = -1f; ndcMax = 1f; return; }
            float theta = MathF.Atan2(c, z);
            float half = MathF.Asin(Math.Clamp(r / dist, 0f, 0.9999f));
            float aMin = theta - half;
            float aMax = theta + half;
            ndcMin = aMin <= -MathF.PI * 0.49f ? -1f : Math.Clamp(MathF.Tan(aMin) / tanHalf, -1f, 1f);
            ndcMax = aMax >= MathF.PI * 0.49f ? 1f : Math.Clamp(MathF.Tan(aMax) / tanHalf, -1f, 1f);
            if (ndcMin > ndcMax) { ndcMin = -1f; ndcMax = 1f; }
        }

        ProjectAxis(cx, cz, lensMaxR, tanX, out float ndcMinX, out float ndcMaxX);
        ProjectAxis(cy, cz, lensMaxR, tanY, out float ndcMinUp, out float ndcMaxUp);

        // Screen Y increases downward: uv.y = 0.5 * (1 - ndcUp)
        float uvMinX = 0.5f * (ndcMinX + 1f);
        float uvMaxX = 0.5f * (ndcMaxX + 1f);
        float uvMinY = 0.5f * (1f - ndcMaxUp);
        float uvMaxY = 0.5f * (1f - ndcMinUp);

        int pad = 8;
        int x0 = Math.Clamp((int)MathF.Floor(uvMinX * extent.Width) - pad, 0, (int)extent.Width);
        int y0 = Math.Clamp((int)MathF.Floor(uvMinY * extent.Height) - pad, 0, (int)extent.Height);
        int x1 = Math.Clamp((int)MathF.Ceiling(uvMaxX * extent.Width) + pad, x0, (int)extent.Width);
        int y1 = Math.Clamp((int)MathF.Ceiling(uvMaxY * extent.Height) + pad, y0, (int)extent.Height);
        return new Rect2D(new Offset2D(x0, y0), new Extent2D((uint)(x1 - x0), (uint)(y1 - y0)));
    }

    private static RenderingAttachmentInfo Attachment(ImageView view, ImageLayout layout) =>
        new() { SType = StructureType.RenderingAttachmentInfo, ImageView = view, ImageLayout = layout, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store };

    private void Write(in WormholeSight sight, uint frame, bool shadows, float exposure)
    {
        static Vector4 Turned(Quaternion q) => new(q.X, q.Y, q.Z, q.W);
        var hole = sight.Hole;
        GpuHole gpu = default;
        if (sight.Views.Count > 0) gpu.Sides[0] = PackSide(sight.Views[0], sight.SideOf(0), shadows, GlassPasses);
        if (sight.Views.Count > 1) gpu.Sides[1] = PackSide(sight.Views[1], sight.SideOf(1), shadows, GlassPasses);

        float high = MathF.Tan(RenderFrameContext.CameraFovY / 2f);
        gpu.NearCenter = new Vector4(hole.Near.Center.ToFloat(), (float)hole.Radius);
        gpu.FarCenter = new Vector4(hole.Far.Center.ToFloat(), sight.Lens.Behind);
        gpu.ThroatCenter = new Vector4(hole.Throat.ToFloat(), (float)WormholeThroat.Sunk(hole));
        gpu.NearFacing = Turned(hole.Near.Facing);
        gpu.FarFacing = Turned(hole.Far.Facing);
        gpu.CameraWorld = new Vector4(sight.From.ToFloat(), hole.HasThroat ? 1f : 0f);
        gpu.Forward = new Vector4(Vector3.Transform(RenderFrameContext.CameraForward, sight.Turn), RenderFrameContext.CameraNear);
        gpu.Right = new Vector4(Vector3.Transform(RenderFrameContext.CameraRight, sight.Turn) * high * RenderFrameContext.CameraAspect, RenderFrameContext.CameraFar);
        gpu.Up = new Vector4(Vector3.Transform(RenderFrameContext.CameraUp, sight.Turn) * high, exposure);
        gpu.Throat = new Vector4((float)hole.Length, sight.Inside ? 1f : 0f, sight.Views.Count > 2 ? 1f : 0f, hole.Flipped ? -1f : 1f);
        gpu.Eye = new Vector4((float)sight.Eye.Side, (float)sight.Eye.Up, (float)sight.Eye.Depth, 0f);
        gpu.Lens = new Vector4(sight.Lens.Bend, sight.Lens.Fall, sight.Lens.Radii, sight.Lens.FadeAfter);
        Vector3 throatAmb = sight.Views.Count > 2 ? sight.Views[2].Ambient : new Vector3(0.3f, 0.32f, 0.36f);
        // Check if any TLAS mesh actually sits inside the throat region so empty throats leap analytically in 0 raycasts!
        bool throatHasMeshes = false;
        if (hole.HasThroat && hole.Length > 0.001)
        {
            float pad = 2.5f;
            float circHalf = MathF.PI * (float)hole.Radius + pad;
            float lenHalf = (float)(hole.Length * 0.5) + pad;
            throatHasMeshes = _ray.HasInstanceNear(hole.Throat.ToFloat(), new Vector3(circHalf, circHalf, lenHalf));
        }
        gpu.ThroatAmbient = new Vector4(throatAmb, throatHasMeshes ? 1f : 0f);
        _holes.GetMappedSpan<GpuHole>()[(int)(frame % _regions)] = gpu;
    }

    private static GpuSideLighting PackSide(in WormholeViews views, ProbeSide side, bool shadows, int glassPasses)
    {
        GpuSideLighting gpu = default;
        int lights = Math.Min(views.Lights.Count, MostLights);
        gpu.SkyUp = new Vector4(views.SkyUp, lights);
        gpu.SkyLevel = new Vector4(views.SkyLevel, glassPasses);
        gpu.SkyDown = new Vector4(views.SkyDown, (float)side);
        gpu.Ambient = new Vector4(views.Ambient, shadows ? 1f : 0f);
        Vector3 axis = views.SkyAxis.LengthSquared() > 1e-4f ? Vector3.Normalize(views.SkyAxis) : Vector3.UnitY;
        gpu.SkyAxis = new Vector4(axis, 0f);
        for (int i = 0; i < lights; i++)
        {
            var light = views.Lights[i];
            // Convert capture-relative point/spot light positions to world space to match TLAS hit positions.
            Vector3 worldPlace = (views.From + light.Place.ToDouble()).ToFloat();
            ((GpuLight*)gpu.Lights)[i] = new GpuLight
            {
                Place = new Vector4(worldPlace, light.Kind),
                Direction = new Vector4(light.Direction, light.Range),
                Color = new Vector4(light.Color, 0f),
                Cone = new Vector4(light.Inner, light.Outer, 0f, 0f)
            };
        }
        return gpu;
    }

    /// <summary>Updates resolution-dependent images and descriptors on swapchain resize (called while device is idle).</summary>
    public void Resize()
    {
        if (_set.Handle == 0)
        {
            _targetsVersion = 0;
            return;
        }
        RebuildScreenTargets(waitIdle: false);
    }

    private void RebuildScreenTargets(bool waitIdle)
    {
        if (waitIdle) _vulkan.Vk.DeviceWaitIdle(_vulkan.Device);
        Bind(_set, 6, _deferred.DepthTarget.ImageView, _deferred.GBufferSampler);
        _before?.Dispose();
        _before = new StorageImage(_vulkan, _deferred.HdrTarget.Extent, DeferredRenderPass.HdrFormat);
        Bind(_set, 8, _before.ImageView, _smooth);

        _halfColor?.Dispose();
        var halfExtent = new Extent2D(
            Math.Max(1u, (_deferred.HdrTarget.Extent.Width + 1u) / 2u),
            Math.Max(1u, (_deferred.HdrTarget.Extent.Height + 1u) / 2u));
        _halfColor = new StorageImage(_vulkan, halfExtent, DeferredRenderPass.HdrFormat);

        if (_upsampleSet.Handle != 0)
        {
            Bind(_upsampleSet, 6, _deferred.DepthTarget.ImageView, _deferred.GBufferSampler);
            Bind(_upsampleSet, 8, _before.ImageView, _smooth);
            Bind(_upsampleSet, 15, _halfColor.ImageView, _smooth);
        }
        _targetsVersion = _deferred.TargetsVersion;
    }

    /// <summary>Allocates descriptors and the HDR snapshot buffer the first time a wormhole is seen.</summary>
    private bool Prepare()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        if (_set.Handle == 0)
        {
            if (!_pipelines.DescriptorSetLayouts.TryGetValue("wormhole", out var layout)) return false;
            SamplerCreateInfo smooth = new()
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                MipmapMode = SamplerMipmapMode.Nearest,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge
            };
            if (vk.CreateSampler(device, &smooth, null, out _smooth) != Result.Success)
                throw new Exception("[WormholePass] Failed to create the sampler.");

            DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[2];
            sizes[0] = new() { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 5 };
            sizes[1] = new() { Type = DescriptorType.StorageBuffer, DescriptorCount = 8 };
            DescriptorPoolCreateInfo pool = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 2, PoolSizeCount = 2, PPoolSizes = sizes };
            if (vk.CreateDescriptorPool(device, &pool, null, out _pool) != Result.Success)
                throw new Exception("[WormholePass] Failed to create the descriptor pool.");

            DescriptorSetAllocateInfo alloc = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = 1, PSetLayouts = &layout };
            if (vk.AllocateDescriptorSets(device, &alloc, out _set) != Result.Success)
                throw new Exception("[WormholePass] Failed to allocate the descriptor set.");

            Bind(_set, 7, _holes);
            Bind(_set, 9, _ray.Hits.Buffer);
            VulkanBuffer[] light = [_bounce.Probes, _bounce.Entries, _bounce.Places, _bounce.Trust];
            for (uint i = 0; i < light.Length; i++) Bind(_set, 10 + i, light[i]);
            Bind(_set, 14, _bounce.Mouths);

            if (_pipelines.DescriptorSetLayouts.TryGetValue("wormhole_upsample", out var upLayout))
            {
                DescriptorSetAllocateInfo upAlloc = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = 1, PSetLayouts = &upLayout };
                if (vk.AllocateDescriptorSets(device, &upAlloc, out _upsampleSet) == Result.Success)
                    Bind(_upsampleSet, 7, _holes);
            }
        }
        if (_targetsVersion != _deferred.TargetsVersion || _before == null || _before.Width != _deferred.HdrTarget.Width || _before.Height != _deferred.HdrTarget.Height)
            RebuildScreenTargets(waitIdle: _before != null);
        return true;
    }

    private void Bind(DescriptorSet target, uint binding, ImageView view, Sampler sampler)
    {
        DescriptorImageInfo image = new() { Sampler = sampler, ImageView = view, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        WriteDescriptorSet write = new() { SType = StructureType.WriteDescriptorSet, DstSet = target, DstBinding = binding, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &image };
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);
    }

    private void Bind(DescriptorSet target, uint binding, VulkanBuffer buffer)
    {
        DescriptorBufferInfo info = new() { Buffer = buffer.Handle, Offset = 0, Range = Vk.WholeSize };
        WriteDescriptorSet write = new() { SType = StructureType.WriteDescriptorSet, DstSet = target, DstBinding = binding, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &info };
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);
    }

    public void Dispose()
    {
        _halfColor?.Dispose();
        _before?.Dispose();
        if (_smooth.Handle != 0) _vulkan.Vk.DestroySampler(_vulkan.Device, _smooth, null);
        if (_pool.Handle != 0) _vulkan.Vk.DestroyDescriptorPool(_vulkan.Device, _pool, null);
        _holes?.Dispose();
    }
}
