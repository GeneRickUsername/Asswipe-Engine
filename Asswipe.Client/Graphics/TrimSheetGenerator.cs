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
    public const int Size = 1024;
    public const string Folder = "Assets/Textures/Trims";
    public const int RecipeVersion = 3;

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
    public static readonly Strip RoadDirt     = new(0.505f, 0.745f);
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

        // Pack Albedo (with strong cavity AO derived from local height depression for rich storybook depth)
        var albedo = new byte[n * 4];
        var normalHeight = new byte[n * 4];
        float relief = kind == TrimSheetKind.Road ? 4.6f : 6.2f;

        Parallel.For(0, Size, y =>
        {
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

                // 3x3 Scharr gradient (seamless across X seam x=0 <-> x=Size-1!)
                float gx = (3f * hTR + 10f * hR + 3f * hBR) - (3f * hTL + 10f * hL + 3f * hBL);
                float gy = (3f * hBL + 10f * hB + 3f * hBR) - (3f * hTL + 10f * hT + 3f * hTR);
                gx *= relief / 32f;
                gy *= relief / 32f;

                var normal = Vector3.Normalize(new Vector3(-gx, -gy, 1f));

                // Multi-tap cavity AO darkens deep mortar joints, window recesses, and cobble gaps
                float hAvg = (hTL + hT + hTR + hL + hR + hBL + hB + hBR) * 0.125f;
                float ao = Math.Clamp(1f - MathF.Max(0f, hAvg - hC) * 1.45f, 0.58f, 1.0f);

                int i = (y * Size + x) * 4;
                int idx = y * Size + x;
                albedo[i + 0] = ToByte(colR[idx] * ao);
                albedo[i + 1] = ToByte(colG[idx] * ao);
                albedo[i + 2] = ToByte(colB[idx] * ao);
                albedo[i + 3] = 255;

                normalHeight[i + 0] = ToByte(normal.X * 0.5f + 0.5f);
                normalHeight[i + 1] = ToByte(normal.Y * 0.5f + 0.5f);
                normalHeight[i + 2] = ToByte(normal.Z * 0.5f + 0.5f);
                normalHeight[i + 3] = ToByte(hC);
            }
        });

        return (albedo, normalHeight);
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
                Vector3 col;
                float elev;

                if (y < 128) // Band 0: Roof shingles / clay or slate tiles (128 px)
                {
                    float lv = (y + 0.5f) / 128f;
                    (col, elev) = SampleRoof(u, lv, town);
                }
                else if (y < 192) // Band 1: Cornice / eave molding (64 px, 45° bevels)
                {
                    float lv = (y - 128 + 0.5f) / 64f;
                    (col, elev) = SampleCornice(u, lv, town);
                }
                else if (y < 448) // Band 2: Main Wall (256 px)
                {
                    float lv = (y - 192 + 0.5f) / 256f;
                    (col, elev) = town ? SampleBrickWall(u, lv) : SampleTimberPlasterWall(u, lv);
                }
                else if (y < 576) // Band 3: Window Strip (128 px, 4 windows across X)
                {
                    float lv = (y - 448 + 0.5f) / 128f;
                    (col, elev) = SampleWindowStrip(u, lv, town);
                }
                else if (y < 704) // Band 4: Door & Storefront / Awning Strip (128 px, 4 bays across X)
                {
                    float lv = (y - 576 + 0.5f) / 128f;
                    (col, elev) = SampleDoorStrip(u, lv, town);
                }
                else if (y < 768) // Band 5: Belt Course / Stringer (64 px, 45° bevels)
                {
                    float lv = (y - 704 + 0.5f) / 64f;
                    (col, elev) = SampleBeltCourse(u, lv, town);
                }
                else if (y < 960) // Band 6: Rusticated Stone Foundation Plinth (192 px)
                {
                    float lv = (y - 768 + 0.5f) / 192f;
                    (col, elev) = SampleStonePlinth(u, lv, town);
                }
                else // Band 7: Metal / Dark Iron / Trim Accent (64 px)
                {
                    float lv = (y - 960 + 0.5f) / 64f;
                    (col, elev) = SampleAccentTrim(u, lv, town);
                }

                r[idx] = col.X; g[idx] = col.Y; b[idx] = col.Z; h[idx] = Math.Clamp(elev, 0f, 1f);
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

        Vector3 warmTileA = town ? new Vector3(0.56f, 0.21f, 0.11f) : new Vector3(0.68f, 0.24f, 0.10f);
        Vector3 warmTileB = town ? new Vector3(0.78f, 0.36f, 0.15f) : new Vector3(0.88f, 0.44f, 0.15f);
        Vector3 warmTileC = town ? new Vector3(0.46f, 0.18f, 0.12f) : new Vector3(0.92f, 0.62f, 0.22f);
        Vector3 baseCol = jitter < 0.72f
            ? Vector3.Lerp(warmTileA, warmTileB, jitter / 0.72f)
            : Vector3.Lerp(warmTileB, warmTileC, (jitter - 0.72f) / 0.28f);

        float troughAO = 0.46f + 0.54f * barrelHeight;
        float lapAO = 0.60f + 0.40f * SmoothStep(0.0f, 0.24f, ty);
        baseCol *= troughAO * lapAO * (0.90f + 0.18f * grain);
        return (baseCol, Math.Clamp(h, 0.04f, 0.98f));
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

        Vector3 col = town
            ? new Vector3(0.46f, 0.30f, 0.17f) // carved dark-honey oak & warm sandstone trim
            : new Vector3(0.30f, 0.18f, 0.10f); // aged dark walnut timber eave
        col *= 0.85f + 0.24f * (grain - 0.5f) + (profile - 0.5f) * 0.20f;
        return (col, Math.Clamp(profile + (grain - 0.5f) * 0.05f, 0.08f, 0.98f));
    }

    private static (Vector3, float) SampleTimberPlasterWall(float u, float lv)
    {
        float stucco = PeriodicFbm(u, lv, 10, 8, 23);
        float fine = PeriodicFbm(u, lv, 28, 24, 37);

        // Old-World storybook half-timbering: vertical posts, top/mid/bottom rails, and diagonal corner struts!
        float studCell = (u * 4f) % 1f;
        bool isPost = studCell < 0.072f || studCell > 0.928f;
        bool isRail = lv < 0.075f || lv > 0.925f || MathF.Abs(lv - 0.50f) < 0.048f;
        // Diagonal brace in upper & lower corners of each timber bay (classic Rothenburg/storybook frame!)
        float bx = studCell;
        float by = lv < 0.5f ? lv * 2f : (lv - 0.5f) * 2f;
        bool isDiag = (MathF.Abs(bx - by * 0.48f) < 0.048f && bx < 0.48f)
                   || (MathF.Abs((1f - bx) - by * 0.48f) < 0.048f && bx > 0.52f);

        if (isPost || isRail || isDiag)
        {
            float woodGrain = PeriodicFbm(u, lv, isRail ? 8 : 44, isRail ? 44 : 8, 41);
            float edge = isPost
                ? SmoothBevel(studCell < 0.5f ? studCell / 0.072f : (1f - studCell) / 0.072f, 0.24f)
                : 0.90f;
            Vector3 wood = Vector3.Lerp(new Vector3(0.20f, 0.11f, 0.06f), new Vector3(0.36f, 0.21f, 0.11f), woodGrain);
            return (wood, Math.Clamp(0.76f + 0.20f * edge + (woodGrain - 0.5f) * 0.06f, 0.1f, 0.98f));
        }

        // Warm sunlit golden-ochre / apricot hand-troweled lime stucco (matching storybook illustration!)
        Vector3 plasterA = new Vector3(0.84f, 0.58f, 0.30f); // warm ochre-apricot
        Vector3 plasterB = new Vector3(0.95f, 0.77f, 0.46f); // sunlit honey-cream
        Vector3 plaster = Vector3.Lerp(plasterA, plasterB, stucco);
        // Subtle vertical rain/age patina + trowel relief
        float patina = SmoothStep(0.66f, 1.0f, lv) * 0.18f + SmoothStep(0.0f, 0.12f, 1f - lv) * 0.06f;
        plaster *= 1f - patina;
        plaster += new Vector3(0.04f, 0.025f, 0.01f) * (fine - 0.5f);
        return (plaster, Math.Clamp(0.36f + (stucco - 0.5f) * 0.16f + (fine - 0.5f) * 0.08f, 0.12f, 0.65f));
    }

    private static (Vector3, float) SampleBrickWall(float u, float lv)
    {
        // Old-World Bohemian/storybook town plaster with exposed warm terracotta masonry patches & timber tie beams!
        float plasterNoise = PeriodicFbm(u, lv, 8, 6, 83);
        float fine = PeriodicFbm(u, lv, 26, 20, 97);

        // Underlying weathered terracotta-clay masonry (shows through at worn patches & lower base)
        int cols = 16;
        int rows = 14;
        int row = Math.Clamp((int)(lv * rows), 0, rows - 1);
        float fu = u * cols + (row & 1) * 0.5f;
        int colIdx = ((int)MathF.Floor(fu)) % cols;
        if (colIdx < 0) colIdx += cols;
        float bx = fu - MathF.Floor(fu);
        float by = lv * rows - row;
        float brickMask = SmoothBevel(bx, 0.08f) * SmoothBevel(by, 0.13f);
        float jitter = Hash2(colIdx, row, 89);

        Vector3 mortarCol = new Vector3(0.64f, 0.54f, 0.42f);
        Vector3 brickCol = Vector3.Lerp(new Vector3(0.62f, 0.27f, 0.15f), new Vector3(0.80f, 0.40f, 0.21f), jitter);
        Vector3 masonryCol = Vector3.Lerp(mortarCol, brickCol, brickMask) * (0.86f + 0.20f * fine);
        float masonryH = 0.16f + 0.68f * brickMask;

        // Warm ochre-peach town stucco over most of the facade, peeling slightly in weathered patches
        float stuccoMask = SmoothStep(0.24f, 0.36f, plasterNoise - SmoothStep(0.80f, 1.0f, lv) * 0.18f);
        Vector3 stuccoCol = Vector3.Lerp(new Vector3(0.84f, 0.52f, 0.27f), new Vector3(0.95f, 0.74f, 0.44f), plasterNoise);
        stuccoCol *= 0.90f + 0.18f * fine - SmoothStep(0.72f, 1.0f, lv) * 0.14f;

        // Horizontal timber stringer / dark oak framing posts at bay edges
        float bayX = (u * 2f) % 1f;
        if (lv < 0.055f || lv > 0.945f || bayX < 0.032f || bayX > 0.968f)
        {
            float wg = PeriodicFbm(u, lv, 36, 10, 47);
            Vector3 oak = Vector3.Lerp(new Vector3(0.23f, 0.13f, 0.07f), new Vector3(0.36f, 0.22f, 0.12f), wg);
            return (oak, 0.84f + (wg - 0.5f) * 0.08f);
        }

        Vector3 col = Vector3.Lerp(masonryCol, stuccoCol, stuccoMask);
        float elev = masonryH * (1f - stuccoMask) + (0.62f + (plasterNoise - 0.5f) * 0.14f + (fine - 0.5f) * 0.07f) * stuccoMask;
        return (col, Math.Clamp(elev, 0.08f, 0.96f));
    }

    private static (Vector3, float) SampleWindowStrip(float u, float lv, bool town)
    {
        // Warm interior wall plaster (upper 65%) + carved dark oak wainscoting & plank floor trim (lower 35%)!
        // Real exterior windows are now genuine cutouts with refractive GlassPass panes so you see straight into this cozy interior!
        float plaster = PeriodicFbm(u, lv, 12, 8, 131);
        float grain = PeriodicFbm(u, lv, 40, 12, 137);

        if (lv > 0.62f)
        {
            // Chair rail molding at lv=0.62..0.67
            if (lv < 0.68f)
            {
                float bev = SmoothBevel((lv - 0.62f) / 0.06f, 0.25f);
                return (new Vector3(0.32f, 0.20f, 0.11f), 0.72f + 0.22f * bev);
            }
            // Vertical oak wainscot planks
            float px = (u * 12f) % 1f;
            float plankBevel = SmoothBevel(px, 0.09f);
            Vector3 wood = Vector3.Lerp(new Vector3(0.30f, 0.19f, 0.11f), new Vector3(0.44f, 0.29f, 0.16f), grain);
            return (wood * (0.76f + 0.24f * plankBevel), 0.34f + 0.42f * plankBevel);
        }

        // Warm candlelit cream-ochre interior stucco with vertical timber wall studs
        float stud = (u * 4f) % 1f;
        if (stud < 0.055f || stud > 0.945f || lv < 0.07f)
            return (Vector3.Lerp(new Vector3(0.26f, 0.16f, 0.09f), new Vector3(0.36f, 0.23f, 0.13f), grain), 0.78f);

        Vector3 innerPlaster = Vector3.Lerp(new Vector3(0.78f, 0.66f, 0.48f), new Vector3(0.88f, 0.78f, 0.60f), plaster);
        return (innerPlaster, 0.42f + (plaster - 0.5f) * 0.10f);
    }

    private static (Vector3, float) SampleDoorStrip(float u, float lv, bool town)
    {
        // Rich vertical oak-plank woodwork for REAL 3D hinged arched doors + interior wooden plank floors + iron strap hinges!
        float planks = 8f;
        float fu = u * planks;
        int pIdx = ((int)MathF.Floor(fu)) & 7;
        float px = fu - MathF.Floor(fu);
        float plankBevel = SmoothBevel(px, 0.08f);
        float grain = PeriodicFbm(u, lv, 64, 6, 53);
        float pJitter = Hash2(pIdx, 3, town ? 151 : 59);

        Vector3 oakA = town ? new Vector3(0.42f, 0.22f, 0.10f) : new Vector3(0.56f, 0.30f, 0.13f); // warm honey-amber oak like the reference door!
        Vector3 oakB = town ? new Vector3(0.58f, 0.32f, 0.14f) : new Vector3(0.74f, 0.43f, 0.18f);
        Vector3 col = Vector3.Lerp(oakA, oakB, pJitter * 0.65f + grain * 0.35f);

        // Subtle plank knot & weathered bottom darkening
        col *= (0.74f + 0.26f * plankBevel) * (1f - SmoothStep(0.82f, 1.0f, lv) * 0.18f);
        float elev = 0.18f + 0.66f * plankBevel + (grain - 0.5f) * 0.10f;

        // Horizontal oak cross-batten cleats near top & bottom with iron nail heads
        if (MathF.Abs(lv - 0.22f) < 0.045f || MathF.Abs(lv - 0.78f) < 0.045f)
        {
            float bolt = MathF.Abs(px - 0.5f) < 0.10f ? 1f : 0f;
            if (bolt > 0.5f) return (new Vector3(0.14f, 0.14f, 0.16f), 0.96f);
            return (col * 0.78f, 0.86f);
        }

        return (col, Math.Clamp(elev, 0.08f, 0.96f));
    }

    private static (Vector3, float) SampleBeltCourse(float u, float lv, bool town)
    {
        // 45-degree beveled stone or timber stringer divider between floors!
        float bevel = SmoothBevel(lv, 0.24f);
        float blockX = (u * 8f) % 1f;
        float joint = town ? SmoothBevel(blockX, 0.04f) : 1f;
        float grain = PeriodicFbm(u, lv, 16, 4, 73);
        Vector3 col = town
            ? new Vector3(0.68f, 0.64f, 0.56f) * (0.90f + 0.16f * grain)
            : new Vector3(0.30f, 0.20f, 0.13f) * (0.88f + 0.20f * grain);
        return (col, 0.30f + 0.64f * bevel * joint);
    }

    private static (Vector3, float) SampleStonePlinth(float u, float lv, bool town)
    {
        // Irregular multi-size European fieldstone / hand-dressed ashlar foundation blocks (X-seamless Voronoi!)
        float warpU = (PeriodicNoise(u, lv, 6, 3, 127) - 0.5f) * 0.025f;
        float warpV = (PeriodicNoise(u, lv, 6, 3, 131) - 0.5f) * 0.045f;
        var vor = PeriodicVoronoi((u + warpU + 1f) % 1f, Math.Clamp(lv + warpV, 0f, 1f),
            town ? 8 : 6, 4, jitter: town ? 0.42f : 0.62f, weightVar: 0.32f, seed: 137);

        float rock = PeriodicFbm(u, lv, 20, 10, 139);
        float blockMask = SmoothStep(0.055f, 0.20f, vor.EdgeDist);
        float stoneH = 0.56f + 0.36f * vor.CellRand;
        float tilt = (vor.TiltX * vor.LocalX + vor.TiltY * vor.LocalY) * 0.22f;
        // Softly flattened chiseled stone face with deep mortar crevices
        float dome = MathF.Pow(SmoothStep(0.03f, 0.32f, vor.EdgeDist), 0.55f);

        Vector3 mortar = new Vector3(0.30f, 0.29f, 0.26f);
        Vector3 stoneA = town ? new Vector3(0.56f, 0.54f, 0.49f) : new Vector3(0.42f, 0.41f, 0.38f);
        Vector3 stoneB = town ? new Vector3(0.66f, 0.63f, 0.57f) : new Vector3(0.54f, 0.50f, 0.44f);
        Vector3 stone = Vector3.Lerp(stoneA, stoneB, vor.CellRand) * (0.84f + 0.28f * rock);
        float groundGrime = SmoothStep(0.65f, 1.0f, lv);
        stone = Vector3.Lerp(stone, new Vector3(0.24f, 0.25f, 0.19f), groundGrime * 0.45f);

        Vector3 col = Vector3.Lerp(mortar, stone, blockMask);
        float elev = 0.08f + (stoneH * dome + tilt) * 0.80f + (rock - 0.5f) * 0.14f;
        return (col, Math.Clamp(elev, 0.05f, 0.98f));
    }

    private static (Vector3, float) SampleAccentTrim(float u, float lv, bool town)
    {
        float bevel = SmoothBevel(lv, 0.22f);
        float rivetCell = (u * 16f) % 1f;
        float rivet = MathF.Max(0f, 1f - Vector2.Distance(new Vector2(rivetCell, lv), new Vector2(0.5f, 0.5f)) * 5.5f);
        float brushed = PeriodicFbm(u, lv, 32, 4, 151);
        Vector3 metal = town
            ? new Vector3(0.24f, 0.28f, 0.26f) // patinated bronze/steel
            : new Vector3(0.20f, 0.21f, 0.23f); // wrought iron
        metal *= 0.88f + 0.22f * brushed;
        return (metal, 0.38f + 0.45f * bevel + rivet * 0.17f);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Road & Sidewalk Trim Sheet (X-axis seamless!)
    // ---------------------------------------------------------------------------------------------------------

    private static void FillRoadSheet(float[] r, float[] g, float[] b, float[] h)
    {
        Parallel.For(0, Size, y =>
        {
            for (int x = 0; x < Size; x++)
            {
                float u = (x + 0.5f) / Size;
                int idx = y * Size + x;
                Vector3 col;
                float elev;

                if (y < 256) // Asphalt City Road
                {
                    float lv = (y + 0.5f) / 256f;
                    float agg = PeriodicFbm(u, lv, 48, 32, 211);
                    float wear = PeriodicFbm(u, lv, 8, 4, 223);
                    float ruts = MathF.Exp(-MathF.Pow((lv - 0.30f) * 8f, 2f)) + MathF.Exp(-MathF.Pow((lv - 0.70f) * 8f, 2f));
                    col = new Vector3(0.19f, 0.20f, 0.22f) * (0.86f + 0.28f * agg - ruts * 0.08f + (wear - 0.5f) * 0.08f);
                    // Subtle weathered dashed yellow centerline
                    bool dash = MathF.Abs(lv - 0.50f) < 0.022f && ((u * 2f) % 1f) < 0.52f;
                    if (dash) col = Vector3.Lerp(col, new Vector3(0.76f, 0.62f, 0.22f), 0.75f * (0.7f + 0.3f * agg));
                    // White shoulder edge lines
                    if (MathF.Abs(lv - 0.08f) < 0.015f || MathF.Abs(lv - 0.92f) < 0.015f)
                        col = Vector3.Lerp(col, new Vector3(0.72f, 0.72f, 0.70f), 0.55f);
                    elev = 0.52f + (agg - 0.5f) * 0.14f - ruts * 0.05f;
                }
                else if (y < 512) // Irregular Multi-Size Worn European Cobblestone Street (X-seamless Voronoi + arch warp!)
                {
                    float lv = (y - 256 + 0.5f) / 256f;
                    // Gentle European fan/arch wave + organic hand-laid course drift (strictly periodic in X!)
                    float archWave = MathF.Sin(lv * MathF.PI * 2f) * 0.022f;
                    float warpU = archWave + (PeriodicNoise(u, lv, 6, 4, 233) - 0.5f) * 0.032f;
                    float warpV = (PeriodicNoise(u, lv, 6, 4, 239) - 0.5f) * 0.045f;
                    var vor = PeriodicVoronoi((u + warpU + 1f) % 1f, Math.Clamp(lv + warpV, 0f, 1f),
                        nx: 13, ny: 9, jitter: 0.74f, weightVar: 0.42f, seed: 241);

                    float grit = PeriodicFbm(u, lv, 36, 28, 251);
                    float fineChip = PeriodicFbm(u, lv, 64, 48, 257);

                    // Worn stone crown: center carriage/foot tracks wear slightly flatter & smoother than rough curb edges!
                    float trafficWear = MathF.Exp(-MathF.Pow((lv - 0.32f) * 5.5f, 2f)) + MathF.Exp(-MathF.Pow((lv - 0.68f) * 5.5f, 2f));
                    float crownPower = 0.52f - trafficWear * 0.14f;
                    float stoneProfile = MathF.Pow(SmoothStep(0.045f, 0.34f, vor.EdgeDist), crownPower);
                    float stoneMask = SmoothStep(0.055f, 0.16f, vor.EdgeDist);

                    // Per-stone individual height + slight random 3D tilt + chipped rock surface
                    float stoneHeight = 0.56f + 0.38f * vor.CellRand;
                    float stoneTilt = (vor.TiltX * vor.LocalX + vor.TiltY * vor.LocalY) * 0.28f;
                    // Occasional sunken / missing-mortar cobble (~10% of stones sit lower)
                    if (vor.CellRand < 0.11f) stoneHeight *= 0.74f;

                    Vector3 grout = new Vector3(0.22f, 0.20f, 0.17f);
                    Vector3 cobble = Vector3.Lerp(new Vector3(0.32f, 0.31f, 0.31f), new Vector3(0.56f, 0.49f, 0.42f), vor.CellRand)
                                   * (0.86f + 0.22f * grit);
                    col = Vector3.Lerp(grout, cobble, stoneMask);
                    elev = 0.08f + (stoneHeight * stoneProfile + stoneTilt) * 0.80f + (grit - 0.5f) * 0.08f + (fineChip - 0.5f) * 0.04f;
                }
                else if (y < 768) // Packed Dirt / Village Country Road
                {
                    float lv = (y - 512 + 0.5f) / 256f;
                    float dirt = PeriodicFbm(u, lv, 16, 12, 263);
                    float pebbles = PeriodicFbm(u, lv, 48, 32, 271);
                    float ruts = MathF.Exp(-MathF.Pow((lv - 0.32f) * 7f, 2f)) + MathF.Exp(-MathF.Pow((lv - 0.68f) * 7f, 2f));
                    float verge = SmoothStep(0.36f, 0.50f, MathF.Abs(lv - 0.50f));
                    Vector3 soil = Vector3.Lerp(new Vector3(0.42f, 0.34f, 0.24f), new Vector3(0.54f, 0.45f, 0.33f), dirt);
                    soil *= 1f - ruts * 0.18f;
                    soil = Vector3.Lerp(soil, new Vector3(0.30f, 0.34f, 0.20f), verge * 0.55f); // mossy/grassy verge
                    if (pebbles > 0.76f) soil = Vector3.Lerp(soil, new Vector3(0.58f, 0.55f, 0.50f), 0.45f);
                    col = soil;
                    elev = 0.54f - ruts * 0.18f + (pebbles - 0.5f) * 0.18f + verge * 0.08f;
                }
                else if (y < 896) // 45° Beveled Weathered Granite Curb & Gutter (irregular block lengths & chipped wear!)
                {
                    float lv = (y - 768 + 0.5f) / 128f;
                    float blockWarp = u + (PeriodicNoise(u, 0.2f, 4, 1, 277) - 0.5f) * 0.08f;
                    float bCell = ((blockWarp * 6f) % 1f + 1f) % 1f;
                    int bIdx = ((int)MathF.Floor(blockWarp * 6f) % 6 + 6) % 6;
                    float joint = SmoothBevel(bCell, 0.055f);
                    float granite = PeriodicFbm(u, lv, 28, 10, 281);
                    float bVar = 0.88f + Hash2(bIdx, 1, 283) * 0.16f;
                    float curbProfile = lv < 0.34f
                        ? 0.16f // deep drainage gutter
                        : lv < 0.52f
                            ? 0.16f + 0.72f * ((lv - 0.34f) / 0.18f) // crisp 45° bevel face
                            : 0.88f * SmoothBevel((lv - 0.52f) / 0.48f, 0.10f);
                    col = new Vector3(0.56f, 0.55f, 0.53f) * (0.86f + 0.22f * granite) * (lv < 0.34f ? 0.76f : 1.0f);
                    elev = curbProfile * bVar * (0.65f + 0.35f * joint) + (granite - 0.5f) * 0.07f;
                }
                else // Irregular Broken-Bond Flagstone Sidewalk (mixed large & small slabs + cracks!)
                {
                    float lv = (y - 896 + 0.5f) / 128f;
                    float warpU = (PeriodicNoise(u, lv, 5, 2, 293) - 0.5f) * 0.025f;
                    float warpV = (PeriodicNoise(u, lv, 5, 2, 299) - 0.5f) * 0.045f;
                    var vor = PeriodicVoronoi((u + warpU + 1f) % 1f, Math.Clamp(lv + warpV, 0f, 1f),
                        nx: 6, ny: 2, jitter: 0.46f, weightVar: 0.34f, seed: 307);

                    float slab = SmoothStep(0.04f, 0.16f, vor.EdgeDist);
                    float grain = PeriodicFbm(u, lv, 28, 10, 311);
                    float tilt = (vor.TiltX * vor.LocalX + vor.TiltY * vor.LocalY) * 0.16f;
                    float slabH = 0.68f + 0.24f * vor.CellRand;
                    Vector3 seam = new Vector3(0.24f, 0.23f, 0.20f);
                    Vector3 paver = Vector3.Lerp(new Vector3(0.54f, 0.52f, 0.48f), new Vector3(0.66f, 0.62f, 0.55f), vor.CellRand) * (0.88f + 0.20f * grain);
                    col = Vector3.Lerp(seam, paver, slab);
                    elev = 0.14f + (slabH * slab + tilt) * 0.76f + (grain - 0.5f) * 0.08f;
                }

                r[idx] = col.X; g[idx] = col.Y; b[idx] = col.Z; h[idx] = Math.Clamp(elev, 0f, 1f);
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
    private static VoronoiResult PeriodicVoronoi(float u, float v, int nx, int ny, float jitter, float weightVar, int seed)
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
            float ox = 0.5f + (Hash2(wx, cy, seed) - 0.5f) * jitter;
            float oy = 0.5f + (Hash2(wx, cy, seed + 17) - 0.5f) * jitter;
            float rx = cx + ox - px;
            float ry = cy + oy - py;
            // Weight-scale distance per cell to produce genuine big/medium/small stones!
            float sizeMul = 1f + (Hash2(wx, cy, seed + 37) - 0.5f) * weightVar;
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
            float ox = 0.5f + (Hash2(wx, cy, seed) - 0.5f) * jitter;
            float oy = 0.5f + (Hash2(wx, cy, seed + 17) - 0.5f) * jitter;
            float rx = cx + ox - px;
            float ry = cy + oy - py;
            float diffX = rx - bestRx, diffY = ry - bestRy;
            float diffLen = MathF.Sqrt(diffX * diffX + diffY * diffY);
            if (diffLen < 1e-5f) continue;
            float edge = ((rx + bestRx) * 0.5f * diffX + (ry + bestRy) * 0.5f * diffY) / diffLen;
            if (edge < minEdge) minEdge = edge;
        }

        int bwx = ((bestCx % nx) + nx) % nx;
        float cellRand = Hash2(bwx, bestCy, seed + 53);
        float tiltX = Hash2(bwx, bestCy, seed + 71) - 0.5f;
        float tiltY = Hash2(bwx, bestCy, seed + 89) - 0.5f;
        return new VoronoiResult(MathF.Max(0f, minEdge), cellRand, -bestRx, -bestRy, tiltX, tiltY);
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
        int y0 = (int)MathF.Floor(y);
        int y1 = y0 + 1;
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
