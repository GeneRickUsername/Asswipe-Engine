using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Draws every live particle in one instanced call (6 vertices per particle, no vertex buffer) on top of the lit image,
/// inside the deferred lighting pass. Particles are tested against the g-buffer depth in the fragment shader, so walls
/// and characters hide the rain behind them. Fed by <c>ParticleSystem</c> through <see cref="Upload"/>.
/// </summary>
public sealed class ParticleRenderPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private DeferredRenderPass _deferred = default!;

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
    private ImageView _boundDepthView;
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

    /// <summary>
    /// Hands over this frame's particles. They are copied into the SSBO in <see cref="Record"/>, once the frame's
    /// fence has been waited on, so the GPU is never reading the region being written.
    /// </summary>
    public void Stage(GpuParticle[] particles, int count)
    {
        _staged = particles;
        _stagedCount = Math.Min(count, Math.Min(particles.Length, MaxParticlesPerFrame));
    }

    /// <summary>
    /// Records the particle draw into the current rendering pass (the swapchain colour target, after lighting).
    /// The g-buffer depth must already be in ShaderReadOnlyOptimal.
    /// </summary>
    public unsafe void Record(CommandBuffer cmd, uint frameIndex, Matrix4x4 viewProjection, Vector3 cameraPosition)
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

        var push = new PushConstants { ViewProjection = viewProjection, CameraPosition = new Vector4(cameraPosition, 1f) };
        vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(PushConstants), &push);

        _staged.AsSpan(0, ParticleCount).CopyTo(ParticleSsbo.GetMappedSpan<GpuParticle>().Slice(RegionBase(frameIndex), ParticleCount));
        vk.CmdDraw(cmd, 6, (uint)ParticleCount, 0, (uint)RegionBase(frameIndex));
    }

    /// <summary>Allocates the set on first use, and re-points it at the depth target when a resize recreated it.</summary>
    private unsafe void EnsureDescriptorSet()
    {
        ImageView depthView = _deferred.DepthTarget.ImageView;
        if (_set.Handle != 0 && depthView.Handle == _boundDepthView.Handle) return;

        var vk = _vulkan.Vk;
        if (_set.Handle == 0)
        {
            if (!_pipeline.DescriptorSetLayouts.TryGetValue(DescriptorLayoutId, out var layout)) return;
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
                SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 0, DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bufferInfo
            };
            vk.UpdateDescriptorSets(_vulkan.Device, 1, &ssboWrite, 0, null);
        }

        // The depth image is recreated on resize (the device is idle then), so rewriting the binding here is safe.
        DescriptorImageInfo depthInfo = new()
        {
            Sampler = _deferred.GBufferSampler, ImageView = depthView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal
        };
        WriteDescriptorSet depthWrite = new()
        {
            SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 1, DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &depthInfo
        };
        vk.UpdateDescriptorSets(_vulkan.Device, 1, &depthWrite, 0, null);
        _boundDepthView = depthView;
    }

    public void Dispose()
    {
        ParticleSsbo?.Dispose();
    }
}
