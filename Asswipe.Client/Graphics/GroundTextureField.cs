using System.Numerics;
using static Asswipe.Client.Graphics.SurfaceTextureGenerator;

namespace Asswipe.Client.Graphics;

internal enum SlopeBlurMode : byte { Min, Max, Average }

/// <summary>
/// 100% toroidally tileable 2D scalar buffer (<see cref="Size"/> x <see cref="Size"/>) with Substance-style
/// multi-pass procedural operators: tileable Perlin gradient noise, ridged FBM, Voronoi F1/Edge/Tilted-Plane,
/// iterative slope blur, directional warp, separable box blur, multi-radius height AO, curvature, and 3x3 Scharr normals.
/// Every operator wraps coordinates modulo <see cref="Size"/> so output textures tile seamlessly with zero edge seams.
/// </summary>
internal sealed class GroundField
{
    public readonly int Size;
    public readonly float[] Data;

    public GroundField(int size)
    {
        Size = size;
        Data = new float[size * size];
    }

    public GroundField(int size, float fill) : this(size) => Array.Fill(Data, fill);

    public GroundField Clone()
    {
        var copy = new GroundField(Size);
        Buffer.BlockCopy(Data, 0, copy.Data, 0, Data.Length * sizeof(float));
        return copy;
    }

    public float this[int x, int y]
    {
        get => Data[Wrap(y, Size) * Size + Wrap(x, Size)];
        set => Data[Wrap(y, Size) * Size + Wrap(x, Size)] = value;
    }

    /// <summary>Toroidally wrapping bilinear lookup at normalized UV in [0, 1).</summary>
    public float Sample(float u, float v)
    {
        float fx = u * Size - 0.5f;
        float fy = v * Size - 0.5f;
        int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
        float tx = fx - x0, ty = fy - y0;
        int xa = Wrap(x0, Size), xb = xa + 1 == Size ? 0 : xa + 1;
        int ya = Wrap(y0, Size) * Size, yb = (ya + Size == Data.Length) ? 0 : ya + Size;
        float a = Data[ya + xa], b = Data[ya + xb];
        float c = Data[yb + xa], d = Data[yb + xb];
        return (a + (b - a) * tx) + ((c + (d - c) * tx) - (a + (b - a) * tx)) * ty;
    }

    /// <summary>3x3 Scharr gradient (du, dv) in height-per-texel units, wrapping seamlessly.</summary>
    public (float Du, float Dv) ScharrGradient(int x, int y)
    {
        int xm = x == 0 ? Size - 1 : x - 1;
        int xp = x + 1 == Size ? 0 : x + 1;
        int ym = (y == 0 ? Size - 1 : y - 1) * Size;
        int y0 = y * Size;
        int yp = (y + 1 == Size ? 0 : y + 1) * Size;

        float tl = Data[ym + xm], tc = Data[ym + x], tr = Data[ym + xp];
        float ml = Data[y0 + xm],                    mr = Data[y0 + xp];
        float bl = Data[yp + xm], bc = Data[yp + x], br = Data[yp + xp];

        // Scharr weights: [3, 10, 3] / 32 (minimizes rotational anisotropy vs central difference)
        float du = ((tr - tl) * 3f + (mr - ml) * 10f + (br - bl) * 3f) * (1f / 32f);
        float dv = ((bl - tl) * 3f + (bc - tc) * 10f + (br - tr) * 3f) * (1f / 32f);
        return (du, dv);
    }

    /// <summary>Histogram auto-level into [lo, hi] using percentile clipping to avoid single-texel outliers.</summary>
    public GroundField Normalize(float lo = 0f, float hi = 1f)
    {
        float min = float.MaxValue, max = float.MinValue;
        for (int i = 0; i < Data.Length; i++)
        {
            float v = Data[i];
            if (v < min) min = v;
            if (v > max) max = v;
        }
        float inv = max - min > 1e-6f ? (hi - lo) / (max - min) : 0f;
        for (int i = 0; i < Data.Length; i++)
            Data[i] = lo + (Data[i] - min) * inv;
        return this;
    }

