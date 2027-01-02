using System.Numerics;
using Asswipe.Shared.Nature;
using Asswipe.Shared.Prototypes.Nature;

namespace Asswipe.Client.Graphics.Foliage.Plants;

/// <summary>Paints the leaves, petals and bark of a plant. The outline of a plain piece is in the alpha of its texture.</summary>
public static class PlantPainter
{
    private const int LeafWide = 128, LeafLong = 256, BarkSize = 512;

    /// <summary>A spot on a leaf: how far along it is and how far from its middle line (-1 to 1 from edge to edge).</summary>
    private readonly record struct Spot(float Along, float Across);

    /// <summary>Paints the leaf or petal of a shape, from the colour of its foot to that of its tip.</summary>
    public static CpuRgbaImage Leaf(string shape, Vector3 foot, Vector3 tip, bool isPetal = false)
    {
        var data = new byte[LeafWide * LeafLong * 4];
        bool petal = isPetal || shape == "Petal";
        bool painted = PlantPiece.IsPainted(shape);
        Parallel.For(0, LeafLong, row =>
        {
            // Keep a 2-texel transparent margin at top/bottom for painted shapes so SamplerAddressMode.Repeat never bleeds
            // an opaque stalk/base dot onto the leaf or petal tip under bilinear/mip filtering.
            bool edgeMargin = painted && (row < 2 || row >= LeafLong - 2);
            for (int column = 0; column < LeafWide; column++)
            {
                float x = (column + 0.5f) / LeafWide - 0.5f, y = (row + 0.5f) / LeafLong;
                bool on = On(shape, x, y, out var spot) && !edgeMargin;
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
        return new CpuRgbaImage(data, LeafWide, LeafLong, painted, true);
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

    /// <summary>
    /// Paints high-resolution (512x512) seamless tileable procedural bark following a multi-stage Substance Designer /
    /// SpeedTree PBR graph: domain-warped Voronoi plates + deep crevices, horizontal plate breaks, fibrous wood grain,
    /// weathered multi-tone wood color ramp, subtle height-blended moss/lichen, Scharr tangent-space normals, and POM height in alpha.
    /// </summary>
    public static (CpuRgbaImage Color, CpuRgbaImage Normal) Bark(PlantBark bark, Vector3 color)
    {
        var high = new float[BarkSize * BarkSize];
        var crevice = new float[BarkSize * BarkSize];
        var mossMask = new float[BarkSize * BarkSize];
        var lichenMask = new float[BarkSize * BarkSize];

        Parallel.For(0, BarkSize, y =>
        {
            float v = y / (float)BarkSize;
            for (int x = 0; x < BarkSize; x++)
            {
                float u = x / (float)BarkSize;
                int idx = y * BarkSize + x;

                // Domain-warp field (seamless periodic!) so ridges twist organically instead of forming ruler-straight stripes
                float w1 = FbmTiled(u, v, 3, 2, 11) - 0.5f;
                float w2 = FbmTiled(u, v, 6, 4, 23) - 0.5f;
                float micro = FbmTiled(u, v, 32, 12, 37);
                float fineGrain = Tiled(u, v, 64, 16, 41);

                float h, crev, moss = 0f, lichen = 0f;
                switch (bark)
                {
                    case PlantBark.Furrows:
                    {
                        // Real-world mature oak / hardwood bark (matching Quercus robur & Ceiba reference photos):
                        // tight interlocking vertical-rectangular bark plates with deep dark fissures, horizontal plate breaks & weathered ridges!
                        float wu = Wrap01(u + 0.068f * w1 + 0.026f * w2);
                        float wv = Wrap01(v + 0.036f * w2);
                        VoronoiTiled(wu, wv, 14, 5, 101, out float f1, out float f2, out float cellHash);
                        VoronoiTiled(Wrap01(wu + 0.018f * (fineGrain - 0.5f)), wv, 26, 10, 211, out _, out float sf2, out _);

                        // Primary deep fissures from Voronoi cell edges (f2 - f1), remapped for crisp oak furrow walls & chunky plates
                        float edge = Math.Clamp((f2 - f1) * 3.3f, 0f, 1f);
                        float primaryRidge = MathF.Pow(Smooth(0.05f, 0.70f, edge), 0.76f);

                        // Secondary interlocking sub-fissures & short horizontal cross-breaks (characteristic rectangular oak scales!)
                        float subFissure = Smooth(0.04f, 0.34f, sf2 * 1.45f);
                        float crossBreak = 1f - 0.48f * Ridge(v * 11f + 0.55f * w1 + cellHash * 2.4f, 0.14f) * primaryRidge;

                        // Per-plate slight height stepping + vertical fibrous micro-striations on ridge plateaus
                        float plateStep = 0.82f + 0.26f * cellHash;
                        float fiber = 0.85f + 0.22f * micro + 0.12f * (fineGrain - 0.5f);
                        h = Math.Clamp(primaryRidge * subFissure * crossBreak * plateStep * fiber, 0f, 1f);
                        crev = Math.Clamp(1f - primaryRidge * subFissure, 0f, 1f);

                        // Patchy organic moss nested inside deep sheltered crevices + pale chalky lichen on weathered ridges
                        float colony = FbmTiled(u, v, 4, 3, 73);
                        float mossPatch = Smooth(0.56f, 0.78f, colony + 0.18f * (micro - 0.5f));
                        moss = mossPatch * Smooth(0.28f, 0.82f, crev) * 0.75f;
                        float lichenPatch = Smooth(0.64f, 0.84f, FbmTiled(u, v, 5, 5, 89) + 0.15f * (fineGrain - 0.5f));
                        lichen = lichenPatch * Smooth(0.52f, 0.86f, h) * 0.52f;
                        break;
                    }
                    case PlantBark.Rings:
                    {
                        // Real-world Cocos nucifera coconut palm trunk: closely spaced subtle horizontal annular leaf-scar rings
                        // (~16 irregular scars per tile) + weathered pale ash-grey ridges + fine fibrous vertical grain!
                        float warpV = v + 0.018f * MathF.Sin(u * MathF.Tau * 2f + w1 * 3.5f) + 0.016f * w2;
                        float ringPos = warpV * 16f;
                        float ringIdx = MathF.Floor(ringPos);
                        float ringF = ringPos - ringIdx;
                        float ringVar = Hash((int)ringIdx & 63, 7, 303);

                        // Subtle stepped annular leaf-scar lip (realistic gentle relief, not deep cartoon grooves!)
                        float lip = Smooth(0.0f, 0.24f, ringF) * (1f - 0.36f * Smooth(0.28f, 0.96f, ringF));
                        float shallowCrease = 1f - 0.42f * Ridge(ringPos + 0.14f * (micro - 0.5f), 0.12f);
                        // Fine vertical weathered fibers + tiny horizontal weathering cracks
                        float fibers = 0.82f + 0.22f * FbmTiled(u, v, 48, 8, 317) + 0.10f * (fineGrain - 0.5f);
                        VoronoiTiled(u, Wrap01(warpV), 12, 16, 331, out float pf1, out float pf2, out _);
                        float scarBump = 0.88f + 0.18f * Smooth(0.05f, 0.45f, pf2 - pf1);

                        h = Math.Clamp((0.38f + 0.62f * lip) * shallowCrease * fibers * scarBump * (0.90f + 0.16f * ringVar), 0f, 1f);
                        crev = Math.Clamp((1f - shallowCrease * (0.50f + 0.50f * lip)) * 0.82f, 0f, 1f);
                        moss = Smooth(0.68f, 0.88f, FbmTiled(u, v, 4, 4, 349)) * crev * 0.30f;
                        lichen = Smooth(0.65f, 0.85f, FbmTiled(u, v, 6, 6, 353)) * Smooth(0.45f, 0.80f, h) * 0.32f;
                        break;
                    }
                    case PlantBark.Spines:
                    {
                        // One rib of a cactus for each time around, with its edge at the seam: waxy skin with a woolly tuft of spines every so often.
                        float off = MathF.Abs(u - MathF.Round(u)), along = v * 3f - MathF.Floor(v * 3f) - 0.5f;
                        float turn = MathF.Atan2(along * 0.33f, u - MathF.Round(u)), far = MathF.Sqrt(off * off + along * along * 0.11f);
                        float tuft = Smooth(0.055f, 0.03f, far), needle = Smooth(0.72f, 0.95f, MathF.Cos(turn * 9f)) * Smooth(0.24f, 0.17f, far);
                        lichen = Math.Clamp(MathF.Max(tuft, needle), 0f, 1f);
                        h = Math.Clamp(0.62f - 0.25f * off + 0.10f * (micro - 0.5f) + 0.3f * lichen, 0f, 1f);
                        crev = Math.Clamp(off * 0.9f, 0f, 1f);
                        break;
                    }
                    default:
                    {
                        // Smooth / birch / beech / vine bark: silky horizontal lenticel dashes, fine papery peel & subtle knots
                        float peel = FbmTiled(u, v, 6, 12, 401);
                        float lenticelLine = Ridge(v * 22f + 0.55f * (Tiled(u, v, 4, 8, 419) - 0.5f), 0.16f);
                        float lenticelDash = Smooth(0.42f, 0.76f, Tiled(u, v, 14, 22, 431));
                        float lenticel = lenticelLine * lenticelDash;
                        float stretch = 0.88f + 0.12f * FbmTiled(u, v, 24, 6, 443) + 0.06f * (fineGrain - 0.5f);
                        h = Math.Clamp(0.62f + 0.24f * peel * stretch - 0.34f * lenticel, 0.05f, 1f);
                        crev = Math.Clamp(lenticel * 0.85f + (1f - peel) * 0.25f, 0f, 1f);
                        lichen = Smooth(0.70f, 0.88f, FbmTiled(u, v, 5, 4, 457)) * 0.35f;
                        break;
                    }
                }

                high[idx] = h;
                crevice[idx] = crev;
                mossMask[idx] = moss;
                lichenMask[idx] = lichen;
            }
        });

        var (paint, normal) = (new byte[high.Length * 4], new byte[high.Length * 4]);
        float steep = bark switch { PlantBark.Furrows => 3.8f, PlantBark.Rings => 2.1f, _ => 1.25f };

        // Derive realistic weathered multi-tone wood palette directly from the user's chosen base stem color
        float lum = color.X * 0.299f + color.Y * 0.587f + color.Z * 0.114f;
        var deepUmber = color * new Vector3(0.26f, 0.23f, 0.21f);
        var warmFlank = Vector3.Lerp(color * new Vector3(0.96f, 0.92f, 0.87f), new Vector3(lum * 0.95f, lum * 0.92f, lum * 0.88f), 0.22f);
        var weatheredGrey = Vector3.Lerp(color, new Vector3(lum * 1.22f + 0.08f, lum * 1.19f + 0.075f, lum * 1.14f + 0.065f), 0.54f);
        var mossCol = new Vector3(0.11f, 0.19f, 0.065f);
        var lichenCol = new Vector3(0.42f, 0.46f, 0.37f);
        if (bark == PlantBark.Spines) (deepUmber, warmFlank, weatheredGrey, lichenCol) = (color * 0.45f, color, color * 1.25f, new Vector3(0.86f, 0.80f, 0.62f));

        Parallel.For(0, BarkSize, y =>
        {
            int ym = (y - 1 + BarkSize) % BarkSize;
            int yp = (y + 1) % BarkSize;
            for (int x = 0; x < BarkSize; x++)
            {
                int xm = (x - 1 + BarkSize) % BarkSize;
                int xp = (x + 1) % BarkSize;
                int i = y * BarkSize + x;

                // Scharr 3x3 gradient filter -> cleaner, less aliased tangent-space normals than 2-tap central difference
                float gx = (3f * high[ym * BarkSize + xm] + 10f * high[y * BarkSize + xm] + 3f * high[yp * BarkSize + xm]
                          - 3f * high[ym * BarkSize + xp] - 10f * high[y * BarkSize + xp] - 3f * high[yp * BarkSize + xp]) / 16f;
                float gy = (3f * high[ym * BarkSize + xm] + 10f * high[ym * BarkSize + x] + 3f * high[ym * BarkSize + xp]
                          - 3f * high[yp * BarkSize + xm] - 10f * high[yp * BarkSize + x] - 3f * high[yp * BarkSize + xp]) / 16f;
                var n = Vector3.Normalize(new Vector3(gx * steep, gy * steep, 1f));

                // Local micro-AO from neighborhood height cavity + macro furrow crevice darkening
                float avgH = (high[ym * BarkSize + x] + high[yp * BarkSize + x] + high[y * BarkSize + xm] + high[y * BarkSize + xp]) * 0.25f;
                float cavityAo = Math.Clamp(0.72f + 0.55f * (high[i] - avgH + 0.5f), 0.52f, 1.08f);
                float hVal = high[i];

                // 3-stop weathered bark gradient: deep dark fissures -> warm wood flanks -> sun-bleached weathered ridge crests
                Vector3 c = hVal < 0.45f
                    ? Vector3.Lerp(deepUmber, warmFlank, hVal / 0.45f)
                    : Vector3.Lerp(warmFlank, weatheredGrey, (hVal - 0.45f) / 0.55f);
                c *= Math.Clamp((1f - 0.42f * crevice[i]) * cavityAo, 0.22f, 1.15f);

                // Subtle height-blended crevice moss and weathered ridge lichen
                if (mossMask[i] > 0.001f) c = Vector3.Lerp(c, mossCol * (0.75f + 0.45f * hVal), mossMask[i]);
                if (lichenMask[i] > 0.001f) c = Vector3.Lerp(c, lichenCol * (0.85f + 0.25f * hVal), lichenMask[i]);

                // Pack true physical micro-roughness into opaque bark's unused albedo.A channel!
                // Deep fissures & moss/lichen stay velvety matte (~0.94); exposed sun-burnished ridges catch crisp specular sheen (~0.58-0.70).
                float barkRough = bark switch
                {
                    PlantBark.Smooth => 0.50f + 0.36f * crevice[i] + 0.12f * (1f - hVal),
                    PlantBark.Rings  => 0.64f + 0.28f * crevice[i] + 0.08f * (1f - hVal),
                    _                => 0.60f + 0.32f * crevice[i] + 0.08f * (1f - hVal)
                };
                barkRough = Math.Clamp(barkRough + mossMask[i] * 0.24f + lichenMask[i] * 0.22f, 0.38f, 0.98f);

                Put(paint, i * 4, c, barkRough);
                Put(normal, i * 4, n * 0.5f + new Vector3(0.5f), Math.Clamp(hVal, 0f, 1f));
            }
        });
        return (new CpuRgbaImage(paint, BarkSize, BarkSize, false, false), new CpuRgbaImage(normal, BarkSize, BarkSize, false, true));
    }

    private static float Wrap01(float v) => v - MathF.Floor(v);

    private static float Smooth(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float FbmTiled(float u, float v, int across, int along, int seed) =>
        0.55f * Tiled(u, v, across, along, seed)
        + 0.30f * Tiled(u, v, across * 2, along * 2, seed + 17)
        + 0.15f * Tiled(u, v, across * 4, along * 4, seed + 37);

    /// <summary>Seamless tileable 2D Voronoi returning closest (F1), second-closest (F2) distances, and stable cell hash.</summary>
    private static void VoronoiTiled(float u, float v, int cellsX, int cellsY, int seed, out float f1, out float f2, out float cellHash)
    {
        float gx = u * cellsX, gy = v * cellsY;
        int ix = (int)MathF.Floor(gx), iy = (int)MathF.Floor(gy);
        f1 = 10f; f2 = 10f; cellHash = 0.5f;
        for (int dy = -1; dy <= 1; dy++)
        {
            int ny = iy + dy;
            int wy = ((ny % cellsY) + cellsY) % cellsY;
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = ix + dx;
                int wx = ((nx % cellsX) + cellsX) % cellsX;
                float px = nx + 0.15f + 0.70f * Hash(wx, wy, seed);
                float py = ny + 0.15f + 0.70f * Hash(wx, wy, seed + 53);
                float ddx = px - gx, ddy = py - gy;
                float d = MathF.Sqrt(ddx * ddx + ddy * ddy);
                if (d < f1)
                {
                    f2 = f1;
                    f1 = d;
                    cellHash = Hash(wx, wy, seed + 97);
                }
                else if (d < f2)
                {
                    f2 = d;
                }
            }
        }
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
