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

    /// <summary>
    /// Works it all out off-thread: stores RG16F per texel where R = local water depth (m; &lt;= -20 in dry sub-sea-level basins)
    /// and G = local basin water surface offset relative to global sea level (0 = global ocean, &gt; 0 = elevated highland sea/lake, &lt; 0 = endorheic sea).
    /// </summary>
    /// <param name="level">Global sea level over the radius (m).</param>
    public static Half[] Make(PlanetGround ground, double level)
    {
        var data = new Half[6 * Size * Size * 2];
        double apart = Apart(ground.Radius);
        float seaF = (float)level;
        bool variable = ground.Climate.HasVariableWaterLevels;
        Parallel.For(0, 6 * Size, line =>
        {
            int side = line / Size, row = line % Size;
            int rowBase = line * Size * 2;
            for (int column = 0; column < Size; column++)
            {
                var dir = Way(side, column, row);
                float h = ground.At(dir, apart).Height;
                float depth, offset;
                if (!variable)
                {
                    depth = seaF - h;
                    offset = 0f;
                }
                else
                {
                    float wl = ground.WaterLevelAt(dir);
                    if (float.IsNaN(wl))
                    {
                        depth = -250f; // well below ocean.frag's dry discard margin even on Earth-scale planets!
                        offset = 0f;
                    }
                    else
                    {
                        depth = wl - h;
                        offset = wl - seaF;
                    }
                }
                data[rowBase + column * 2 + 0] = (Half)depth;
                data[rowBase + column * 2 + 1] = (Half)offset;
            }
        });
        return data;
    }

    public static LayeredImage Upload(VulkanContext vulkan, VulkanBufferManager buffers, Half[] depths) => LayeredImage.Cube(vulkan, buffers, Size, Format.R16G16Sfloat, depths);
}