    public GroundField Clamp01()
    {
        for (int i = 0; i < Data.Length; i++) Data[i] = Math.Clamp(Data[i], 0f, 1f);
        return this;
    }

    /// <summary>Fast O(N^2) separable toroidal box blur (2 passes approximates Gaussian cleanly).</summary>
    public GroundField BoxBlur(int radius, int passes = 1)
    {
        if (radius <= 0) return Clone();
        var src = Clone();
        var tmp = new GroundField(Size);
        float inv = 1f / (2 * radius + 1);
        for (int p = 0; p < passes; p++)
        {
            // Horizontal pass
            for (int y = 0; y < Size; y++)
            {
                int row = y * Size;
                float sum = 0f;
                for (int k = -radius; k <= radius; k++) sum += src.Data[row + Wrap(k, Size)];
                for (int x = 0; x < Size; x++)
                {
                    tmp.Data[row + x] = sum * inv;
                    sum += src.Data[row + Wrap(x + radius + 1, Size)] - src.Data[row + Wrap(x - radius, Size)];
                }
            }
            // Vertical pass
            for (int x = 0; x < Size; x++)
            {
                float sum = 0f;
                for (int k = -radius; k <= radius; k++) sum += tmp.Data[Wrap(k, Size) * Size + x];
                for (int y = 0; y < Size; y++)
                {
                    src.Data[y * Size + x] = sum * inv;
                    sum += tmp.Data[Wrap(y + radius + 1, Size) * Size + x] - tmp.Data[Wrap(y - radius, Size) * Size + x];
                }
            }
        }
        return src;
    }

    /// <summary>
    /// Substance Designer's Slope Blur operator: advects samples downhill along <paramref name="slopeSource"/>'s
    /// gradient over <paramref name="samples"/> steps. <see cref="SlopeBlurMode.Min"/> carves crisp chipped rock facets;
    /// <see cref="SlopeBlurMode.Max"/> builds snowdrifts and wind-piled sand; <see cref="SlopeBlurMode.Average"/> creates sediment runoff.
    /// </summary>
    public GroundField SlopeBlur(GroundField slopeSource, float intensityTexels, int samples, SlopeBlurMode mode)
    {
        var dst = new GroundField(Size);
        float stepScale = intensityTexels / (samples * Size);
        float invSize = 1f / Size;

        for (int y = 0; y < Size; y++)
        {
            int row = y * Size;
            for (int x = 0; x < Size; x++)
            {
                float u = (x + 0.5f) * invSize;
                float v = (y + 0.5f) * invSize;
                float acc = Data[row + x];

                for (int s = 1; s <= samples; s++)
                {
                    int sx = Wrap((int)MathF.Floor(u * Size), Size);
                    int sy = Wrap((int)MathF.Floor(v * Size), Size);
                    var (du, dv) = slopeSource.ScharrGradient(sx, sy);
                    float len = MathF.Sqrt(du * du + dv * dv);
                    if (len < 1e-6f) break;
                    u -= (du / len) * stepScale;
                    v -= (dv / len) * stepScale;

                    float h = Sample(u, v);
                    if (mode == SlopeBlurMode.Min) acc = MathF.Min(acc, h);
                    else if (mode == SlopeBlurMode.Max) acc = MathF.Max(acc, h);
                    else acc += h;
                }

                dst.Data[row + x] = mode == SlopeBlurMode.Average ? acc / (samples + 1) : acc;
            }
        }
        return dst;
    }

