using System.Numerics;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Clustered light culling. The view frustum is cut into <see cref="TilesX"/> x <see cref="TilesY"/> screen tiles and
/// <see cref="Slices"/> depth slices (exponential, so near slices are thin), and every point / spot light is binned on
/// the CPU into the clusters its range sphere touches. The lighting pass finds its pixel's cluster from the screen
/// position and view depth and loops only that cluster's lights, plus the directional lights, which touch everything.
/// <para>
/// Buffer layout (uints, one region per frame in flight, read by deferred_lighting.frag at set 0 binding 8):
/// [0] directional count, [1 .. 14) camera right, up, forward, tan(fov x / 2), tan(fov y / 2), slice scale, near (float
/// bits), [16 .. 16 + MaxDirectional) directional light indices, then per cluster (offset, count),
/// then the light index list. Keep the constants in step with the shader.
/// </para>
/// </summary>
public sealed class LightClusterGrid : EngineClass, IDisposable
{
    [Dependency] private VulkanBufferManager _buffer = default!;

    public const int TilesX = 16, TilesY = 9, Slices = 24;
    public const int ClusterCount = TilesX * TilesY * Slices;
    public const int MaxDirectional = 16;
    public const int MaxIndices = 131072;
    /// <summary>Depth slices cover near .. this distance (m); anything further falls in the last slice.</summary>
    public const float ClusterFar = 400f;

    private const int DirectionalBase = 16;
    private const int ClusterBase = DirectionalBase + MaxDirectional;
    private const int IndexBase = ClusterBase + ClusterCount * 2;
    public const int RegionUints = IndexBase + MaxIndices;

    public VulkanBuffer Buffer { get; private set; } = null!;
    public uint FrameRegionCount { get; private set; } = 1;
    public static ulong RegionBytes => RegionUints * sizeof(uint);

    /// <summary>Stats of the last <see cref="Build"/>.</summary>
    public int LastLightCount { get; private set; }
    public int LastDirectionalCount { get; private set; }
    public int LastIndexCount { get; private set; }
    public int LastMaxPerCluster { get; private set; }
    public bool LastOverflow { get; private set; }
    public uint LastRegion { get; private set; }

    /// <summary>x = Slices / ln(far / near), y = near: what the shader needs to find a depth slice.</summary>
    public Vector2 SliceParams { get; private set; }

    private readonly uint[] _staging = new uint[RegionUints];
    private readonly int[] _counts = new int[ClusterCount];
    private readonly List<(int light, int x0, int x1, int y0, int y1, int z0, int z1)> _spans = new();
    private bool[] _regionEmpty = Array.Empty<bool>();

