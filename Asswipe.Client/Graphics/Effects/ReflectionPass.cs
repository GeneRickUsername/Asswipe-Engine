using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Effects;

/// <summary>
/// What shiny surfaces mirror, by rays through the scene (reflect_*.comp), and the glow of the air round lamps (lamp_halo.comp). Both are
/// worked out at half the size and added to the lit picture.
/// </summary>
public sealed unsafe class ReflectionPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;
    [Dependency] private LitScene _scene = default!;

    private const string Folder = "Assets/Shaders/";
    private enum Step : uint { Trace, Blur, Halo, Apply }
    private const uint Steps = 4;

    private ComputeProgram _program = null!;
    private StorageImage? _first, _second, _halo;
    private Sampler _linear;
    private uint _frames;
    private bool _fresh, _mirrored, _haloed;

    /// <summary>What is mirrored, at half the size, and how far away it is (tests).</summary>
    public StorageImage Mirrored => _first!;
    public StorageImage Halo => _halo!;

    public void Initialize(uint framesInFlight)
    {
        _frames = Math.Max(1u, framesInFlight);
        _program = _scene.Program(_frames * Steps, DescriptorType.CombinedImageSampler);
        _linear = Samplers.Linear(_vulkan);
        foreach (string shader in new[] { "reflect_trace", "reflect_blur", "lamp_halo", "reflect_apply" }) _program.Load(Path(shader));
    }

    private static string Path(string shader) => $"{Folder}{shader}.comp";

    /// <summary>Takes the pictures of a new size. Nothing may be drawing.</summary>
    public void Resize(DeferredRenderPass deferred)
    {
        foreach (var image in new[] { _first, _second, _halo }) image?.Dispose();
        var half = new Extent2D((deferred.HdrTarget.Width + 1) / 2, (deferred.HdrTarget.Height + 1) / 2);
        // Volumetric lamp halos are soft low-frequency air scatter: quarter-res + bilinear upsample looks identical at 4x lower RT cost!
        var quarter = new Extent2D(Math.Max(1u, (deferred.HdrTarget.Width + 3) / 4), Math.Max(1u, (deferred.HdrTarget.Height + 3) / 4));
        (_first, _second, _halo) = (new StorageImage(_vulkan, half, DeferredRenderPass.HdrFormat), new StorageImage(_vulkan, half, DeferredRenderPass.HdrFormat), new StorageImage(_vulkan, quarter, DeferredRenderPass.HdrFormat));
        _fresh = true;
        LitScene.Watch(_program, deferred);
        for (uint set = 0; set < _frames * Steps; set++)
        {
            var step = (Step)(set % Steps);
            _program.Bind(set, 14, deferred.HdrTarget);
            _program.Bind(set, 15, step == Step.Blur ? _first : _second, _linear);
            _program.Bind(set, 16, step switch { Step.Halo => _halo, Step.Trace => _first, _ => _second });
            _program.Bind(set, 20, _halo, _linear);
        }
    }

    /// <summary>Adds both to the lit picture, which has to be in the General layout. Outside any rendering pass.</summary>
    public void Record(CommandBuffer cmd, uint frameIndex, bool mirrors, bool halos)
    {
        if (_ray.Tlas.Handle.Handle == 0 || _first == null || !mirrors && !halos) return;
        // What was switched off would leave its last picture.
        if (_fresh || mirrors != _mirrored || halos != _haloed) foreach (var image in new[] { _first, _second!, _halo! }) image.Clear(cmd, _fresh);
        (_fresh, _mirrored, _haloed) = (false, mirrors, halos);
        uint sets = frameIndex % _frames * Steps;
        for (uint set = sets; set < sets + Steps; set++) _program.Bind(set, 0, _ray.Tlas.Handle);
        void Run(Step step, string shader, uint width, uint height, bool barrier = true) => _program.Run(cmd, sets + (uint)step, Path(shader), new Vector4D<int>(0, 0, 0, 0), (width + 7) / 8, (height + 7) / 8, barrier: barrier);
        if (mirrors)
        {
            Run(Step.Trace, "reflect_trace", _first.Width, _first.Height);
            Run(Step.Blur, "reflect_blur", _first.Width, _first.Height);
        }
        // Lamp halo reads depth and writes _halo independently of reflect_blur -> overlap in parallel on GPU!
        if (halos) Run(Step.Halo, "lamp_halo", _halo!.Width, _halo.Height, barrier: !mirrors);
        var picture = _vulkan.PrimaryTarget.Swapchain.Extent;
        Run(Step.Apply, "reflect_apply", picture.Width, picture.Height);
    }

    public void Dispose()
    {
        _program?.Dispose();
        foreach (var image in new[] { _first, _second, _halo }) image?.Dispose();
        if (_linear.Handle != 0) _vulkan.Vk.DestroySampler(_vulkan.Device, _linear, null);
    }
}