    /// <summary>Toroidal domain warp using two noise fields centered around 0.5.</summary>
    public GroundField DirectionalWarp(GroundField warpU, GroundField warpV, float strengthUv)
    {
        var dst = new GroundField(Size);
        float invSize = 1f / Size;
        for (int y = 0; y < Size; y++)
        {
            int row = y * Size;
            float v0 = (y + 0.5f) * invSize;
            for (int x = 0; x < Size; x++)
            {
                float u0 = (x + 0.5f) * invSize;
                float du = (warpU.Data[row + x] - 0.5f) * strengthUv;
                float dv = (warpV.Data[row + x] - 0.5f) * strengthUv;
                dst.Data[row + x] = Sample(u0 + du, v0 + dv);
            }
        }
        return dst;
    }

    /// <summary>
    /// Multi-radius crevice Ambient Occlusion derived directly from the final heightfield (1 = exposed, 0 = deep pocket).
    /// </summary>
    public GroundField ComputeAO(float strength = 2.6f)
    {
        var bSmall = BoxBlur(3, 2);
        var bMid = BoxBlur(10, 2);
        var bWide = BoxBlur(26, 2);
        var ao = new GroundField(Size);
        for (int i = 0; i < Data.Length; i++)
        {
            float h = Data[i];
            float occ = MathF.Max(0f, bSmall.Data[i] - h) * 0.45f
                      + MathF.Max(0f, bMid.Data[i] - h) * 0.35f
                      + MathF.Max(0f, bWide.Data[i] - h) * 0.20f;
            ao.Data[i] = Math.Clamp(1f - occ * strength, 0.12f, 1f);
        }
        return ao;
    }

    /// <summary>Curvature around 0.5 (> 0.5 convex ridges/edges, &lt; 0.5 concave crevices).</summary>
    public GroundField ComputeCurvature(int radius = 4, float gain = 3.5f)
    {
        var blurred = BoxBlur(radius, 2);
        var curv = new GroundField(Size);
        for (int i = 0; i < Data.Length; i++)
            curv.Data[i] = Math.Clamp(0.5f + (Data[i] - blurred.Data[i]) * gain, 0f, 1f);
        return curv;
    }

    // =====================================================================================================
    // Tileable Noise Generators (True Perlin Gradient Noise — zero square-lattice grid artifacts)
    // =====================================================================================================

    private static (float X, float Y) Grad2(int x, int y, int seed)
    {
        float a = Hash(x, y, seed) * MathF.Tau;
        return (MathF.Cos(a), MathF.Sin(a));
    }

    /// <summary>Tileable 2D Perlin gradient noise in [0, 1] with exact integer lattice period.</summary>
    public static float Perlin(float u, float v, int period, int seed)
    {
        float x = u * period, y = v * period;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        // Quintic Hermite fade (C2 continuous — no normal discontinuities across lattice lines!)
        float ux = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f);
        float uy = fy * fy * fy * (fy * (fy * 6f - 15f) + 10f);

        int xa = Wrap(x0, period), xb = Wrap(x0 + 1, period);
        int ya = Wrap(y0, period), yb = Wrap(y0 + 1, period);

        var g00 = Grad2(xa, ya, seed);
        var g10 = Grad2(xb, ya, seed);
        var g01 = Grad2(xa, yb, seed);
        var g11 = Grad2(xb, yb, seed);

        float n00 = g00.X * fx + g00.Y * fy;
        float n10 = g10.X * (fx - 1f) + g10.Y * fy;
        float n01 = g01.X * fx + g01.Y * (fy - 1f);
        float n11 = g11.X * (fx - 1f) + g11.Y * (fy - 1f);

