using System.Numerics;
using Asswipe.Shared.Nature;
using Asswipe.Shared.Prototypes.Nature;

namespace Asswipe.Client.Graphics.Foliage.Plants;

/// <summary>Paints the leaves, petals and bark of a plant. The outline of a plain piece is in the alpha of its texture.</summary>
public static class PlantPainter
{
    private const int LeafWide = 128, LeafLong = 256, BarkSize = 128;

    /// <summary>A spot on a leaf: how far along it is and how far from its middle line (-1 to 1 from edge to edge).</summary>
    private readonly record struct Spot(float Along, float Across);

    /// <summary>Paints the leaf of a shape, from the colour of its foot to that of its tip.</summary>
    public static CpuRgbaImage Leaf(string shape, Vector3 foot, Vector3 tip)
    {
        var data = new byte[LeafWide * LeafLong * 4];
        bool petal = shape == "Petal";
        Parallel.For(0, LeafLong, row =>
        {
            for (int column = 0; column < LeafWide; column++)
            {
                float x = (column + 0.5f) / LeafWide - 0.5f, y = (row + 0.5f) / LeafLong;
                bool on = On(shape, x, y, out var spot);
                float across = MathF.Abs(spot.Across), share = Math.Clamp(shape is "Hand" or "Spray" ? 0.5f * spot.Along + 0.5f * y : 0.65f * y + 0.45f * across, 0f, 1f);
                var color = Vector3.Lerp(foot, tip, share * share * (3f - 2f * share));
                // A light rib down the middle and darker veins off to the sides.
                float rib = MathF.Exp(-across * across * (shape == "Frond" ? 30f : 260f)), vein = Ridge(spot.Along * (petal ? 0f : 9f) - across * 2.2f, 0.10f) * (1f - across);
                float grain = 0.94f + 0.12f * Noise(column / 5f, row / 9f, 7);
                color *= grain * (1f - 0.28f * vein) * (1f - 0.35f * MathF.Pow(across, 5f));
                if (!petal) color = Vector3.Lerp(color, tip * 1.1f, rib * 0.55f);
                else color *= 1f - 0.25f * Ridge(across * 3.5f, 0.12f) * (1f - y);
                Put(data, (row * LeafWide + column) * 4, color, on ? 1f : 0f);
            }
        });
        return new CpuRgbaImage(data, LeafWide, LeafLong, PlantPiece.IsPainted(shape), true);
    }

    /// <summary>Whether a shape covers a place, x from -0.5 to 0.5 and y from foot to tip.</summary>
    private static bool On(string shape, float x, float y, out Spot spot)
    {
        float side = MathF.Abs(x);
        switch (shape)
        {
            case "Banana":
            {
                float half = 0.47f * MathF.Pow(MathF.Sin(MathF.PI * MathF.Pow(y, 0.8f)), 0.55f);
                spot = new Spot(y, x / MathF.Max(half, 0.01f));
                // The wind tears it from the edge along its veins.
                float t = (y - side * 0.45f) * 11f + (x > 0f ? 0.5f : 0f), cell = MathF.Floor(t);
                float deep = Hash((int)cell, x > 0f ? 1 : 0, 3), from = half * (1f - 0.75f * deep * deep);
                return Stalk(x, y, half) || side < half && !(side > from && MathF.Abs(t - cell - 0.5f) < 0.16f * (side - from) / MathF.Max(0.02f, half - from));
            }
            case "Frond":
            {
                float half = 0.49f * MathF.Pow(MathF.Sin(MathF.PI * (0.10f + 0.88f * MathF.Pow(y, 0.9f))), 0.6f), t = (y - side * 0.55f) * 20f + (x > 0f ? 0.5f : 0f);
                float cell = MathF.Floor(t), reach = half * (0.85f + 0.15f * Hash((int)cell, 5, 9)), out_ = side / MathF.Max(reach, 0.01f);
                spot = new Spot(out_, (t - cell - 0.5f) * 2f);
                return Stalk(x, y, half) || y > 0.06f && out_ < 1f && MathF.Abs(t - cell - 0.5f) < 0.42f * MathF.Pow(1f - out_, 0.45f);
            }
            case "Hand":
            {
                spot = default;
                var p = new Vector2(x, y * 1.05f - 0.26f);
                float best = 1f;
                const int Lobes = 7;
                for (int i = 0; i < Lobes; i++)
                {
                    float turn = (i - (Lobes - 1) / 2f) * 0.60f, size = 0.72f - 0.13f * MathF.Abs(i - (Lobes - 1) / 2f);
                    Blade(p, turn, size * (MathF.Abs(turn) < 0.1f ? 1f : 0.86f), 0.115f, ref best, ref spot);
                }
                return best < 1f || side < 0.018f && y < 0.28f;
            }
            case "Spray":
            {
                spot = default;
                float best = 1f;
                const int Pairs = 6;
                for (int i = 0; i < Pairs * 2; i++)
                {
                    float foot = 0.06f + 0.13f * (i / 2) + (i % 2) * 0.05f, turn = (i % 2 == 0 ? 1f : -1f) * (1.15f - 0.10f * (i / 2)) + 0.3f * (Hash(i, 1, 4) - 0.5f);
                    Blade(new Vector2(x, y - foot), turn, 0.42f - 0.02f * (i / 2), 0.085f, ref best, ref spot);
                }
                Blade(new Vector2(x, y - 0.70f), 0f, 0.29f, 0.085f, ref best, ref spot);
                return best < 1f || side < 0.012f && y < 0.75f;
            }
            case "Petal":
            {
                float half = 0.48f * MathF.Pow(MathF.Sin(MathF.PI * MathF.Pow(0.04f + 0.96f * y, 1.45f)), 0.75f) + 0.05f * (1f - y);
                spot = new Spot(y, x / MathF.Max(half, 0.01f));
                return side < half;
            }
            case "Oval":
            {
                float half = 0.47f * MathF.Pow(MathF.Sin(MathF.PI * MathF.Pow(y, 0.72f)), 0.9f);
                spot = new Spot(y, x / MathF.Max(half, 0.01f));
                return Stalk(x, y, half) || side < half;
            }
            default: // a model has its own outline
                spot = new Spot(y, x * 2f);
                return true;
        }
    }

