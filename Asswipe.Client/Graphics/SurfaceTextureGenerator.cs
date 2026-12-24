using Asswipe.Shared.Components.Graphics;
using System.Numerics;
using Asswipe.Client.Components.Graphics;

namespace Asswipe.Client.Graphics;

/// <summary>
/// Procedural stand-ins for the surface material textures, used when <c>Assets/Textures/Materials</c> has no file for a
/// layer. Every texture tiles. Layouts match what gbuffer.frag reads:
/// <list type="bullet">
/// <item>Detail (one layer per <see cref="SurfaceMaterial"/>, sampled on UV2): R = where colour B shows,
/// G = where colour C shows, B = grain (0.5 = neutral brightness), A = roughness variation (0.5 = neutral).</item>
/// <item>Effects (sampled on UV0): layer 0 = dirt mask, layer 1 = damage mask. A texel shows the effect once the
/// slot's amount passes (1 - value), so bright texels get dirty or damaged first.</item>
/// </list>
/// </summary>
public static class SurfaceTextureGenerator
{
    public const int Size = 256;

    public static byte[] Detail(SurfaceMaterial type, int size = Size) => type switch
    {
        SurfaceMaterial.Flesh => Build(size, Flesh),
        SurfaceMaterial.Metal => Build(size, Metal),
        SurfaceMaterial.Leather => Build(size, Leather),
        SurfaceMaterial.Wood => Build(size, Wood),
        SurfaceMaterial.Glass => Build(size, (_, _) => new Vector4(0f, 0f, 0.5f, 0.5f)),
        _ => Build(size, Plastic),
    };

    public static byte[] DirtMask(int size = Size) => Build(size, (u, v) =>
    {
        float n = Fbm(u, v, 4, 5, 11);
        float splat = Fbm(u, v, 16, 3, 12);
        float m = Math.Clamp((n - 0.25f) * 1.6f + (splat - 0.5f) * 0.35f, 0f, 1f);
        return new Vector4(m, m, m, 1f);
    });

    public static byte[] DamageMask(int size = Size)
    {
        // Scratches: random straight strokes, plus a few broad dents/cuts from noise.
        var px = new float[size * size];
        var rng = new Random(1337);
        for (int s = 0; s < 70; s++)
        {
            float x = rng.NextSingle() * size, y = rng.NextSingle() * size;
            float a = rng.NextSingle() * MathF.Tau;
            float len = 8f + rng.NextSingle() * 60f;
            float strength = 0.45f + rng.NextSingle() * 0.55f;
            int steps = (int)(len * 2);
            for (int k = 0; k < steps; k++)
            {
                float t = k / (float)steps;
                int ix = Wrap((int)(x + MathF.Cos(a) * len * t), size);
                int iy = Wrap((int)(y + MathF.Sin(a) * len * t), size);
                // Thin at the ends, deepest in the middle.
                float w = strength * MathF.Sin(t * MathF.PI);
                px[iy * size + ix] = MathF.Max(px[iy * size + ix], w);
            }
        }

        return Build(size, (u, v) =>
        {
            int ix = Wrap((int)(u * size), size), iy = Wrap((int)(v * size), size);
            float broad = Fbm(u, v, 6, 4, 21);
            float m = MathF.Max(px[iy * size + ix], Math.Clamp((broad - 0.55f) * 2.2f, 0f, 1f) * 0.8f);
            return new Vector4(m, m, m, 1f);
        });
    }

    // =====================================================================================================
    // Detail layers
    // =====================================================================================================

    private static Vector4 Flesh(float u, float v)
    {
        float blotch = Fbm(u, v, 3, 4, 1);                                  // redness / bruising (colour B)
        float freckles = MathF.Pow(Math.Clamp(Value(u, v, 48, 2) * 1.6f - 0.75f, 0f, 1f), 1.5f); // spots (colour C)
        float pores = 0.5f + (Value(u, v, 96, 3) - 0.5f) * 0.18f;           // fine pores
        return new Vector4(Smooth(0.45f, 0.75f, blotch), freckles, pores, 0.45f + Value(u, v, 32, 4) * 0.2f);
    }

    private static Vector4 Metal(float u, float v)
    {
        float brushed = Fbm(u * 0.05f, v, 64, 3, 5);                       // streaks along U
        float patina = Smooth(0.55f, 0.8f, Fbm(u, v, 4, 4, 6));            // oxidised spots (colour C)
        float trim = Smooth(0.6f, 0.65f, Fbm(u, v, 2, 2, 7));              // two-tone panels (colour B)
        return new Vector4(trim, patina, 0.5f + (brushed - 0.5f) * 0.25f, 0.35f + brushed * 0.3f);
    }

