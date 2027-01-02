using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Prototypes.Graphics;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Effects;

/// <summary>Hot air for shape.comp: where it rises from and how wide it is, and where to and how much it bends light.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct HotAir(Vector4 From, Vector4 Rise);

/// <summary>A light that shines into the lens (glare.glsl).</summary>
/// <param name="At">Where it is, and how big (m).</param>
/// <param name="Light">Its glare's colour and strength, and how wide that is (share of the picture's height).</param>
/// <param name="Seen">Filled in on the graphics card.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Glare(Vector4 At, Vector4 Light, Vector4 Seen = default);

/// <summary>
/// Takes the lit scene to the screen: depth of field, hot air, bloom, the glare of lights, lens flares, the tone curve with the dirt on the lens, and smooth edges
/// (FXAA). Each step is a small shader that turns pictures into another.
/// </summary>
public sealed unsafe class PictureEffectsPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private VulkanPipelineManager _pipelines = default!;
    [Dependency] private EffectViewBuffer _view = default!;

    public const int MostHotAirs = 16, MostGlares = 48;
    private const int Blooms = 5;
    private const uint FocusSet = 0, BokehSet = 1, ShapeSet = 2, DownSet = 3, UpSet = DownSet + Blooms, FlareSet = UpSet + Blooms, DirtSet = FlareSet + 1, GlareSet = DirtSet + 1, SetCount = GlareSet + 1;

    /// <summary>What air is hot this frame, the nearest first.</summary>
    public List<HotAir> HotAirs { get; } = [];
    /// <summary>The lights that shine into the lens this frame, the strongest first.</summary>
    public List<Glare> Glares { get; } = [];
    /// <summary>x and y: sharp from here to there (m). z and w: most blur behind and in front, as a share of the picture's height.</summary>
    public Vector4 Focus { get; set; }
    /// <summary>What the player's body does to the picture.</summary>
    public BodyView Body { get; set; } = BodyView.Clear;
    /// <summary>The water around the camera and on its lens.</summary>
    public LensWater Water { get; set; } = LensWater.None;

    /// <summary>The steps' pictures (tests): the scene with depth of field and hot air, the bloom, and the finished picture before its edges are smoothed.</summary>
    public StorageImage Shaped => _shaped!;
    public StorageImage Bloom => _blooms[0];
    public StorageImage Flare => _flare!;
    public StorageImage Dirt => _dirt!;
    public StorageImage Shown => _shown!;

    private ComputeProgram _program = null!;
    private VulkanBuffer _hot = null!, _glares = null!;
    private readonly StorageImage[] _blooms = new StorageImage[Blooms];
    private StorageImage? _half, _soft, _shaped, _flare, _dirt, _shown;
    private DescriptorSetLayout _toneLayout, _edgeLayout;
    private DescriptorSet _toneSet, _edgeSet;
    private DescriptorPool _pool;
    private Sampler _linear;
    private bool _fresh, _cleared;
    /// <summary>The buffer still holds something. At first that is whatever was in its memory, so the first frame always sends a count.</summary>
    private bool _hadHotAirs = true;

    public void Initialize()
    {
        const DescriptorType read = DescriptorType.CombinedImageSampler, buffer = DescriptorType.StorageBuffer;
        _program = new ComputeProgram(_vulkan, SetCount, (uint)sizeof(Vector4), read, read, read, DescriptorType.StorageImage, buffer, buffer, buffer);
        _hot = _buffers.CreateBuffer((ulong)(16 + MostHotAirs * sizeof(HotAir)), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit);
        _glares = _buffers.CreateBuffer((ulong)(16 + MostGlares * sizeof(Glare)), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.DeviceLocalBit);
        _program.Bind(4, _view.Buffer.Handle);
        _program.Bind(5, _hot.Handle);
        _program.Bind(6, _glares.Handle);
        _linear = Samplers.Linear(_vulkan);
        foreach (string shader in new[] { "focus", "bokeh", "shape", "bloom_down", "bloom_up", "glare_sight", "glare", "flare", "lens_dirt" }) _program.Load(Path(shader));

        // As hdrInput.yml.
        DescriptorSetLayoutBinding Input(uint at) => FoxPipelineFactory.Binding(at, read, ShaderStageFlags.FragmentBit);
        _toneLayout = FoxPipelineFactory.CreateDescriptorSetLayout(_vulkan.Vk, _vulkan.Device, Input(0), Input(1), Input(2), Input(3));
        _edgeLayout = FoxPipelineFactory.CreateDescriptorSetLayout(_vulkan.Vk, _vulkan.Device, Input(0));
        DescriptorPoolSize size = new() { Type = read, DescriptorCount = 5 };
        DescriptorPoolCreateInfo pool = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 2, PoolSizeCount = 1, PPoolSizes = &size };
        if (_vulkan.Vk.CreateDescriptorPool(_vulkan.Device, &pool, null, out _pool) != Result.Success) throw new Exception("[PictureEffectsPass] Failed to create the descriptor pool.");
        (_toneSet, _edgeSet) = (Allocate(_toneLayout), Allocate(_edgeLayout));
    }

    private static string Path(string shader) => $"Assets/Shaders/{shader}.comp";

    private DescriptorSet Allocate(DescriptorSetLayout layout)
    {
        DescriptorSetAllocateInfo info = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = 1, PSetLayouts = &layout };
        if (_vulkan.Vk.AllocateDescriptorSets(_vulkan.Device, &info, out var set) != Result.Success) throw new Exception("[PictureEffectsPass] Failed to allocate a descriptor set.");
        return set;
    }

    private IEnumerable<StorageImage> Images => new[] { _half, _soft, _shaped, _flare, _dirt, _shown }.Concat(_blooms).OfType<StorageImage>();

    /// <summary>Takes the pictures of a new size. Nothing may be drawing.</summary>
    public void Resize(DeferredRenderPass deferred)
    {
        foreach (var image in Images) image.Dispose();
        var full = deferred.HdrTarget.Extent;
        StorageImage Make(int halvings, Format format = DeferredRenderPass.HdrFormat) => new(_vulkan, new Extent2D(Math.Max(1u, full.Width >> halvings), Math.Max(1u, full.Height >> halvings)), format);
        (_half, _soft, _shaped, _flare, _dirt, _shown) = (Make(1), Make(1), Make(0), Make(2), Make(1), Make(0, Format.R8G8B8A8Unorm));
        for (int i = 0; i < Blooms; i++) _blooms[i] = Make(i + 1);
        _fresh = true;

        _program.Bind(2, deferred.DepthTarget.ImageView, deferred.GBufferSampler);
        void Step(uint set, StorageImage? from, StorageImage to, StorageImage? also = null)
        {
            // The lit scene comes from the rendering passes; everything else stays where compute shaders want it.
            if (from == null) _program.Bind(set, 0, deferred.HdrTarget.ImageView, _linear, ImageLayout.ShaderReadOnlyOptimal);
            else _program.Bind(set, 0, from, _linear);
            _program.Bind(set, 1, also ?? _soft, _linear);
            _program.Bind(set, 3, to);
        }
        Step(FocusSet, null, _half);
        Step(BokehSet, _half, _soft, _half);
        Step(ShapeSet, null, _shaped, _soft);
        for (uint i = 0; i < Blooms; i++)
        {
            Step(DownSet + i, i == 0 ? _shaped : _blooms[i - 1], _blooms[i]);
            Step(UpSet + i, _blooms[Math.Min(i + 1, Blooms - 1)], _blooms[i]);
        }
        Step(FlareSet, _blooms[1], _flare);
        Step(DirtSet, _half, _dirt);
        Step(GlareSet, _half, _blooms[1]);
        StorageImage[] tones = [_shaped, _blooms[0], _flare, _dirt];
        for (uint i = 0; i < tones.Length; i++) Write(_toneSet, i, tones[i]);
        Write(_edgeSet, 0, _shown);
    }

    private void Write(DescriptorSet set, uint binding, StorageImage image)
    {
        DescriptorImageInfo info = new() { Sampler = _linear, ImageView = image.ImageView, ImageLayout = ImageLayout.General };
        WriteDescriptorSet write = new() { SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = binding, DescriptorCount = 1, DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &info };
        _vulkan.Vk.UpdateDescriptorSets(_vulkan.Device, 1, &write, 0, null);
    }

    /// <summary>From the lit scene (ShaderReadOnly layout) to the swapchain's picture, which ends up ready to present.</summary>
    /// <param name="curve">The tone curve: the first two vectors of tonemap.frag.</param>
    public void Record(CommandBuffer cmd, PictureEffectsPrototype rules, GraphicsSettings settings, (Vector4 A, Vector4 B) curve)
    {
        if (_fresh)
        {
            foreach (var image in Images) image.Clear(cmd);
            Run(cmd, DirtSet, "lens_dirt", _dirt!, default);
        }
        _fresh = false;
        bool flares = settings.LensFlares && !Asswipe.Client.Context.RenderFrameContext.MapEditorView;
        bool bloom = settings.Bloom || flares;
        if (!bloom && !_cleared) foreach (var image in _blooms.Append(_flare!)) image.Clear(cmd, fresh: false);
        _cleared = !bloom;

        bool hasHot = HotAirs.Count > 0;
        if (hasHot || _hadHotAirs) Send(cmd, _hot, HotAirs, MostHotAirs);
        _hadHotAirs = hasHot;
        bool glares = settings.Bloom && Glares.Count > 0;
        if (glares) Send(cmd, _glares, Glares, MostGlares);
        if (Focus.Z > 0f || Focus.W > 0f)
        {
            Run(cmd, FocusSet, "focus", _half!, default);
            Run(cmd, BokehSet, "bokeh", _soft!, default);
        }
        Run(cmd, ShapeSet, "shape", _shaped!, default);
        if (bloom)
        {
            for (uint i = 0; i < Blooms; i++) Run(cmd, DownSet + i, "bloom_down", _blooms[i], new Vector4(i == 0 ? rules.BloomFrom : -1f, rules.BloomSoftness, 0f, 0f));
            if (glares)
            {
                // Into the bloom, so that it is softened with it, and shows on the dirt and in the flares.
                Vector4 how = new(rules.GlareStreak, 0f, 0f, 0f);
                _program.Run(cmd, GlareSet, Path("glare_sight"), how, 1);
                Run(cmd, GlareSet, "glare", _blooms[1], how);
            }
            if (flares) Run(cmd, FlareSet, "flare", _flare!, new Vector4(MathF.Max(rules.FlareFrom - rules.BloomFrom, 0f), rules.FlareMost, 0f, 0f));
            for (int i = Blooms - 2; i >= 0; i--) Run(cmd, UpSet + (uint)i, "bloom_up", _blooms[i], new Vector4(rules.BloomSpread, 0f, 0f, 0f));
        }

        var swapchain = _vulkan.PrimaryTarget.Swapchain;
        var screen = swapchain.SwapchainImages[swapchain.ImageIndex];
        _shown!.Move(cmd, ImageLayout.General, ImageLayout.ColorAttachmentOptimal);
        float lens = flares ? 1f : 0f;
        Vector4* tones = stackalloc Vector4[7];
        (tones[0], tones[1], tones[2]) = (curve.A, curve.B, new Vector4(settings.Bloom ? rules.Bloom : 0f, rules.LensDirt * lens, rules.Flare * lens, rules.DarkCorners));
        tones[3] = new Vector4(Body.Eyes.Left, Body.Eyes.Right, rules.OneEyeReach, rules.OneEyeSoftness);
        tones[4] = new Vector4(Body.BloodLost, Body.Out, Body.Pain, Body.Beat);
        tones[5] = new Vector4(rules.BloodlessColor, rules.PainRed, 0f, 0f);
        tones[6] = new Vector4(rules.OutWidth, rules.OutHeight, rules.OutLight, 0f);
        Draw(cmd, "tonemap", _toneSet, _shown.ImageView, tones, 7);
        _shown.Move(cmd, ImageLayout.ColorAttachmentOptimal, ImageLayout.General);

        VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, screen, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal);
        bool linear = swapchain.ImageFormat.ToString().EndsWith("Srgb", StringComparison.Ordinal);
        Vector4 edges = new(settings.SmoothEdges ? 1f : 0f, linear ? 1f : 0f, 0f, 0f);
        Draw(cmd, "fxaa", _edgeSet, swapchain.SwapchainImageViews[swapchain.ImageIndex], &edges, 1);
        VulkanBarrierHelper.TransitionImageLayout(_vulkan.Vk, cmd, screen, ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr);
    }

    private void Run(CommandBuffer cmd, uint set, string shader, StorageImage to, Vector4 how) => _program.Run(cmd, set, Path(shader), how, (to.Width + 7) / 8, (to.Height + 7) / 8);

    /// <summary>A count, and then so many of them.</summary>
    private void Send<T>(CommandBuffer cmd, VulkanBuffer to, List<T> what, int most) where T : unmanaged
    {
        int count = Math.Min(what.Count, most);
        byte* data = stackalloc byte[16 + most * sizeof(T)];
        *(Vector4*)data = default;
        *(int*)data = count;
        for (int i = 0; i < count; i++) ((T*)(data + 16))[i] = what[i];
        const AccessFlags all = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
        MemoryBarrier barrier = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = all, DstAccessMask = all };
        _vulkan.Vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit, PipelineStageFlags.TransferBit, 0, 1, &barrier, 0, null, 0, null);
        _vulkan.Vk.CmdUpdateBuffer(cmd, to.Handle, 0, (ulong)(16 + count * sizeof(T)), data);
        MemoryBarrier after = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
        _vulkan.Vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.ComputeShaderBit, 0, 1, &after, 0, null, 0, null);
    }

    private void Draw(CommandBuffer cmd, string shader, DescriptorSet set, ImageView to, Vector4* push, uint pushed)
    {
        var vk = _vulkan.Vk;
        var pipeline = _pipelines.GetPipeline(shader);
        RenderingAttachmentInfo target = new() { SType = StructureType.RenderingAttachmentInfo, ImageView = to, ImageLayout = ImageLayout.ColorAttachmentOptimal, LoadOp = AttachmentLoadOp.DontCare, StoreOp = AttachmentStoreOp.Store };
        RenderingInfo info = new() { SType = StructureType.RenderingInfo, RenderArea = new Rect2D { Extent = _shown!.Extent }, LayerCount = 1, ColorAttachmentCount = 1, PColorAttachments = &target };
        vk.CmdBeginRendering(cmd, &info);
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 1, &set, 0, null);
        vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.FragmentBit, 0, pushed * 16, push);
        vk.CmdDraw(cmd, 3, 1, 0, 0);
        vk.CmdEndRendering(cmd);
    }

    public void Dispose()
    {
        _program?.Dispose();
        _hot?.Dispose();
        _glares?.Dispose();
        foreach (var image in Images) image.Dispose();
        var (vk, device) = (_vulkan.Vk, _vulkan.Device);
        if (_linear.Handle != 0) vk.DestroySampler(device, _linear, null);
        if (_pool.Handle != 0) vk.DestroyDescriptorPool(device, _pool, null);
        if (_toneLayout.Handle != 0) vk.DestroyDescriptorSetLayout(device, _toneLayout, null);
        if (_edgeLayout.Handle != 0) vk.DestroyDescriptorSetLayout(device, _edgeLayout, null);
    }
}
