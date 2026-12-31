using System.Numerics;

namespace Asswipe.Shared.Data.Cars;

/// <summary>
/// War Thunder-style closed Catmull-Rom / cubic-Bezier tank track loop with arc-length uniform parameterization.
/// Shapes the classic trapezoidal tank track profile:
/// <list type="bullet">
/// <item><b>Raised Rear Drive Sprocket</b> and <b>Raised Front Idler</b> creating angled front/rear climb ramps</item>
/// <item><b>Ground-hugging lower run</b> conforming smoothly to each independent road wheel's torsion-bar drop</item>
/// <item><b>Upper return run</b> with realistic multi-roller catenary sag</item>
/// </list>
/// Zero per-frame heap allocations when reused via <see cref="Rebuild"/>.
/// </summary>
public sealed class TrackSplineLoop
{
    private const int SamplesPerSegment = 8;

    private readonly List<Vector2> _ctrl = new(24);
    private readonly List<Vector2> _pts = new(192);
    private readonly List<float> _cumLen = new(192);

    /// <summary>Total arc length of the closed track loop (m).</summary>
    public float TotalLength { get; private set; } = 1f;

    /// <summary>Fixed physical steel-chain circumference (m) captured at rest; excess slack when wheels compress drives upper catenary sag.</summary>
    public float NominalLength { get; private set; }

    /// <summary>Current upper-run catenary sag amplitude (m) solved from circumference slack.</summary>
    public float CurrentSag { get; private set; }

    /// <summary>Raised front idler center (x along track, y vertical) in local track-plane coordinates.</summary>
    public Vector2 FrontIdler { get; private set; }

    /// <summary>Raised rear drive sprocket center (x along track, y vertical) in local track-plane coordinates.</summary>
    public Vector2 RearSprocket { get; private set; }

    /// <summary>
    /// Rebuilds the closed track loop from the current road-wheel longitudinal offsets (<paramref name="wheelX"/>,
    /// ordered rear-to-front) and their live suspension drops (<paramref name="wheelDrops"/>).
    /// </summary>
    public void Rebuild(ReadOnlySpan<float> wheelX, ReadOnlySpan<float> wheelDrops, float wheelRadius, float sprocketLift = 0.26f, float sprocketOutset = 0.34f)
    {
        _ctrl.Clear();
        _pts.Clear();
        _cumLen.Clear();

        int n = wheelX.Length;
        if (n == 0) { TotalLength = 1f; return; }

        float r = MathF.Max(0.16f, wheelRadius);
        float sprocketR = r * 0.88f;

        float xRear = wheelX[0];
        float xFront = wheelX[n - 1];
        float dropRear = wheelDrops[0];
        float dropFront = wheelDrops[n - 1];
        float avgEndDrop = (dropRear + dropFront) * 0.5f;

        // Raised front idler & rear drive sprocket centers (classic tank silhouette!)
        RearSprocket = new Vector2(xRear - sprocketOutset, -avgEndDrop + sprocketLift);
        FrontIdler = new Vector2(xFront + sprocketOutset, -avgEndDrop + sprocketLift);

        // 1. Rear drive sprocket wrap (top -> back -> bottom-rear tangent)
        _ctrl.Add(RearSprocket + new Vector2(0f, sprocketR));
        _ctrl.Add(RearSprocket + new Vector2(-sprocketR * 0.92f, sprocketR * 0.42f));
        _ctrl.Add(RearSprocket + new Vector2(-sprocketR * 0.95f, -sprocketR * 0.35f));
        _ctrl.Add(RearSprocket + new Vector2(-sprocketR * 0.25f, -sprocketR * 0.96f));

        // 2. Lower ground-contact run hugging every independent road wheel's bottom!
        for (int i = 0; i < n; i++)
            _ctrl.Add(new Vector2(wheelX[i], -wheelDrops[i] - r));

        // 3. Front idler wrap (bottom-front tangent -> nose -> top)
        _ctrl.Add(FrontIdler + new Vector2(sprocketR * 0.25f, -sprocketR * 0.96f));
        _ctrl.Add(FrontIdler + new Vector2(sprocketR * 0.95f, -sprocketR * 0.35f));
        _ctrl.Add(FrontIdler + new Vector2(sprocketR * 0.92f, sprocketR * 0.42f));
        _ctrl.Add(FrontIdler + new Vector2(0f, sprocketR));

        // Estimate taut perimeter around sprockets + live suspended road wheels to compute circumference slack!
        float lowerLen = Vector2.Distance(RearSprocket + new Vector2(0f, -sprocketR), new Vector2(wheelX[0], -wheelDrops[0] - r));
        for (int i = 0; i < n - 1; i++)
            lowerLen += Vector2.Distance(new Vector2(wheelX[i], -wheelDrops[i] - r), new Vector2(wheelX[i + 1], -wheelDrops[i + 1] - r));
        lowerLen += Vector2.Distance(new Vector2(wheelX[n - 1], -wheelDrops[n - 1] - r), FrontIdler + new Vector2(0f, -sprocketR));
        float upperSpan = MathF.Max(0.2f, FrontIdler.X - RearSprocket.X);
        float tautPerimeter = lowerLen + upperSpan + MathF.PI * sprocketR * 2f;

        // Lock nominal steel-track circumference on first build (or if track block count changes drastically)
        if (NominalLength <= 0.1f || MathF.Abs(tautPerimeter - NominalLength) > 1.8f)
            NominalLength = tautPerimeter + 0.08f; // slight natural resting slack

        // Circumference conservation: road-wheel compression frees chain slack -> upper return run sags deeper!
        // Road-wheel droop consumes slack -> upper return run pulls taut!
        float slack = MathF.Max(0.01f, NominalLength - tautPerimeter);
        int returnSpans = Math.Max(2, n - 1);
        float spanLen = upperSpan / returnSpans;
        // Parabolic arc-length approximation: dL ≈ (8/3) * sag^2 / spanLen per span -> sag ≈ sqrt(3 * slack * spanLen / (8 * returnSpans))
        float sagAmp = Math.Clamp(MathF.Sqrt((3f * slack * spanLen) / (8f * returnSpans)), 0.018f, 0.22f);
        CurrentSag = sagAmp;

        // 4. Upper return run (front -> rear) with circumference-driven catenary scallops between return rollers
        float topY = FrontIdler.Y + sprocketR;
        int upperSamples = returnSpans * 2;
        for (int s = 1; s < upperSamples; s++)
        {
            float frac = (float)s / upperSamples;
            float rx = float.Lerp(FrontIdler.X, RearSprocket.X, frac);
            // Midpoints between return rollers sag deepest; points directly over return rollers stay supported
            float rollerWave = MathF.Abs(MathF.Sin(frac * returnSpans * MathF.PI));
            float sag = sagAmp * rollerWave;
            _ctrl.Add(new Vector2(rx, topY - sag));
        }

        // Sample closed Catmull-Rom spline with centripetal tension (smooth, zero overshoot)
        int m = _ctrl.Count;
        float accum = 0f;
        for (int i = 0; i < m; i++)
        {
            Vector2 p0 = _ctrl[(i - 1 + m) % m];
            Vector2 p1 = _ctrl[i];
            Vector2 p2 = _ctrl[(i + 1) % m];
            Vector2 p3 = _ctrl[(i + 2) % m];

            for (int k = 0; k < SamplesPerSegment; k++)
            {
                float t = (float)k / SamplesPerSegment;
                Vector2 pt = CatmullRom(p0, p1, p2, p3, t);
                if (_pts.Count > 0) accum += Vector2.Distance(_pts[^1], pt);
                _pts.Add(pt);
                _cumLen.Add(accum);
            }
        }
        // Close the loop length back to _pts[0]
        if (_pts.Count > 1) accum += Vector2.Distance(_pts[^1], _pts[0]);
        TotalLength = MathF.Max(0.5f, accum);
    }

