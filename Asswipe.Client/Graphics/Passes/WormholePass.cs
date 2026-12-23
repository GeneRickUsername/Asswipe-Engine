using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Wormholes;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>One lamp or sun on the far side: where it is, which way it shines, its color with its strength, and its cone.</summary>
public readonly record struct FarLight(Vector3 Place, float Kind, Vector3 Direction, float Range, Vector3 Color, float Inner, float Outer);

/// <summary>What is seen through a mouth this frame.</summary>
/// <param name="Hole">From the camera's side.</param>
/// <param name="Capture">Where the views are taken from: the far mouth's middle, or closer to where the camera would come out.</param>
/// <param name="Size">Pixels along one view.</param>
/// <param name="Bend">How much the rim bends light (radians).</param>
/// <param name="SkyUp">The sky straight up, at the horizon and below it.</param>
public readonly record struct WormholeSight(Wormhole Hole, Vector3D<double> Capture, int Size, float Bend, IReadOnlyList<FarLight> Lights,
    Vector3 Ambient, Vector3 SkyUp, Vector3 SkyLevel, Vector3 SkyDown);

/// <summary>
/// Shows the other side of a wormhole (wormhole_light.frag, wormhole_view.frag): the far space is drawn into six views around a
/// point in the far mouth, which get lit, and then every pixel of the near mouth follows its ray through into them.
/// </summary>
public sealed unsafe class WormholePass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private VulkanPipelineManager _pipelines = default!;
    [Dependency] private DeferredRenderPass _deferred = default!;
    [Dependency] private ShadowRenderPass _shadow = default!;

    public const int Faces = 6, MostSize = 512, MostLights = 16;
    private const float Near = 0.05f, Far = 5000f;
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
    private struct GpuHole
    {
        public fixed float ToFace[Faces * 16];
        public fixed float FromFace[Faces * 16];
        public Vector4 Capture, Near, NearFacing, FarFacing, Far, Forward, Right, Up, SkyUp, SkyLevel, SkyDown, Ambient;
        public fixed float Lights[MostLights * 16];
    }

    private VulkanRenderTarget? _rt0, _rt1, _rt2, _lit;
    private VulkanDepthTarget? _depth;
    private VulkanBuffer _holes = null!;
    private Sampler _smooth;
    private DescriptorPool _pool;
    private DescriptorSet _set;
    private ImageView _sceneDepth;
    private uint _regions = 1;

    /// <summary>What to show this frame, set by WormholeViewSystem. Null when no mouth is in sight.</summary>
    public WormholeSight? Sight { get; set; }
    /// <summary>Frames in which a mouth was seen through (tests).</summary>
    public long FramesShown { get; private set; }

    public void Initialize(uint framesInFlight)
    {
        _regions = Math.Max(1u, framesInFlight);
        _holes = _buffers.CreateBuffer(_regions * (ulong)sizeof(GpuHole), BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
    }

    /// <summary>The far space as the camera of a view sees it, from the world and from the point the views are taken from.</summary>
    public static (Matrix4x4 World, Matrix4x4 Here) View(in Vector3D<double> capture, int face)
    {
        var (forward, up) = Ways[face];
        var projection = Matrix4X4.CreatePerspectiveFieldOfView(2.0 * Math.Atan(Wide), 1.0, (double)Near, (double)Far);
        projection.M22 *= -1; // as CameraSystem
        projection = Asswipe.Client.Systems.CameraSystem.ReverseDepth(projection);
        var here = Matrix4X4.CreateLookAt(default, forward.ToDouble(), up.ToDouble()) * projection;
        return ((Matrix4X4.CreateTranslation(-capture) * here).ToFloat(), here.ToFloat());
    }

    /// <summary>Draws the views and lights them. Outside any rendering pass, before the main one; <paramref name="draw"/> draws the far
    /// space into the g-buffer that is bound.</summary>
    public void Record(CommandBuffer cmd, uint frame, bool shadows, float exposure, Action<Matrix4x4> draw)
    {
        if (Sight is not { } sight || !Prepare()) return;
        var vk = _vulkan.Vk;
        Write(sight, frame, shadows, exposure);

        var depthAspect = FoxPipelineFactory.GetDepthAspectFlags(_depth!.Format);
        VulkanRenderTarget[] colors = [_rt0!, _rt1!, _rt2!];
        foreach (var target in colors) VulkanBarrierHelper.TransitionImageLayout(vk, cmd, target.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _depth.Image, ImageLayout.Undefined, ImageLayout.DepthStencilAttachmentOptimal, depthAspect);

        var area = new Rect2D { Extent = new Extent2D((uint)sight.Size * 3, (uint)sight.Size * 2) };
        RenderingAttachmentInfo* attachments = stackalloc RenderingAttachmentInfo[3];
        for (int i = 0; i < 3; i++) attachments[i] = Attachment(colors[i].ImageView, ImageLayout.ColorAttachmentOptimal);
        var depth = Attachment(_depth.ImageView, ImageLayout.DepthStencilAttachmentOptimal);
        RenderingInfo info = new() { SType = StructureType.RenderingInfo, RenderArea = area, LayerCount = 1, ColorAttachmentCount = 3, PColorAttachments = attachments, PDepthAttachment = &depth };
        vk.CmdBeginRendering(cmd, &info);
        for (int face = 0; face < Faces; face++)
        {
            Look(cmd, face % 3 * sight.Size, face / 3 * sight.Size, (uint)sight.Size, (uint)sight.Size);
            draw(View(sight.Capture, face).World);
        }
        vk.CmdEndRendering(cmd);

        foreach (var target in colors) VulkanBarrierHelper.TransitionImageLayout(vk, cmd, target.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _depth.Image, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal, depthAspect);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _lit!.Image, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        Look(cmd, 0, 0, area.Extent.Width, area.Extent.Height);
        var lit = Attachment(_lit.ImageView, ImageLayout.ColorAttachmentOptimal);
        info = new() { SType = StructureType.RenderingInfo, RenderArea = area, LayerCount = 1, ColorAttachmentCount = 1, PColorAttachments = &lit };
        Fill(cmd, info, "wormhole_light", frame, withScene: true);
        VulkanBarrierHelper.TransitionImageLayout(vk, cmd, _lit.Image, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);

        var whole = _vulkan.PrimaryTarget.Swapchain.Extent;
        Look(cmd, 0, 0, whole.Width, whole.Height);
    }

    /// <summary>Fills the near mouth in the lit picture, where nothing is in front of it. Outside any rendering pass, while the picture can be
    /// drawn to and the depth be read.</summary>
    public void Show(CommandBuffer cmd, uint frame)
    {
        if (Sight == null || _set.Handle == 0) return;
        var picture = Attachment(_deferred.HdrTarget.ImageView, ImageLayout.ColorAttachmentOptimal) with { LoadOp = AttachmentLoadOp.Load };
        // What the lighting pass wrote has to be there first.
        MemoryBarrier written = new()
        {
            SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
            DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit
        };
        _vulkan.Vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ColorAttachmentOutputBit, PipelineStageFlags.ColorAttachmentOutputBit, 0, 1, &written, 0, null, 0, null);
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
        static Vector4 Of(Quaternion q) => new(q.X, q.Y, q.Z, q.W);
        var hole = sight.Hole;
        GpuHole gpu = default;
        for (int face = 0; face < Faces; face++)
        {
            var here = View(sight.Capture, face).Here;
            Matrix4x4.Invert(here, out var back);
            ((Matrix4x4*)gpu.ToFace)[face] = here;
            ((Matrix4x4*)gpu.FromFace)[face] = back;
        }
        float high = MathF.Tan(RenderFrameContext.CameraFovY / 2f);
        gpu.Capture = new Vector4(sight.Capture.ToFloat(), sight.Size);
        gpu.Near = new Vector4((hole.Near.Center - RenderFrameContext.CameraPosition.ToDouble()).ToFloat(), (float)hole.Radius);
        gpu.Far = new Vector4((hole.Far.Center - sight.Capture).ToFloat(), sight.Bend);
        (gpu.NearFacing, gpu.FarFacing) = (Of(hole.Near.Facing), Of(hole.Far.Facing));
        gpu.Forward = new Vector4(RenderFrameContext.CameraForward, RenderFrameContext.CameraNear);
        gpu.Right = new Vector4(RenderFrameContext.CameraRight * high * RenderFrameContext.CameraAspect, RenderFrameContext.CameraFar);
        gpu.Up = new Vector4(RenderFrameContext.CameraUp * high, exposure);
        int lights = Math.Min(sight.Lights.Count, MostLights);
        gpu.SkyUp = new Vector4(sight.SkyUp, lights);
        gpu.SkyLevel = new Vector4(sight.SkyLevel, 0f);
        gpu.SkyDown = new Vector4(sight.SkyDown, 0f);
        gpu.Ambient = new Vector4(sight.Ambient, shadows ? 1f : 0f);
        for (int i = 0; i < lights; i++)
        {
            var light = sight.Lights[i];
            ((GpuLight*)gpu.Lights)[i] = new GpuLight
            {
                Place = new Vector4(light.Place, light.Kind), Direction = new Vector4(light.Direction, light.Range), Color = new Vector4(light.Color, 0f), Cone = new Vector4(light.Inner, light.Outer, 0f, 0f)
            };
        }
        _holes.GetMappedSpan<GpuHole>()[(int)(frame % _regions)] = gpu;
    }

    /// <summary>Makes what only a wormhole needs the first time there is one.</summary>
    private bool Prepare()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        if (_set.Handle == 0)
        {
            if (!_pipelines.DescriptorSetLayouts.TryGetValue("wormhole", out var layout)) return false;
            var size = new Extent2D(MostSize * 3, MostSize * 2);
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
            sizes[0] = new() { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 7 };
            sizes[1] = new() { Type = DescriptorType.StorageBuffer, DescriptorCount = 1 };
            DescriptorPoolCreateInfo pool = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 2, PPoolSizes = sizes };
            if (vk.CreateDescriptorPool(device, &pool, null, out _pool) != Result.Success) throw new Exception("[WormholePass] Failed to create the descriptor pool.");
            DescriptorSetAllocateInfo alloc = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = 1, PSetLayouts = &layout };
            if (vk.AllocateDescriptorSets(device, &alloc, out _set) != Result.Success) throw new Exception("[WormholePass] Failed to allocate the descriptor set.");
            ImageView[] views = [_rt0.ImageView, _rt1.ImageView, _rt2.ImageView, _depth.ImageView, _lit.ImageView, _lit.ImageView];
            for (uint i = 0; i < views.Length; i++) Bind(i, views[i], i == 4 ? _smooth : _deferred.GBufferSampler);
            DescriptorBufferInfo holes = new() { Buffer = _holes.Handle, Offset = 0, Range = Vk.WholeSize };
            WriteDescriptorSet write = new() { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 7, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &holes };
            vk.UpdateDescriptorSets(device, 1, &write, 0, null);
        }
        if (_sceneDepth.Handle != _deferred.DepthTarget.ImageView.Handle)
        {
            // The window has another size now. Nothing that was drawn with the old one is still under way.
            vk.DeviceWaitIdle(device);
            Bind(6, _sceneDepth = _deferred.DepthTarget.ImageView, _deferred.GBufferSampler);
        }
        return true;
    }

    private void Bind(uint binding, ImageView view, Sampler sampler)
    {
        DescriptorImageInfo image = new() { Sampler = sampler, ImageView = view, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        WriteDescriptorSet write = new() { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = binding, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &image };
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);
    }

    public void Dispose()
    {
        foreach (var target in (VulkanRenderTarget?[])[_rt0, _rt1, _rt2, _lit, _depth]) target?.Dispose();
        if (_smooth.Handle != 0) _vulkan.Vk.DestroySampler(_vulkan.Device, _smooth, null);
        if (_pool.Handle != 0) _vulkan.Vk.DestroyDescriptorPool(_vulkan.Device, _pool, null);
        _holes?.Dispose();
    }
}
