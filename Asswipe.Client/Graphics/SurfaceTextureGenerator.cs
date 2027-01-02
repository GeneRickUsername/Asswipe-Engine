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
        SurfaceMaterial.Plaster => Build(size, Plaster),
        SurfaceMaterial.Stone => Build(size, Stone),
        SurfaceMaterial.Mud => Build(size, Mud),
        SurfaceMaterial.Cloth => Build(size, Cloth),
        SurfaceMaterial.Mail => Build(size, Mail),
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
        // Natural skin sebum variation: smoother pore crests vs slightly rougher micro-valleys
        float rough = Math.Clamp(0.32f + Value(u, v, 32, 4) * 0.38f + (0.5f - pores) * 0.5f, 0.18f, 0.85f);
        return new Vector4(Smooth(0.45f, 0.75f, blotch), freckles, pores, rough);
    }

    private static Vector4 Metal(float u, float v)
    {
        float brushed = Fbm(u * 0.05f, v, 64, 3, 5);                       // streaks along U
        float patina = Smooth(0.55f, 0.8f, Fbm(u, v, 4, 4, 6));            // oxidised spots (colour C)
        float trim = Smooth(0.6f, 0.65f, Fbm(u, v, 2, 2, 7));              // two-tone panels (colour B)
        // Wide micro-roughness range: sleek brushed streaks (~0.18) vs dull matte oxidized patina (~0.84)
        float rough = Math.Clamp(0.18f + brushed * 0.36f + patina * 0.42f, 0.08f, 0.94f);
        return new Vector4(trim, patina, 0.5f + (brushed - 0.5f) * 0.25f, rough);
    }

    private static Vector4 Leather(float u, float v)
    {
        float creases = 1f - MathF.Abs(Fbm(u, v, 6, 4, 8) * 2f - 1f);      // ridged wrinkles (colour B)
        float worn = Smooth(0.55f, 0.8f, Fbm(u, v, 3, 3, 9));              // worn patches (colour C)
        float pebble = Cellular(u, v, 40, 10);                             // pebbled grain
        // Burnished smooth worn leather folds (~0.24) vs rougher pebbled pores & matte creases (~0.86)
        float rough = Math.Clamp(0.30f + pebble * 0.42f + Smooth(0.70f, 0.95f, creases) * 0.24f - worn * 0.16f, 0.16f, 0.94f);
        return new Vector4(Smooth(0.75f, 0.95f, creases), worn, 0.42f + pebble * 0.16f, rough);
    }

    private static Vector4 Wood(float u, float v)
    {
        // Alternating staggered rustic planks with per-plank grain phase, gnarly knot swirls, and drying checks/splits!
        const int plankRows = 6;
        int row = Wrap((int)MathF.Floor(v * plankRows), plankRows);
        float pv = v * plankRows - MathF.Floor(v * plankRows);
        float stagger = Hash(row, 19, 101) * 0.85f;
        float puRaw = u * 2f + stagger;
        int col = Wrap((int)MathF.Floor(puRaw), 2);
        float pu = puRaw - MathF.Floor(puRaw);

        float plankSeedA = Hash(col, row, 107);
        float plankSeedB = Hash(col, row, 113);
        float plankEdge = Smooth(0f, 0.06f, pv) * Smooth(0f, 0.06f, 1f - pv) * Smooth(0f, 0.03f, pu) * Smooth(0f, 0.03f, 1f - pu);

        // Localized gnarly wood knot (elliptical swirl pushing growth rings outward around it!)
        float kx = 0.25f + plankSeedA * 0.55f;
        float ky = 0.25f + plankSeedB * 0.50f;
        float dkx = (pu - kx) * 2.2f;
        float dky = (pv - ky) * 4.5f;
        float kDist = MathF.Sqrt(dkx * dkx + dky * dky);
        float knotSwirl = MathF.Exp(-kDist * kDist * 2.2f) * 2.8f;
        float knotDark = Smooth(0.42f, 0.08f, kDist) * (plankSeedA > 0.35f ? 1f : 0f);

        // Gnarled grain rings with per-plank phase offset so adjacent planks never look identical!
        float gnarl = Fbm(u + plankSeedA * 3.7f, v + plankSeedB * 2.3f, 4, 4, 13) * 4.2f + knotSwirl;
        float rings = 0.5f + 0.5f * MathF.Sin(((pv + plankSeedB) * 6.5f + gnarl) * MathF.Tau);
        float ringMask = Smooth(0.48f, 0.92f, rings) * (0.55f + 0.45f * plankSeedA);

        // Occasional longitudinal drying check/crack + subtle weathered plank darkening
        float checkCrack = Smooth(0.92f, 0.985f, Fbm(u * 0.35f + plankSeedB, v * 4f, 12, 2, 17));
        float knotAndCrack = Math.Clamp(MathF.Max(knotDark, checkCrack * 0.85f) + (1f - plankEdge) * 0.75f, 0f, 1f);
        float fibre = 0.46f + (Fbm(u * 0.12f + plankSeedA, v, 48, 3, 15) - 0.5f) * 0.32f - (1f - plankEdge) * 0.22f + (plankSeedA - 0.5f) * 0.12f;
        float rough = 0.48f + (rings - 0.5f) * 0.28f + (1f - plankEdge) * 0.30f;
        return new Vector4(ringMask, knotAndCrack, Math.Clamp(fibre, 0.05f, 0.98f), Math.Clamp(rough, 0.08f, 0.98f));
    }

    private static Vector4 Plaster(float u, float v)
    {
        // Hand-troweled adobe / lime stucco (Kalkputz): sweeping trowel arcs, sand grit, and tiny chopped straw flecks!
        float warpX = (Fbm(u, v, 3, 3, 51) - 0.5f) * 0.28f;
        float warpY = (Fbm(u, v, 3, 3, 53) - 0.5f) * 0.28f;
        // Curved trowel fan sweeps (completely organic, zero linear wood streaks!)
        float sweep = Fbm(u + warpX, v + warpY, 5, 4, 57);
        float trowelRidge = 1f - MathF.Abs(sweep * 2f - 1f);
        float mottling = Smooth(0.32f, 0.78f, Fbm(u, v, 4, 4, 61));
        float mineralGrit = Value(u, v, 64, 63) * 0.65f + Value(u, v, 128, 67) * 0.35f;
        // Sparse dark earthy clay pockets & fine chopped straw binder specks
        float daubPatch = Smooth(0.68f, 0.88f, Fbm(u, v, 6, 3, 71));
        float grain = 0.48f + (trowelRidge - 0.5f) * 0.22f + (mineralGrit - 0.5f) * 0.18f;
        float rough = 0.74f + (mineralGrit - 0.5f) * 0.22f + daubPatch * 0.16f;
        return new Vector4(mottling, daubPatch, Math.Clamp(grain, 0.1f, 0.95f), Math.Clamp(rough, 0.4f, 0.99f));
    }

    private static Vector4 Stone(float u, float v)
    {
        // Quarry-cut granite / sandstone / terracotta mineral grain with sedimentary veins & pitted speckles
        float warp = Fbm(u, v, 4, 3, 73) * 0.35f;
        float vein = Smooth(0.55f, 0.85f, 1f - MathF.Abs(Fbm(u + warp, v - warp * 0.6f, 6, 4, 79) * 2f - 1f));
        float mossPits = Smooth(0.66f, 0.88f, Fbm(u, v, 8, 4, 83));
        float crystal = Cellular(u, v, 36, 89) * 0.55f + Value(u, v, 96, 97) * 0.45f;
        float grain = 0.44f + crystal * 0.22f + (vein - 0.5f) * 0.12f;
        float rough = 0.55f + (1f - crystal) * 0.30f + mossPits * 0.15f;
        return new Vector4(vein, mossPits, Math.Clamp(grain, 0.1f, 0.95f), Math.Clamp(rough, 0.2f, 0.98f));
    }

    private static Vector4 Mud(float u, float v)
    {
        // Heavily trodden muddy village alleyway: churned clay clods + glossy water-logged puddle pockets in A!
        float clods = Fbm(u, v, 8, 5, 103);
        float tracks = Fbm(u * 0.4f, v * 2.2f, 6, 3, 109);
        float wetness = Smooth(0.46f, 0.72f, tracks * 0.65f + (1f - clods) * 0.35f);
        float pebbles = Smooth(0.74f, 0.90f, Cellular(u, v, 28, 113));
        float grain = 0.42f + clods * 0.26f + pebbles * 0.14f;
        // Low A = glossy wet puddle mud; High A = matte rough dried mud clods
        float rough = 0.92f - wetness * 0.76f;
        return new Vector4(Smooth(0.35f, 0.75f, clods), pebbles, Math.Clamp(grain, 0.1f, 0.95f), Math.Clamp(rough, 0.08f, 0.98f));
    }

    private static Vector4 Cloth(float u, float v)
    {
        // Fine woven cotton/denim/linen twill: subtle warp/weft thread relief with organic yarn slub and
        // gentle contrast so close-ups show tactile weave without mid-distance moire striations on curved limbs.
        const int threads = 96;
        float x = u * threads, y = v * threads;
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        bool warp = Wrap(ix + iy, 3) == 0;
        float across = warp ? x - ix : y - iy;
        float round = MathF.Sin(across * MathF.PI);
        float fineYarn = Value(u, v, 64, 127) - 0.5f;
        float slub = (Value(u, v, 24, 131) - 0.5f) * 0.6f + (Fbm(u, v, 6, 3, 133) - 0.5f) * 0.4f;
        float worn = Smooth(0.58f, 0.86f, Fbm(u, v, 3, 3, 137));
        float weftMix = Math.Clamp((warp ? 0.18f : 0.34f) + slub * 0.18f + fineYarn * 0.08f, 0f, 1f);
        float height = Math.Clamp(0.46f + (round - 0.5f) * 0.14f + slub * 0.10f + fineYarn * 0.05f, 0.15f, 0.85f);
        float rough = Math.Clamp(0.58f + (1f - round) * 0.18f + worn * 0.12f, 0.35f, 0.92f);
        return new Vector4(weftMix, worn * 0.18f, height, rough);
    }

    private static Vector4 Mail(float u, float v)
    {
        // Authentic European 4-in-1 interlocking maille: alternating rows shift by half a pitch and tilt in opposite
        // 3D directions so each ring physically rides OVER one neighboring row and dives UNDER the other.
        // Channels: R = hole mask (0 = solid wire, 1 = open gap), G = rust/patina, B = 3D interlocking height (0 = hole),
        // A = micro-roughness (polished crests, darker oxidized undersides).
        const int rings = 16;
        const float rMajor = 0.44f;
        const float rWire = 0.168f;

        float gu = u * rings;
        float gv = v * rings;
        int baseRow = (int)MathF.Floor(gv);

        float bestZ = 0f;
        float bestTube = 0f;
        float bestWire = 0f;

        for (int dr = -1; dr <= 1; dr++)
        {
            int rowIdx = baseRow + dr;
            float rowOffset = Wrap(rowIdx, 2) == 0 ? 0f : 0.5f;
            float tiltSign = Wrap(rowIdx, 2) == 0 ? 1f : -1f;
            float dy = gv - (rowIdx + 0.5f);

            float shiftedU = gu + rowOffset;
            int baseCol = (int)MathF.Floor(shiftedU);

            for (int dc = -1; dc <= 1; dc++)
            {
                int colIdx = baseCol + dc;
                float dx = shiftedU - (colIdx + 0.5f);

                // Slightly foreshortened tilted ellipse so rows interlock tightly in 4-in-1 pattern
                float dRadial = MathF.Sqrt(dx * dx + (dy * 1.28f) * (dy * 1.28f));
                float tubeDist = MathF.Abs(dRadial - rMajor) / rWire;
                if (tubeDist >= 1.18f) continue;

                // Smooth ~1.5-texel anti-aliased wire coverage for clean mipmaps & Bayer cutout rims
                float wireCov = 1f - Smooth(0.76f, 1.12f, tubeDist);
                float clamped = MathF.Min(tubeDist, 1f);
                float tubeProfile = MathF.Sqrt(MathF.Max(0f, 1f - clamped * clamped));

                // 3D tilted plane: alternating rows lean forward/back so rings physically weave over & under each other
                float zTilt = 0.50f + tiltSign * (dy * 0.44f + dx * 0.10f);
                float z = Math.Clamp(zTilt * 0.64f + tubeProfile * 0.36f, 0.14f, 1.0f);

                if (z * wireCov > bestZ * bestWire || (wireCov > 0.01f && bestWire < 0.01f))
                {
                    bestZ = z;
                    bestTube = tubeProfile;
                    bestWire = MathF.Max(bestWire, wireCov);
                }
            }
        }

        float height = bestZ * bestWire; // 0.0 in open holes, 0.18..1.0 across interlocking 3D steel rings
        float rust = Smooth(0.60f, 0.90f, Fbm(u, v, 4, 4, 139)) * 0.22f * bestWire;
        float rough = Math.Clamp(0.62f - bestTube * 0.26f - bestZ * 0.10f, 0.22f, 0.85f);
        return new Vector4(1f - bestWire, rust, height, rough);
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
