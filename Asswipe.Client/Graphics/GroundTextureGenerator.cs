using System.Numerics;
using Asswipe.Shared.Prototypes;
using static Asswipe.Client.Graphics.SurfaceTextureGenerator;

namespace Asswipe.Client.Graphics;

/// <summary>
/// Planet ground textures. Every layer tiles and covers <see cref="TileMeters"/> on a side. Each has two
/// RGBA8 (UNORM) images, matching what terrain.frag reads:
/// <list type="bullet">
/// <item>Detail: R = where the biome's colorB shows, G = where colorC shows, B = grain (0.5 = neutral brightness),
/// A = roughness variation (0.5 = neutral). The textures hold no colour of their own; the biome tints them.</item>
/// <item>Normal + height: RGB = tangent-space normal (+X along U, +Y along V), A = height.</item>
/// </list>
/// The game loads them from PNGs in <see cref="Folder"/>: <c>&lt;layer&gt;_detail.png</c>, <c>&lt;layer&gt;_height.png</c>
/// (grey) and <c>&lt;layer&gt;_normal.png</c>, e.g. <c>leaf_litter_height.png</c>. A missing file is generated instead, so
/// after painting a new height map, delete its normal map to have one worked out from it.
/// Changing a recipe here needs a new bake, from the repo root:
/// <c>dotnet run --project Asswipe.Client -- --bake-ground Assets/Textures/Ground</c>. It overwrites painted files.
/// </summary>
public static class GroundTextureGenerator
{
    public const int Size = 1024;
    public const float TileMeters = 4f;
    public const string Folder = "Assets/Textures/Ground";

    private readonly record struct Texel(float Height, float MaskB, float MaskC, float Grain, float Roughness);

    /// <summary>Snake_case file name stem of a layer.</summary>
    public static string FileName(GroundLayer layer) => layer == GroundLayer.LeafLitter ? "leaf_litter" : layer.ToString().ToLowerInvariant();

    /// <summary>Loads one layer's baked images, generating whichever are missing. Safe to call for several layers in parallel.</summary>
    public static (byte[] Detail, byte[] NormalHeight) Build(GroundLayer layer)
    {
        string stem = Path.Combine(Folder, FileName(layer));
        byte[]? detail = Load(stem + "_detail.png");
        byte[]? height = Load(stem + "_height.png");
        byte[]? normal = Load(stem + "_normal.png");

        float[] heights;
        if (detail == null || height == null)
        {
            (byte[] generated, heights) = Generate(layer);
            detail ??= generated;
        }
        else
        {
            heights = new float[Size * Size];
        }
        if (height != null)
            for (int i = 0; i < heights.Length; i++) heights[i] = height[i * 4] / 255f;

        return (detail, PackNormalHeight(heights, normal, Relief(layer)));
    }

    /// <summary>Generates every layer and writes its three PNGs to <paramref name="folder"/>, replacing what is there.</summary>
    public static void Bake(string folder)
    {
        Directory.CreateDirectory(folder);
        Parallel.ForEach(Enum.GetValues<GroundLayer>(), layer =>
        {
            (byte[] detail, float[] heights) = Generate(layer);
            byte[] normalHeight = PackNormalHeight(heights, null, Relief(layer));

            var height = new byte[Size * Size];
            var normal = new byte[Size * Size * 3];
            for (int i = 0; i < height.Length; i++)
            {
                Buffer.BlockCopy(normalHeight, i * 4, normal, i * 3, 3);
                height[i] = normalHeight[i * 4 + 3];
            }

            string stem = Path.Combine(folder, FileName(layer));
            Save(stem + "_detail.png", detail, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
            Save(stem + "_height.png", height, StbImageWriteSharp.ColorComponents.Grey);
            Save(stem + "_normal.png", normal, StbImageWriteSharp.ColorComponents.RedGreenBlue);
        });
    }

    private static (byte[] Detail, float[] Heights) Generate(GroundLayer layer)
    {
        Func<float, float, Texel> texel = Recipe(layer);
        var detail = new byte[Size * Size * 4];
        var heights = new float[Size * Size];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                Texel t = texel((x + 0.5f) / Size, (y + 0.5f) / Size);
                int i = y * Size + x;
                heights[i] = Math.Clamp(t.Height, 0f, 1f);
                detail[i * 4 + 0] = ToByte(t.MaskB);
                detail[i * 4 + 1] = ToByte(t.MaskC);
                detail[i * 4 + 2] = ToByte(t.Grain);
                detail[i * 4 + 3] = ToByte(t.Roughness);
            }
        return (detail, heights);
    }

    /// <summary>Peak-to-trough height of a layer in metres, which sets how steep its normals are.</summary>
    private static float Relief(GroundLayer layer) => layer switch
    {
        GroundLayer.Rock => 0.25f,
        GroundLayer.Gravel => 0.06f,
        GroundLayer.Soil => 0.05f,
        GroundLayer.Grass => 0.06f,
        GroundLayer.LeafLitter => 0.04f,
        GroundLayer.Snow => 0.06f,
        _ => 0.035f,
    };