    private static bool Stalk(float x, float y, float half) => MathF.Abs(x) < 0.022f * (1.2f - y) && half > 0.02f;

    /// <summary>One small leaf of several. The one whose middle is nearest is on top.</summary>
    private static void Blade(Vector2 p, float turn, float length, float half, ref float best, ref Spot spot)
    {
        var (sin, cos) = MathF.SinCos(turn);
        float along = (p.X * sin + p.Y * cos) / length, out_ = p.X * cos - p.Y * sin;
        if (along is <= 0f or >= 1f) return;
        float across = out_ / (half * MathF.Pow(MathF.Sin(MathF.PI * MathF.Pow(along, 0.85f)), 0.75f) + 0.002f);
        if (MathF.Abs(across) >= best) return;
        (best, spot) = (MathF.Abs(across), new Spot(along, across));
    }

    /// <summary>Paints a stem, and how light falls on it.</summary>
    public static (CpuRgbaImage Color, CpuRgbaImage Normal) Bark(PlantBark bark, Vector3 color)
    {
        var high = new float[BarkSize * BarkSize];
        for (int y = 0; y < BarkSize; y++)
            for (int x = 0; x < BarkSize; x++)
            {
                float u = x / (float)BarkSize, v = y / (float)BarkSize;
                high[y * BarkSize + x] = bark switch
                {
                    PlantBark.Furrows => MathF.Pow(1f - Ridge(u * 9f + 0.9f * (Tiled(u, v, 3, 2, 1) - 0.5f) + 0.5f * (Tiled(u, v, 6, 5, 2) - 0.5f), 0.22f), 1.5f) * (0.75f + 0.25f * Tiled(u, v, 24, 6, 3)),
                    PlantBark.Rings => (1f - Ridge(v * 4f + 0.25f * (Tiled(u, v, 4, 2, 4) - 0.5f), 0.14f)) * (0.8f + 0.2f * Tiled(u, v, 32, 4, 5)),
                    _ => 0.85f + 0.15f * Tiled(u, v, 20, 2, 6)
                };
            }
        var (paint, normal) = (new byte[high.Length * 4], new byte[high.Length * 4]);
        float steep = bark == PlantBark.Smooth ? 0.6f : 2.2f;
        for (int y = 0; y < BarkSize; y++)
            for (int x = 0; x < BarkSize; x++)
            {
                int i = y * BarkSize + x;
                float At(int dx, int dy) => high[(y + dy + BarkSize) % BarkSize * BarkSize + (x + dx + BarkSize) % BarkSize];
                var n = Vector3.Normalize(new Vector3((At(-1, 0) - At(1, 0)) * steep, (At(0, -1) - At(0, 1)) * steep, 1f));
                Put(paint, i * 4, color * (0.5f + 0.65f * high[i]), 1f);
                Put(normal, i * 4, n * 0.5f + new Vector3(0.5f), 0.5f);
            }
        return (new CpuRgbaImage(paint, BarkSize, BarkSize, false, false), new CpuRgbaImage(normal, BarkSize, BarkSize, false, false));
    }

    public static CpuRgbaImage Plain(Vector3 color)
    {
        var data = new byte[4];
        Put(data, 0, color, 1f);
        return new CpuRgbaImage(data, 1, 1, false, false);
    }

    private static void Put(byte[] data, int at, Vector3 c, float a)
    {
        static byte B(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
        (data[at], data[at + 1], data[at + 2], data[at + 3]) = (B(c.X), B(c.Y), B(c.Z), B(a));
    }

    /// <summary>1 on every whole number, and 0 from <paramref name="wide"/> away from it.</summary>
    private static float Ridge(float t, float wide)
    {
        float d = MathF.Abs(t - MathF.Round(t)) / wide;
        return d >= 1f ? 0f : (1f - d) * (1f - d) * (1f + 2f * d);
    }

    private static float Hash(int x, int y, int seed)
    {
        uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)seed * 2147483647u;
        h = (h ^ h >> 13) * 1274126177u;
        return ((h ^ h >> 16) & 0xFFFF) / 65535f;
    }

    private static float Noise(float x, float y, int seed) => Noise(x, y, seed, int.MaxValue, int.MaxValue);

    /// <summary>Noise that goes on without a seam where the texture starts again.</summary>
    private static float Tiled(float u, float v, int across, int along, int seed) => Noise(u * across, v * along, seed, across, along);

    private static float Noise(float x, float y, int seed, int across, int along)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        (fx, fy) = (fx * fx * (3f - 2f * fx), fy * fy * (3f - 2f * fy));
        float At(int dx, int dy) => Hash((ix + dx) % across, (iy + dy) % along, seed);
        return float.Lerp(float.Lerp(At(0, 0), At(1, 0), fx), float.Lerp(At(0, 1), At(1, 1), fx), fy);
    }
}
