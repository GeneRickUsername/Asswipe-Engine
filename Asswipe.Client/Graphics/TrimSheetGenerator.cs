using System.IO.Compression;
using System.Numerics;
using StbImageSharp;
using StbImageWriteSharp;

namespace Asswipe.Client.Graphics;

/// <summary>Built-in procedural X-axis seamless PBR trim sheets for settlements, architecture, and roads.</summary>
public enum TrimSheetKind : byte
{
    /// <summary>Timber-framed plaster, clay roof tiles, mullioned windows, timber doors, rusticated stone plinth.</summary>
    ArchVillage = 0,
    /// <summary>Running-bond brick, slate roof, arched urban windows, sandstone cornice, ashlar limestone plinth (identical UV strip layout to ArchVillage!).</summary>
    ArchTown = 1,
    /// <summary>Asphalt road, cobblestone street, packed dirt road, 45-deg granite curb/gutter, flagstone sidewalk.</summary>
    Road = 2
}

/// <summary>
/// Generates 1024x1024 X-axis seamless PBR trim sheets following Insomniac's "Ultimate Trim" layout:
/// horizontal bands wrap seamlessly along X (U), every strip boundary carries a baked 45-degree chamfered bevel
/// in its tangent-space normal map, and height is packed in <c>NormalHeight.A</c> so <c>gbuffer.frag</c>'s POM
/// raymarch renders real masonry, shingle, and cobblestone relief.
///
/// <para>
/// Architectural sheets (<see cref="TrimSheetKind.ArchVillage"/> and <see cref="TrimSheetKind.ArchTown"/>) share
/// <b>exact identical V-strip coordinates</b>, so any building mesh can switch architectural styles with zero UV edits:
/// <list type="bullet">
/// <item><c>V 0.0000..0.1250</c> (128 px): Roof tiles / shingles</item>
/// <item><c>V 0.1250..0.1875</c> ( 64 px): Cornice / eave molding (45° bevel)</item>
/// <item><c>V 0.1875..0.4375</c> (256 px): Main wall surface (stucco+timber / brick)</item>
/// <item><c>V 0.4375..0.5625</c> (128 px): Window bay strip (frame, sill, mullioned panes)</item>
/// <item><c>V 0.5625..0.6875</c> (128 px): Door &amp; storefront / striped awning strip</item>
/// <item><c>V 0.6875..0.7500</c> ( 64 px): Belt course / timber or stone stringer (45° bevel)</item>
/// <item><c>V 0.7500..0.9375</c> (192 px): Heavy rusticated / ashlar stone foundation plinth</item>
/// <item><c>V 0.9375..1.0000</c> ( 64 px): Dark iron / copper trim accent (lamps, roof ridges, railings)</item>
/// </list>
/// </para>
///
/// <para>
/// Road sheet (<see cref="TrimSheetKind.Road"/>):
/// <list type="bullet">
/// <item><c>V 0.0000..0.2500</c> (256 px): Paved asphalt city road (with subtle lane stripe &amp; wear)</item>
/// <item><c>V 0.2500..0.5000</c> (256 px): Cobblestone town street (arched stone courses)</item>
/// <item><c>V 0.5000..0.7500</c> (256 px): Packed dirt &amp; gravel village road (wheel ruts + verge)</item>
/// <item><c>V 0.7500..0.8750</c> (128 px): 45° beveled granite curb &amp; gutter</item>
/// <item><c>V 0.8750..1.0000</c> (128 px): Flagstone / concrete sidewalk pavers</item>
/// </list>
/// </para>
/// </summary>
public static class TrimSheetGenerator
{
    public const int Size = 2048;
    public const string Folder = "Assets/Textures/Trims";
    public const int RecipeVersion = 12;

    // Shared normalized V ranges (inclusive inner bounds with 2 px padding to prevent mip bleeding across strips).
    public readonly record struct Strip(float V0, float V1);

    public static readonly Strip Roof       = new(0.003f, 0.122f);
    public static readonly Strip Cornice    = new(0.128f, 0.184f);
    public static readonly Strip Wall       = new(0.191f, 0.434f);
    public static readonly Strip Window     = new(0.441f, 0.559f);
    public static readonly Strip Door       = new(0.566f, 0.684f);
    public static readonly Strip Belt       = new(0.691f, 0.747f);
    public static readonly Strip Foundation = new(0.754f, 0.934f);
    public static readonly Strip Accent     = new(0.941f, 0.997f);

    public static readonly Strip RoadAsphalt  = new(0.005f, 0.245f);
    public static readonly Strip RoadCobble   = new(0.255f, 0.495f);
    public static readonly Strip RoadDirt     = new(0.504f, 0.621f); // Dry packed country dirt & gravel footpath (Photos 1 & 2)
    public static readonly Strip RoadMud      = new(0.629f, 0.746f); // Churned wet mud track with ruts & puddles (Photos 3 & 4)
    public static readonly Strip RoadCurb     = new(0.755f, 0.870f);
    public static readonly Strip RoadSidewalk = new(0.880f, 0.995f);

    private static readonly string CacheDirectory = ResolveCacheDirectory();

    private static string ResolveCacheDirectory()
    {
        string? env = Environment.GetEnvironmentVariable("ASSWIPE_TRIM_CACHE")
            ?? Environment.GetEnvironmentVariable("ASSWIPE_SHADER_CACHE");
        string dir = !string.IsNullOrWhiteSpace(env)
            ? Path.Combine(env, "trims")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsswipeEngine", "TrimCache");
        try { Directory.CreateDirectory(dir); } catch { }
        return dir;
    }

    public static string FileName(TrimSheetKind kind) => kind switch
    {
        TrimSheetKind.ArchVillage => "arch_village",
        TrimSheetKind.ArchTown => "arch_town",
        TrimSheetKind.Road => "road_trim",
        _ => "arch_village"
    };

    /// <summary>Loads artist PNG overrides if present in <see cref="Folder"/>, else versioned local disk cache, else bakes procedurally.</summary>
    public static (byte[] Albedo, byte[] NormalHeight) Build(TrimSheetKind kind)
    {
        string stem = Path.Combine(Folder, FileName(kind));
        byte[]? albedo = LoadPng(stem + "_albedo.png");
        byte[]? normal = LoadPng(stem + "_normal.png");
        if (albedo != null && normal != null) return (albedo, normal);

        if (albedo == null && normal == null && TryReadCache(kind, out var cAlb, out var cNorm))
            return (cAlb, cNorm);

        var built = Synthesize(kind);
        if (albedo == null && normal == null)
            TryWriteCache(kind, built.Albedo, built.NormalHeight);

        return (albedo ?? built.Albedo, normal ?? built.NormalHeight);
    }

