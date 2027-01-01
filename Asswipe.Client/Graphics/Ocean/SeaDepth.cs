using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Shared.Data.Ground;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Ocean;

/// <summary>How deep the water is all round a planet, on the six sides of a cube. Below 0 there is land.</summary>
public static class SeaDepth
{
    /// <summary>Points along a side (1024 -> ~4.6 m texel spacing on R=3000 m planets; computed once off-thread, 0 ms GPU frame cost).</summary>
    public const int Size = 1024;

    /// <summary>How wide a point is on the ground (m).</summary>
    public static double Apart(double radius) => radius * Math.PI / 2 / Size;

    /// <summary>The way a point on a side is in from the middle, as a graphics card looks it up.</summary>
    /// <param name="size">Points along a side.</param>
    public static Vector3D<double> Way(int side, int column, int row, int size = Size)
    {
        double s = (column + 0.5) / size * 2 - 1, t = (row + 0.5) / size * 2 - 1;
        return Vector3D.Normalize(side switch
        {
            0 => new Vector3D<double>(1, -t, -s),
            1 => new(-1, -t, s),
            2 => new(s, 1, t),
            3 => new(s, -1, -t),
            4 => new(s, -t, 1),
            _ => new(-s, -t, -1)
        });
    }

    /// <summary>Works it all out. It takes a moment, so not on the thread that draws.</summary>
    /// <param name="level">How high the sea stands over the radius (m).</param>
    public static Half[] Make(PlanetGround ground, double level)
    {
        var depths = new Half[6 * Size * Size];
        double apart = Apart(ground.Radius);
        Parallel.For(0, 6 * Size, line =>
        {
            for (int column = 0; column < Size; column++) depths[line * Size + column] = (Half)(level - ground.At(Way(line / Size, column, line % Size), apart).Height);
        });
        return depths;
    }

    public static LayeredImage Upload(VulkanContext vulkan, VulkanBufferManager buffers, Half[] depths) => LayeredImage.Cube(vulkan, buffers, Size, Format.R16Sfloat, depths);
}