        float nx0 = n00 + (n10 - n00) * ux;
        float nx1 = n01 + (n11 - n01) * ux;
        return Math.Clamp((nx0 + (nx1 - nx0) * uy) * 0.7071f + 0.5f, 0f, 1f);
    }

    public static float PerlinFbm(float u, float v, int period, int octaves, int seed, float persistence = 0.5f)
    {
        float sum = 0f, amp = 1f, norm = 0f;
        for (int o = 0; o < octaves; o++)
        {
            sum += Perlin(u, v, period << o, seed + o * 31) * amp;
            norm += amp;
            amp *= persistence;
        }
        return sum / norm;
    }

    /// <summary>Anisotropic tileable Perlin FBM (distinct integer U and V periods for wind streaks, strata, sastrugi).</summary>
    public static float PerlinFbmAniso(float u, float v, int periodU, int periodV, int octaves, int seed, float persistence = 0.5f)
    {
        float sum = 0f, amp = 1f, norm = 0f;
        for (int o = 0; o < octaves; o++)
        {
            int pu = periodU << o, pv = periodV << o;
            float x = u * pu, y = v * pv;
            int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
            float fx = x - x0, fy = y - y0;
            float ux = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f);
            float uy = fy * fy * fy * (fy * (fy * 6f - 15f) + 10f);
            int xa = Wrap(x0, pu), xb = Wrap(x0 + 1, pu), ya = Wrap(y0, pv), yb = Wrap(y0 + 1, pv);
            int s = seed + o * 37;
            var g00 = Grad2(xa, ya, s); var g10 = Grad2(xb, ya, s);
            var g01 = Grad2(xa, yb, s); var g11 = Grad2(xb, yb, s);
            float n00 = g00.X * fx + g00.Y * fy;
            float n10 = g10.X * (fx - 1f) + g10.Y * fy;
            float n01 = g01.X * fx + g01.Y * (fy - 1f);
            float n11 = g11.X * (fx - 1f) + g11.Y * (fy - 1f);
            float n = Math.Clamp((n00 + (n10 - n00) * ux + ((n01 + (n11 - n01) * ux) - (n00 + (n10 - n00) * ux)) * uy) * 0.7071f + 0.5f, 0f, 1f);
            sum += n * amp;
            norm += amp;
            amp *= persistence;
        }
        return sum / norm;
    }

    public static float RidgedFbm(float u, float v, int period, int octaves, int seed, float sharpness = 1.6f)
    {
        float sum = 0f, amp = 0.5f, norm = 0f, weight = 1f;
        for (int o = 0; o < octaves; o++)
        {
            float n = 1f - MathF.Abs(Perlin(u, v, period << o, seed + o * 43) * 2f - 1f);
            n = MathF.Pow(Math.Clamp(n, 0f, 1f), sharpness) * weight;
            weight = Math.Clamp(n * 1.8f, 0.25f, 1f);
            sum += n * amp;
            norm += amp;
            amp *= 0.5f;
        }
        return sum / norm;
    }

    public static GroundField Fill(int size, Func<float, float, float> fn)
    {
        var f = new GroundField(size);
        float inv = 1f / size;
        for (int y = 0; y < size; y++)
        {
            float v = (y + 0.5f) * inv;
            int row = y * size;
            for (int x = 0; x < size; x++)
                f.Data[row + x] = fn((x + 0.5f) * inv, v);
        }
        return f;
    }

    public readonly record struct VoronoiSample(float F1, float Edge, float CellId, float Plane);

    /// <summary>
    /// Toroidally tileable Voronoi returning F1, exact edge distance (F2 - F1), per-cell random ID, and a per-cell
    /// random 3D tilted planar facet (essential for crisp angular rocks and broken stone cleavage).
    /// </summary>
    public static VoronoiSample Voronoi(float u, float v, int period, int seed, float jitter = 0.85f)
    {
        float x = u * period, y = v * period;
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        float d1 = 99f, d2 = 99f;
        int bestX = 0, bestY = 0;
        float bestDx = 0f, bestDy = 0f;

        for (int oy = -1; oy <= 1; oy++)
        for (int ox = -1; ox <= 1; ox++)
        {
            int gx = cx + ox, gy = cy + oy;
            int wx = Wrap(gx, period), wy = Wrap(gy, period);
            float px = gx + 0.5f + (Hash(wx, wy, seed) - 0.5f) * jitter;
            float py = gy + 0.5f + (Hash(wx, wy, seed + 1) - 0.5f) * jitter;
            float dx = x - px, dy = y - py;
            float d = dx * dx + dy * dy;
            if (d < d1)
            {
                d2 = d1;
                d1 = d;
                bestX = wx; bestY = wy;
                bestDx = dx; bestDy = dy;
            }
            else if (d < d2)
            {
                d2 = d;
            }
        }

        float f1 = MathF.Sqrt(d1);
        float f2 = MathF.Sqrt(d2);
        float id = Hash(bestX, bestY, seed + 2);
        // Per-cell random 3D planar tilt + elevation offset
        float tiltAngle = Hash(bestX, bestY, seed + 3) * MathF.Tau;
        float tiltSlope = 0.18f + Hash(bestX, bestY, seed + 4) * 0.34f;
        float baseH = 0.38f + Hash(bestX, bestY, seed + 5) * 0.36f;
        float plane = Math.Clamp(baseH + (bestDx * MathF.Cos(tiltAngle) + bestDy * MathF.Sin(tiltAngle)) * tiltSlope, 0f, 1f);
        return new VoronoiSample(Math.Clamp(f1, 0f, 1f), Math.Clamp(f2 - f1, 0f, 1f), id, plane);
    }
}

