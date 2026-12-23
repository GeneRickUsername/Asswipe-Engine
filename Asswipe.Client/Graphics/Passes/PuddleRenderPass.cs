using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Globs;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Prototypes.Spills;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Draws all spilled liquid, on floors and walls, into the g-buffer at the end of its pass and before the particles: one
/// instanced call for films (a quad each, painted onto the surface) and one for pools (a box each, in which every pixel's
/// ray is followed to the skin). Both read the same field (glob.glsl), so patches that touch become one skin. A tiling
/// noise eats into the edges. Fed by SpillViewSystem.
/// </summary>
public sealed class PuddleRenderPass : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;
    [Dependency] private VulkanTextureManager _texture = default!;

    public const string FilmPipelineId = "puddles";
    public const string PoolPipelineId = "pools";
    public const string DescriptorLayoutId = "puddles";

    /// <summary>Puddles one frame can draw.</summary>
    public const int MaxPuddlesPerFrame = 1024;

    /// <summary>Width and height of the noise.</summary>
    public const int TextureSize = 256;

    [StructLayout(LayoutKind.Sequential)]
    public struct PushConstants
    {
        public Matrix4x4 ViewProjection;
        public Vector4 CameraPosition;
        public Vector4 Skin, Look; // GlobField.Constants
    }

    public VulkanBuffer PuddleSsbo { get; private set; } = null!;
    public uint FrameRegionCount { get; private set; } = 1;
    public uint TextureId { get; private set; }

    /// <summary>Puddles drawn by the last <see cref="Record"/>.</summary>
    public int PuddleCount { get; private set; }
    /// <summary>How many of them were pools.</summary>
    public int PoolCount { get; private set; }

    private DescriptorSet _set;
    private bool _missingPipelineWarned;
    private GpuPuddle[] _staged = Array.Empty<GpuPuddle>();
    private int _stagedCount, _stagedFilms;
    private Vector3D<double> _stagedFrom;
    private (Vector4 Skin, Vector4 Look) _look;

    public int RegionBase(uint frameIndex) => (int)(frameIndex % FrameRegionCount) * MaxPuddlesPerFrame;

    public void Initialize(uint framesInFlight = 2)
    {
        FrameRegionCount = Math.Max(1u, framesInFlight);
        PuddleSsbo = _buffer.CreateBuffer(
            size: FrameRegionCount * MaxPuddlesPerFrame * (ulong)Marshal.SizeOf<GpuPuddle>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        TextureId = _texture.CreateTextureArray(new[] { NoiseLayer(7) }, TextureSize, TextureSize, Format.R8G8B8A8Unorm);
    }

    /// <summary>Tiling fractal value noise (four octaves, all periodic over the texture), 0..1 in every channel.</summary>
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

    /// <summary>
    /// Hands over this frame's puddles, sorted by <see cref="GlobLinker"/> with <paramref name="films"/> films first. They
    /// reach the SSBO in <see cref="Record"/>, after the frame's fence. Their places are measured from <paramref name="from"/>.
    /// </summary>
    public void Stage(GpuPuddle[] puddles, int films, int count, SpillLookPrototype look, Vector3D<double> from)
    {
        _staged = puddles;
        _stagedFrom = from;
        _stagedCount = Math.Min(count, Math.Min(puddles.Length, MaxPuddlesPerFrame));
        _stagedFilms = Math.Min(films, _stagedCount);
        _look = GlobField.Constants(look);
    }

    /// <summary>Records the draws into the g-buffer pass (three colour targets plus depth), after the opaque geometry.</summary>
    public unsafe void Record(CommandBuffer cmd, uint frameIndex, Matrix4x4 viewFromEye, Vector3D<double> eye)
    {
        PuddleCount = _stagedCount;
        PoolCount = _stagedCount - _stagedFilms;
        if (PuddleCount == 0) return;
        EnsureDescriptorSet();
        if (_set.Handle == 0) return;

        _staged.AsSpan(0, PuddleCount).CopyTo(PuddleSsbo.GetMappedSpan<GpuPuddle>().Slice(RegionBase(frameIndex), PuddleCount));
        var push = new PushConstants { ViewProjection = viewFromEye, CameraPosition = new Vector4((eye - _stagedFrom).ToFloat(), 1f), Skin = _look.Skin, Look = _look.Look };
        Draw(cmd, FilmPipelineId, 6, _stagedFilms, RegionBase(frameIndex), push);
        Draw(cmd, PoolPipelineId, 36, PoolCount, RegionBase(frameIndex) + _stagedFilms, push);
    }

    private unsafe void Draw(CommandBuffer cmd, string pipelineId, uint vertices, int count, int first, PushConstants push)
    {
        if (count == 0) return;
        if (!_pipeline.TryGetPipeline(pipelineId, out var pipeline))
        {
            if (!_missingPipelineWarned) { _missingPipelineWarned = true; LogWarning($"No '{pipelineId}' pipeline; its puddles are not drawn."); }
            return;
        }
        var vk = _vulkan.Vk;
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);
        DescriptorSet set = _set;
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 1, &set, 0, null);
        vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(PushConstants), &push);
        vk.CmdDraw(cmd, vertices, (uint)count, 0, (uint)first);
    }

    /// <summary>Allocates the set (the puddle SSBO and the noise) on first use.</summary>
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
