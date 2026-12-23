using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Ground;

/// <summary>Smooth hills and hollows about 1 apart, the same on every machine: the randomness comes from whole numbers.</summary>
public static class GroundNoise
{
    private static uint Hash(int x, int y, int z, uint seed)
    {
        uint h = seed ^ (uint)x * 0x8DA6B343u ^ (uint)y * 0xD8163841u ^ (uint)z * 0xCB1AB31Fu;
        h = (h ^ h >> 15) * 0x2C1B3C6Du;
        h = (h ^ h >> 12) * 0x297A2D39u;
        return h ^ h >> 15;
    }

    /// <summary>A number from 0 to 1 that belongs to a cell.</summary>
    public static float Roll(int x, int y, int z, uint seed) => (Hash(x, y, z, seed) >> 8) / 16777216f;

    // The twelve edges of a cube, four of them twice.
    private static readonly Vector3[] Ways =
    [
        new(1, 1, 0), new(-1, 1, 0), new(1, -1, 0), new(-1, -1, 0), new(1, 0, 1), new(-1, 0, 1), new(1, 0, -1), new(-1, 0, -1),
        new(0, 1, 1), new(0, -1, 1), new(0, 1, -1), new(0, -1, -1), new(1, 1, 0), new(-1, 1, 0), new(0, -1, 1), new(0, -1, -1)
    ];

    /// <summary>The height, from about -1 to 1, and how it rises along each axis.</summary>
    public static float At(in Vector3D<double> p, uint seed, out Vector3 rise)
    {
        double fx = Math.Floor(p.X), fy = Math.Floor(p.Y), fz = Math.Floor(p.Z);
        int x = (int)(long)fx, y = (int)(long)fy, z = (int)(long)fz;
        var f = new Vector3((float)(p.X - fx), (float)(p.Y - fy), (float)(p.Z - fz));
        Vector3 blend = f * f * f * (f * (f * 6f - new Vector3(15f)) + new Vector3(10f));
        Vector3 steep = f * f * (f * (f - new Vector3(2f)) + Vector3.One) * 30f;
        float sum = 0f;
        rise = Vector3.Zero;
        for (int i = 0; i < 8; i++)
        {
            int cx = i & 1, cy = i >> 1 & 1, cz = i >> 2;
            Vector3 way = Ways[Hash(x + cx, y + cy, z + cz, seed) & 15];
            float height = Vector3.Dot(way, f - new Vector3(cx, cy, cz));
            float wx = cx == 0 ? 1f - blend.X : blend.X, wy = cy == 0 ? 1f - blend.Y : blend.Y, wz = cz == 0 ? 1f - blend.Z : blend.Z;
            sum += height * wx * wy * wz;
            rise += way * (wx * wy * wz) + new Vector3((cx == 0 ? -steep.X : steep.X) * wy * wz, (cy == 0 ? -steep.Y : steep.Y) * wx * wz, (cz == 0 ? -steep.Z : steep.Z) * wx * wy) * height;
        }
        return sum;
    }

    public static float At(in Vector3D<double> p, uint seed) => At(p, seed, out _);
}