    /// <summary>Exports all trim sheets as inspectable/paintable PNGs (<c>*_albedo.png</c>, <c>*_normal.png</c>).</summary>
    public static void Bake(string folder)
    {
        Directory.CreateDirectory(folder);
        Parallel.ForEach(Enum.GetValues<TrimSheetKind>(), kind =>
        {
            var (albedo, normalHeight) = Synthesize(kind);
            string stem = Path.Combine(folder, FileName(kind));
            SavePng(stem + "_albedo.png", albedo, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
            SavePng(stem + "_normal.png", normalHeight, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha);
        });
    }

    // ---------------------------------------------------------------------------------------------------------
    // Synthesis (100% seamless along X, baked 45° bevels per strip, Scharr tangent normals + POM height)
    // ---------------------------------------------------------------------------------------------------------

    private static (byte[] Albedo, byte[] NormalHeight) Synthesize(TrimSheetKind kind)
    {
        int n = Size * Size;
        var colR = new float[n];
        var colG = new float[n];
        var colB = new float[n];
        var height = new float[n];

        switch (kind)
        {
            case TrimSheetKind.ArchVillage:
                FillArchSheet(colR, colG, colB, height, town: false);
                break;
            case TrimSheetKind.ArchTown:
                FillArchSheet(colR, colG, colB, height, town: true);
                break;
            case TrimSheetKind.Road:
                FillRoadSheet(colR, colG, colB, height);
                break;
        }

        // Pack Material Mask (R = pixel-exact stone/tile/plank ID, G = chipped edge wear, B = solid-vs-crevice mask, A = micro-roughness)
        // + physical-metric aspect-corrected Scharr tangent normals (RGB) + deep sculpted 3D SPOM heightmap (A)!
        var maskTex = new byte[n * 4];
        var normalHeight = new byte[n * 4];

        Parallel.For(0, Size, y =>
        {
            float v = (y + 0.5f) / Size;
            // Exact physical band dimensions (metersX, metersY, bandVFrac, reliefMeters) so X and Y normal slopes have
            // identical crisp 3D physical angles on 2048px trim bands instead of flat washed-out lavender faces!
            float metersX, metersY, bandFrac, reliefM;
            if (kind == TrimSheetKind.Road)
            {
                metersX = 3.2f;
                if (v < 0.25f)       { metersY = 6.4f; bandFrac = 0.25f;  reliefM = 0.035f; } // Asphalt
                else if (v < 0.50f)  { metersY = 3.2f; bandFrac = 0.25f;  reliefM = 0.145f; } // Chunky 3D Cobbles
                else if (v < 0.625f) { metersY = 3.6f; bandFrac = 0.125f; reliefM = 0.095f; } // Dry Packed Dirt & Gravel Path
                else if (v < 0.75f)  { metersY = 3.0f; bandFrac = 0.125f; reliefM = 0.165f; } // Churned Wet Mud & Standing Puddles
                else if (v < 0.875f) { metersY = 0.9f; bandFrac = 0.125f; reliefM = 0.095f; } // Granite Curb
                else                 { metersY = 1.6f; bandFrac = 0.125f; reliefM = 0.130f; } // Flagstone Sidewalk
            }
            else
            {
                metersX = 4.0f;
                if (v < 0.125f)       { metersY = 2.0f; bandFrac = 0.125f;  reliefM = 0.150f; } // Clay Barrel Roof
                else if (v < 0.1875f) { metersY = 0.6f; bandFrac = 0.0625f; reliefM = 0.085f; } // Cornice
                else if (v < 0.4375f) { metersY = 3.2f; bandFrac = 0.25f;   reliefM = 0.032f; } // Adobe Lime Plaster
                else if (v < 0.5625f) { metersY = 2.4f; bandFrac = 0.125f;  reliefM = 0.048f; } // Interior Wainscot
                else if (v < 0.6875f) { metersY = 2.2f; bandFrac = 0.125f;  reliefM = 0.058f; } // Oak Planks
                else if (v < 0.75f)   { metersY = 0.6f; bandFrac = 0.0625f; reliefM = 0.080f; } // Belt Course
                else if (v < 0.9375f) { metersY = 1.8f; bandFrac = 0.1875f; reliefM = 0.145f; } // Fieldstone Plinth
                else                  { metersY = 0.5f; bandFrac = 0.0625f; reliefM = 0.038f; } // Iron Accent
            }
            float dxMeters = metersX / Size;
            float dyMeters = metersY / (bandFrac * Size);

            int ym = Math.Max(0, y - 1);
            int yp = Math.Min(Size - 1, y + 1);
            for (int x = 0; x < Size; x++)
            {
                // Seamless wrap along X, clamped along Y (strip isolation!)
                int xm = (x - 1 + Size) & (Size - 1);
                int xp = (x + 1) & (Size - 1);

                float hC = height[y * Size + x];
                float hTL = height[ym * Size + xm], hT = height[ym * Size + x], hTR = height[ym * Size + xp];
                float hL  = height[y * Size + xm],                              hR  = height[y * Size + xp];
                float hBL = height[yp * Size + xm], hB = height[yp * Size + x], hBR = height[yp * Size + xp];

                // Physical-metric 3x3 Scharr gradient (dh/dx_m, dh/dy_m) -> crisp 3D beveled stone sides & faceted rock detail!
                float dhPxX = ((3f * hTR + 10f * hR + 3f * hBR) - (3f * hTL + 10f * hL + 3f * hBL)) / 32f;
                float dhPxY = ((3f * hBL + 10f * hB + 3f * hBR) - (3f * hTL + 10f * hT + 3f * hTR)) / 32f;
                float gx = Math.Clamp((dhPxX * reliefM) / dxMeters, -4.8f, 4.8f);
                float gy = Math.Clamp((dhPxY * reliefM) / dyMeters, -4.8f, 4.8f);

                var normal = Vector3.Normalize(new Vector3(-gx, -gy, 1f));

                // Curvature-based chipped edge highlight (G) strictly on solid stone shoulders; on RoadDirt preserve explicit pebble/gravel mask!
                float hAvg = (hTL + hT + hTR + hL + hR + hBL + hB + hBR) * 0.125f;
                float solidHere = colB[y * Size + x];
                float edgeChip = (kind == TrimSheetKind.Road && v >= 0.50f && v < 0.625f)
                    ? colG[y * Size + x]
                    : Math.Clamp(MathF.Max(0f, (hC - hAvg) * 9.5f) * SmoothStep(0.45f, 0.85f, solidHere), 0f, 1f);

                int i = (y * Size + x) * 4;
                int idx = y * Size + x;
                // Compute true per-band authored physical micro-roughness [0..1] for maskTex.a
                float baseRough;
                if (kind == TrimSheetKind.Road)
                {
                    if (v < 0.25f)       baseRough = 0.78f + (colG[idx] - 0.5f) * 0.28f - (1f - solidHere) * 0.26f; // Asphalt: rough aggregate, smoother tire ruts
                    else if (v < 0.50f)  baseRough = solidHere > 0.2f
                        ? (0.78f - SmoothStep(0.45f, 0.90f, hC) * 0.44f + (colG[idx] - 0.5f) * 0.26f) // Cobbles: polished worn crowns, rough cleaved sides
                        : 0.96f;
                    else if (v < 0.625f) baseRough = 0.92f - colG[idx] * 0.24f + (hC - hAvg) * 1.4f; // Dry dirt vs embedded smooth pebbles
                    else if (v < 0.75f)  baseRough = 0.06f + solidHere * 0.86f + (colG[idx] - 0.5f) * 0.14f; // Wet mud puddles -> slick film -> dry clods
                    else if (v < 0.875f) baseRough = 0.68f - SmoothStep(0.55f, 0.92f, hC) * 0.24f + (colG[idx] - 0.5f) * 0.22f; // Granite curb
                    else                 baseRough = solidHere > 0.2f
                        ? (0.74f - SmoothStep(0.48f, 0.88f, hC) * 0.36f + (colG[idx] - 0.5f) * 0.24f) // Flagstone sidewalk
                        : 0.96f;
                }
                else
                {
                    if (v < 0.125f)       baseRough = 0.44f + (1f - solidHere) * 0.48f + (colG[idx] - 0.5f) * 0.24f + edgeChip * 0.28f; // Satin clay roof tiles vs dusty troughs/chips
                    else if (v < 0.1875f) baseRough = 0.76f + (colG[idx] - 0.5f) * 0.22f + (1f - solidHere) * 0.18f; // Cornice
                    else if (v < 0.4375f) baseRough = 0.84f + (colG[idx] - 0.5f) * 0.16f + (1f - solidHere) * 0.12f - MathF.Max(0f, hC - hAvg) * 1.2f; // Plaster / brick
                    else if (v < 0.5625f) baseRough = 0.74f + (colG[idx] - 0.5f) * 0.20f; // Wainscot / window
                    else if (v < 0.6875f) baseRough = 0.58f + (colG[idx] - 0.5f) * 0.30f + (1f - solidHere) * 0.34f; // Oak planks: satin wood grain vs matte seams/knots
                    else if (v < 0.75f)   baseRough = 0.72f + (colG[idx] - 0.5f) * 0.24f + (1f - solidHere) * 0.22f; // Belt course
                    else if (v < 0.9375f) baseRough = solidHere > 0.2f
                        ? (0.76f - SmoothStep(0.50f, 0.90f, hC) * 0.30f + (colG[idx] - 0.5f) * 0.26f) // Fieldstone plinth
                        : 0.96f;
                    else                  baseRough = 0.32f + (colG[idx] - 0.5f) * 0.26f + (1f - solidHere) * 0.46f; // Forged iron accent vs oxidized crevices
                }
                // R = per-island ID [0..1] (100% locked to exact stone/tile/plank border!)
                // G = edge wear / chipped shoulder highlight [0..1]
                // B = solid surface vs deep mortar/grout/trough mask [0..1]
                // A = authored physical micro-roughness [0..1]
                maskTex[i + 0] = ToByte(colR[idx]);
                maskTex[i + 1] = ToByte(edgeChip);
                maskTex[i + 2] = ToByte(colB[idx]);
                maskTex[i + 3] = ToByte(Math.Clamp(baseRough, 0.04f, 0.98f));

                normalHeight[i + 0] = ToByte(normal.X * 0.5f + 0.5f);
                normalHeight[i + 1] = ToByte(normal.Y * 0.5f + 0.5f);
                normalHeight[i + 2] = ToByte(normal.Z * 0.5f + 0.5f);
                normalHeight[i + 3] = ToByte(hC);
            }
        });

        return (maskTex, normalHeight);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Architectural Trim Sheet (Village vs Town — exact same V layout)
    // ---------------------------------------------------------------------------------------------------------

    private static void FillArchSheet(float[] r, float[] g, float[] b, float[] h, bool town)
    {
        Parallel.For(0, Size, y =>
        {
            float v = (y + 0.5f) / Size;
            for (int x = 0; x < Size; x++)
            {
                float u = (x + 0.5f) / Size; // [0..1) periodic along X!
                int idx = y * Size + x;
                Vector3 mask; // X = per-island ID, Y = grit/roughness, Z = solid-vs-crevice mask
                float elev;

                if (v < 0.125f) // Band 0: Roof barrel tiles
                {
                    float lv = v / 0.125f;
                    (mask, elev) = SampleRoof(u, lv, town);
                }
                else if (v < 0.1875f) // Band 1: Cornice / eave molding (45° bevels)
                {
                    float lv = (v - 0.125f) / 0.0625f;
                    (mask, elev) = SampleCornice(u, lv, town);
                }
                else if (v < 0.4375f) // Band 2: Main Wall (adobe / lime plaster)
                {
                    float lv = (v - 0.1875f) / 0.25f;
                    (mask, elev) = town ? SampleBrickWall(u, lv) : SampleTimberPlasterWall(u, lv);
                }
                else if (v < 0.5625f) // Band 3: Interior plaster / wainscoting
                {
                    float lv = (v - 0.4375f) / 0.125f;
                    (mask, elev) = SampleWindowStrip(u, lv, town);
                }
                else if (v < 0.6875f) // Band 4: Alternating gnarled oak planks (doors, floors, stalls)
                {
                    float lv = (v - 0.5625f) / 0.125f;
                    (mask, elev) = SampleDoorStrip(u, lv, town);
                }
                else if (v < 0.75f) // Band 5: Belt Course / Timber Stringer (45° bevels)
                {
                    float lv = (v - 0.6875f) / 0.0625f;
                    (mask, elev) = SampleBeltCourse(u, lv, town);
                }
                else if (v < 0.9375f) // Band 6: Fractured Fieldstone Foundation Plinth
                {
                    float lv = (v - 0.75f) / 0.1875f;
                    (mask, elev) = SampleStonePlinth(u, lv, town);
                }
                else // Band 7: Wrought-Iron Metal Trim Accent
                {
                    float lv = (v - 0.9375f) / 0.0625f;
                    (mask, elev) = SampleAccentTrim(u, lv, town);
                }

                r[idx] = mask.X; g[idx] = mask.Y; b[idx] = mask.Z; h[idx] = Math.Clamp(elev, 0f, 1f);
            }
        });
    }

    private static (Vector3, float) SampleRoof(float u, float lv, bool town)
    {
        // Irregular hand-laid Old-World clay barrel tiles: organic width wobble, slipped tiles, chips & per-tile tilt!
        int cols = town ? 14 : 12;
        int rows = 4;
        float wobbleU = (PeriodicNoise(u, lv, 4, 2, 13) - 0.5f) * 0.025f;
        float wobbleV = (PeriodicNoise(u, lv, 6, 3, 29) - 0.5f) * 0.06f;
        float wu = (u + wobbleU + 1f) % 1f;
        float wv = Math.Clamp(lv + wobbleV, 0.001f, 0.999f);

        int row = Math.Clamp((int)(wv * rows), 0, rows - 1);
        float stagger = (row & 1) * 0.5f + (Hash2(row, 7, 17) - 0.5f) * 0.14f;
        float fu = wu * cols + stagger;
        int colIdx = ((int)MathF.Floor(fu)) % cols;
        if (colIdx < 0) colIdx += cols;
        float tx = fu - MathF.Floor(fu);
        // Individual slipped tile vertical shift
        float slip = (Hash2(colIdx, row, 43) - 0.5f) * 0.16f;
        float ty = Math.Clamp(wv * rows - row + slip, 0f, 1f);

        float jitter = Hash2(colIdx, row, town ? 71 : 19);
        float tiltX = (Hash2(colIdx, row, 83) - 0.5f) * 0.16f;
        float crownScale = 0.72f + Hash2(colIdx, row, 97) * 0.28f;
        float grain = PeriodicFbm(u, lv, 18, 5, 3);

        // Chipped corner on ~18% of aged clay tiles
        float chip = (jitter > 0.82f && tx > 0.76f && ty > 0.78f) ? 0.55f : 1.0f;

        float barrelArch = MathF.Sin(tx * MathF.PI);
        float barrelHeight = MathF.Pow(MathF.Max(0f, barrelArch), 0.70f);
        float lapStep = SmoothStep(0.0f, 0.16f, ty);
        float h = (0.08f + 0.78f * barrelHeight * crownScale * (0.44f + 0.56f * ty)) * (0.45f + 0.55f * lapStep) * chip
                + (tx - 0.5f) * tiltX + (grain - 0.5f) * 0.08f;

        float troughMask = SmoothStep(0.05f, 0.28f, barrelHeight) * SmoothStep(0.0f, 0.20f, ty);
        // Pack exact per-tile ID (X), micro-grit (Y), and tile-vs-trough solid mask (Z)!
        return (new Vector3(jitter, grain, troughMask), Math.Clamp(h, 0.04f, 0.98f));
    }

    private static (Vector3, float) SampleCornice(float u, float lv, bool town)
    {
        float grain = PeriodicFbm(u, lv, 12, 3, 11);
        // Classic 45-degree stepped architectural molding + carved wooden corbel dentils across X!
        float profile = 0.20f;
        if (lv > 0.06f && lv < 0.26f) profile = 0.42f + 0.52f * SmoothBevel((lv - 0.06f) / 0.20f, 0.28f);
        else if (lv >= 0.26f && lv < 0.74f)
        {
            float bx = (u * 12f) % 1f;
            float bracket = SmoothBevel(bx, 0.18f) * SmoothBevel((lv - 0.26f) / 0.48f, 0.20f);
            profile = 0.30f + 0.65f * bracket;
        }
        else if (lv >= 0.74f && lv < 0.94f) profile = 0.34f + 0.48f * SmoothBevel((lv - 0.74f) / 0.20f, 0.32f);

        // Pack molding mask: ID (X), grain (Y), solid molding vs shadow groove (Z)
        float solid = SmoothStep(0.18f, 0.45f, profile);
        return (new Vector3(0.5f, grain, solid), Math.Clamp(profile + (grain - 0.5f) * 0.05f, 0.08f, 0.98f));
    }

    private static (Vector3, float) SampleTimberPlasterWall(float u, float lv)
    {
        // Pure hand-troweled adobe / lime stucco (Kalkputz) driven by smooth gradient Perlin noise —
        // broad organic plaster undulations, subtle trowel ridges, mineral sand pits, zero vertical plywood streaks!
        float warpU = PeriodicPerlinFbm(u, lv, 4, 3, 21) * 0.08f;
        float warpV = PeriodicPerlinFbm(u, lv, 4, 3, 23) * 0.08f;
        float macroWave = PeriodicPerlinFbm((u + warpU + 1f) % 1f, Math.Clamp(lv + warpV, 0f, 1f), 6, 5, 29);
        float trowelArc = 1f - MathF.Abs(macroWave * 2f); // soft sweeping plaster trowel hollows & crests
        float sandGrit = PeriodicPerlinFbm(u, lv, 28, 22, 37);
        float finePits = PeriodicPerlin(u, lv, 52, 40, 41);

        // Perlin height-blend: occasional weathered flaking adobe depression revealing rougher raw clay daub underneath
        float flakeField = PeriodicPerlinFbm(u, lv, 5, 4, 43) + SmoothStep(0.74f, 1.0f, lv) * 0.35f;
        float plasterH = 0.68f + trowelArc * 0.14f + sandGrit * 0.06f - (finePits > 0.45f ? 0.05f : 0f);
        float rawDaubH = 0.36f + PeriodicPerlinFbm(u, lv, 24, 20, 47) * 0.22f + flakeField * 0.38f;
        float daubWeight = HeightBlend(rawDaubH, plasterH, 0.08f);

        float elev = plasterH * (1f - daubWeight) + (0.38f + PeriodicPerlinFbm(u, lv, 24, 20, 47) * 0.20f) * daubWeight;
        // Pack soft plaster tonal wash (X), grit (Y), and top-coat vs exposed raw daub mask (Z)
        return (new Vector3(Math.Clamp(0.5f + macroWave * 0.6f, 0f, 1f), Math.Clamp(0.5f + sandGrit * 0.5f, 0f, 1f), 1f - daubWeight * 0.65f), Math.Clamp(elev, 0.12f, 0.94f));
    }

    private static (Vector3, float) SampleBrickWall(float u, float lv)
    {
        // Old-World lime-plastered town wall: smooth hand-troweled adobe/lime stucco (identical organic plaster feel,
        // slightly coarser mineral render + Perlin height-blended lower stone/plaster weathering, zero fake stamped bricks!)
        float warpU = PeriodicPerlinFbm(u, lv, 5, 4, 81) * 0.07f;
        float warpV = PeriodicPerlinFbm(u, lv, 5, 4, 83) * 0.07f;
        float plasterWave = PeriodicPerlinFbm((u + warpU + 1f) % 1f, Math.Clamp(lv + warpV, 0f, 1f), 7, 6, 85);
        float trowelArc = 1f - MathF.Abs(plasterWave * 2f);
        float mineralGrit = PeriodicPerlinFbm(u, lv, 32, 26, 97);

        // Weathered base coat height-blended softly near the lower wall skirt where rain splashes
        float dampBase = SmoothStep(0.68f, 1.0f, lv) * 0.45f + PeriodicPerlinFbm(u, lv, 6, 5, 91) * 0.35f;
        float topCoatH = 0.70f + trowelArc * 0.15f + mineralGrit * 0.07f;
        float roughCoatH = 0.38f + mineralGrit * 0.24f + dampBase * 0.42f;
        float roughW = HeightBlend(roughCoatH, topCoatH, 0.09f);

        float elev = topCoatH * (1f - roughW) + (0.40f + mineralGrit * 0.22f) * roughW;
        return (new Vector3(Math.Clamp(0.5f + plasterWave * 0.6f, 0f, 1f), Math.Clamp(0.5f + mineralGrit * 0.5f, 0f, 1f), 1f - roughW * 0.60f), Math.Clamp(elev, 0.12f, 0.95f));
    }

    private static (Vector3, float) SampleWindowStrip(float u, float lv, bool town)
    {
        // Warm interior wall plaster (upper 65%) + carved dark oak wainscoting & plank floor trim (lower 35%)!
        // Real exterior windows are now genuine cutouts with refractive GlassPass panes so you see straight into this cozy interior!
        float plaster = PeriodicFbm(u, lv, 12, 8, 131);
        float grain = PeriodicFbm(u, lv, 40, 12, 137);

        if (lv > 0.62f)
        {
            // Chair rail molding at lv=0.62..0.68
            if (lv < 0.68f)
            {
                float bev = SmoothBevel((lv - 0.62f) / 0.06f, 0.25f);
                return (new Vector3(0.35f, grain, 0.75f + 0.25f * bev), 0.72f + 0.22f * bev);
            }
            // Vertical oak wainscot planks
            float fu = u * 12f;
            int pIdx = ((int)MathF.Floor(fu)) % 12;
            float px = fu - MathF.Floor(fu);
            float plankBevel = SmoothBevel(px, 0.09f);
            float pId = Hash2(pIdx, 3, town ? 141 : 139);
            return (new Vector3(pId, grain, plankBevel), 0.34f + 0.42f * plankBevel);
        }

        // Warm candlelit cream interior stucco with vertical timber wall studs
        float stud = (u * 4f) % 1f;
        if (stud < 0.055f || stud > 0.945f || lv < 0.07f)
            return (new Vector3(0.18f, grain, 0.88f), 0.78f);

        return (new Vector3(Math.Clamp(0.45f + plaster * 0.3f, 0f, 1f), plaster, 0.95f), 0.46f + (plaster - 0.5f) * 0.10f);
    }

    private static (Vector3, float) SampleDoorStrip(float u, float lv, bool town)
    {
        // Alternating staggered rustic oak planks with varied plank widths, gnarly knot swirls, drying splits & iron pegs!
        // Warp plank seams slightly so planks vary in width organically instead of uniform ruler strips
        float wWarp = (PeriodicNoise(u, 0.15f, 4, 1, 51) - 0.5f) * 0.045f;
        float fu = ((u + wWarp + 1f) % 1f) * 9f;
        int pIdx = ((int)MathF.Floor(fu)) % 9;
        float px = fu - MathF.Floor(fu);

        // Staggered horizontal butt joints between alternating planks!
        float buttShift = Hash2(pIdx, 5, 61);
        float fv = lv * 2f + buttShift;
        int segIdx = (int)MathF.Floor(fv);
        float py = fv - segIdx;

        float plankBevel = SmoothBevel(px, 0.075f) * SmoothBevel(py, 0.035f);
        float pRandA = Hash2(pIdx, segIdx, town ? 151 : 59);
        float pRandB = Hash2(pIdx, segIdx, 73);

        // Gnarled wood knot inside plank deflecting fibers around it
        float kx = 0.25f + pRandA * 0.50f;
        float ky = 0.22f + pRandB * 0.56f;
        float dkx = (px - kx) * 3.0f;
        float dky = (py - ky) * 2.2f;
        float kDist = MathF.Sqrt(dkx * dkx + dky * dky);
        float knotBump = MathF.Exp(-kDist * kDist * 2.8f) * (pRandA > 0.35f ? 0.18f : 0f);

        // Longitudinal gnarled wood grain + occasional drying check split
        float grain = PeriodicFbm(u + pRandA * 0.37f, lv + knotBump * 0.4f, 56, 8, 53);
        float split = SmoothStep(0.90f, 0.97f, PeriodicFbm(u * 2f + pRandB, lv * 0.5f, 32, 4, 67));

        // Pack exact per-plank ID (X), grain/knot variation (Y), and plank-vs-seam/split solid mask (Z)!
        float solid = plankBevel * (1f - split * 0.85f);
        float elev = (0.14f + 0.68f * plankBevel) * (1f - split * 0.72f) + (grain - 0.5f) * 0.14f + knotBump;
        // Hand-forged iron nail studs near butt ends
        if ((py < 0.09f || py > 0.91f) && (MathF.Abs(px - 0.25f) < 0.08f || MathF.Abs(px - 0.75f) < 0.08f))
            return (new Vector3(0.05f, 0.9f, 0.25f), 0.96f);

        return (new Vector3(pRandA, Math.Clamp(grain + knotBump, 0f, 1f), solid), Math.Clamp(elev, 0.06f, 0.97f));
    }

    private static (Vector3, float) SampleBeltCourse(float u, float lv, bool town)
    {
        // 45-degree beveled stone or timber stringer divider between floors!
        float bevel = SmoothBevel(lv, 0.24f);
        float fu = u * 8f;
        int bIdx = ((int)MathF.Floor(fu)) % 8;
        float blockX = fu - MathF.Floor(fu);
        float joint = town ? SmoothBevel(blockX, 0.04f) : 1f;
        float grain = PeriodicFbm(u, lv, 16, 4, 73);
        float bId = Hash2(bIdx, 2, town ? 79 : 71);
        return (new Vector3(bId, grain, bevel * joint), 0.30f + 0.64f * bevel * joint);
    }

    private static (Vector3, float) SampleStonePlinth(float u, float lv, bool town)
    {
        // Sculpted 3D fractured fieldstone & dressed granite masonry blocks with deep SPOM height volume & rock cleavage!
        float coarseWarpU = PeriodicPerlinFbm(u, lv, 6, 3, 127) * 0.025f;
        float coarseWarpV = PeriodicPerlinFbm(u, lv, 6, 3, 131) * 0.045f;
        float chipWarpU = PeriodicPerlinFbm(u, lv, 36, 18, 141) * 0.014f;
        float chipWarpV = PeriodicPerlinFbm(u, lv, 36, 18, 143) * 0.022f;
        var vor = PeriodicVoronoi((u + coarseWarpU + chipWarpU + 1f) % 1f, Math.Clamp(lv + coarseWarpV + chipWarpV, 0f, 1f),
            town ? 9 : 7, 4, jitter: town ? 0.54f : 0.74f, weightVar: 0.48f, seed: 137);

        float rockCleavage = PeriodicPerlinFbm(u, lv, 24, 12, 139);
        float sharpFacets = PeriodicPerlinFbm(u, lv, 58, 28, 149) * 0.075f;
        float microPits = PeriodicPerlinFbm(u, lv, 128, 64, 159) * 0.032f;
        // Occasional straight per-stone natural hairline split (never squiggly worms crossing between stones!)
        float splitAngle = vor.CellRand * MathF.PI;
        float splitDist = MathF.Abs(vor.LocalX * MathF.Cos(splitAngle) + vor.LocalY * MathF.Sin(splitAngle));
        float hairlineSplit = (vor.CellRand > 0.87f ? SmoothStep(0.035f, 0.0f, splitDist) * 0.045f : 0f);

        // Steep 3D prism side-walls + sculpted volumetric rock dome so SPOM renders real protruding 3D stone blocks!
        float blockMask = SmoothStep(0.018f, 0.095f, vor.EdgeDist);
        float volumeDome = MathF.Pow(SmoothStep(0.018f, 0.30f, vor.EdgeDist), 0.42f);
        float stoneH = (0.58f + 0.30f * vor.CellRand) * (0.52f + 0.48f * volumeDome);
        float tilt = (vor.TiltX * vor.LocalX + vor.TiltY * vor.LocalY) * 0.24f;
        float gravel = SmoothStep(0.20f, 0.70f, PeriodicPerlinFbm(u, lv, 64, 32, 157) + 0.5f) * 0.10f;

        float topHeight = stoneH + tilt + rockCleavage * 0.12f + sharpFacets + microPits - hairlineSplit;
        float gapHeight = 0.04f + gravel;
        float elev = gapHeight * (1f - blockMask) + topHeight * blockMask;
        return (new Vector3(vor.CellRand, Math.Clamp(0.5f + rockCleavage * 0.8f, 0f, 1f), blockMask), Math.Clamp(elev, 0.03f, 0.98f));
    }

    private static (Vector3, float) SampleAccentTrim(float u, float lv, bool town)
    {
        float bevel = SmoothBevel(lv, 0.22f);
        float rivetCell = (u * 16f) % 1f;
        float rivet = MathF.Max(0f, 1f - Vector2.Distance(new Vector2(rivetCell, lv), new Vector2(0.5f, 0.5f)) * 5.5f);
        float brushed = PeriodicFbm(u, lv, 32, 4, 151);
        return (new Vector3(0.5f, brushed, Math.Clamp(0.65f + 0.35f * bevel, 0f, 1f)), 0.38f + 0.45f * bevel + rivet * 0.17f);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Road & Sidewalk Trim Sheet (X-axis seamless!)
    // ---------------------------------------------------------------------------------------------------------

    private static void FillRoadSheet(float[] r, float[] g, float[] b, float[] h)
    {
        Parallel.For(0, Size, y =>
        {
            float v = (y + 0.5f) / Size;
            for (int x = 0; x < Size; x++)
            {
                float u = (x + 0.5f) / Size;
                int idx = y * Size + x;
                Vector3 mask; // X = pixel-exact stone ID [0..1], Y = rock grit/roughness, Z = stone-vs-mortar/dirt mask [0..1]
                float elev;

                if (v < 0.25f) // Asphalt City Road
                {
                    float lv = v / 0.25f;
                    float agg = PeriodicPerlinFbm(u, lv, 48, 32, 211) + 0.5f;
                    float wear = PeriodicPerlinFbm(u, lv, 8, 4, 223) + 0.5f;
                    float ruts = MathF.Exp(-MathF.Pow((lv - 0.30f) * 8f, 2f)) + MathF.Exp(-MathF.Pow((lv - 0.70f) * 8f, 2f));
                    elev = 0.52f + (agg - 0.5f) * 0.16f - ruts * 0.06f;
                    mask = new Vector3(Math.Clamp(wear, 0f, 1f), Math.Clamp(agg, 0f, 1f), 1f - ruts * 0.25f);
                }
                else if (v < 0.50f) // High-Res 2048px Tightly-Fitted Fractured European Cobblestones (matching Reference Photos 1-4!)
                {
                    float lv = (v - 0.25f) / 0.25f;
                    // Smooth Perlin course meander + crisp high-frequency Perlin rock-fracture edge warp (100% seamless in X & Y!)
                    float driftU = PeriodicPerlinFbm(u, lv, 4, 4, 221) * 0.032f + PeriodicPerlinFbm(u, lv, 40, 40, 227) * 0.0075f;
                    float driftV = PeriodicPerlinFbm(u, lv, 4, 4, 223) * 0.032f + PeriodicPerlinFbm(u, lv, 40, 40, 229) * 0.0075f;
                    float wu = (u + driftU + 1f) % 1f;
                    float wv = (lv + driftV + 1f) % 1f;

                    // Layer 1: Chunky tightly-fitted multi-size fractured basalt/granite cobblestones (~29 cm on 3.2 m tile, 1:1 aspect!)
                    var cob = PeriodicVoronoi(wu, wv, nx: 11, ny: 11, jitter: 0.76f, weightVar: 0.58f, seed: 241, wrapY: true);
                    // Layer 2: Small fitted wedge stones nestled cleanly inside wider 3-way stone corners!
                    var peb = PeriodicVoronoi((u + driftU * 0.75f + 1f) % 1f, (lv + driftV * 0.75f + 1f) % 1f,
                        nx: 22, ny: 22, jitter: 0.80f, weightVar: 0.46f, seed: 263, wrapY: true);

                    // Smooth worn granite/basalt cobble surface: gentle broad quarry undulation, fine mineral grain & subtle
                    // perimeter shoulder wear (no artificial squiggly Perlin worm cuts or discontinuous Floor() cliffs!).
                    float rockCleavage = PeriodicPerlinFbm(u, lv, 24, 24, 251);
                    float hammeredFacets = PeriodicPerlinFbm(u, lv, 64, 64, 257) * 0.065f;
                    float mineralPits = PeriodicPerlinFbm(u, lv, 136, 136, 277) * 0.030f;
                    // Subtle straight per-stone cleavage fracture on only ~12% of stones (strictly local to that stone!)
                    float splitAngle = cob.CellRand * MathF.PI;
                    float splitDist = MathF.Abs(cob.LocalX * MathF.Cos(splitAngle) + cob.LocalY * MathF.Sin(splitAngle));
                    float hairlineSplit = (cob.CellRand > 0.88f ? SmoothStep(0.030f, 0.0f, splitDist) * 0.040f : 0f);
                    // Subtle outer-edge chamfer chipping only along stone perimeters
                    float edgeRough = SmoothStep(0.15f, 0.03f, cob.EdgeDist) * MathF.Max(0f, -hammeredFacets) * 0.45f;

                    // Tall sculpted 3D prism side-walls + rounded worn crown dome so SPOM carves clean 3D stone volume!
                    float cobMask = SmoothStep(0.014f, 0.088f, cob.EdgeDist);
                    float volumeDome = MathF.Pow(SmoothStep(0.014f, 0.30f, cob.EdgeDist), 0.44f);
                    float cobTop = (0.58f + 0.30f * cob.CellRand) * (0.48f + 0.52f * volumeDome)
                                 + (cob.TiltX * cob.LocalX + cob.TiltY * cob.LocalY) * 0.22f
                                 + rockCleavage * 0.11f + hammeredFacets + mineralPits - hairlineSplit - edgeRough;
                    if (cob.CellRand < 0.12f) cobTop -= 0.14f;
                    float cobH = cobMask * cobTop;

                    // Small wedge stones tucked only into deep corner pockets
                    float pebMask = SmoothStep(0.040f, 0.125f, peb.EdgeDist) * (1f - cobMask);
                    float pebDome = MathF.Pow(SmoothStep(0.040f, 0.24f, peb.EdgeDist), 0.45f);
                    float pebH = pebMask * ((0.38f + 0.22f * peb.CellRand) * (0.55f + 0.45f * pebDome) + rockCleavage * 0.10f);
                    float stonesH = MathF.Max(cobH, pebH);
                    float stoneId = cobH >= pebH ? cob.CellRand : peb.CellRand;
                    float solidStone = MathF.Max(cobMask, pebMask * 0.85f);

                    // Layer 3: Deeply recessed Perlin soil/gravel floor strictly inside narrow stone joints (never floods stone tops!)
                    float soilPerlin = PeriodicPerlinFbm(u, lv, 6, 6, 271);
                    float soilH = 0.040f + (soilPerlin + 0.5f) * 0.065f + MathF.Max(0f, hammeredFacets) * 0.35f;
                    float soilWeight = HeightBlend(soilH, stonesH, 0.028f);

                    elev = stonesH * (1f - soilWeight) + soilH * soilWeight;
                    // X = PIXEL-EXACT per-stone ID, Y = rock cleavage grit, Z = tight solid-stone vs dark-joint mask!
                    mask = new Vector3(stoneId, Math.Clamp(0.5f + rockCleavage * 0.8f, 0f, 1f), solidStone * (1f - soilWeight));
                }
                else if (v < 0.625f) // Packed Country Dirt Road & Gritty Gravel Footpath (matching Reference Photos 1 & 2!)
                {
                    float lv = (v - 0.50f) / 0.125f;
                    // Gentle organic meander of two worn wheel/foot tracks across the flat packed dirt path
                    float trackWarp = PeriodicPerlinFbm(u, lv, 3, 2, 263) * 0.09f;
                    float wlv = Math.Clamp(lv + trackWarp, 0f, 1f);
                    float rutL = MathF.Exp(-MathF.Pow((wlv - 0.30f) * 6.8f, 2f));
                    float rutR = MathF.Exp(-MathF.Pow((wlv - 0.70f) * 6.8f, 2f));
                    float rutSum = MathF.Min(1f, rutL + rutR);
                    // Subtle displaced dust shoulders beside compacted tracks (inside heightmap, zero geometric donut!)
                    float centerCrest = MathF.Exp(-MathF.Pow((wlv - 0.50f) * 7.5f, 2f)) * 0.12f;

                    float macroSoil = PeriodicPerlinFbm(u, lv, 6, 4, 265);
                    float soilClumps = PeriodicPerlinFbm(u, lv, 26, 16, 269);
                    float fineDust = PeriodicPerlinFbm(u, lv, 84, 52, 271);

                    // Embedded scattered gravel pebbles & small field stones pressed into the packed dirt (Photo 2!)
                    var pebA = PeriodicVoronoi(u, lv, nx: 26, ny: 16, jitter: 0.85f, weightVar: 0.55f, seed: 277);
                    var pebB = PeriodicVoronoi(u, lv, nx: 52, ny: 32, jitter: 0.85f, weightVar: 0.50f, seed: 281);
                    float hasPebA = pebA.CellRand > 0.74f ? SmoothStep(0.16f, 0.32f, pebA.EdgeDist) : 0f;
                    float hasPebB = pebB.CellRand > 0.66f ? SmoothStep(0.14f, 0.30f, pebB.EdgeDist) : 0f;
                    float pebbleMask = MathF.Max(hasPebA, hasPebB * 0.75f);
                    // Tiny scattered dry twigs / root marks pressed into dirt
                    float twigField = 1f - MathF.Abs(PeriodicPerlin(u * 1.4f, lv * 2.2f, 28, 16, 285) * 2.4f);
                    float twigMask = SmoothStep(0.88f, 0.99f, twigField) * SmoothStep(0.25f, 0.65f, macroSoil + 0.5f);

                    float baseDirtH = 0.56f - rutSum * 0.16f + centerCrest + macroSoil * 0.14f + soilClumps * 0.13f + fineDust * 0.06f;
                    elev = baseDirtH + pebbleMask * 0.22f + twigMask * 0.05f;
                    // X = compacted track vs soil tone (0 = loose earthy soil, 1 = sunlit pale compacted track),
                    // Y = gravel/pebble mask (0 = dirt, 1 = embedded stone!), Z = dry-vs-damp trough mask (1 = dry, 0.35 = shallow rut)
                    float trackTone = Math.Clamp(0.45f + rutSum * 0.42f + macroSoil * 0.28f - centerCrest * 1.4f, 0f, 1f);
                    mask = new Vector3(trackTone, Math.Clamp(pebbleMask + twigMask * 0.35f, 0f, 1f), Math.Clamp(0.92f - rutSum * 0.42f + pebbleMask * 0.15f, 0.25f, 1f));
                }
                else if (v < 0.75f) // Deeply Churned Wet Mud Track with Bootprints, Squeezed Ridges & Narrow Standing Water Puddles (Photos 3 & 4!)
                {
                    float lv = (v - 0.625f) / 0.125f;
                    // Substance Designer Mud Pipeline (78% sculpted 3D churned mud clods & ridges, 22% narrow winding water puddles!):
                    // 1) Organic meandering longitudinal ruts + secondary hoof/boot channels
                    float warpA = PeriodicPerlinFbm(u, lv, 3, 2, 317) * 0.14f;
                    float warpB = PeriodicPerlinFbm(u, lv, 5, 3, 323) * 0.09f;
                    float wlv = Math.Clamp(lv + warpA, 0f, 1f);
                    float dRut1 = MathF.Abs(wlv - 0.31f);
                    float dRut2 = MathF.Abs(wlv - 0.69f);
                    float dRutMid = MathF.Abs(Math.Clamp(lv + warpB, 0f, 1f) - 0.50f);
                    float rut1 = MathF.Exp(-dRut1 * dRut1 * 95f);
                    float rut2 = MathF.Exp(-dRut2 * dRut2 * 88f);
                    float rutMid = MathF.Exp(-dRutMid * dRutMid * 120f) * 0.45f;
                    float rutDepth = MathF.Min(1f, rut1 + rut2 + rutMid);

                    // 2) Prominent squeezed mud ridges pushed up RIGHT ALONG the rims of every rut (Photo 4!)
                    float rim1 = MathF.Exp(-MathF.Pow((dRut1 - 0.12f) * 15f, 2f));
                    float rim2 = MathF.Exp(-MathF.Pow((dRut2 - 0.12f) * 15f, 2f));
                    float squeezedRim = MathF.Min(1f, (rim1 + rim2) * 0.90f);

                    // 3) High-relief churned Voronoi mud clods, squished boot/hoof craters & raised squeezed crater lips (Photo 3!)
                    float clodWarpU = PeriodicPerlinFbm(u, lv, 14, 10, 331) * 0.032f;
                    float clodWarpV = PeriodicPerlinFbm(u, lv, 14, 10, 337) * 0.052f;
                    var clod = PeriodicVoronoi((u + clodWarpU + 1f) % 1f, Math.Clamp(lv + clodWarpV, 0f, 1f),
                        nx: 20, ny: 12, jitter: 0.88f, weightVar: 0.62f, seed: 341);
                    var print = PeriodicVoronoi((u + clodWarpU * 0.6f + 1f) % 1f, Math.Clamp(lv + clodWarpV * 0.6f, 0f, 1f),
                        nx: 42, ny: 22, jitter: 0.86f, weightVar: 0.55f, seed: 347);

                    // Sunken squished boot/hoof craters with tall squeezed mud rims + chunky jagged mud lumps!
                    bool isBootHollow = clod.CellRand < 0.28f;
                    float clodDome = SmoothStep(0.02f, 0.24f, clod.EdgeDist);
                    float clodLip = SmoothStep(0.01f, 0.09f, clod.EdgeDist) * (1f - SmoothStep(0.09f, 0.22f, clod.EdgeDist));
                    float clodShape = isBootHollow
                        ? (-0.24f * clodDome + 0.26f * clodLip)
                        : (0.28f * clodDome * (0.55f + 0.65f * clod.CellRand));

                    float subClods = (print.CellRand - 0.42f) * 0.24f * SmoothStep(0.03f, 0.22f, print.EdgeDist);
                    // Longitudinal tire/hoof drag ridges + crisp high-frequency mud texture
                    float mudStreaks = PeriodicPerlinFbm(u * 0.65f, lv * 2.6f, 22, 18, 353) * 0.20f;
                    float fineSludge = PeriodicPerlinFbm(u, lv, 110, 64, 359) * 0.085f;

                    // Keep mud ridges high (0.52..0.95) so ONLY deep rut bottoms & boot craters drop below puddle water table!
                    float rawMudH = 0.60f - rutDepth * 0.44f + squeezedRim * 0.24f + clodShape + subClods + mudStreaks + fineSludge;

                    // 4) Narrow height-driven Standing Water Puddle Mask (strictly ~18-22% in deepest rut channels & boot hollows!)
                    float puddleNoise = PeriodicPerlinFbm(u, lv, 4, 2, 367);
                    float puddleLevel = 0.28f + puddleNoise * 0.065f;
                    float puddleMask = 1f - SmoothStep(puddleLevel - 0.025f, puddleLevel + 0.025f, rawMudH);
                    // Flatten water surface cleanly inside standing puddles so normals reflect bright sky!
                    elev = rawMudH * (1f - puddleMask) + puddleLevel * puddleMask;

                    // X = clod tonal variety (drier grey-brown vs dark wet mud), Y = fine mud lumpiness/grit,
                    // Z = dry/solid-vs-water mask (0.0 = mirror standing water puddle, 0.35 = glossy wet mud film, 0.78..1.0 = drier clod crest!)
                    float wetZone = 1f - SmoothStep(puddleLevel + 0.01f, puddleLevel + 0.28f, rawMudH);
                    float solidDry = (1f - puddleMask) * (1f - wetZone * 0.52f);
                    mask = new Vector3(Math.Clamp(clod.CellRand * 0.65f + (mudStreaks + 0.22f), 0f, 1f), Math.Clamp(0.5f + fineSludge * 5f, 0f, 1f), Math.Clamp(solidDry, 0f, 1f));
                }
                else if (v < 0.875f) // 45° Beveled Weathered Granite Curb & Gutter
                {
                    float lv = (v - 0.75f) / 0.125f;
                    float blockWarp = u + PeriodicPerlin(u, 0.2f, 4, 1, 277) * 0.08f;
                    float bCell = ((blockWarp * 5f) % 1f + 1f) % 1f;
                    int bIdx = ((int)MathF.Floor(blockWarp * 5f) % 5 + 5) % 5;
                    float joint = SmoothBevel(bCell, 0.045f);
                    float granite = PeriodicPerlinFbm(u, lv, 28, 12, 281);
                    float bId = Hash2(bIdx, 1, 283);
                    float curbProfile = lv < 0.34f
                        ? 0.14f
                        : lv < 0.52f
                            ? 0.14f + 0.74f * ((lv - 0.34f) / 0.18f)
                            : 0.88f * SmoothBevel((lv - 0.52f) / 0.48f, 0.08f);
                    elev = curbProfile * (0.86f + bId * 0.16f) * (0.62f + 0.38f * joint) + granite * 0.09f;
                    mask = new Vector3(bId, Math.Clamp(0.5f + granite * 0.7f, 0f, 1f), joint * (lv < 0.32f ? 0.35f : 1.0f));
                }
                else // Irregular Fractured Flagstone Sidewalk (Photos 1 & 2: sharp chipped rock slabs + gravel mortar!)
                {
                    float lv = (v - 0.875f) / 0.125f;
                    float warpU = PeriodicPerlinFbm(u, lv, 5, 2, 293) * 0.03f + PeriodicPerlinFbm(u, lv, 44, 18, 295) * 0.012f;
                    float warpV = PeriodicPerlinFbm(u, lv, 5, 2, 299) * 0.05f + PeriodicPerlinFbm(u, lv, 44, 18, 301) * 0.020f;
                    var vor = PeriodicVoronoi((u + warpU + 1f) % 1f, Math.Clamp(lv + warpV, 0f, 1f),
                        nx: 6, ny: 3, jitter: 0.62f, weightVar: 0.48f, seed: 307);

                    float slab = SmoothStep(0.020f, 0.095f, vor.EdgeDist);
                    float slabDome = MathF.Pow(SmoothStep(0.020f, 0.28f, vor.EdgeDist), 0.40f);
                    float rockFacet = PeriodicPerlinFbm(u, lv, 28, 14, 311);
                    float microGrit = PeriodicPerlinFbm(u, lv, 76, 36, 313) * 0.065f + PeriodicPerlinFbm(u, lv, 144, 68, 317) * 0.028f;
                    float splitAngle = vor.CellRand * MathF.PI;
                    float splitDist = MathF.Abs(vor.LocalX * MathF.Cos(splitAngle) + vor.LocalY * MathF.Sin(splitAngle));
                    float hairlineSplit = (vor.CellRand > 0.88f ? SmoothStep(0.028f, 0.0f, splitDist) * 0.038f : 0f);
                    float tilt = (vor.TiltX * vor.LocalX + vor.TiltY * vor.LocalY) * 0.18f;
                    float slabH = (0.60f + 0.26f * vor.CellRand) * (0.55f + 0.45f * slabDome) + tilt + rockFacet * 0.11f + microGrit - hairlineSplit;
                    float gapGravel = 0.04f + SmoothStep(0.15f, 0.65f, microGrit * 4f + 0.5f) * 0.08f;
                    elev = gapGravel * (1f - slab) + slabH * slab;
                    mask = new Vector3(vor.CellRand, Math.Clamp(0.5f + rockFacet * 0.8f, 0f, 1f), slab);
                }

                r[idx] = mask.X; g[idx] = mask.Y; b[idx] = mask.Z; h[idx] = Math.Clamp(elev, 0f, 1f);
            }
        });
    }

    // ---------------------------------------------------------------------------------------------------------
    // Periodic X-Seamless Noise & Math Helpers
    // ---------------------------------------------------------------------------------------------------------

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / MathF.Max(1e-5f, b - a), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>Symmetric 45-degree-friendly edge ramp from 0 at 0/1 to 1 across the interior.</summary>
    private static float SmoothBevel(float t, float margin) =>
        SmoothStep(0f, margin, t) * SmoothStep(0f, margin, 1f - t);

    private readonly record struct VoronoiResult(float EdgeDist, float CellRand, float LocalX, float LocalY, float TiltX, float TiltY);

    /// <summary>
    /// Strictly X-periodic weighted Voronoi (Worley) cellular generator with exact Inigo-Quilez border distance
    /// (<c>EdgeDist</c>) and multiplicative stone-size variation (<paramref name="weightVar"/>), so cobbles, flagstones,
    /// and fieldstone blocks naturally mix large worn setts, medium stones, and small wedge fillers with zero X-seam!
    /// </summary>
    private static VoronoiResult PeriodicVoronoi(float u, float v, int nx, int ny, float jitter, float weightVar, int seed, bool wrapY = false)
    {
        float px = u * nx;
        float py = v * ny;
        int ix = (int)MathF.Floor(px);
        int iy = (int)MathF.Floor(py);

        float bestD = 1e9f;
        float bestRx = 0f, bestRy = 0f;
        int bestCx = 0, bestCy = 0;

        // Pass 1: find closest weighted stone center
        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
        {
            int cx = ix + dx;
            int cy = iy + dy;
            int wx = ((cx % nx) + nx) % nx;
            int wy = wrapY ? (((cy % ny) + ny) % ny) : cy;
            float ox = 0.5f + (Hash2(wx, wy, seed) - 0.5f) * jitter;
            float oy = 0.5f + (Hash2(wx, wy, seed + 17) - 0.5f) * jitter;
            float rx = cx + ox - px;
            float ry = cy + oy - py;
            // Weight-scale distance per cell to produce genuine big/medium/small stones!
            float sizeMul = 1f + (Hash2(wx, wy, seed + 37) - 0.5f) * weightVar;
            float d = MathF.Sqrt(rx * rx + ry * ry) * sizeMul;
            if (d < bestD)
            {
                bestD = d;
                bestRx = rx;
                bestRy = ry;
                bestCx = cx;
                bestCy = cy;
            }
        }

        // Pass 2: true perpendicular distance to closest Voronoi border (uniform mortar width regardless of stone size!)
        float minEdge = 1e9f;
        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
        {
            int cx = ix + dx;
            int cy = iy + dy;
            if (cx == bestCx && cy == bestCy) continue;
            int wx = ((cx % nx) + nx) % nx;
            int wy = wrapY ? (((cy % ny) + ny) % ny) : cy;
            float ox = 0.5f + (Hash2(wx, wy, seed) - 0.5f) * jitter;
            float oy = 0.5f + (Hash2(wx, wy, seed + 17) - 0.5f) * jitter;
            float rx = cx + ox - px;
            float ry = cy + oy - py;
            float diffX = rx - bestRx, diffY = ry - bestRy;
            float diffLen = MathF.Sqrt(diffX * diffX + diffY * diffY);
            if (diffLen < 1e-5f) continue;
            float edge = ((rx + bestRx) * 0.5f * diffX + (ry + bestRy) * 0.5f * diffY) / diffLen;
            if (edge < minEdge) minEdge = edge;
        }

        int bwx = ((bestCx % nx) + nx) % nx;
        int bwy = wrapY ? (((bestCy % ny) + ny) % ny) : bestCy;
        float cellRand = Hash2(bwx, bwy, seed + 53);
        float tiltX = Hash2(bwx, bwy, seed + 71) - 0.5f;
        float tiltY = Hash2(bwx, bwy, seed + 89) - 0.5f;
        return new VoronoiResult(MathF.Max(0f, minEdge), cellRand, -bestRx, -bestRy, tiltX, tiltY);
    }

    /// <summary>Sharp height-blend weight of layer A over layer B (0 = all B, 1 = all A; crisp stone-through-dirt transitions!).</summary>
    private static float HeightBlend(float hA, float hB, float depth)
    {
        float ma = MathF.Max(hA, hB) - depth;
        float wA = MathF.Max(hA - ma, 0f);
        float wB = MathF.Max(hB - ma, 0f);
        return wA / MathF.Max(wA + wB, 1e-5f);
    }

    /// <summary>True 2D quintic gradient Perlin noise strictly periodic in X with integer period <paramref name="periodX"/>. Returns roughly [-0.7..+0.7].</summary>
    private static float PeriodicPerlin(float u, float v, int periodX, int freqY, int seed)
    {
        float x = u * periodX;
        float y = v * freqY;
        int x0 = ((int)MathF.Floor(x)) % periodX;
        if (x0 < 0) x0 += periodX;
        int x1 = (x0 + 1) % periodX;
        int y0 = ((int)MathF.Floor(y)) % freqY;
        if (y0 < 0) y0 += freqY;
        int y1 = (y0 + 1) % freqY;
        float fx = x - MathF.Floor(x);
        float fy = y - MathF.Floor(y);
        // Smooth C2 quintic fade curve (zero derivative artifacts on normals!)
        float ux = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f);
        float uy = fy * fy * fy * (fy * (fy * 6f - 15f) + 10f);

        float Grad(int gx, int gy, float dx, float dy)
        {
            float ang = Hash2(gx, gy, seed) * MathF.Tau;
            return MathF.Cos(ang) * dx + MathF.Sin(ang) * dy;
        }

        float n00 = Grad(x0, y0, fx,      fy);
        float n10 = Grad(x1, y0, fx - 1f, fy);
        float n01 = Grad(x0, y1, fx,      fy - 1f);
        float n11 = Grad(x1, y1, fx - 1f, fy - 1f);
        return (n00 * (1f - ux) + n10 * ux) * (1f - uy) + (n01 * (1f - ux) + n11 * ux) * uy;
    }

    private static float PeriodicPerlinFbm(float u, float v, int basePeriodX, int baseFreqY, int seed)
    {
        float sum = 0f, amp = 0.55f, norm = 0f;
        int px = basePeriodX, fy = baseFreqY;
        for (int oct = 0; oct < 4; oct++)
        {
            sum += PeriodicPerlin(u, v, px, fy, seed + oct * 37) * amp;
            norm += amp;
            amp *= 0.5f;
            px *= 2;
            fy *= 2;
        }
        return sum / norm;
    }

    private static float Hash2(int x, int y, int seed)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0x00FFFFFFu) / 16777216f;
    }