    public void Initialize(uint framesInFlight)
    {
        FrameRegionCount = Math.Max(1u, framesInFlight);
        _regionEmpty = new bool[FrameRegionCount];
        Buffer = _buffer.CreateBuffer(FrameRegionCount * RegionBytes, BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
    }

    /// <summary>Bins this frame's lights (the light buffer RenderFrameContext.LightBufferContext points at) for the active camera.</summary>
    public unsafe uint Build(uint frameIndex)
    {
        uint region = frameIndex % FrameRegionCount;
        ref readonly var ctx = ref RenderFrameContext.LightBufferContext;
        int lightCount = ctx.HostLightsPtr == null ? 0 : (int)Math.Min(ctx.ActiveLightCount, (uint)ctx.MaxLights);

        float near = MathF.Max(RenderFrameContext.CameraNear, 0.01f);
        float far = MathF.Max(ClusterFar, near * 2f);
        float logScale = Slices / MathF.Log(far / near);
        SliceParams = new Vector2(logScale, near);

        Vector3 camPos = RenderFrameContext.CameraPosition;
        Vector3 fwd = RenderFrameContext.CameraForward, right = RenderFrameContext.CameraRight, up = RenderFrameContext.CameraUp;
        float tanY = MathF.Tan(RenderFrameContext.CameraFovY * 0.5f);
        float tanX = tanY * RenderFrameContext.CameraAspect;

        _spans.Clear();
        int dirCount = 0;
        bool overflow = false;
        bool anyPointOrSpot = false;

        for (int i = 0; i < lightCount; i++)
        {
            ref readonly GpuLightData light = ref *(ctx.HostLightsPtr + i);
            int type = (int)light.PositionWS.W;
            if (type == 0)
            {
                if (dirCount < MaxDirectional) _staging[DirectionalBase + dirCount++] = (uint)i;
                else overflow = true;
                continue;
            }
            if (!anyPointOrSpot) { Array.Clear(_counts); anyPointOrSpot = true; }

            float radius = light.DirectionWS.W;
            if (!(radius > 0f)) continue;
            Vector3 rel = new Vector3(light.PositionWS.X, light.PositionWS.Y, light.PositionWS.Z) - camPos;
            // View space: x right, y up, z forward (depth).
            float cx = Vector3.Dot(rel, right), cy = Vector3.Dot(rel, up), cz = Vector3.Dot(rel, fwd);
            float zMin = cz - radius, zMax = cz + radius;
            if (zMax < near) continue; // wholly behind the camera

            int z0 = Slice(MathF.Max(zMin, near), near, logScale), z1 = Slice(zMax, near, logScale);
            // Bound the sphere slice by slice: within one slice it only reaches as far sideways as its cross-section
            // there, and only as close to the camera as the slice's near edge. A light that reaches the camera plane
            // then covers the whole screen only in the slices right at the camera, not all the way back.
            for (int z = z0; z <= z1; z++)
            {
                float sa = MathF.Max(SliceStart(z, near, logScale), zMin), sb = MathF.Min(SliceStart(z + 1, near, logScale), zMax);
                if (z == Slices - 1) sb = zMax;
                if (sb < sa) continue;
                // Widest cross-section of the sphere over [sa, sb]: at the depth closest to its centre.
                float dz = cz < sa ? sa - cz : cz > sb ? cz - sb : 0f;
                float rr = MathF.Sqrt(MathF.Max(radius * radius - dz * dz, 0f));
                float lo = MathF.Max(sa, near);
                float nx0 = Bound(cx - rr, lo, sb, tanX, min: true), nx1 = Bound(cx + rr, lo, sb, tanX, min: false);
                float ny0 = Bound(cy - rr, lo, sb, tanY, min: true), ny1 = Bound(cy + rr, lo, sb, tanY, min: false);
                if (nx1 < -1f || nx0 > 1f || ny1 < -1f || ny0 > 1f) continue; // off screen in this slice
                int x0 = Tile(nx0, TilesX), x1 = Tile(nx1, TilesX);
                // Rows: NDC +y (up) is row 0. The shader projects with the same basis (header), so this only has to
                // agree with FindCluster in deferred_lighting.frag.
                int y0 = Tile(-ny1, TilesY), y1 = Tile(-ny0, TilesY);
                _spans.Add((i, x0, x1, y0, y1, z, z));
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        _counts[(z * TilesY + y) * TilesX + x]++;
            }
        }

        _staging[0] = (uint)dirCount;
        // Header [1 .. 14): the camera basis the lights were binned with, as float bits. The shader projects its pixel's
        // world position with the same numbers, so CPU and GPU always agree on the cluster (no screen-flip conventions).
        WriteFloats(1, right.X, right.Y, right.Z, up.X, up.Y, up.Z, fwd.X, fwd.Y, fwd.Z, tanX, tanY, logScale, near);

        var gpuRegion = Buffer.GetMappedSpan<uint>().Slice((int)(region * RegionUints), RegionUints);
        int total = 0, maxPer = 0;
        if (_spans.Count == 0)
        {
            // Fast path when no point/spot lights are in view (e.g. outdoor sunlight): avoid clearing/copying 28 KB every frame!
            int headerUints = DirectionalBase + dirCount;
            _staging.AsSpan(0, headerUints).CopyTo(gpuRegion.Slice(0, headerUints));
            if (!_regionEmpty[region])
            {
                gpuRegion.Slice(ClusterBase, ClusterCount * 2).Clear();
                _regionEmpty[region] = true;
            }
        }
        else
        {
            _regionEmpty[region] = false;
            // Offsets, then fill.
            for (int c = 0; c < ClusterCount; c++)
            {
                int n = _counts[c];
                if (total + n > MaxIndices) { n = Math.Max(0, MaxIndices - total); overflow = true; }
                _staging[ClusterBase + c * 2] = (uint)total;
                _staging[ClusterBase + c * 2 + 1] = 0;
                _counts[c] = n; // capacity
                total += n;
                if (n > maxPer) maxPer = n;
            }
            for (int si = 0; si < _spans.Count; si++)
            {
                var s = _spans[si];
                for (int z = s.z0; z <= s.z1; z++)
                    for (int y = s.y0; y <= s.y1; y++)
                        for (int x = s.x0; x <= s.x1; x++)
                        {
                            int c = (z * TilesY + y) * TilesX + x;
                            uint used = _staging[ClusterBase + c * 2 + 1];
                            if (used >= _counts[c]) continue;
                            _staging[IndexBase + _staging[ClusterBase + c * 2] + used] = (uint)s.light;
                            _staging[ClusterBase + c * 2 + 1] = used + 1;
                        }
            }
            int usedUints = IndexBase + total;
            _staging.AsSpan(0, usedUints).CopyTo(gpuRegion.Slice(0, usedUints));
        }

        LastLightCount = lightCount;
        LastDirectionalCount = dirCount;
        LastIndexCount = total;
        LastMaxPerCluster = maxPer;
        LastOverflow = overflow;
        LastRegion = region;
        return region;
    }

    /// <summary>The cluster (x, y, slice) a world point at a screen position falls in, for tests and debug views.</summary>
    public (int x, int y, int z) ClusterOf(Vector2 ndc, float viewDepth)
        => (Tile(ndc.X, TilesX), Tile(-ndc.Y, TilesY), Slice(MathF.Max(viewDepth, SliceParams.Y), SliceParams.Y, SliceParams.X));

    /// <summary>Lights binned into one cluster in the given region (reads back the mapped buffer).</summary>
    public uint[] LightsIn(uint region, int x, int y, int z)
    {
        var span = Buffer.GetMappedSpan<uint>().Slice((int)(region * RegionUints), RegionUints);
        int c = (z * TilesY + y) * TilesX + x;
        uint offset = span[ClusterBase + c * 2], count = span[ClusterBase + c * 2 + 1];
        return span.Slice(IndexBase + (int)offset, (int)count).ToArray();
    }

    private void WriteFloats(int start, float f0, float f1, float f2, float f3, float f4, float f5, float f6, float f7, float f8, float f9, float f10, float f11, float f12)
    {
        _staging[start + 0]  = BitConverter.SingleToUInt32Bits(f0);
        _staging[start + 1]  = BitConverter.SingleToUInt32Bits(f1);
        _staging[start + 2]  = BitConverter.SingleToUInt32Bits(f2);
        _staging[start + 3]  = BitConverter.SingleToUInt32Bits(f3);
        _staging[start + 4]  = BitConverter.SingleToUInt32Bits(f4);
        _staging[start + 5]  = BitConverter.SingleToUInt32Bits(f5);
        _staging[start + 6]  = BitConverter.SingleToUInt32Bits(f6);
        _staging[start + 7]  = BitConverter.SingleToUInt32Bits(f7);
        _staging[start + 8]  = BitConverter.SingleToUInt32Bits(f8);
        _staging[start + 9]  = BitConverter.SingleToUInt32Bits(f9);
        _staging[start + 10] = BitConverter.SingleToUInt32Bits(f10);
        _staging[start + 11] = BitConverter.SingleToUInt32Bits(f11);
        _staging[start + 12] = BitConverter.SingleToUInt32Bits(f12);
    }

    private static float SliceStart(int z, float near, float logScale) => near * MathF.Exp(z / logScale);

    private static int Slice(float depth, float near, float logScale)
        => Math.Clamp((int)MathF.Floor(MathF.Log(depth / near) * logScale), 0, Slices - 1);

    private static int Tile(float ndc, int tiles)
        => Math.Clamp((int)MathF.Floor((Math.Clamp(ndc, -1f, 1f) * 0.5f + 0.5f) * tiles), 0, tiles - 1);

    private static float Bound(float edge, float zMin, float zMax, float tan, bool min)
    {
        // edge / (z * tan) over z in [zMin, zMax]: monotonic in z, so the extreme is at an end.
        float a = edge / (zMin * tan), b = edge / (zMax * tan);
        return min ? MathF.Min(a, b) : MathF.Max(a, b);
    }

    public void Dispose() => Buffer?.Dispose();
}
