using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Draws every live particle in one instanced call (6 vertices per particle, no vertex buffer) into the g-buffer, at the
/// end of the g-buffer pass. They write all three targets (albedo, their own normal, the liquid material), blended, so
/// the lighting pass lights them as wet drops; the hardware depth test against the g-buffer depth hides particles behind
/// walls and characters. Fed by <c>ParticleSystem</c> through <see cref="Stage"/>.
/// </summary>
public sealed class ParticleRenderPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;

    public const string PipelineId = "particles";
    public const string DescriptorLayoutId = "particles";

    /// <summary>Particles one frame can draw.</summary>
    public const int MaxParticlesPerFrame = 16384;

    [StructLayout(LayoutKind.Sequential)]
    private struct PushConstants
    {
        public Matrix4x4 ViewProjection;
        public Vector4 CameraPosition;
    }

    public VulkanBuffer ParticleSsbo { get; private set; } = null!;
    public uint FrameRegionCount { get; private set; } = 1;

    /// <summary>Particles drawn by the last <see cref="Record"/>.</summary>
    public int ParticleCount { get; private set; }

    private DescriptorSet _set;
    private bool _missingPipelineWarned;

    public int RegionBase(uint frameIndex) => (int)(frameIndex % FrameRegionCount) * MaxParticlesPerFrame;

    public void Initialize(uint framesInFlight = 2)
    {
        FrameRegionCount = Math.Max(1u, framesInFlight);
        ParticleSsbo = _buffer.CreateBuffer(
            size: FrameRegionCount * MaxParticlesPerFrame * (ulong)Marshal.SizeOf<GpuParticle>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
    }

    private GpuParticle[] _staged = Array.Empty<GpuParticle>();
    private int _stagedCount;
    private Vector3D<double> _stagedFrom;

    /// <summary>
    /// Hands over this frame's particles. They are copied into the SSBO in <see cref="Record"/>, once the frame's
    /// fence has been waited on, so the GPU is never reading the region being written. Their places are measured from <paramref name="from"/>.
    /// </summary>
    public void Stage(GpuParticle[] particles, int count, Vector3D<double> from)
    {
        _staged = particles;
        _stagedFrom = from;
        _stagedCount = Math.Min(count, Math.Min(particles.Length, MaxParticlesPerFrame));
    }

    /// <summary>
    /// Records the particle draw into the current rendering pass: the g-buffer pass (three colour targets plus depth),
    /// after the opaque geometry.
    /// </summary>
    public unsafe void Record(CommandBuffer cmd, uint frameIndex, Matrix4x4 viewFromEye, Vector3D<double> eye)
    {
        ParticleCount = _stagedCount;
        if (ParticleCount == 0) return;
        if (!_pipeline.TryGetPipeline(PipelineId, out var pipeline))
        {
            if (!_missingPipelineWarned) { _missingPipelineWarned = true; LogWarning($"No '{PipelineId}' pipeline; particles are not drawn."); }
            return;
        }

        EnsureDescriptorSet();
        if (_set.Handle == 0) return;

        var vk = _vulkan.Vk;
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);
        DescriptorSet set = _set;
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 1, &set, 0, null);

        var push = new PushConstants { ViewProjection = viewFromEye, CameraPosition = new Vector4((eye - _stagedFrom).ToFloat(), 1f) };
        vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(PushConstants), &push);

        _staged.AsSpan(0, ParticleCount).CopyTo(ParticleSsbo.GetMappedSpan<GpuParticle>().Slice(RegionBase(frameIndex), ParticleCount));
        vk.CmdDraw(cmd, 6, (uint)ParticleCount, 0, (uint)RegionBase(frameIndex));
    }

    /// <summary>Allocates the set (the particle SSBO only) on first use.</summary>
    private unsafe void EnsureDescriptorSet()
    {
        if (_set.Handle != 0) return;
        if (!_pipeline.DescriptorSetLayouts.TryGetValue(DescriptorLayoutId, out var layout)) return;

        var vk = _vulkan.Vk;
        DescriptorSetAllocateInfo alloc = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _vulkan.DescriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout
        };
        if (vk.AllocateDescriptorSets(_vulkan.Device, &alloc, out _set) != Result.Success)
        {
            LogError("Failed to allocate the particle descriptor set.");
            _set = default;
            return;
        }

        DescriptorBufferInfo bufferInfo = new() { Buffer = ParticleSsbo.Handle, Offset = 0, Range = Vk.WholeSize };
        WriteDescriptorSet ssboWrite = new()
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &bufferInfo
        };
        vk.UpdateDescriptorSets(_vulkan.Device, 1, &ssboWrite, 0, null);
    }

    public void Dispose()
    {
        ParticleSsbo?.Dispose();
    }
}
