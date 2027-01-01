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
    public const int RecipeVersion = 1;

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

        // Pack Albedo (with subtle cavity AO derived from local height depression)
        var albedo = new byte[n * 4];
        var normalHeight = new byte[n * 4];
        float relief = kind == TrimSheetKind.Road ? 4.2f : 5.0f;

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
        int cols = town ? 16 : 12;
        int rows = 4;
        int row = Math.Clamp((int)(lv * rows), 0, rows - 1);
        float stagger = (row & 1) * 0.5f;
        float fu = u * cols + stagger;
        int colIdx = ((int)MathF.Floor(fu)) % cols;
        if (colIdx < 0) colIdx += cols;
        float tx = fu - MathF.Floor(fu);
        float ty = lv * rows - row;

        float jitter = Hash2(colIdx, row, town ? 71 : 19);
        float grain = PeriodicFbm(u, lv, 16, 4, 3);

        // Overlapping shingle lip + vertical tile channel
        float sideGap = SmoothBevel(tx, 0.06f);
        float botStep = SmoothStep(0.0f, 0.14f, ty);
        float h = (0.35f + 0.45f * ty) * sideGap * (0.65f + 0.35f * botStep) + grain * 0.06f;

        Vector3 baseCol = town
            ? Vector3.Lerp(new Vector3(0.18f, 0.21f, 0.25f), new Vector3(0.28f, 0.31f, 0.35f), jitter) // blue-grey slate
            : Vector3.Lerp(new Vector3(0.48f, 0.23f, 0.15f), new Vector3(0.64f, 0.33f, 0.20f), jitter); // terracotta clay tiles
        // Subtle weathering moss/soot near top of each tile
        baseCol *= 0.85f + 0.22f * ty + (grain - 0.5f) * 0.12f;
        if (!town && jitter > 0.72f) baseCol = Vector3.Lerp(baseCol, new Vector3(0.28f, 0.34f, 0.20f), (1f - ty) * 0.35f);
        return (baseCol, h);
    }

    private static (Vector3, float) SampleCornice(float u, float lv, bool town)
    {
        float grain = PeriodicFbm(u, lv, 8, 2, 11);
        // Classic 45-degree stepped architectural molding profile across V!
        float profile = 0.25f;
        if (lv > 0.08f && lv < 0.28f) profile = 0.45f + 0.45f * SmoothBevel((lv - 0.08f) / 0.20f, 0.30f);
        else if (lv >= 0.28f && lv < 0.72f)
        {
            // Repeating dentil/corbel brackets seamlessly across X (16 per sheet)
            float bx = (u * 16f) % 1f;
            float bracket = SmoothBevel(bx, 0.18f) * SmoothBevel((lv - 0.28f) / 0.44f, 0.22f);
            profile = 0.40f + 0.52f * bracket;
        }
        else if (lv >= 0.72f && lv < 0.92f) profile = 0.35f + 0.40f * SmoothBevel((lv - 0.72f) / 0.20f, 0.35f);

        Vector3 col = town
            ? new Vector3(0.64f, 0.59f, 0.51f) // carved sandstone cornice
            : new Vector3(0.32f, 0.22f, 0.14f); // dark oak timber eave
        col *= 0.88f + 0.24f * (grain - 0.5f) + (profile - 0.5f) * 0.16f;
        return (col, profile + (grain - 0.5f) * 0.04f);
    }

    private static (Vector3, float) SampleTimberPlasterWall(float u, float lv)
    {
        float stucco = PeriodicFbm(u, lv, 12, 8, 23);
        float fine = PeriodicFbm(u, lv, 32, 24, 37);

        // Half-timbered framing: 4 vertical studs + top/bottom sill beams + subtle diagonal brace feel
        float studCell = (u * 4f) % 1f;
        bool isPost = studCell < 0.065f || studCell > 0.935f;
        bool isRail = lv < 0.07f || lv > 0.93f || MathF.Abs(lv - 0.50f) < 0.045f;

        if (isPost || isRail)
        {
            float woodGrain = PeriodicFbm(u, lv, isRail ? 8 : 48, isRail ? 48 : 8, 41);
            float edge = isPost
                ? SmoothBevel(studCell < 0.5f ? studCell / 0.065f : (1f - studCell) / 0.065f, 0.25f)
                : 0.88f;
            Vector3 wood = Vector3.Lerp(new Vector3(0.24f, 0.16f, 0.10f), new Vector3(0.36f, 0.25f, 0.16f), woodGrain);
            return (wood, 0.72f + 0.20f * edge + (woodGrain - 0.5f) * 0.06f);
        }

        // Warm troweled lime plaster with slight grime near base
        Vector3 plaster = Vector3.Lerp(new Vector3(0.76f, 0.71f, 0.62f), new Vector3(0.86f, 0.82f, 0.74f), stucco);
        float grime = SmoothStep(0.70f, 1.0f, lv) * 0.16f;
        plaster *= 1f - grime;
        plaster += new Vector3(0.03f, 0.02f, 0.01f) * (fine - 0.5f);
        return (plaster, 0.48f + (stucco - 0.5f) * 0.10f + (fine - 0.5f) * 0.05f);
    }

    private static (Vector3, float) SampleBrickWall(float u, float lv)
    {
        int cols = 16;
        int rows = 16;
        int row = Math.Clamp((int)(lv * rows), 0, rows - 1);
        float fu = u * cols + (row & 1) * 0.5f;
        int colIdx = ((int)MathF.Floor(fu)) % cols;
        if (colIdx < 0) colIdx += cols;
        float bx = fu - MathF.Floor(fu);
        float by = lv * rows - row;

        float mortarX = SmoothBevel(bx, 0.075f);
        float mortarY = SmoothBevel(by, 0.12f);
        float brickMask = mortarX * mortarY;

        float jitter = Hash2(colIdx, row, 89);
        float grain = PeriodicFbm(u, lv, 24, 16, 97);

        Vector3 mortarCol = new Vector3(0.62f, 0.59f, 0.54f) * (0.92f + 0.15f * grain);
        Vector3 brickA = new Vector3(0.46f, 0.21f, 0.16f);
        Vector3 brickB = new Vector3(0.62f, 0.30f, 0.21f);
        Vector3 brickC = new Vector3(0.38f, 0.20f, 0.17f);
        Vector3 brickCol = jitter < 0.65f
            ? Vector3.Lerp(brickA, brickB, jitter / 0.65f)
            : Vector3.Lerp(brickB, brickC, (jitter - 0.65f) / 0.35f);
        brickCol *= 0.88f + 0.22f * grain;
        // Subtle weather darkening near bottom of wall band
        brickCol *= 1f - SmoothStep(0.75f, 1.0f, lv) * 0.14f;

        Vector3 col = Vector3.Lerp(mortarCol, brickCol, brickMask);
        float elev = 0.24f + 0.62f * brickMask + (grain - 0.5f) * 0.07f;
        return (col, elev);
    }

    private static (Vector3, float) SampleWindowStrip(float u, float lv, bool town)
    {
        // 4 modular window bays seamlessly across X
        float fu = u * 4f;
        int bay = ((int)MathF.Floor(fu)) & 3;
        float bx = fu - MathF.Floor(fu);

        // Surround wall matches main wall palette seamlessly
        var (wallCol, wallH) = town ? SampleBrickWall(u, lv * 0.5f) : SampleTimberPlasterWall(u, lv * 0.5f);

        // Outer frame bounds: bx in [0.18..0.82], lv in [0.10..0.88]
        bool inSill = bx >= 0.14f && bx <= 0.86f && lv >= 0.84f && lv <= 0.96f;
        bool inLintel = bx >= 0.14f && bx <= 0.86f && lv >= 0.04f && lv <= 0.15f;
        if (inSill || inLintel)
        {
            float t = inSill ? (lv - 0.84f) / 0.12f : (lv - 0.04f) / 0.11f;
            float bev = SmoothBevel(t, 0.25f) * SmoothBevel((bx - 0.14f) / 0.72f, 0.08f);
            Vector3 stone = town ? new Vector3(0.68f, 0.64f, 0.56f) : new Vector3(0.34f, 0.24f, 0.16f);
            return (stone, 0.72f + 0.26f * bev);
        }

        if (bx < 0.20f || bx > 0.80f || lv < 0.15f || lv > 0.84f)
            return (wallCol, wallH);

        // Inner window frame + mullions
        float wx = (bx - 0.20f) / 0.60f;
        float wy = (lv - 0.15f) / 0.69f;
        bool isFrame = wx < 0.10f || wx > 0.90f || wy < 0.09f || wy > 0.91f
            || MathF.Abs(wx - 0.50f) < 0.045f || MathF.Abs(wy - 0.48f) < 0.045f;
        if (isFrame)
        {
            Vector3 frame = town ? new Vector3(0.84f, 0.82f, 0.78f) : new Vector3(0.28f, 0.19f, 0.12f);
            return (frame, 0.66f);
        }

        // Recessed glass pane (mix of sky reflection & occasional warm interior glow!)
        bool warmLit = (bay == 1 || bay == 3);
        Vector3 glassTop = warmLit ? new Vector3(0.55f, 0.42f, 0.24f) : new Vector3(0.18f, 0.26f, 0.34f);
        Vector3 glassBot = warmLit ? new Vector3(0.82f, 0.62f, 0.30f) : new Vector3(0.10f, 0.15f, 0.22f);
        float sheen = MathF.Exp(-MathF.Pow((wx * 0.7f + wy * 0.6f - 0.55f) * 4.5f, 2f)) * 0.22f;
        Vector3 glass = Vector3.Lerp(glassTop, glassBot, wy) + new Vector3(sheen);
        return (glass, 0.14f); // deep recess for POM!
    }

    private static (Vector3, float) SampleDoorStrip(float u, float lv, bool town)
    {
        float fu = u * 4f;
        int bay = ((int)MathF.Floor(fu)) & 3;
        float bx = fu - MathF.Floor(fu);

        // Bays 0 & 2: Paneled architectural door; Bays 1 & 3: Striped shop awning + timber fascia
        if ((bay & 1) == 1)
        {
            // Striped cloth awning / storefront lintel
            float stripe = MathF.Floor(bx * 8f) % 2f;
            float wave = MathF.Sin(bx * MathF.Tau * 4f) * 0.08f;
            Vector3 aCol = town
                ? (stripe < 0.5f ? new Vector3(0.58f, 0.16f, 0.16f) : new Vector3(0.86f, 0.82f, 0.74f))
                : (stripe < 0.5f ? new Vector3(0.22f, 0.42f, 0.28f) : new Vector3(0.84f, 0.78f, 0.66f));
            float cloth = PeriodicFbm(u, lv, 32, 16, 61);
            aCol *= 0.88f + 0.18f * cloth - SmoothStep(0.82f, 1.0f, lv) * 0.20f;
            return (aCol, 0.58f + wave);
        }

        var (wallCol, wallH) = town ? SampleBrickWall(u, lv * 0.5f) : SampleTimberPlasterWall(u, lv * 0.5f);
        if (bx < 0.16f || bx > 0.84f || lv < 0.05f) return (wallCol, wallH);

        float dx = (bx - 0.16f) / 0.68f;
        float dy = (lv - 0.05f) / 0.95f;
        // Stone/wood jamb & header frame
        if (dx < 0.10f || dx > 0.90f || dy < 0.10f)
        {
            Vector3 frame = town ? new Vector3(0.66f, 0.62f, 0.55f) : new Vector3(0.26f, 0.17f, 0.11f);
            return (frame, 0.78f);
        }

        // Recessed heavy planked wood door with iron strap hinges & brass handle
        float plank = (dx * 5f) % 1f;
        float plankGap = SmoothBevel(plank, 0.09f);
        float grain = PeriodicFbm(u, lv, 48, 8, 53);
        Vector3 doorCol = town
            ? Vector3.Lerp(new Vector3(0.18f, 0.26f, 0.22f), new Vector3(0.26f, 0.36f, 0.30f), grain)
            : Vector3.Lerp(new Vector3(0.28f, 0.18f, 0.11f), new Vector3(0.40f, 0.27f, 0.17f), grain);

        // Iron strap hinges
        if ((MathF.Abs(dy - 0.26f) < 0.03f || MathF.Abs(dy - 0.74f) < 0.03f) && dx < 0.45f)
            return (new Vector3(0.16f, 0.17f, 0.19f), 0.52f);
        // Brass door handle
        if (Vector2.Distance(new Vector2(dx, dy), new Vector2(0.80f, 0.54f)) < 0.045f)
            return (new Vector3(0.76f, 0.60f, 0.24f), 0.62f);

        return (doorCol * (0.78f + 0.22f * plankGap), 0.24f + 0.22f * plankGap);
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
        int cols = town ? 8 : 6;
        int rows = 4;
        int row = Math.Clamp((int)(lv * rows), 0, rows - 1);
        float fu = u * cols + (row & 1) * 0.5f;
        int colIdx = ((int)MathF.Floor(fu)) % cols;
        if (colIdx < 0) colIdx += cols;
        float sx = fu - MathF.Floor(fu);
        float sy = lv * rows - row;

        // 45-degree chamfered stone blocks!
        float blockMask = SmoothBevel(sx, 0.09f) * SmoothBevel(sy, 0.14f);
        float jitter = Hash2(colIdx, row, 131);
        float rock = PeriodicFbm(u, lv, 16, 8, 139);

        Vector3 mortar = new Vector3(0.32f, 0.31f, 0.29f);
        Vector3 stoneA = town ? new Vector3(0.56f, 0.54f, 0.49f) : new Vector3(0.42f, 0.41f, 0.38f);
        Vector3 stoneB = town ? new Vector3(0.66f, 0.63f, 0.57f) : new Vector3(0.54f, 0.50f, 0.44f);
        Vector3 stone = Vector3.Lerp(stoneA, stoneB, jitter) * (0.86f + 0.26f * rock);

        // Damp moss/dirt gradient at very bottom of foundation skirt where it meets planet ground
        float groundGrime = SmoothStep(0.65f, 1.0f, lv);
        stone = Vector3.Lerp(stone, new Vector3(0.24f, 0.25f, 0.19f), groundGrime * 0.45f);

        Vector3 col = Vector3.Lerp(mortar, stone, blockMask);
        float elev = 0.18f + 0.72f * blockMask + (rock - 0.5f) * 0.12f;
        return (col, elev);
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
                else if (y < 512) // Cobblestone Town Street
                {
                    float lv = (y - 256 + 0.5f) / 256f;
                    int cols = 16, rows = 12;
                    int row = Math.Clamp((int)(lv * rows), 0, rows - 1);
                    float fu = u * cols + (row & 1) * 0.5f;
                    int colIdx = ((int)MathF.Floor(fu)) % cols;
                    if (colIdx < 0) colIdx += cols;
                    float cx = fu - MathF.Floor(fu);
                    float cy = lv * rows - row;
                    // Rounded pillowed cobblestone height profile!
                    float dome = MathF.Sin(Math.Clamp(cx, 0f, 1f) * MathF.PI) * MathF.Sin(Math.Clamp(cy, 0f, 1f) * MathF.PI);
                    float stoneMask = SmoothStep(0.08f, 0.30f, dome);
                    float jitter = Hash2(colIdx, row, 241);
                    float grit = PeriodicFbm(u, lv, 32, 24, 251);
                    Vector3 grout = new Vector3(0.24f, 0.22f, 0.19f);
                    Vector3 cobble = Vector3.Lerp(new Vector3(0.36f, 0.35f, 0.34f), new Vector3(0.52f, 0.48f, 0.44f), jitter) * (0.88f + 0.22f * grit);
                    col = Vector3.Lerp(grout, cobble, stoneMask);
                    elev = 0.18f + 0.72f * MathF.Pow(MathF.Max(0f, dome), 0.65f) + (grit - 0.5f) * 0.06f;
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
                else if (y < 896) // 45° Beveled Granite Curb & Gutter
                {
                    float lv = (y - 768 + 0.5f) / 128f;
                    float joint = SmoothBevel((u * 8f) % 1f, 0.04f);
                    float granite = PeriodicFbm(u, lv, 24, 8, 281);
                    float curbProfile = lv < 0.35f
                        ? 0.25f // drainage gutter channel
                        : lv < 0.52f
                            ? 0.25f + 0.65f * ((lv - 0.35f) / 0.17f) // crisp 45° curb face!
                            : 0.90f * SmoothBevel((lv - 0.52f) / 0.48f, 0.10f);
                    col = new Vector3(0.56f, 0.55f, 0.53f) * (0.88f + 0.20f * granite) * (lv < 0.35f ? 0.78f : 1.0f);
                    elev = curbProfile * (0.85f + 0.15f * joint);
                }
                else // Flagstone / Concrete Sidewalk
                {
                    float lv = (y - 896 + 0.5f) / 128f;
                    float sx = (u * 8f) % 1f;
                    float sy = (lv * 2f) % 1f;
                    float slab = SmoothBevel(sx, 0.045f) * SmoothBevel(sy, 0.08f);
                    float grain = PeriodicFbm(u, lv, 24, 8, 293);
                    float jitter = Hash2((int)(u * 8f), (int)(lv * 2f), 307);
                    Vector3 seam = new Vector3(0.28f, 0.27f, 0.25f);
                    Vector3 paver = Vector3.Lerp(new Vector3(0.56f, 0.54f, 0.50f), new Vector3(0.64f, 0.61f, 0.56f), jitter) * (0.90f + 0.18f * grain);
                    col = Vector3.Lerp(seam, paver, slab);
                    elev = 0.25f + 0.62f * slab + (grain - 0.5f) * 0.06f;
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