    private static byte[] PackNormalHeight(float[] heights, byte[]? normal, float relief)
    {
        var data = new byte[Size * Size * 4];
        float slope = relief / (2f * TileMeters / Size); // height difference over two texels -> gradient
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                int i = y * Size + x;
                if (normal != null)
                {
                    Buffer.BlockCopy(normal, i * 4, data, i * 4, 3);
                }
                else
                {
                    float du = (heights[y * Size + Wrap(x + 1, Size)] - heights[y * Size + Wrap(x - 1, Size)]) * slope;
                    float dv = (heights[Wrap(y + 1, Size) * Size + x] - heights[Wrap(y - 1, Size) * Size + x]) * slope;
                    Vector3 n = Vector3.Normalize(new Vector3(-du, -dv, 1f));
                    data[i * 4 + 0] = ToByte(n.X * 0.5f + 0.5f);
                    data[i * 4 + 1] = ToByte(n.Y * 0.5f + 0.5f);
                    data[i * 4 + 2] = ToByte(n.Z * 0.5f + 0.5f);
                }
                data[i * 4 + 3] = ToByte(heights[i]);
            }
        return data;
    }

    private static byte[]? Load(string path)
    {
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        var image = StbImageSharp.ImageResult.FromStream(stream, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
        if (image.Width != Size || image.Height != Size)
            throw new InvalidOperationException($"Ground texture '{path}' is {image.Width}x{image.Height}; it must be {Size}x{Size}.");
        return image.Data;
    }

    private static void Save(string path, byte[] pixels, StbImageWriteSharp.ColorComponents components)
    {
        using var stream = File.Create(path);
        new StbImageWriteSharp.ImageWriter().WritePng(pixels, Size, Size, components, stream);
    }

    private static byte ToByte(float v) => (byte)(Math.Clamp(v, 0f, 1f) * 255f + 0.5f);

    // =====================================================================================================
    // Layers. Noise periods are cells per tile, so period 64 over a 4 m tile is a 6 cm feature.
    // =====================================================================================================

    private static Func<float, float, Texel> Recipe(GroundLayer layer) => layer switch
    {
        GroundLayer.Sand => Sand,
        GroundLayer.Rock => Rock,
        GroundLayer.Gravel => Gravel,
        GroundLayer.Soil => Soil,
        GroundLayer.Grass => Grass,
        GroundLayer.LeafLitter => LeafLitter,
        _ => Snow,
    };

    private static Texel Sand(float u, float v)
    {
        // Wind ripples: asymmetric ridges across V, bent by noise. Integer ripple count keeps the tile seamless.
        float warp = Fbm(u, v, 4, 4, 101) * 2.2f;
        float phase = v * 22f + warp;
        float ripple = MathF.Pow(0.5f + 0.5f * MathF.Sin(phase * MathF.Tau), 1.6f);
        float grain = Value(u, v, 512, 102);
        float patches = Smooth(0.45f, 0.7f, Fbm(u, v, 3, 4, 103));
        float pebbles = Scattered(u, v, 90, 104, 0.05f);
        return new Texel(0.2f + ripple * 0.55f + grain * 0.08f + pebbles * 0.15f,
            patches * 0.8f, Smooth(0f, 0.3f, pebbles), 0.5f + (grain - 0.5f) * 0.3f, 0.55f + (grain - 0.5f) * 0.2f);
    }

    private static Texel Rock(float u, float v)
    {
        float mass = Fbm(u, v, 3, 6, 111);
        float ridge = 1f - MathF.Abs(Fbm(u, v, 5, 5, 112) * 2f - 1f);
        // Thin cracks that fade in and out along their length instead of closing into outlines.
        float crack = Smooth(0.955f, 1f, 1f - MathF.Abs(Fbm(u, v, 5, 6, 113) * 2f - 1f))
                    * Smooth(0.42f, 0.65f, Fbm(u, v, 6, 3, 117));
        float strata = 0.5f + 0.5f * MathF.Sin((v * 7f + Fbm(u, v, 3, 3, 114) * 3f) * MathF.Tau);
        float lichen = Smooth(0.6f, 0.72f, Fbm(u, v, 9, 4, 115));
        float grain = Value(u, v, 384, 116);
        return new Texel(mass * 0.6f + ridge * ridge * 0.35f - crack * 0.22f + grain * 0.04f,
            Smooth(0.4f, 0.8f, strata), lichen, 0.5f + (grain - 0.5f) * 0.3f - crack * 0.18f, 0.45f + mass * 0.2f);
    }

    private static Texel Gravel(float u, float v)
    {
        // Two sizes of rounded stones over fine grit.
        float big = Stone(u, v, 28, 121, out float bigTone);
        float small = Stone(u, v, 72, 122, out float smallTone);
        float grit = Value(u, v, 384, 123);
        bool top = big >= small * 0.6f;
        float height = MathF.Max(big, small * 0.6f) + grit * 0.08f;
        float tone = top ? bigTone : smallTone;
        float stone = Smooth(0.05f, 0.2f, height);
        return new Texel(height, Smooth(0.5f, 0.6f, tone) * stone, 1f - stone,
            0.5f + (tone - 0.5f) * 0.35f + (grit - 0.5f) * 0.2f, 0.5f + (grit - 0.5f) * 0.25f);
    }

    private static Texel Soil(float u, float v)
    {
        float clods = Fbm(u, v, 12, 5, 131);
        float crumbs = 1f - Cellular(u, v, 64, 132);
        float damp = Smooth(0.5f, 0.75f, Fbm(u, v, 3, 4, 133));
        float stones = Scattered(u, v, 40, 134, 0.12f);
        float grain = Value(u, v, 384, 135);
        return new Texel(clods * 0.6f + crumbs * 0.2f + stones * 0.2f,
            damp, Smooth(0f, 0.3f, stones), 0.5f + (grain - 0.5f) * 0.3f + (clods - 0.5f) * 0.25f, 0.55f - damp * 0.15f);
    }

    private static Texel Grass(float u, float v)
    {
        // Tufts of short blades in several directions, with bare soil between them.
        float tuft = Fbm(u, v, 14, 4, 141);
        float warp = Value(u, v, 24, 142) * 3f;
        float a = Value((u + v) % 1f, v, 160, 143);
        float b = Value(u, (v - u + 1f) % 1f, 160, 144);
        float blades = MathF.Max(Value(u * 4f % 1f, v, 64, 145), MathF.Max(a, b));
        float bare = 1f - Smooth(0.3f, 0.45f, tuft + (Value(u, v, 48, 146) - 0.5f) * 0.15f);
        float dry = Smooth(0.5f, 0.68f, Fbm(u, v, 4, 4, 147) + (warp - 1.5f) * 0.03f);
        float height = tuft * 0.55f + blades * 0.45f * (1f - bare);
        return new Texel(height, dry, bare, 0.5f + (blades - 0.7f) * 0.5f, 0.6f);
    }

    private static Texel LeafLitter(float u, float v)
    {
        float leaf = Stone(u, v, 36, 151, out float tone);
        float under = Stone((u + 0.5f) % 1f, (v + 0.5f) % 1f, 44, 152, out float underTone);
        bool top = leaf >= under * 0.8f;
        float body = MathF.Max(leaf, under * 0.8f);
        float t = top ? tone : underTone;
        float vein = Value(u, v, 256, 153);
        float moss = Smooth(0.58f, 0.72f, Fbm(u, v, 4, 5, 154));
        return new Texel(Smooth(0f, 0.3f, body) * (0.4f + t * 0.4f) + moss * 0.15f + vein * 0.05f,
            0.55f + Smooth(0.1f, 0.6f, t) * 0.45f, moss, 0.25f + Smooth(0f, 0.25f, body) * 0.15f + t * 0.25f + (vein - 0.5f) * 0.2f, 0.5f);
    }

    private static Texel Snow(float u, float v)
    {
        float drift = Fbm(u, v, 3, 5, 161);
        float crust = Fbm(u, v, 24, 3, 162);
        float sparkle = Smooth(0.9f, 0.97f, Value(u, v, 512, 163));
        float shade = Smooth(0.55f, 0.8f, 1f - drift);
        return new Texel(drift * 0.8f + crust * 0.15f, Smooth(0.5f, 0.75f, crust) * 0.5f, shade * 0.6f,
            0.5f + sparkle * 0.08f + (crust - 0.5f) * 0.06f, 0.4f - sparkle * 0.3f);
    }

    /// <summary>Like <see cref="Stone"/>, but only about <paramref name="share"/> of the pieces are there.</summary>
    private static float Scattered(float u, float v, int period, int seed, float share)
    {
        float height = Stone(u, v, period, seed, out float tone);
        return tone < share ? height : 0f;
    }

    /// <summary>
    /// Height (0 between stones) of rounded, jittered pieces on a wrapping grid, and a random tone for the piece.
    /// </summary>
    private static float Stone(float u, float v, int period, int seed, out float tone)
    {
        // Wobble the lookup so outlines are not perfect circles.
        float x = u * period + (Value(u, v, period * 3, seed + 7) - 0.5f) * 0.5f;
        float y = v * period + (Value(u, v, period * 3, seed + 8) - 0.5f) * 0.5f;
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        float height = 0f;
        tone = 0.5f;
        for (int oy = -1; oy <= 1; oy++)
            for (int ox = -1; ox <= 1; ox++)
            {
                int gx = cx + ox, gy = cy + oy;
                int wx = Wrap(gx, period), wy = Wrap(gy, period);
                float px = gx + Hash(wx, wy, seed), py = gy + Hash(wx, wy, seed + 1);
                float r = 0.45f + Hash(wx, wy, seed + 2) * 0.4f;
                float d = ((px - x) * (px - x) + (py - y) * (py - y)) / (r * r);
                if (d >= 1f) continue;
                float h = MathF.Sqrt(1f - d) * (0.5f + Hash(wx, wy, seed + 3) * 0.5f);
                if (h > height) { height = h; tone = Hash(wx, wy, seed + 4); }
            }
        return height;
    }
}