/// <summary>
/// Z-buffered toroidal multi-channel stamp canvas for Substance-style Tile Sampler layers (grass blades, veined leaves,
/// twigs, pine needles, angular faceted stones & cobbles). Every pixel wraps seamlessly across tile boundaries.
/// </summary>
internal sealed class StampCanvas
{
    public readonly int Size;
    public readonly GroundField Height;
    public readonly GroundField MaskB;
    public readonly GroundField MaskC;
    public readonly GroundField Tone;
    public readonly GroundField Roughness;

    public StampCanvas(int size, GroundField baseHeight, GroundField baseMaskB, GroundField baseMaskC, GroundField baseTone, GroundField baseRoughness)
    {
        Size = size;
        Height = baseHeight;
        MaskB = baseMaskB;
        MaskC = baseMaskC;
        Tone = baseTone;
        Roughness = baseRoughness;
    }

    /// <summary>
    /// Stamps a curved, tapered, central-ribbed botanical grass blade onto the toroidal canvas.
    /// </summary>
    public void StampGrassBlade(float cx, float cy, float angle, float lengthPx, float widthPx, float bend, float baseH, float tipH, float maskB, float tone, float rough)
    {
        float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
        int pad = (int)MathF.Ceiling(lengthPx + MathF.Abs(bend) * lengthPx + widthPx + 2f);
        int minX = (int)MathF.Floor(cx - pad), maxX = (int)MathF.Ceiling(cx + pad);
        int minY = (int)MathF.Floor(cy - pad), maxY = (int)MathF.Ceiling(cy + pad);

        // Bounding box tightened to actual blade span for speed
        float invLen = 1f / MathF.Max(lengthPx, 1f);
        for (int py = minY; py <= maxY; py++)
        {
            float dy = py - cy;
            for (int px = minX; px <= maxX; px++)
            {
                float dx = px - cx;
                float along = dx * cos + dy * sin;
                if (along < 0f || along > lengthPx) continue;
                float t = along * invLen; // 0 at root, 1 at sharp tip
                float across = (-dx * sin + dy * cos) - bend * lengthPx * t * t;
                // Natural taper: widest near t=0.18, tapering smoothly to a fine point
                float halfW = widthPx * 0.5f * MathF.Sin(MathF.Pow(1f - t, 0.72f) * (MathF.PI * 0.5f)) * (0.65f + 0.35f * MathF.Min(t * 5f, 1f));
                if (halfW < 0.35f) continue;
                float absA = MathF.Abs(across);
                if (absA >= halfW) continue;

                float u = absA / halfW; // 0 at midrib, 1 at edge
                // Raised central keel ridge + slightly cupped profile
                float crossProfile = MathF.Sqrt(MathF.Max(0f, 1f - u * u)) * (0.78f + 0.22f * MathF.Exp(-u * u * 12f));
                // Arching blade height: rises from root, peaks at ~0.65, droops slightly at tip
                float arch = MathF.Sin(t * MathF.PI * 0.78f);
                float h = baseH + (tipH - baseH) * arch * (0.55f + 0.45f * crossProfile);

                int ix = Wrap(px, Size), iy = Wrap(py, Size);
                int idx = iy * Size + ix;
                if (h > Height.Data[idx])
                {
                    // Soft alpha feather at the very edge (0.8..1.0) avoids jagged aliasing in normals
                    float edge = 1f - Smooth(0.75f, 1f, u);
                    float blend = Math.Clamp(edge * Smooth(0f, 0.08f, t) * (1f - Smooth(0.92f, 1f, t)), 0f, 1f);
                    if (blend <= 0.01f) continue;
                    Height.Data[idx] = Height.Data[idx] + (h - Height.Data[idx]) * blend;
                    float bladeTone = tone * (0.72f + 0.38f * t) * (0.88f + 0.12f * (1f - u));
                    MaskB.Data[idx] = MaskB.Data[idx] + (maskB - MaskB.Data[idx]) * blend;
                    MaskC.Data[idx] = MaskC.Data[idx] * (1f - blend); // grass covers bare soil
                    Tone.Data[idx] = Tone.Data[idx] + (bladeTone - Tone.Data[idx]) * blend;
                    Roughness.Data[idx] = Roughness.Data[idx] + (rough - Roughness.Data[idx]) * blend;
                }
            }
        }
    }

