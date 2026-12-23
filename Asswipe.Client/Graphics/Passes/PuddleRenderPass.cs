using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Draws every puddle, on floors and walls, in one instanced call (6 vertices per puddle, no vertex buffer) into the g-buffer, at
/// the end of the g-buffer pass and before the particles. Each puddle is a flat quad scaled to its radius that samples one
/// 256x256 texture array: layer 0 is the puddle's shape (a soft disc), layer 1 a tiling noise that eats into its edge, read
/// at the puddle's own seed so no two outlines match. Like the particles, it writes albedo, its normal and the liquid
/// material, blended, and the hardware depth test hides it under whatever stands on it. Fed by SpillViewSystem.
/// </summary>
public sealed class PuddleRenderPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private VulkanTextureManager _texture = default!;

    public const string PipelineId = "puddles";
    public const string DescriptorLayoutId = "puddles";

    /// <summary>Puddles one frame can draw.</summary>
    public const int MaxPuddlesPerFrame = 1024;

    /// <summary>Width and height of the shape and noise layers.</summary>
    public const int TextureSize = 256;

    [StructLayout(LayoutKind.Sequential)]
    private struct PushConstants
    {
        public Matrix4x4 ViewProjection;
        public Vector4 CameraPosition;
    }

    public VulkanBuffer PuddleSsbo { get; private set; } = null!;
    public uint FrameRegionCount { get; private set; } = 1;
    public uint TextureId { get; private set; }

    /// <summary>Puddles drawn by the last <see cref="Record"/>.</summary>
    public int PuddleCount { get; private set; }

    private DescriptorSet _set;
    private bool _missingPipelineWarned;
    private GpuPuddle[] _staged = Array.Empty<GpuPuddle>();
    private int _stagedCount;

    public int RegionBase(uint frameIndex) => (int)(frameIndex % FrameRegionCount) * MaxPuddlesPerFrame;

    public void Initialize(uint framesInFlight = 2)
    {
        FrameRegionCount = Math.Max(1u, framesInFlight);
        PuddleSsbo = _buffer.CreateBuffer(
            size: FrameRegionCount * MaxPuddlesPerFrame * (ulong)Marshal.SizeOf<GpuPuddle>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        TextureId = _texture.CreateTextureArray(new[] { ShapeLayer(), NoiseLayer(7) }, TextureSize, TextureSize, Format.R8G8B8A8Unorm);
    }

    /// <summary>
    /// Layer 0: the puddle's body, 1 at the centre falling to 0 at the texture's edge (and 0 along the border, so the
    /// repeating sampler never wraps one side into the other).
    /// </summary>
    public static byte[] ShapeLayer()
    {
        var px = new byte[TextureSize * TextureSize * 4];
        for (int y = 0; y < TextureSize; y++)
            for (int x = 0; x < TextureSize; x++)
            {
                float u = (x + 0.5f) / TextureSize - 0.5f, v = (y + 0.5f) / TextureSize - 0.5f;
                float d = MathF.Sqrt(u * u + v * v) / 0.5f;              // 0 centre .. 1 at the edge's middle
                float body = Math.Clamp(1f - d, 0f, 1f);
                body = MathF.Pow(body, 0.8f);                              // a little fuller than a cone
                byte b = (byte)MathF.Round(body * 255f);
                int i = (y * TextureSize + x) * 4;
                px[i] = px[i + 1] = px[i + 2] = b;
                px[i + 3] = 255;
            }
        return px;
    }

    /// <summary>Layer 1: tiling fractal value noise (four octaves, all periodic over the texture), 0..1 in every channel.</summary>
    public static byte[] NoiseLayer(int seed)
    {
        var px = new byte[TextureSize * TextureSize * 4];
        var values = new float[TextureSize * TextureSize];
        float total = 0f;
        for (int octave = 0, cells = 4; octave < 4; octave++, cells *= 2)
        {
            var rng = new Random(seed * 131 + octave);
            var lattice = new float[cells * cells];
            for (int i = 0; i < lattice.Length; i++) lattice[i] = rng.NextSingle();
            float amp = MathF.Pow(0.5f, octave);
            total += amp;
            for (int y = 0; y < TextureSize; y++)
                for (int x = 0; x < TextureSize; x++)
                {
                    float fx = (float)x * cells / TextureSize, fy = (float)y * cells / TextureSize;
                    int x0 = (int)fx, y0 = (int)fy;
                    float tx = Smooth(fx - x0), ty = Smooth(fy - y0);
                    int x1 = (x0 + 1) % cells, y1 = (y0 + 1) % cells;
                    float a = lattice[y0 * cells + x0], b = lattice[y0 * cells + x1];
                    float c = lattice[y1 * cells + x0], d = lattice[y1 * cells + x1];
                    values[y * TextureSize + x] += amp * (a + (b - a) * tx + (c - a) * ty + (a - b - c + d) * tx * ty);
                }
        }
        // Stretch to the full 0..1 range so the edge eats in and pushes out evenly.
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var v in values) { lo = MathF.Min(lo, v); hi = MathF.Max(hi, v); }
        for (int i = 0; i < values.Length; i++)
        {
            byte b = (byte)MathF.Round((values[i] - lo) / MathF.Max(1e-5f, hi - lo) * 255f);
            px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = b;
            px[i * 4 + 3] = 255;
        }
        return px;
    }

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    /// <summary>Hands over this frame's puddles; they reach the SSBO in <see cref="Record"/>, after the frame's fence.</summary>
    public void Stage(GpuPuddle[] puddles, int count)
    {
        _staged = puddles;
        _stagedCount = Math.Min(count, Math.Min(puddles.Length, MaxPuddlesPerFrame));
    }

    /// <summary>Records the puddle draw into the g-buffer pass (three colour targets plus depth), after the opaque geometry.</summary>
    public unsafe void Record(CommandBuffer cmd, uint frameIndex, Matrix4x4 viewProjection, Vector3 cameraPosition)
    {
        PuddleCount = _stagedCount;
        if (PuddleCount == 0) return;
        if (!_pipeline.TryGetPipeline(PipelineId, out var pipeline))
        {
            if (!_missingPipelineWarned) { _missingPipelineWarned = true; LogWarning($"No '{PipelineId}' pipeline; puddles are not drawn."); }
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

        _staged.AsSpan(0, PuddleCount).CopyTo(PuddleSsbo.GetMappedSpan<GpuPuddle>().Slice(RegionBase(frameIndex), PuddleCount));
        vk.CmdDraw(cmd, 6, (uint)PuddleCount, 0, (uint)RegionBase(frameIndex));
    }

    /// <summary>Allocates the set (the puddle SSBO and the shape/noise texture) on first use.</summary>
    private unsafe void EnsureDescriptorSet()
    {
        if (_set.Handle != 0) return;
        if (!_pipeline.DescriptorSetLayouts.TryGetValue(DescriptorLayoutId, out var layout)) return;
        var texture = _texture.GetTexture(TextureId);
        if (texture == null) return;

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
            LogError("Failed to allocate the puddle descriptor set.");
            _set = default;
            return;
        }

        DescriptorBufferInfo bufferInfo = new() { Buffer = PuddleSsbo.Handle, Offset = 0, Range = Vk.WholeSize };
        DescriptorImageInfo imageInfo = new() { Sampler = texture.Sampler, ImageView = texture.ImageView, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        var writes = stackalloc WriteDescriptorSet[2];
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &bufferInfo
        };
        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = _set,
            DstBinding = 1,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfo
        };
        vk.UpdateDescriptorSets(_vulkan.Device, 2, writes, 0, null);
    }

    public void Dispose()
    {
        PuddleSsbo?.Dispose();
    }
}
