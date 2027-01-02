using System.IO.Compression;
using System.Numerics;
using Asswipe.Shared.Prototypes;
using static Asswipe.Client.Graphics.SurfaceTextureGenerator;

namespace Asswipe.Client.Graphics;

/// <summary>
/// Semi-realistic PBR planet ground textures. Every layer is 100% toroidally tileable and covers <see cref="TileMeters"/>
/// on a side. Each produces two RGBA8 (UNORM) images matching <c>Assets/Shaders/terrain.frag</c>:
/// <list type="bullet">
/// <item><b>Detail</b>: R = where the biome's colorB shows, G = where colorC shows, B = grain &amp; multi-radius cavity AO
/// (0.5 = neutral brightness), A = micro-roughness (0 = glossy, 1 = matte). Textures hold no colour of their own; biomes tint them.</item>
/// <item><b>Normal + Height</b>: RGB = 3x3 Scharr tangent-space normal (+X along U, +Y along V), A = normalized height.</item>
/// </list>
/// <para>
/// At startup (on first planet load), <see cref="Build"/> checks <see cref="Folder"/> for any artist-painted PNG overrides
/// (<c>&lt;layer&gt;_detail.png</c>, <c>&lt;layer&gt;_height.png</c>, <c>&lt;layer&gt;_normal.png</c>). When absent, it loads
/// from a versioned local disk cache, or bakes procedurally on first run and caches the result automatically so the repo
/// does not need to store ~34 MB of generated PNGs. Run <c>dotnet run --project Asswipe.Client -- --bake-ground &lt;dir&gt;</c>
/// anytime to export PNGs for visual inspection or manual painting.
/// </para>
/// </summary>
public static class GroundTextureGenerator
{
    public const int Size = 1024;
    public const float TileMeters = 4f;
    public const string Folder = "Assets/Textures/Ground";
    /// <summary>Bump whenever procedural recipes change so cached ground textures automatically re-bake on next launch.</summary>
    public const int RecipeVersion = 3;

    private static readonly string CacheDirectory = ResolveCacheDirectory();

    private static string ResolveCacheDirectory()
    {
        string? env = Environment.GetEnvironmentVariable("ASSWIPE_GROUND_CACHE");
        if (string.IsNullOrWhiteSpace(env))
            env = Environment.GetEnvironmentVariable("ASSWIPE_SHADER_CACHE");
        string dir = !string.IsNullOrWhiteSpace(env)
            ? Path.Combine(env, "ground")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsswipeEngine", "GroundCache");
        try { Directory.CreateDirectory(dir); } catch { /* best-effort */ }
        return dir;
    }

    private sealed record LayerBuffers(GroundField Height, GroundField MaskB, GroundField MaskC, GroundField Grain, GroundField Roughness);

    /// <summary>Snake_case file name stem of a layer.</summary>
    public static string FileName(GroundLayer layer) => layer == GroundLayer.LeafLitter ? "leaf_litter" : layer.ToString().ToLowerInvariant();