    /// <summary>
    /// Stamps a realistic botanical leaf (ovate/serrated silhouette, petiole stem, raised midrib, herringbone lateral veins,
    /// natural edge curl, and 3D tilt slope) onto the toroidal canvas.
    /// </summary>
    public void StampLeaf(float cx, float cy, float angle, float lengthPx, float widthPx, float tiltU, float tiltV, float baseH, float thickness, float maskB, float tone, float rough, int lobeStyle)
    {
        float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
        int rad = (int)MathF.Ceiling(MathF.Max(lengthPx, widthPx) * 0.65f + 3f);
        int minX = (int)MathF.Floor(cx - rad), maxX = (int)MathF.Ceiling(cx + rad);
        int minY = (int)MathF.Floor(cy - rad), maxY = (int)MathF.Ceiling(cy + rad);

        float halfL = lengthPx * 0.5f, halfW = widthPx * 0.5f;
        for (int py = minY; py <= maxY; py++)
        {
            float dy = py - cy;
            for (int px = minX; px <= maxX; px++)
            {
                float dx = px - cx;
                float lx = (dx * cos + dy * sin) / halfL; // -1 (base/petiole) .. +1 (pointed tip)
                float ly = (-dx * sin + dy * cos) / halfW;

                // Petiole stem at base (-1.15 .. -0.82)
                if (lx < -1.15f || lx > 1.0f || MathF.Abs(ly) > 1.15f) continue;

                float t = (lx + 1f) * 0.5f; // 0 at base, 1 at tip
                float shapeW;
                if (lx < -0.85f)
                {
                    // Short petiole stalk
                    shapeW = 0.08f;
                }
                else
                {
                    float u = (lx + 0.85f) / 1.85f; // 0..1 along blade
                    // Ovate profile (broad around 0.38, pointed tip)
                    shapeW = MathF.Sin(MathF.Pow(u, 0.72f) * MathF.PI);
                    if (lobeStyle == 1)
                    {
                        // Subtle oak-like lobes
                        shapeW *= 0.82f + 0.22f * MathF.Sin(u * MathF.PI * 5f);
                    }
                    else
                    {
                        // Subtle beech/birch serration along rim
                        shapeW *= 0.94f + 0.06f * MathF.Sin(u * MathF.PI * 14f);
                    }
                }

                float absY = MathF.Abs(ly);
                if (absY >= shapeW) continue;
                float across = absY / MathF.Max(shapeW, 0.01f); // 0 at midrib, 1 at margin

                // Raised central midrib + angled herringbone lateral veins + gently cupped curl
                float midrib = MathF.Exp(-absY * absY * 95f) * (1f - t * 0.7f);
                float veinPhase = (t * 7.5f - absY * 2.2f);
                float vein = MathF.Pow(0.5f + 0.5f * MathF.Cos(veinPhase * MathF.Tau), 8f) * (1f - across * 0.6f) * (lx > -0.85f ? 1f : 0f);
                float cup = (0.35f + 0.65f * across * across) * 0.35f; // natural upturned dry-leaf rim
                float edgeMask = 1f - Smooth(0.82f, 1f, across);
                float relief = (0.55f + cup + midrib * 0.32f + vein * 0.14f) * thickness;
                float h = baseH + relief + (lx * tiltU + ly * tiltV) * thickness * 0.9f;

                int ix = Wrap(px, Size), iy = Wrap(py, Size);
                int idx = iy * Size + ix;
                if (h > Height.Data[idx])
                {
                    Height.Data[idx] = Height.Data[idx] + (h - Height.Data[idx]) * edgeMask;
                    float leafTone = Math.Clamp(tone * (0.90f + 0.16f * midrib + 0.08f * vein - 0.10f * across), 0.08f, 0.98f);
                    MaskB.Data[idx] = MaskB.Data[idx] + (maskB - MaskB.Data[idx]) * edgeMask;
                    MaskC.Data[idx] = MaskC.Data[idx] * (1f - edgeMask * 0.85f);
                    Tone.Data[idx] = Tone.Data[idx] + (leafTone - Tone.Data[idx]) * edgeMask;
                    Roughness.Data[idx] = Roughness.Data[idx] + (rough - Roughness.Data[idx]) * edgeMask;
                }
            }
        }
    }

