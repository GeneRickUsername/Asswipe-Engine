using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Effects;

/// <summary>Bindings 0 to 19 of the shaders that trace what is seen from the lit picture (reflect.glsl, sky.glsl): the scene, its lamps, the bounced
/// light, the sky and the g-buffer.</summary>
public sealed unsafe class LitScene : EngineClass
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private SceneRayTracingManager _ray = default!;
    [Dependency] private BounceLightPass _light = default!;
    [Dependency] private AtmospherePass _atmosphere = default!;
    [Dependency] private SurfaceLightingLut _lut = default!;
    [Dependency] private EffectViewBuffer _view = default!;

    /// <summary>A program with all of them that don't change with the size of the picture bound. The scene (0) changes every frame.</summary>
    /// <param name="own">What bindings 20 and up are.</param>
    public ComputeProgram Program(uint sets, params DescriptorType[] own)
    {
        const DescriptorType storage = DescriptorType.StorageBuffer, uniform = DescriptorType.UniformBuffer, read = DescriptorType.CombinedImageSampler, write = DescriptorType.StorageImage;
        var program = new ComputeProgram(_vulkan, sets, (uint)sizeof(Vector4D<int>), [DescriptorType.AccelerationStructureKhr, storage, uniform, storage, storage, storage, storage, storage,
            read, read, read, read, uniform, storage, write, read, write, storage, storage, storage, .. own]);
        program.Bind(1, _buffers.LightBuffer, _buffers.LightBufferSize);
        program.Bind(2, _buffers.CountsBuffer, _buffers.CountsBufferSize > 0 ? _buffers.CountsBufferSize : (ulong)sizeof(LightCounts));
        VulkanBuffer[] rest = [_light.Probes, _light.Entries, _light.Places, _light.Trust, _ray.Hits.Buffer];
        for (uint i = 0; i < rest.Length; i++) program.Bind(3 + i, rest[i].Handle);
        program.Bind(12, _lut.Buffer.Handle, SurfaceLightingLut.Size);
        program.Bind(13, _view.Buffer.Handle);
        program.Bind(17, _atmosphere.Params.Handle);
        program.Bind(18, _atmosphere.Transmittance.Handle);
        program.Bind(19, _atmosphere.Sky.Handle);
        return program;
    }

    /// <summary>Binds the g-buffer (8 to 11), whenever it is made anew.</summary>
    public static void Watch(ComputeProgram program, DeferredRenderPass deferred)
    {
        VulkanRenderTarget[] inputs = [deferred.DepthTarget, deferred.GBufferRT0, deferred.GBufferRT1, deferred.GBufferRT2];
        for (uint i = 0; i < inputs.Length; i++) program.Bind(8 + i, inputs[i].ImageView, deferred.GBufferSampler);
    }
}