    /// <summary>2D value noise that is strictly periodic in X with integer period <paramref name="periodX"/>.</summary>
    private static float PeriodicNoise(float u, float v, int periodX, int freqY, int seed)
    {
        float x = u * periodX;
        float y = v * freqY;
        int x0 = ((int)MathF.Floor(x)) % periodX;
        if (x0 < 0) x0 += periodX;
        int x1 = (x0 + 1) % periodX;
        int y0 = ((int)MathF.Floor(y)) % freqY;
        if (y0 < 0) y0 += freqY;
        int y1 = (y0 + 1) % freqY;
        float fx = x - MathF.Floor(x);
        float fy = y - MathF.Floor(y);
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        float a = Hash2(x0, y0, seed), b = Hash2(x1, y0, seed);
        float c = Hash2(x0, y1, seed), d = Hash2(x1, y1, seed);
        return (a * (1f - fx) + b * fx) * (1f - fy) + (c * (1f - fx) + d * fx) * fy;
    }

    private static float PeriodicFbm(float u, float v, int basePeriodX, int baseFreqY, int seed)
    {
        float sum = 0f, amp = 0.55f, norm = 0f;
        int px = basePeriodX, fy = baseFreqY;
        for (int oct = 0; oct < 4; oct++)
        {
            sum += PeriodicNoise(u, v, px, fy, seed + oct * 31) * amp;
            norm += amp;
            amp *= 0.5f;
            px *= 2;
            fy *= 2;
        }
        return sum / norm;
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    // ---------------------------------------------------------------------------------------------------------
    // Disk Cache & PNG I/O
    // ---------------------------------------------------------------------------------------------------------

    private static string CachePath(TrimSheetKind kind) =>
        Path.Combine(CacheDirectory, $"{FileName(kind)}_v{RecipeVersion}_{Size}.bin.gz");

    private static bool TryReadCache(TrimSheetKind kind, out byte[] albedo, out byte[] normalHeight)
    {
        albedo = normalHeight = Array.Empty<byte>();
        string path = CachePath(kind);
        if (!File.Exists(path)) return false;
        try
        {
            int expected = Size * Size * 4;
            using var fs = File.OpenRead(path);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            var alb = new byte[expected];
            var nh = new byte[expected];
            gz.ReadExactly(alb);
            gz.ReadExactly(nh);
            albedo = alb;
            normalHeight = nh;
            return true;
        }
        catch { return false; }
    }

    private static void TryWriteCache(TrimSheetKind kind, byte[] albedo, byte[] normalHeight)
    {
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            string tmp = CachePath(kind) + ".tmp";
            using (var fs = File.Create(tmp))
            using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
            {
                gz.Write(albedo);
                gz.Write(normalHeight);
            }
            File.Move(tmp, CachePath(kind), overwrite: true);
        }
        catch { }
    }

    private static byte[]? LoadPng(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            var img = ImageResult.FromStream(stream, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            return img.Width == Size && img.Height == Size ? img.Data : null;
        }
        catch { return null; }
    }

    private static void SavePng(string path, byte[] data, StbImageWriteSharp.ColorComponents comps)
    {
        using var fs = File.Create(path);
        new ImageWriter().WritePng(data, Size, Size, comps, fs);
    }
}