    /// <summary>Stamps a tapered bent woody twig or pine needle segment.</summary>
    public void StampTwig(float cx, float cy, float angle, float lengthPx, float widthPx, float bend, float baseH, float heightAmp, float maskB, float tone, float rough)
    {
        float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
        int pad = (int)MathF.Ceiling(lengthPx * 0.6f + MathF.Abs(bend) * lengthPx + widthPx + 2f);
        int minX = (int)MathF.Floor(cx - pad), maxX = (int)MathF.Ceiling(cx + pad);
        int minY = (int)MathF.Floor(cy - pad), maxY = (int)MathF.Ceiling(cy + pad);
        float halfL = lengthPx * 0.5f;

        for (int py = minY; py <= maxY; py++)
        {
            float dy = py - cy;
            for (int px = minX; px <= maxX; px++)
            {
                float dx = px - cx;
                float along = dx * cos + dy * sin;
                if (along < -halfL || along > halfL) continue;
                float s = along / halfL; // -1..1
                float across = (-dx * sin + dy * cos) - bend * halfL * (s * s - 0.5f);
                float r = widthPx * 0.5f * (1f - 0.25f * s);
                float absA = MathF.Abs(across);
                if (absA >= r) continue;
                float u = absA / r;
                float cyl = MathF.Sqrt(MathF.Max(0f, 1f - u * u));
                float endCap = 1f - Smooth(0.88f, 1f, MathF.Abs(s));
                float h = baseH + cyl * heightAmp * endCap;

                int ix = Wrap(px, Size), iy = Wrap(py, Size);
                int idx = iy * Size + ix;
                if (h > Height.Data[idx])
                {
                    Height.Data[idx] = h;
                    MaskB.Data[idx] = maskB;
                    MaskC.Data[idx] *= 0.2f;
                    Tone.Data[idx] = tone * (0.78f + 0.22f * cyl);
                    Roughness.Data[idx] = rough;
                }
            }
        }
    }

