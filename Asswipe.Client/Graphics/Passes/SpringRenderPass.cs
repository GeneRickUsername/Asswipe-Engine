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
/// GPU-layout instance record for <c>Assets/Shaders/spring.vert</c> (64 bytes, std430-aligned).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuSpring
{
    /// <summary>xyz = start endpoint (relative to staged origin), w = coil radius (m).</summary>
    public Vector4 StartPosAndCoilR;
    /// <summary>xyz = end endpoint (relative to staged origin), w = wire radius (m).</summary>
    public Vector4 EndPosAndWireR;
    /// <summary>x = turns, y = oval aspect (1.0 = round), z = glow, w = unused.</summary>
    public Vector4 Params;
    /// <summary>rgb = spring wire color, a = 1.0.</summary>
    public Vector4 ColorAndPad;
}

/// <summary>
/// Draws all active procedural helical springs in one instanced draw call (no vertex buffer) directly into the
/// G-buffer pass using <c>Assets/Shaders/spring.vert</c> + <c>gbuffer.frag</c>.
/// Automatically does zero work when no springs are staged (e.g. when firearm X-ray cutaway is off).
/// </summary>
public sealed class SpringRenderPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private VulkanMaterialManager _material = default!;

    public const string PipelineId = "spring";
    public const string DescriptorLayoutId = "springData";

    /// <summary>Must match RING_SEGMENTS * LENGTH_SEGMENTS * 6 in Assets/Shaders/spring.vert.</summary>
    public const uint VerticesPerSpring = 6u * 96u * 6u;

    public const int MaxSpringsPerFrame = 1024;

    public VulkanBuffer SpringSsbo { get; private set; } = null!;
    public uint FrameRegionCount { get; private set; } = 1;
    public int SpringCount { get; private set; }

    private DescriptorSet _set;
    private bool _missingPipelineWarned;

    private GpuSpring[] _staged = new GpuSpring[MaxSpringsPerFrame];
    private int _stagedCount;
    private Vector3D<double> _stagedFrom;

    public int RegionBase(uint frameIndex) => (int)(frameIndex % FrameRegionCount) * MaxSpringsPerFrame;

    public void Initialize(uint framesInFlight = 2)
    {
        FrameRegionCount = Math.Max(1u, framesInFlight);
        SpringSsbo = _buffer.CreateBuffer(
            size: FrameRegionCount * MaxSpringsPerFrame * (ulong)Marshal.SizeOf<GpuSpring>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
    }

    /// <summary>
    /// Clears this frame's spring batch and sets the eye-relative reference origin for subsequent <see cref="Submit"/> calls.
    /// Allows multiple systems (firearm internals, vehicle/tank suspension, actuators) to share one instanced GPU draw call.
    /// </summary>
    public void BeginBatch(Vector3D<double> from)
    {
        _stagedFrom = from;
        _stagedCount = 0;
    }

    /// <summary>
    /// Appends one procedural helical spring (endpoints relative to the current batch origin) into this frame's GPU draw call.
    /// </summary>
    public bool Submit(in GpuSpring spring)
    {
        if (_stagedCount >= MaxSpringsPerFrame) return false;
        _staged[_stagedCount++] = spring;
        return true;
    }

    /// <summary>
    /// Replaces this frame's visible springs with a prebuilt array (measured relative to <paramref name="from"/>).
    /// Pass <c>count = 0</c> to cull all springs with zero GPU cost.
    /// </summary>
    public void Stage(GpuSpring[] springs, int count, Vector3D<double> from)
    {
        _stagedFrom = from;
        _stagedCount = Math.Clamp(count, 0, Math.Min(springs.Length, MaxSpringsPerFrame));
        if (_stagedCount > 0)
            springs.AsSpan(0, _stagedCount).CopyTo(_staged.AsSpan(0, _stagedCount));
    }

    /// <summary>
    /// Records the instanced procedural spring draw into the active G-buffer rendering pass.
    /// </summary>
    public unsafe void Record(CommandBuffer cmd, uint frameIndex, Matrix4x4 viewFromEye, Vector3D<double> eye)
    {
        SpringCount = _stagedCount;
        if (SpringCount == 0) return;
        if (!_pipeline.TryGetPipeline(PipelineId, out var pipeline))
        {
            if (!_missingPipelineWarned)
            {
                _missingPipelineWarned = true;
                LogWarning($"No '{PipelineId}' pipeline; procedural springs are not drawn.");
            }
            return;
        }

        EnsureDescriptorSet();
        if (_set.Handle == 0) return;

        var vk = _vulkan.Vk;
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);

        DescriptorSet* sets = stackalloc DescriptorSet[3];
        sets[0] = _material.DefaultMaterialDescriptorSet;
        sets[1] = _set;
        sets[2] = _material.SurfaceMaterialDescriptorSet;
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 3, sets, 0, null);

        // Shift from staged origin into eye-relative space before applying viewProjection
        var shift = (_stagedFrom - eye).ToFloat();
        var vp = Matrix4x4.CreateTranslation(shift) * viewFromEye;
        vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Matrix4x4), &vp);

        int baseIdx = RegionBase(frameIndex);
        _staged.AsSpan(0, SpringCount).CopyTo(SpringSsbo.GetMappedSpan<GpuSpring>().Slice(baseIdx, SpringCount));
        vk.CmdDraw(cmd, VerticesPerSpring, (uint)SpringCount, 0, (uint)baseIdx);
    }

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
            LogError("Failed to allocate the procedural spring descriptor set.");
            _set = default;
            return;
        }

        DescriptorBufferInfo bufferInfo = new() { Buffer = SpringSsbo.Handle, Offset = 0, Range = Vk.WholeSize };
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
        SpringSsbo?.Dispose();
    }
}