    private static Vector4 Leather(float u, float v)
    {
        float creases = 1f - MathF.Abs(Fbm(u, v, 6, 4, 8) * 2f - 1f);      // ridged wrinkles (colour B)
        float worn = Smooth(0.55f, 0.8f, Fbm(u, v, 3, 3, 9));              // worn patches (colour C)
        float pebble = Cellular(u, v, 40, 10);                             // pebbled grain
        return new Vector4(Smooth(0.75f, 0.95f, creases), worn, 0.42f + pebble * 0.16f, 0.4f + pebble * 0.25f);
    }

    private static Vector4 Wood(float u, float v)
    {
        // Growth rings: stripes along U, bent by low-frequency noise. Knots: a few dark round spots.
        float warp = Fbm(u, v, 3, 3, 13) * 3.5f;
        float rings = 0.5f + 0.5f * MathF.Sin((v * 9f + warp) * MathF.Tau);
        float ringMask = Smooth(0.55f, 0.95f, rings);
        float knots = Smooth(0.82f, 0.9f, Fbm(u, v, 3, 2, 14));
        float fibre = 0.5f + (Fbm(u * 0.08f, v, 48, 2, 15) - 0.5f) * 0.3f;
        return new Vector4(ringMask, knots, fibre, 0.5f + (rings - 0.5f) * 0.3f);
    }

    private static Vector4 Plastic(float u, float v)
    {
        float speck = Value(u, v, 128, 16);
        return new Vector4(0f, 0f, 0.5f + (speck - 0.5f) * 0.04f, 0.5f);
    }

    // =====================================================================================================
    // Tileable noise
    // =====================================================================================================

    private static byte[] Build(int size, Func<float, float, Vector4> texel)
    {
        var data = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                Vector4 c = Vector4.Clamp(texel((x + 0.5f) / size, (y + 0.5f) / size), Vector4.Zero, Vector4.One);
                int i = (y * size + x) * 4;
                data[i + 0] = (byte)(c.X * 255f + 0.5f);
                data[i + 1] = (byte)(c.Y * 255f + 0.5f);
                data[i + 2] = (byte)(c.Z * 255f + 0.5f);
                data[i + 3] = (byte)(c.W * 255f + 0.5f);
            }
        return data;
    }

    internal static int Wrap(int i, int n) => ((i % n) + n) % n;

    internal static float Smooth(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    internal static float Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0xFFFFFF;
        }
    }

    /// <summary>Value noise on a <paramref name="period"/> x <paramref name="period"/> lattice that wraps at u,v = 1.</summary>
    internal static float Value(float u, float v, int period, int seed)
    {
        float x = u * period, y = v * period;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        int xa = Wrap(x0, period), xb = Wrap(x0 + 1, period), ya = Wrap(y0, period), yb = Wrap(y0 + 1, period);
        float a = Hash(xa, ya, seed), b = Hash(xb, ya, seed), c = Hash(xa, yb, seed), d = Hash(xb, yb, seed);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }

    internal static float Fbm(float u, float v, int period, int octaves, int seed)
    {
        float sum = 0f, amp = 0.5f, norm = 0f;
        for (int o = 0; o < octaves; o++)
        {
            sum += Value(u, v, period << o, seed + o * 17) * amp;
            norm += amp;
            amp *= 0.5f;
        }
        return sum / norm;
    }

    /// <summary>Distance to the nearest jittered cell point (0 at the point, ~1 at cell edges), wrapping.</summary>
    internal static float Cellular(float u, float v, int period, int seed)
    {
        float x = u * period, y = v * period;
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        float best = 9f;
        for (int oy = -1; oy <= 1; oy++)
            for (int ox = -1; ox <= 1; ox++)
            {
                int gx = cx + ox, gy = cy + oy;
                float px = gx + Hash(Wrap(gx, period), Wrap(gy, period), seed);
                float py = gy + Hash(Wrap(gx, period), Wrap(gy, period), seed + 1);
                float d = (px - x) * (px - x) + (py - y) * (py - y);
                if (d < best) best = d;
            }
        return Math.Clamp(MathF.Sqrt(best), 0f, 1f);
    }
}