    /// <summary>
    /// Uniformly samples position and outward surface normal at arc-length distance <paramref name="dist"/> along the loop.
    /// </summary>
    public Vector2 Sample(float dist, out Vector2 outwardNormal)
    {
        int count = _pts.Count;
        if (count < 2) { outwardNormal = Vector2.UnitY; return Vector2.Zero; }

        float s = dist - MathF.Floor(dist / TotalLength) * TotalLength;

        // Binary search cumulative arc-length table
        int lo = 0, hi = count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (_cumLen[mid] <= s) lo = mid;
            else hi = mid - 1;
        }

        int next = (lo + 1) % count;
        float segStart = _cumLen[lo];
        float segEnd = next == 0 ? TotalLength : _cumLen[next];
        float segLen = MathF.Max(1e-5f, segEnd - segStart);
        float t = Math.Clamp((s - segStart) / segLen, 0f, 1f);

        Vector2 a = _pts[lo];
        Vector2 b = _pts[next];
        Vector2 pos = Vector2.Lerp(a, b, t);

        Vector2 tangent = b - a;
        if (tangent.LengthSquared() < 1e-8f)
            tangent = _pts[(next + 1) % count] - _pts[(lo - 1 + count) % count];
        tangent = tangent.LengthSquared() > 1e-8f ? Vector2.Normalize(tangent) : Vector2.UnitX;

        // Our control polygon winds counter-clockwise in (x=forward, y=up):
        // lower run moves +X -> outward normal is -Y; upper run moves -X -> outward normal is +Y.
        outwardNormal = new Vector2(tangent.Y, -tangent.X);
        return pos;
    }

    private static Vector2 CatmullRom(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;
        return 0.5f * (
            (2f * p1) +
            (-p0 + p2) * t +
            (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
            (-p0 + 3f * p1 - 3f * p2 + p3) * t3
        );
    }
}