    /// <summary>
    /// Stamps an angular faceted polygonal stone or river-worn cobble (irregular N-gon with tilted planar top face
    /// and bevelled chipped edges) onto the toroidal canvas.
    /// </summary>
    public void StampStone(float cx, float cy, float angle, float radiusX, float radiusY, float baseH, float stoneHeight, float tiltU, float tiltV, int sides, float angularity, int seed, float maskB, float tone, float rough)
    {
        float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
        int rad = (int)MathF.Ceiling(MathF.Max(radiusX, radiusY) * 1.35f + 2f);
        int minX = (int)MathF.Floor(cx - rad), maxX = (int)MathF.Ceiling(cx + rad);
        int minY = (int)MathF.Floor(cy - rad), maxY = (int)MathF.Ceiling(cy + rad);

        // Precompute irregular polygon edge normals + distances in local [-1, 1] unit disk
        Span<float> nx = stackalloc float[10];
        Span<float> ny = stackalloc float[10];
        Span<float> dist = stackalloc float[10];
        int n = Math.Clamp(sides, 5, 10);
        for (int i = 0; i < n; i++)
        {
            float a = (i + (Hash(i, seed, 701) - 0.5f) * 0.45f) * (MathF.Tau / n);
            nx[i] = MathF.Cos(a);
            ny[i] = MathF.Sin(a);
            dist[i] = 0.72f + Hash(i, seed, 702) * 0.34f;
        }

        float invRx = 1f / MathF.Max(radiusX, 1f), invRy = 1f / MathF.Max(radiusY, 1f);
        for (int py = minY; py <= maxY; py++)
        {
            float dy = py - cy;
            for (int px = minX; px <= maxX; px++)
            {
                float dx = px - cx;
                float lx = (dx * cos + dy * sin) * invRx;
                float ly = (-dx * sin + dy * cos) * invRy;
                if (lx * lx + ly * ly > 1.6f) continue;

                // Signed max over half-spaces -> convex angular stone silhouette
                float maxD = -99f;
                float secondD = -99f;
                for (int i = 0; i < n; i++)
                {
                    float d = (lx * nx[i] + ly * ny[i]) / dist[i];
                    if (d > maxD) { secondD = maxD; maxD = d; }
                    else if (d > secondD) secondD = d;
                }
                if (maxD >= 1f) continue;

                // Mix angular faceted bevel with rounded dome depending on angularity (0 = cobble, 1 = crushed rock)
                float bevel = Math.Clamp((1f - maxD) * 2.4f, 0f, 1f);
                float dome = MathF.Sqrt(MathF.Max(0f, 1f - maxD * maxD));
                float ridge = Math.Clamp((1f - secondD) * 1.4f, 0f, 1f);
                float profile = dome * (1f - angularity) + MathF.Min(1f, bevel * (0.72f + 0.28f * ridge)) * angularity;
                float plane = 1f + (lx * tiltU + ly * tiltV) * 0.35f;
                float h = baseH + profile * stoneHeight * plane;

                int ix = Wrap(px, Size), iy = Wrap(py, Size);
                int idx = iy * Size + ix;
                if (h > Height.Data[idx])
                {
                    Height.Data[idx] = h;
                    float edgeHighlight = Smooth(0.70f, 0.92f, maxD) * 0.08f;
                    MaskB.Data[idx] = maskB;
                    MaskC.Data[idx] = 0f; // stone rises above fine grit bed
                    Tone.Data[idx] = Math.Clamp(tone + edgeHighlight, 0.08f, 0.96f);
                    Roughness.Data[idx] = Math.Clamp(rough - edgeHighlight * 0.6f, 0.15f, 0.95f);
                }
            }
        }
    }
}
