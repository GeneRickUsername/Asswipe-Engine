using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Data.Ocean;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Ocean;

/// <summary>Where the water flows all round a planet (<see cref="CurrentMap"/>), on the six sides of a cube, for ocean.frag.</summary>
public static class SeaFlow
{
    /// <summary>Points along a side, about as many as the map has.</summary>
    private const int Size = CurrentMap.Width / 4;

    /// <param name="map">Null: the water stands still.</param>
    public static LayeredImage Upload(VulkanContext vulkan, VulkanBufferManager buffers, CurrentMap? map)
    {
        var flows = new Half[6 * Size * Size * 4];
        if (map != null)
            for (int i = 0; i < 6 * Size * Size; i++)
            {
                var flow = map.At(SeaDepth.Way(i / (Size * Size), i % Size, i / Size % Size, Size));
                (flows[i * 4], flows[i * 4 + 1], flows[i * 4 + 2]) = ((Half)flow.X, (Half)flow.Y, (Half)flow.Z);
            }
        return LayeredImage.Cube(vulkan, buffers, Size, Format.R16G16B16A16Sfloat, flows);
    }
}
