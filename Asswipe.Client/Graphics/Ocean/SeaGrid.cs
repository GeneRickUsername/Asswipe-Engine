using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Ocean;

/// <summary>Which points of the rings around the camera (ocean.vert) make triangles.</summary>
public sealed class SeaGrid : IDisposable
{
    private readonly VulkanBuffer _indices;

    public uint Rings { get; }
    public uint Spokes { get; }
    public uint Count { get; }
    public Silk.NET.Vulkan.Buffer Indices => _indices.Handle;

    public SeaGrid(VulkanBufferManager buffers, uint rings, uint spokes)
    {
        (Rings, Spokes, Count) = (rings, spokes, rings * spokes * 6);
        _indices = buffers.CreateBuffer(Count * sizeof(uint), BufferUsageFlags.IndexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        var to = _indices.GetMappedSpan<uint>();
        int at = 0;
        // The nearest first, so that crests hide what is behind them before it is painted.
        for (uint ring = 0; ring < rings; ring++)
        for (uint spoke = 0; spoke < spokes; spoke++)
        {
            uint a = ring * (spokes + 1) + spoke, b = a + spokes + 1;
            foreach (uint corner in (ReadOnlySpan<uint>)[a, b, b + 1, a, b + 1, a + 1]) to[at++] = corner;
        }
    }

    public void Dispose() => _indices.Dispose();
}
