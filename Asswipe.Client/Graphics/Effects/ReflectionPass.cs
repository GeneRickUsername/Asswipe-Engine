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
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;
    [Dependency] private BounceLightPass _light = default!;
    [Dependency] private AtmospherePass _atmosphere = default!;
    [Dependency] private SurfaceLightingLut _lut = default!;
    [Dependency] private EffectViewBuffer _view = default!;

    private const string Folder = "Assets/Shaders/";
    private enum Step : uint { Trace, Blur, BlurAgain, Halo, Apply }
    private const uint Steps = 5;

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
        const DescriptorType storage = DescriptorType.StorageBuffer, uniform = DescriptorType.UniformBuffer, read = DescriptorType.CombinedImageSampler, write = DescriptorType.StorageImage;
        _program = new ComputeProgram(_vulkan, _frames * Steps, (uint)sizeof(Vector4D<int>), DescriptorType.AccelerationStructureKhr, storage, uniform, storage, storage, storage, storage, storage,
            read, read, read, read, uniform, storage, write, read, write, storage, storage, storage, read);
        _program.Bind(1, _buffers.LightBuffer, _buffers.LightBufferSize);
        _program.Bind(2, _buffers.CountsBuffer, _buffers.CountsBufferSize > 0 ? _buffers.CountsBufferSize : (ulong)sizeof(LightCounts));
        VulkanBuffer[] rest = [_light.Probes, _light.Entries, _light.Places, _light.Trust, _ray.Hits.Buffer];
        for (uint i = 0; i < rest.Length; i++) _program.Bind(3 + i, rest[i].Handle);
        _program.Bind(12, _lut.Buffer.Handle, SurfaceLightingLut.Size);
        _program.Bind(13, _view.Buffer.Handle);
        _program.Bind(17, _atmosphere.Params.Handle);
        _program.Bind(18, _atmosphere.Transmittance.Handle);
        _program.Bind(19, _atmosphere.Sky.Handle);
        _linear = Samplers.Linear(_vulkan);
        foreach (string shader in new[] { "reflect_trace", "reflect_blur", "lamp_halo", "reflect_apply" }) _program.Load(Path(shader));
    }

    private static string Path(string shader) => $"{Folder}{shader}.comp";

    /// <summary>Takes the pictures of a new size. Nothing may be drawing.</summary>
    public void Resize(DeferredRenderPass deferred)
    {
        foreach (var image in new[] { _first, _second, _halo }) image?.Dispose();
        var half = new Extent2D((deferred.HdrTarget.Width + 1) / 2, (deferred.HdrTarget.Height + 1) / 2);
        (_first, _second, _halo) = (new StorageImage(_vulkan, half, DeferredRenderPass.HdrFormat), new StorageImage(_vulkan, half, DeferredRenderPass.HdrFormat), new StorageImage(_vulkan, half, DeferredRenderPass.HdrFormat));
        _fresh = true;
        VulkanRenderTarget[] inputs = [deferred.DepthTarget, deferred.GBufferRT0, deferred.GBufferRT1, deferred.GBufferRT2];
        for (uint i = 0; i < inputs.Length; i++) _program.Bind(8 + i, inputs[i].ImageView, deferred.GBufferSampler);
        for (uint set = 0; set < _frames * Steps; set++)
        {
            var step = (Step)(set % Steps);
            _program.Bind(set, 14, deferred.HdrTarget);
            _program.Bind(set, 15, step is Step.Blur or Step.Apply ? _first : _second, _linear);
            _program.Bind(set, 16, step switch { Step.Halo => _halo, Step.Trace or Step.BlurAgain => _first, _ => _second });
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
        void Run(Step step, string shader, uint width, uint height) => _program.Run(cmd, sets + (uint)step, Path(shader), new Vector4D<int>(step == Step.BlurAgain ? 1 : 0, 0, 0, 0), (width + 7) / 8, (height + 7) / 8);
        if (mirrors)
        {
            Run(Step.Trace, "reflect_trace", _first.Width, _first.Height);
            Run(Step.Blur, "reflect_blur", _first.Width, _first.Height);
            Run(Step.BlurAgain, "reflect_blur", _first.Width, _first.Height);
        }
        if (halos) Run(Step.Halo, "lamp_halo", _first.Width, _first.Height);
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