    /// <summary>
    /// Loads one layer's images: artist-painted PNG overrides in <see cref="Folder"/> if present, otherwise a versioned
    /// local disk cache (baked automatically on first run). Safe to call for several layers in parallel.
    /// </summary>
    public static (byte[] Detail, byte[] NormalHeight) Build(GroundLayer layer)
    {
        string stem = Path.Combine(Folder, FileName(layer));
        byte[]? detail = Load(stem + "_detail.png");
        byte[]? height = Load(stem + "_height.png");
        byte[]? normal = Load(stem + "_normal.png");

        // Fast path: no manual PNG overrides — use automatic first-run disk cache.
        if (detail == null && height == null && normal == null)
        {
            if (TryReadCache(layer, out var cachedDetail, out var cachedNh))
                return (cachedDetail, cachedNh);

            var built = SynthesizeAndPack(layer);
            TryWriteCache(layer, built.Detail, built.NormalHeight);
            return built;
        }

        // Artist override path: fill any missing channel procedurally, derive normals from height if normal PNG deleted.
        float[] heights;
        if (detail == null || height == null)
        {
            var generated = Synthesize(layer);
            detail ??= PackDetail(generated);
            heights = generated.Height.Data;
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
            var (detail, normalHeight) = SynthesizeAndPack(layer);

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

    private static (byte[] Detail, byte[] NormalHeight) SynthesizeAndPack(GroundLayer layer)
    {
        var buffers = Synthesize(layer);
        byte[] detail = PackDetail(buffers);
        byte[] normalHeight = PackNormalHeight(buffers.Height.Data, null, Relief(layer));
        return (detail, normalHeight);
    }

    private static string CacheFilePath(GroundLayer layer) =>
        Path.Combine(CacheDirectory, $"ground-v{RecipeVersion}-{FileName(layer)}-{Size}.bin");

    private static bool TryReadCache(GroundLayer layer, out byte[] detail, out byte[] normalHeight)
    {
        detail = null!;
        normalHeight = null!;
        string path = CacheFilePath(layer);
        if (!File.Exists(path)) return false;
        try
        {
            int expected = Size * Size * 4;
            using var fs = File.OpenRead(path);
            using var gz = new DeflateStream(fs, CompressionMode.Decompress);
            detail = new byte[expected];
            normalHeight = new byte[expected];
            gz.ReadExactly(detail);
            gz.ReadExactly(normalHeight);
            return true;
        }
        catch
        {
            detail = null!;
            normalHeight = null!;
            return false;
        }
    }

    private static void TryWriteCache(GroundLayer layer, byte[] detail, byte[] normalHeight)
    {
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            string path = CacheFilePath(layer);
            string tmp = $"{path}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.tmp";
            using (var fs = File.Create(tmp))
            using (var gz = new DeflateStream(fs, CompressionLevel.Fastest))
            {
                gz.Write(detail);
                gz.Write(normalHeight);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* best-effort cache */ }
    }

    private static byte[] PackDetail(LayerBuffers b)
    {
        var detail = new byte[Size * Size * 4];
        for (int i = 0; i < Size * Size; i++)
        {
            detail[i * 4 + 0] = ToByte(b.MaskB.Data[i]);
            detail[i * 4 + 1] = ToByte(b.MaskC.Data[i]);
            detail[i * 4 + 2] = ToByte(b.Grain.Data[i]);
            detail[i * 4 + 3] = ToByte(b.Roughness.Data[i]);
        }
        return detail;
    }

    /// <summary>Peak-to-trough height of a layer in metres, controlling normal relief steepness.</summary>
    private static float Relief(GroundLayer layer) => layer switch
    {
        GroundLayer.Rock => 0.28f,
        GroundLayer.Gravel => 0.075f,
        GroundLayer.Soil => 0.06f,
        GroundLayer.Grass => 0.085f,
        GroundLayer.LeafLitter => 0.06f,
        GroundLayer.Snow => 0.09f,
        _ => 0.055f, // Sand
    };

    private static byte[] PackNormalHeight(float[] heights, byte[]? normal, float relief)
    {
        var data = new byte[Size * Size * 4];
        var field = new GroundField(Size);
        Buffer.BlockCopy(heights, 0, field.Data, 0, heights.Length * sizeof(float));
        // Scharr gradient returns delta-height per 1 texel; divide by metres-per-texel for true world slope.
        float slope = relief / (TileMeters / Size);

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
                    var (du, dv) = field.ScharrGradient(x, y);
                    Vector3 n = Vector3.Normalize(new Vector3(-du * slope, -dv * slope, 1f));
                    data[i * 4 + 0] = ToByte(n.X * 0.5f + 0.5f);
                    data[i * 4 + 1] = ToByte(n.Y * 0.5f + 0.5f);
                    data[i * 4 + 2] = ToByte(n.Z * 0.5f + 0.5f);
                }
                data[i * 4 + 3] = ToByte(Math.Clamp(heights[i], 0f, 1f));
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
    // Multi-pass Substance-style 100% seamlessly tileable material recipes (all 7 GroundLayers)
    // =====================================================================================================

    private static LayerBuffers Synthesize(GroundLayer layer) => layer switch
    {
        GroundLayer.Sand => BuildSand(),
        GroundLayer.Rock => BuildRock(),
        GroundLayer.Gravel => BuildGravel(),
        GroundLayer.Soil => BuildSoil(),
        GroundLayer.Grass => BuildGrass(),
        GroundLayer.LeafLitter => BuildLeafLitter(),
        _ => BuildSnow(),
    };

    // -----------------------------------------------------------------------------------------------------
    // 1. ROCK — Voronoi tilted-plane rock blocks, SlopeBlur(Min) chipped angular facets, sedimentary strata,
    //           deep F2-F1 fracture seams, crevice moss/lichen, multi-radius AO & mineral roughness.
    // -----------------------------------------------------------------------------------------------------
    private static LayerBuffers BuildRock()
    {
        var warpU = GroundField.Fill(Size, (u, v) => GroundField.PerlinFbm(u, v, 5, 4, 201));
        var warpV = GroundField.Fill(Size, (u, v) => GroundField.PerlinFbm(u, v, 5, 4, 202));

        var blocks = new GroundField(Size);
        var cracks = new GroundField(Size);
        var strata = new GroundField(Size);
        var micro = new GroundField(Size);
        var lichenNoise = new GroundField(Size);

        float inv = 1f / Size;
        for (int y = 0; y < Size; y++)
        {
            float v = (y + 0.5f) * inv;
            int row = y * Size;
            for (int x = 0; x < Size; x++)
            {
                float u = (x + 0.5f) * inv;
                int idx = row + x;
                float wu = u + (warpU.Data[idx] - 0.5f) * 0.085f;
                float wv = v + (warpV.Data[idx] - 0.5f) * 0.085f;

                var vBig = GroundField.Voronoi(wu, wv, 5, 211, 0.88f);
                var vMed = GroundField.Voronoi(wu, wv, 11, 212, 0.86f);
                var vSmall = GroundField.Voronoi(wu, wv, 23, 213, 0.82f);

                // Stepped planar cleavage blocks + ridged outcrop mass
                float ridge = GroundField.RidgedFbm(wu, wv, 4, 5, 214, 1.5f);
                float block = MathF.Max(vBig.Plane * 0.72f + 0.14f, vMed.Plane * 0.62f + 0.10f);
                block = block * 0.68f + ridge * 0.32f;

                // Terraced sedimentary strata ledges warped organically
                float sCoord = v * 6f + (warpV.Data[idx] - 0.5f) * 1.4f + block * 1.8f;
                float sFrac = sCoord - MathF.Floor(sCoord);
                float terrace = Smooth(0.08f, 0.32f, sFrac) - Smooth(0.75f, 0.96f, sFrac) * 0.35f;
                strata.Data[idx] = terrace;

                // Crisp structural fractures (F2 - F1) modulated by a regional fracture mask so massive cohesive
                // cliff slabs alternate organically with fissured rock joints (avoiding uniform cobblestone look)
                float fracZone = Smooth(0.28f, 0.72f, GroundField.PerlinFbm(u, v, 3, 3, 218));
                float cBig = (1f - Smooth(0.0f, 0.048f, vBig.Edge)) * (0.45f + 0.55f * fracZone);
                float cMed = (1f - Smooth(0.0f, 0.036f, vMed.Edge)) * 0.42f * fracZone;
                float cFine = (1f - Smooth(0.0f, 0.030f, vSmall.Edge)) * 0.20f * Smooth(0.45f, 0.80f, ridge) * fracZone;
                float crack = Math.Clamp(MathF.Max(cBig, MathF.Max(cMed, cFine)), 0f, 1f);
                cracks.Data[idx] = crack;

                // Combine massive ridged cliff relief, tilted planar slabs, and horizontal bedding ledges
                float slab = GroundField.PerlinFbmAniso(wu, wv, 3, 7, 5, 219, 0.54f);
                blocks.Data[idx] = slab * 0.42f + block * 0.46f + terrace * 0.16f - crack * 0.28f;
                micro.Data[idx] = GroundField.PerlinFbm(u, v, 24, 4, 215, 0.55f);
                lichenNoise.Data[idx] = GroundField.PerlinFbm(u, v, 8, 4, 216);
            }
        }

        // Substance-style SlopeBlur(Min) chips angular facets and bevels rock faces realistically!
        var chipSlope = GroundField.Fill(Size, (u, v) => GroundField.RidgedFbm(u, v, 14, 4, 217, 1.4f));
        var chipped = blocks.SlopeBlur(chipSlope, 11f, 7, SlopeBlurMode.Min);

        var height = new GroundField(Size);
        for (int i = 0; i < height.Data.Length; i++)
        {
            float h = chipped.Data[i] * 0.80f + blocks.Data[i] * 0.20f + (micro.Data[i] - 0.5f) * 0.065f - cracks.Data[i] * 0.14f;
            height.Data[i] = h;
        }
        height.Normalize(0.02f, 0.98f);

        var ao = height.ComputeAO(3.2f);
        var curv = height.ComputeCurvature(5, 3.8f);

        var maskB = new GroundField(Size);
        var maskC = new GroundField(Size);
        var grain = new GroundField(Size);
        var rough = new GroundField(Size);

        for (int i = 0; i < height.Data.Length; i++)
        {
            float c = cracks.Data[i];
            float edgeWear = Smooth(0.54f, 0.82f, curv.Data[i]);
            // MaskB: mineral strata + weathered rock edge highlights
            maskB.Data[i] = Math.Clamp(strata.Data[i] * 0.65f + edgeWear * 0.45f, 0f, 1f);
            // MaskC: lichen/moss settles on stable micro-ledges & damp crevices, never inside razor deep cracks
            float moss = Smooth(0.56f, 0.74f, lichenNoise.Data[i] + (1f - ao.Data[i]) * 0.22f) * (1f - c * 0.8f);
            maskC.Data[i] = Math.Clamp(moss, 0f, 1f);
            // Grain: physical cavity AO + crisp mineral sparkle + edge highlight
            float mineral = 0.5f + (micro.Data[i] - 0.5f) * 0.26f + edgeWear * 0.12f - c * 0.22f;
            grain.Data[i] = Math.Clamp(mineral * (0.45f + 0.55f * ao.Data[i]), 0.08f, 0.95f);
            // Roughness: exposed mineral facets semi-matte (0.50-0.65), dusty cracks & moss rough (0.84-0.94)
            rough.Data[i] = Math.Clamp(0.62f - edgeWear * 0.14f + c * 0.24f + moss * 0.22f + (micro.Data[i] - 0.5f) * 0.16f, 0.35f, 0.96f);
        }

        return new LayerBuffers(height, maskB, maskC, grain, rough);
    }

    // -----------------------------------------------------------------------------------------------------
    // 2. GRASS — Rough cloddy soil base + matted dead thatch + ~450 natural radial clumps of curved, ribbed
    //            botanical grass blades + deep root cavity AO + waxy blade roughness.
    // -----------------------------------------------------------------------------------------------------
    private static LayerBuffers BuildGrass()
    {
        // Underlying cloddy humus + lush soft turf mounds so ground reads as dense meadow turf (not loose straw)
        var barePatch = GroundField.Fill(Size, (u, v) => GroundField.PerlinFbm(u, v, 4, 4, 303));
        var dryPatch = GroundField.Fill(Size, (u, v) => GroundField.PerlinFbm(u, v, 3, 4, 304));
        var baseH = GroundField.Fill(Size, (u, v) =>
        {
            float clod = GroundField.PerlinFbm(u, v, 14, 5, 301, 0.55f);
            float mound = GroundField.PerlinFbm(u, v, 8, 4, 307, 0.52f);
            float grit = GroundField.Perlin(u, v, 192, 302);
            float turf = Smooth(0.28f, 0.50f, barePatch.Sample(u, v));
            return 0.05f + clod * 0.14f + mound * 0.22f * turf + grit * 0.03f;
        });

        var maskB = new GroundField(Size, 0f);
        var maskC = GroundField.Fill(Size, (u, v) => 1f - Smooth(0.24f, 0.44f, barePatch.Sample(u, v)));
        var tone = GroundField.Fill(Size, (u, v) => 0.38f + GroundField.PerlinFbm(u, v, 20, 3, 305) * 0.20f);
        var rough = GroundField.Fill(Size, (u, v) => 0.84f - Smooth(0.28f, 0.50f, barePatch.Sample(u, v)) * 0.24f);

        var canvas = new StampCanvas(Size, baseH, maskB, maskC, tone, rough);
        var rng = new Random(14001);

        // Pass 1: Matted dry thatch blades lying near the soil (high MaskB = golden-brown dry grass)
        for (int i = 0; i < 3200; i++)
        {
            float cx = rng.NextSingle() * Size;
            float cy = rng.NextSingle() * Size;
            float bare = barePatch.Sample(cx / Size, cy / Size);
            if (bare < 0.28f && rng.NextSingle() < 0.82f) continue;

            float angle = rng.NextSingle() * MathF.Tau;
            float len = 20f + rng.NextSingle() * 28f;
            float wid = 4.5f + rng.NextSingle() * 3.4f;
            float bend = (rng.NextSingle() - 0.5f) * 0.50f;
            float bh = baseH.Sample(cx / Size, cy / Size);
            canvas.StampGrassBlade(cx, cy, angle, len, wid, bend, bh * 0.8f, bh + 0.22f + rng.NextSingle() * 0.10f,
                maskB: 0.72f + rng.NextSingle() * 0.28f,
                tone: 0.40f + rng.NextSingle() * 0.16f,
                rough: 0.74f + rng.NextSingle() * 0.12f);
        }

        // Pass 2: Dense mid-canopy broad meadow grass blades
        for (int i = 0; i < 4800; i++)
        {
            float cx = rng.NextSingle() * Size;
            float cy = rng.NextSingle() * Size;
            float bare = barePatch.Sample(cx / Size, cy / Size);
            if (bare < 0.31f && rng.NextSingle() < 0.86f) continue;

            float dry = Smooth(0.46f, 0.72f, dryPatch.Sample(cx / Size, cy / Size));
            float angle = rng.NextSingle() * MathF.Tau;
            float len = 22f + rng.NextSingle() * 30f;
            float wid = 4.8f + rng.NextSingle() * 3.6f;
            float bend = (rng.NextSingle() - 0.5f) * 0.58f;
            float tipH = 0.48f + rng.NextSingle() * 0.26f;
            canvas.StampGrassBlade(cx, cy, angle, len, wid, bend, 0.24f, tipH,
                maskB: Math.Clamp(dry * 0.82f + (rng.NextSingle() < 0.16f ? 0.45f : 0.06f), 0f, 1f),
                tone: 0.46f + rng.NextSingle() * 0.22f,
                rough: 0.48f + dry * 0.22f + rng.NextSingle() * 0.10f);
        }

        // Pass 3: ~560 lush hero radial grass tufts (each fans 8-12 curving broader blades from a shared crown)
        for (int c = 0; c < 560; c++)
        {
            float rx = rng.NextSingle() * Size;
            float ry = rng.NextSingle() * Size;
            float bare = barePatch.Sample(rx / Size, ry / Size);
            if (bare < 0.33f) continue;

            float dry = Smooth(0.48f, 0.74f, dryPatch.Sample(rx / Size, ry / Size));
            int blades = 8 + rng.Next(5);
            float baseAngle = rng.NextSingle() * MathF.Tau;
            for (int b = 0; b < blades; b++)
            {
                float a = baseAngle + (b + (rng.NextSingle() - 0.5f) * 0.65f) * (MathF.Tau / blades);
                float bx = rx + MathF.Cos(a) * (1f + rng.NextSingle() * 5f);
                float by = ry + MathF.Sin(a) * (1f + rng.NextSingle() * 5f);
                float len = 24f + rng.NextSingle() * 28f;
                float wid = 5.0f + rng.NextSingle() * 3.2f;
                float bend = (rng.NextSingle() - 0.5f) * 0.62f;
                float tipH = 0.64f + rng.NextSingle() * 0.28f;
                canvas.StampGrassBlade(bx, by, a, len, wid, bend, 0.32f, tipH,
                    maskB: Math.Clamp(dry * 0.72f + rng.NextSingle() * 0.20f, 0f, 1f),
                    tone: 0.54f + rng.NextSingle() * 0.20f,
                    rough: 0.44f + dry * 0.20f + rng.NextSingle() * 0.08f);
            }
        }

        // Tiny scattered pebbles inside exposed bare soil patches
        for (int s = 0; s < 160; s++)
        {
            float sx = rng.NextSingle() * Size, sy = rng.NextSingle() * Size;
            if (barePatch.Sample(sx / Size, sy / Size) > 0.42f) continue;
            canvas.StampStone(sx, sy, rng.NextSingle() * MathF.Tau, 3f + rng.NextSingle() * 5f, 2.5f + rng.NextSingle() * 4f,
                0.10f, 0.14f, (rng.NextSingle() - 0.5f), (rng.NextSingle() - 0.5f), 6, 0.5f, 350 + s, 0.2f, 0.52f, 0.72f);
        }

        canvas.Height.Normalize(0.02f, 0.98f);
        var ao = canvas.Height.ComputeAO(3.0f);
        var grain = new GroundField(Size);
        for (int i = 0; i < grain.Data.Length; i++)
            grain.Data[i] = Math.Clamp(canvas.Tone.Data[i] * (0.42f + 0.58f * ao.Data[i]), 0.08f, 0.96f);

        return new LayerBuffers(canvas.Height, canvas.MaskB, canvas.MaskC, grain, canvas.Roughness);
    }

    // -----------------------------------------------------------------------------------------------------
    // 3. LEAF LITTER — Damp forest humus + mossy cushions + broken twigs & pine needles + 3 depth-sorted
    //                  tiers of veined, lobed/serrated botanical leaves with curl & cast height AO.
    // -----------------------------------------------------------------------------------------------------
    private static LayerBuffers BuildLeafLitter()
    {
        var mossField = GroundField.Fill(Size, (u, v) => Smooth(0.56f, 0.76f, GroundField.PerlinFbm(u, v, 4, 4, 401)));
        var baseH = GroundField.Fill(Size, (u, v) =>
        {
            float humus = GroundField.PerlinFbm(u, v, 16, 5, 402, 0.55f);
            float micro = GroundField.Perlin(u, v, 160, 403);
            return 0.06f + humus * 0.14f + micro * 0.03f;
        });
        var maskB = new GroundField(Size, 0.85f); // dark forest humus starts on colorB (brown earth)
        var maskC = mossField.Clone();
        var tone = GroundField.Fill(Size, (u, v) => 0.30f + GroundField.PerlinFbm(u, v, 24, 3, 404) * 0.14f);
        var rough = GroundField.Fill(Size, (u, v) => 0.82f - mossField.Sample(u, v) * 0.10f);

        // Raise velvety mossy cushions slightly above soil
        for (int i = 0; i < baseH.Data.Length; i++)
            baseH.Data[i] += mossField.Data[i] * 0.14f;

        var canvas = new StampCanvas(Size, baseH, maskB, maskC, tone, rough);
        var rng = new Random(15002);

        // Pass 1: Pine needles & small forest twigs scattered on the humus bed
        for (int i = 0; i < 750; i++)
        {
            float cx = rng.NextSingle() * Size, cy = rng.NextSingle() * Size;
            bool twig = i < 240;
            float len = twig ? 28f + rng.NextSingle() * 52f : 14f + rng.NextSingle() * 18f;
            float wid = twig ? 3.5f + rng.NextSingle() * 4.5f : 1.8f + rng.NextSingle() * 1.2f;
            canvas.StampTwig(cx, cy, rng.NextSingle() * MathF.Tau, len, wid, (rng.NextSingle() - 0.5f) * 0.35f,
                0.18f + rng.NextSingle() * 0.08f, twig ? 0.16f : 0.07f,
                maskB: 0.90f, tone: twig ? 0.34f + rng.NextSingle() * 0.14f : 0.42f + rng.NextSingle() * 0.14f,
                rough: twig ? 0.84f : 0.68f);
        }

        // Pass 2..4: Three depth-sorted layers of veined botanical leaves (decayed bottom -> mid -> fresh curled top)
        int[] counts = [780, 720, 620];
        float[] baseHeights = [0.24f, 0.42f, 0.60f];
        float[] thicknesses = [0.14f, 0.18f, 0.22f];
        float[] toneBases = [0.34f, 0.50f, 0.62f];
        float[] roughBases = [0.76f, 0.56f, 0.40f]; // fresh leaves have waxy sheen; decayed bottom leaves are matte/damp

        for (int tier = 0; tier < 3; tier++)
        {
            for (int i = 0; i < counts[tier]; i++)
            {
                float cx = rng.NextSingle() * Size, cy = rng.NextSingle() * Size;
                // Keep some mossy cushions peeking through
                if (tier == 2 && mossField.Sample(cx / Size, cy / Size) > 0.65f && rng.NextSingle() < 0.7f) continue;

                float len = 24f + rng.NextSingle() * 34f;
                float wid = len * (0.44f + rng.NextSingle() * 0.28f);
                float angle = rng.NextSingle() * MathF.Tau;
                float tiltU = (rng.NextSingle() - 0.5f) * 0.55f;
                float tiltV = (rng.NextSingle() - 0.5f) * 0.55f;
                float bh = baseHeights[tier] + rng.NextSingle() * 0.14f;
                // Mix dead brown (MaskB high) and fresher greenish/olive leaves (MaskB lower)
                float deadness = tier == 0 ? 0.75f + rng.NextSingle() * 0.25f
                               : tier == 1 ? 0.45f + rng.NextSingle() * 0.45f
                                           : 0.18f + rng.NextSingle() * 0.68f;
                canvas.StampLeaf(cx, cy, angle, len, wid, tiltU, tiltV, bh, thicknesses[tier],
                    maskB: deadness,
                    tone: toneBases[tier] + (rng.NextSingle() - 0.5f) * 0.18f,
                    rough: roughBases[tier] + (rng.NextSingle() - 0.5f) * 0.14f,
                    lobeStyle: rng.Next(2));
            }
        }

        // Top scattered twigs resting across leaves
        for (int i = 0; i < 65; i++)
        {
            float cx = rng.NextSingle() * Size, cy = rng.NextSingle() * Size;
            canvas.StampTwig(cx, cy, rng.NextSingle() * MathF.Tau, 36f + rng.NextSingle() * 58f, 3.8f + rng.NextSingle() * 4.2f,
                (rng.NextSingle() - 0.5f) * 0.4f, 0.72f, 0.20f, 0.92f, 0.44f + rng.NextSingle() * 0.14f, 0.85f);
        }

        canvas.Height.Normalize(0.02f, 0.98f);
        var ao = canvas.Height.ComputeAO(3.1f);
        var grain = new GroundField(Size);
        for (int i = 0; i < grain.Data.Length; i++)
            grain.Data[i] = Math.Clamp(canvas.Tone.Data[i] * (0.38f + 0.62f * ao.Data[i]), 0.08f, 0.96f);

        return new LayerBuffers(canvas.Height, canvas.MaskB, canvas.MaskC, grain, canvas.Roughness);
    }

    // -----------------------------------------------------------------------------------------------------
    // 4. SAND — Bifurcating (Y-junction) asymmetric wind ripples (gentle windward ramp, steeper lee face),
    //           wind-drifted SlopeBlur(Max), trough pebbles/shell flecks, and quartz crystal sparkle roughness.
    // -----------------------------------------------------------------------------------------------------
    private static LayerBuffers BuildSand()
    {
        var height = new GroundField(Size);
        var troughMask = new GroundField(Size);
        var patchField = new GroundField(Size);
        var quartzField = new GroundField(Size);

        float inv = 1f / Size;
        for (int y = 0; y < Size; y++)
        {
            float v = (y + 0.5f) * inv;
            int row = y * Size;
            for (int x = 0; x < Size; x++)
            {
                float u = (x + 0.5f) * inv;
                int idx = row + x;

                // Two slightly different integer-tileable wave trains blended via low-frequency Perlin ->
                // creates genuine natural Y-junction ripple bifurcations & terminations (no rigid stripes!).
                float warp1 = GroundField.PerlinFbmAniso(u, v, 3, 2, 4, 501) * 1.65f;
                float warp2 = GroundField.PerlinFbmAniso(u, v, 2, 3, 4, 502) * 1.85f;
                float blend = Smooth(0.28f, 0.72f, GroundField.PerlinFbm(u, v, 2, 3, 503));

                // Skewed ripple wave: integer periods (u*2 + v*14) and (-u*1 + v*16) tile seamlessly!
                float pA = (v * 14f + u * 2f) + warp1;
                float pB = (v * 16f - u * 1f) + warp2;

                // Asymmetric aeolian sand profile: gentle windward ramp, sharper leeward slip face
                static float AsymmetricWave(float phase)
                {
                    float f = phase - MathF.Floor(phase); // 0..1
                    // Windward rise over 0..0.68, steep leeward drop over 0.68..1.0
                    float rise = f < 0.68f ? Smooth(0f, 0.68f, f) : 1f - Smooth(0.68f, 1f, f);
                    return MathF.Pow(rise, 1.35f);
                }

                float rA = AsymmetricWave(pA);
                float rB = AsymmetricWave(pB);
                // Smooth max/blend preserves sharp crests at Y-junctions
                float ripple = MathF.Max(rA * (1f - blend * 0.45f), rB * (0.55f + blend * 0.45f));

                // Broad dune undulation + fine wind-blown micro grain
                float dune = GroundField.PerlinFbmAniso(u, v, 2, 4, 3, 504);
                float microGrain = Value(u, v, 512, 505);
                float fineGrain = GroundField.Perlin(u, v, 128, 506);

                height.Data[idx] = dune * 0.24f + ripple * 0.66f + fineGrain * 0.055f + microGrain * 0.045f;
                troughMask.Data[idx] = 1f - Smooth(0.10f, 0.42f, ripple);
                patchField.Data[idx] = Smooth(0.35f, 0.72f, GroundField.PerlinFbm(u, v, 3, 4, 507));
                quartzField.Data[idx] = microGrain;
            }
        }

        // Subtle windward drift smoothing via SlopeBlur(Max)
        var driftSlope = GroundField.Fill(Size, (u, v) => GroundField.PerlinFbmAniso(u, v, 4, 12, 3, 508));
        var drifted = height.SlopeBlur(driftSlope, 4f, 4, SlopeBlurMode.Max);
        for (int i = 0; i < height.Data.Length; i++)
            height.Data[i] = height.Data[i] * 0.70f + drifted.Data[i] * 0.30f;

        // Scatter fine wind-sorted gravel grains & shell flecks specifically inside ripple troughs!
        var maskB = patchField.Clone();
        var maskC = new GroundField(Size, 0f);
        var tone = GroundField.Fill(Size, (u, v) => 0.50f + (Value(u, v, 384, 509) - 0.5f) * 0.22f);
        var rough = new GroundField(Size, 0.72f);

        var canvas = new StampCanvas(Size, height, maskB, maskC, tone, rough);
        var rng = new Random(16003);
        for (int i = 0; i < 650; i++)
        {
            float sx = rng.NextSingle() * Size, sy = rng.NextSingle() * Size;
            float inTrough = troughMask.Sample(sx / Size, sy / Size);
            if (inTrough < 0.35f && rng.NextSingle() < 0.85f) continue;
            float r = 1.8f + rng.NextSingle() * 3.8f;
            float baseH = height.Sample(sx / Size, sy / Size);
            canvas.StampStone(sx, sy, rng.NextSingle() * MathF.Tau, r, r * (0.65f + rng.NextSingle() * 0.5f),
                baseH, 0.08f + rng.NextSingle() * 0.07f, (rng.NextSingle() - 0.5f), (rng.NextSingle() - 0.5f),
                6, 0.55f, 520 + i, maskB: 0.35f, tone: 0.44f + rng.NextSingle() * 0.26f, rough: 0.62f);
        }

        height.Normalize(0.04f, 0.96f);
        var ao = height.ComputeAO(1.8f);
        var grain = new GroundField(Size);
        for (int i = 0; i < grain.Data.Length; i++)
        {
            float glint = Smooth(0.93f, 0.99f, quartzField.Data[i]);
            float trough = troughMask.Data[i];
            maskB.Data[i] = Math.Clamp(patchField.Data[i] * 0.75f + trough * 0.25f, 0f, 1f);
            maskC.Data[i] = Math.Clamp(trough * 0.35f + glint * 0.5f, 0f, 1f);
            grain.Data[i] = Math.Clamp((canvas.Tone.Data[i] + glint * 0.14f) * (0.72f + 0.28f * ao.Data[i]), 0.15f, 0.98f);
            rough.Data[i] = Math.Clamp(0.72f + (quartzField.Data[i] - 0.5f) * 0.16f - glint * 0.48f, 0.18f, 0.92f);
        }

        return new LayerBuffers(height, maskB, maskC, grain, rough);
    }

    // -----------------------------------------------------------------------------------------------------
    // 5. GRAVEL — Compacted sandy-silt bed + 3 size tiers of angular faceted polygonal stones (cobbles,
    //             crushed gravel, fine grit) + SlopeBlur(Min) edge chipping + strong pocket AO.
    // -----------------------------------------------------------------------------------------------------
    private static LayerBuffers BuildGravel()
    {
        var baseH = GroundField.Fill(Size, (u, v) => 0.05f + GroundField.PerlinFbm(u, v, 24, 4, 601) * 0.10f + Value(u, v, 384, 602) * 0.03f);
        var maskB = new GroundField(Size, 0f);
        var maskC = new GroundField(Size, 1f); // fine compacted grit bed between stones
        var tone = GroundField.Fill(Size, (u, v) => 0.38f + (Value(u, v, 384, 603) - 0.5f) * 0.18f);
        var rough = new GroundField(Size, 0.88f);

        var canvas = new StampCanvas(Size, baseH, maskB, maskC, tone, rough);
        var rng = new Random(17004);

        // Tier 3 (background fine grit chips): 3,200 tiny angular chips
        for (int i = 0; i < 3200; i++)
        {
            float cx = rng.NextSingle() * Size, cy = rng.NextSingle() * Size;
            float rx = 4.5f + rng.NextSingle() * 6.5f;
            float ry = rx * (0.55f + rng.NextSingle() * 0.55f);
            float t = rng.NextSingle();
            canvas.StampStone(cx, cy, rng.NextSingle() * MathF.Tau, rx, ry,
                0.10f + rng.NextSingle() * 0.10f, 0.22f + rng.NextSingle() * 0.14f,
                (rng.NextSingle() - 0.5f) * 0.8f, (rng.NextSingle() - 0.5f) * 0.8f,
                5 + rng.Next(4), 0.72f, 610 + i,
                maskB: Smooth(0.45f, 0.65f, t),
                tone: 0.38f + t * 0.30f,
                rough: 0.56f + rng.NextSingle() * 0.24f);
        }

        // Tier 2 (medium angular crushed gravel): 920 pieces
        for (int i = 0; i < 920; i++)
        {
            float cx = rng.NextSingle() * Size, cy = rng.NextSingle() * Size;
            float rx = 10f + rng.NextSingle() * 14f;
            float ry = rx * (0.52f + rng.NextSingle() * 0.52f);
            float t = rng.NextSingle();
            canvas.StampStone(cx, cy, rng.NextSingle() * MathF.Tau, rx, ry,
                0.20f + rng.NextSingle() * 0.16f, 0.34f + rng.NextSingle() * 0.18f,
                (rng.NextSingle() - 0.5f) * 0.9f, (rng.NextSingle() - 0.5f) * 0.9f,
                5 + rng.Next(4), 0.68f, 4000 + i,
                maskB: Smooth(0.42f, 0.68f, t),
                tone: 0.36f + t * 0.36f,
                rough: 0.48f + rng.NextSingle() * 0.28f);
        }

        // Tier 1 (hero cobbles / larger broken rocks): 145 pieces
        for (int i = 0; i < 145; i++)
        {
            float cx = rng.NextSingle() * Size, cy = rng.NextSingle() * Size;
            float rx = 20f + rng.NextSingle() * 20f;
            float ry = rx * (0.58f + rng.NextSingle() * 0.44f);
            float t = rng.NextSingle();
            canvas.StampStone(cx, cy, rng.NextSingle() * MathF.Tau, rx, ry,
                0.32f + rng.NextSingle() * 0.18f, 0.42f + rng.NextSingle() * 0.18f,
                (rng.NextSingle() - 0.5f) * 0.75f, (rng.NextSingle() - 0.5f) * 0.75f,
                6 + rng.Next(4), 0.58f, 3400 + i,
                maskB: Smooth(0.40f, 0.70f, t),
                tone: 0.40f + t * 0.34f,
                rough: 0.42f + rng.NextSingle() * 0.26f);
        }

        // Light SlopeBlur(Min) chips stone rims subtly + fine mineral micro-texture
        var chip = GroundField.Fill(Size, (u, v) => GroundField.PerlinFbm(u, v, 32, 3, 604));
        var chipped = canvas.Height.SlopeBlur(chip, 3.5f, 4, SlopeBlurMode.Min);
        var micro = GroundField.Fill(Size, (u, v) => Value(u, v, 384, 605));
        for (int i = 0; i < canvas.Height.Data.Length; i++)
            canvas.Height.Data[i] = chipped.Data[i] * 0.65f + canvas.Height.Data[i] * 0.35f + (micro.Data[i] - 0.5f) * 0.025f;

        canvas.Height.Normalize(0.02f, 0.98f);
        var ao = canvas.Height.ComputeAO(3.5f);
        var grain = new GroundField(Size);
        for (int i = 0; i < grain.Data.Length; i++)
            grain.Data[i] = Math.Clamp((canvas.Tone.Data[i] + (micro.Data[i] - 0.5f) * 0.12f) * (0.32f + 0.68f * ao.Data[i]), 0.08f, 0.96f);

        return new LayerBuffers(canvas.Height, canvas.MaskB, canvas.MaskC, grain, canvas.Roughness);
    }

    // -----------------------------------------------------------------------------------------------------
    // 6. SOIL — Organic cloddy humus shaped by SlopeBlur(Max+Min), warped fine mud/desiccation cracks,
    //           damp low-lying glossy hollows, embedded small pebbles & dried rootlets.
    // -----------------------------------------------------------------------------------------------------
    private static LayerBuffers BuildSoil()
    {
        var warpU = GroundField.Fill(Size, (u, v) => GroundField.PerlinFbm(u, v, 6, 4, 701));
        var warpV = GroundField.Fill(Size, (u, v) => GroundField.PerlinFbm(u, v, 6, 4, 702));

        var clods = new GroundField(Size);
        var cracks = new GroundField(Size);
        var damp = new GroundField(Size);
        var micro = new GroundField(Size);

        float inv = 1f / Size;
        for (int y = 0; y < Size; y++)
        {
            float v = (y + 0.5f) * inv;
            int row = y * Size;
            for (int x = 0; x < Size; x++)
            {
                float u = (x + 0.5f) * inv;
                int idx = row + x;
                float wu = u + (warpU.Data[idx] - 0.5f) * 0.06f;
                float wv = v + (warpV.Data[idx] - 0.5f) * 0.06f;

                float macro = GroundField.PerlinFbm(u, v, 4, 5, 703, 0.55f);
                float mid = GroundField.PerlinFbm(wu, wv, 14, 4, 704, 0.55f);
                var vor = GroundField.Voronoi(wu, wv, 12, 705, 0.88f);
                var fineVor = GroundField.Voronoi(wu, wv, 36, 706, 0.85f);

                // Damp patches gather in lower depressions
                float wet = Smooth(0.50f, 0.76f, 1f - macro * 0.65f + (GroundField.PerlinFbm(u, v, 3, 3, 707) - 0.5f) * 0.5f);
                damp.Data[idx] = wet;

                // Fine desiccation cracks form primarily in drier elevated clay patches
                float crack = (1f - Smooth(0.0f, 0.048f, vor.Edge)) * (1f - wet * 0.85f);
                cracks.Data[idx] = crack;

                // Organic crumb/clod structure (no golf-ball dimples!)
                float crumb = (1f - fineVor.F1) * 0.16f + mid * 0.48f + macro * 0.36f;
                clods.Data[idx] = crumb - crack * 0.24f;
                micro.Data[idx] = Value(u, v, 384, 708);
            }
        }

        // Clump earth gently with SlopeBlur(Max), then crumble sharp ridges with fine noise
        var slopeSrc = GroundField.Fill(Size, (u, v) => GroundField.PerlinFbm(u, v, 18, 4, 709));
        var clumped = clods.SlopeBlur(slopeSrc, 6f, 5, SlopeBlurMode.Max);
        var height = new GroundField(Size);
        for (int i = 0; i < height.Data.Length; i++)
            height.Data[i] = clumped.Data[i] * 0.55f + clods.Data[i] * 0.45f + (micro.Data[i] - 0.5f) * 0.055f - cracks.Data[i] * 0.12f;

        var maskB = damp.Clone();
        var maskC = new GroundField(Size, 0f);
        var tone = new GroundField(Size);
        var rough = new GroundField(Size);
        for (int i = 0; i < height.Data.Length; i++)
        {
            float w = damp.Data[i];
            tone.Data[i] = Math.Clamp(0.48f + (micro.Data[i] - 0.5f) * 0.22f - w * 0.10f - cracks.Data[i] * 0.18f, 0.12f, 0.88f);
            rough.Data[i] = Math.Clamp(0.86f - w * 0.34f + (micro.Data[i] - 0.5f) * 0.12f, 0.38f, 0.96f);
        }

        // Embed scattered angular pebbles & fine organic rootlets/twigs
        var canvas = new StampCanvas(Size, height, maskB, maskC, tone, rough);
        var rng = new Random(18005);
        for (int i = 0; i < 260; i++)
        {
            float cx = rng.NextSingle() * Size, cy = rng.NextSingle() * Size;
            float r = 3.2f + rng.NextSingle() * 7.5f;
            float bh = height.Sample(cx / Size, cy / Size);
            canvas.StampStone(cx, cy, rng.NextSingle() * MathF.Tau, r, r * (0.6f + rng.NextSingle() * 0.5f),
                bh - 0.02f, 0.14f + rng.NextSingle() * 0.12f, (rng.NextSingle() - 0.5f), (rng.NextSingle() - 0.5f),
                6, 0.65f, 750 + i, maskB: 0.15f, tone: 0.54f + rng.NextSingle() * 0.22f, rough: 0.64f);
            // Mark small pebbles into MaskC
            int ix = Wrap((int)cx, Size), iy = Wrap((int)cy, Size);
            int rad = (int)MathF.Ceiling(r);
            for (int oy = -rad; oy <= rad; oy++)
            for (int ox = -rad; ox <= rad; ox++)
            {
                if (ox * ox + oy * oy > r * r) continue;
                int idx = Wrap(iy + oy, Size) * Size + Wrap(ix + ox, Size);
                if (canvas.Height.Data[idx] > bh + 0.02f) maskC.Data[idx] = 0.85f;
            }
        }
        for (int i = 0; i < 320; i++)
        {
            float cx = rng.NextSingle() * Size, cy = rng.NextSingle() * Size;
            float bh = height.Sample(cx / Size, cy / Size);
            canvas.StampTwig(cx, cy, rng.NextSingle() * MathF.Tau, 14f + rng.NextSingle() * 24f, 1.8f + rng.NextSingle() * 1.6f,
                (rng.NextSingle() - 0.5f) * 0.55f, bh, 0.055f, 0.35f, 0.44f, 0.82f);
        }

        height.Normalize(0.02f, 0.98f);
        var ao = height.ComputeAO(2.8f);
        var grain = new GroundField(Size);
        for (int i = 0; i < grain.Data.Length; i++)
            grain.Data[i] = Math.Clamp(canvas.Tone.Data[i] * (0.45f + 0.55f * ao.Data[i]), 0.08f, 0.94f);

        return new LayerBuffers(height, canvas.MaskB, maskC, grain, canvas.Roughness);
    }

    // -----------------------------------------------------------------------------------------------------
    // 7. SNOW — Wind-carved sastrugi ridges (anisotropic drifts + SlopeBlur(Max) piled crests + sharp
    //           eroded lee undercuts), cool shadowed troughs, and crystalline micro-sparkle roughness.
    // -----------------------------------------------------------------------------------------------------
    private static LayerBuffers BuildSnow()
    {
        var baseDrift = GroundField.Fill(Size, (u, v) =>
        {
            // Broad wind-elongated drifts + medium sastrugi crests
            float broad = GroundField.PerlinFbmAniso(u, v, 2, 5, 4, 801, 0.52f);
            float sastrugi = GroundField.RidgedFbm(u, v, 4, 4, 802, 1.45f);
            float windStreak = GroundField.PerlinFbmAniso(u, v, 3, 14, 4, 803, 0.5f);
            return broad * 0.50f + sastrugi * 0.32f + windStreak * 0.18f;
        });

        // Substance SlopeBlur(Max) piles smooth windward snow crests; smoothed Min carves soft lee undercuts without hairlines
        var windSlope = GroundField.Fill(Size, (u, v) => GroundField.PerlinFbmAniso(u, v, 4, 10, 4, 804));
        var piled = baseDrift.SlopeBlur(windSlope, 16f, 8, SlopeBlurMode.Max).BoxBlur(2, 1);
        var scoured = baseDrift.SlopeBlur(windSlope, 8f, 5, SlopeBlurMode.Min).BoxBlur(2, 1);

        var crustNoise = GroundField.Fill(Size, (u, v) => GroundField.PerlinFbm(u, v, 20, 4, 805));
        var sparkleNoise = GroundField.Fill(Size, (u, v) => Value(u, v, 512, 806));
        var fineSnow = GroundField.Fill(Size, (u, v) => Value(u, v, 256, 807));

        var height = new GroundField(Size);
        for (int i = 0; i < height.Data.Length; i++)
        {
            float ridge = Smooth(0.45f, 0.78f, baseDrift.Data[i]);
            float h = piled.Data[i] * (0.45f + 0.30f * ridge) + scoured.Data[i] * (0.55f - 0.30f * ridge)
                    + (crustNoise.Data[i] - 0.5f) * 0.08f + (fineSnow.Data[i] - 0.5f) * 0.025f;
            height.Data[i] = h;
        }
        height.Normalize(0.05f, 0.98f);

        var ao = height.ComputeAO(2.0f);
        var curv = height.ComputeCurvature(6, 3.0f);

        var maskB = new GroundField(Size);
        var maskC = new GroundField(Size);
        var grain = new GroundField(Size);
        var rough = new GroundField(Size);

        for (int i = 0; i < height.Data.Length; i++)
        {
            float convex = Smooth(0.52f, 0.80f, curv.Data[i]);
            float concave = 1f - Smooth(0.24f, 0.52f, curv.Data[i]);
            float glint = Smooth(0.91f, 0.98f, sparkleNoise.Data[i]);
            // MaskB: wind-packed blue-white crust on exposed crests
            maskB.Data[i] = Math.Clamp(convex * 0.65f + Smooth(0.52f, 0.78f, crustNoise.Data[i]) * 0.35f, 0f, 1f);
            // MaskC: cool shadow tint in drift hollows
            maskC.Data[i] = Math.Clamp(concave * 0.60f + (1f - ao.Data[i]) * 0.55f, 0f, 1f);
            // Grain: crisp snow luminance + subtle ice crystal glint
            grain.Data[i] = Math.Clamp((0.50f + glint * 0.14f + (crustNoise.Data[i] - 0.5f) * 0.06f) * (0.78f + 0.22f * ao.Data[i]), 0.30f, 0.98f);
            // Roughness: soft powdery snow (0.58) with wind-glazed crust (0.38) and razor-crisp ice crystal sparkle (0.08)!
            rough.Data[i] = Math.Clamp(0.58f - convex * 0.18f - glint * 0.46f + (fineSnow.Data[i] - 0.5f) * 0.10f, 0.08f, 0.85f);
        }

        return new LayerBuffers(height, maskB, maskC, grain, rough);
    }
}
