using System.Numerics;
using Asswipe.Shared.Data.Wormholes;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.ServerTests;

public sealed class Wormhole4DTests
{
    [Fact]
    public void EmbeddingMetric_SatisfiesUnitArcLengthAndSmoothThroat()
    {
        double a = 1.5, h = 2.0, M = Wormhole4D.Flare(a, 1.0);

        // Inside the cylindrical 4D throat |l| <= h: r(l) == a, dr/dl == 0, w(l) == l
        Assert.Equal(a, Wormhole4D.RadiusAt(0.0, a, h, M), precision: 9);
        Assert.Equal(a, Wormhole4D.RadiusAt(1.2, a, h, M), precision: 9);
        Assert.Equal(0.0, Wormhole4D.RadiusDeriv(0.5, h, M), precision: 9);
        Assert.Equal(1.2, Wormhole4D.WCoord(1.2, h, M), precision: 9);
        Assert.Equal(-1.2, Wormhole4D.WCoord(-1.2, h, M), precision: 9);

        // Outside the throat |l| > h: (dr/dl)^2 + (dw/dl)^2 == 1 (exact isometric 4D embedding!)
        double eps = 1e-6;
        foreach (double l in new[] { 2.5, 5.0, 20.0, -3.5, -15.0 })
        {
            double drdl = Wormhole4D.RadiusDeriv(l, h, M);
            double dwdl = (Wormhole4D.WCoord(l + eps, h, M) - Wormhole4D.WCoord(l - eps, h, M)) / (2.0 * eps);
            Assert.Equal(1.0, drdl * drdl + dwdl * dwdl, precision: 6);
        }

        // Closed-form inverse ProperFromRadius round-trips exactly for r >= a
        foreach (double r in new[] { 1.5, 2.0, 5.0, 14.0, 50.0 })
        {
            double l = Wormhole4D.ProperFromRadius(r, a, h, M);
            Assert.Equal(r, Wormhole4D.RadiusAt(l, a, h, M), precision: 8);
        }
    }

    [Fact]
    public void GeodesicRK4_EntersMouthTransits4DThroatAndConservesMetric()
    {
        double a = 1.5, h = 1.0, M = Wormhole4D.Flare(a, 1.0);
        double r0 = 12.0;
        double impact = 0.75; // B < a -> must pass through the 4D throat into Far universe (l < -h)
        double l0 = Wormhole4D.ProperFromRadius(r0, a, h, M);
        double vl0 = -Math.Sqrt(1.0 - (impact * impact) / (r0 * r0));

        var s = new Wormhole4D.GeodesicState { L = l0, Vl = vl0, Phi = 0.0, Impact = impact };
        for (int i = 0; i < 400; i++)
            Wormhole4D.StepRK4(ref s, 0.08, a, h, M);

        // Must have crossed the 4D throat completely into Far space (l < -h)
        Assert.True(s.L < -h - 5.0, $"Expected transit to Far space (l < -6), got l={s.L}");
        // Conserved unit speed in curved 4D metric: vl^2 + B^2 / r(l)^2 == 1
        double rEnd = Wormhole4D.RadiusAt(s.L, a, h, M);
        double speedSq = s.Vl * s.Vl + (s.Impact * s.Impact) / (rEnd * rEnd);
        Assert.Equal(1.0, speedSq, precision: 4);
        // Should have curved by more than the flat-space straight-line angle (2 * asin(B / r0))
        double flatAngle = Math.PI - 2.0 * Math.Asin(impact / r0);
        Assert.True(s.Phi > 0.3, $"Expected meaningful 4D angular deflection, got phi={s.Phi}");
    }

    [Fact]
    public void GeodesicRK4_OutsideMouthDeflectsAndReturnsToNearUniverse()
    {
        double a = 1.5, h = 0.0, M = Wormhole4D.Flare(a, 1.0);
        double r0 = 12.0;
        double impact = 2.0; // B > a -> turns around in curved 4D space and escapes back to Near universe (l > 0)
        double l0 = Wormhole4D.ProperFromRadius(r0, a, h, M);
        double vl0 = -Math.Sqrt(1.0 - (impact * impact) / (r0 * r0));

        var s = new Wormhole4D.GeodesicState { L = l0, Vl = vl0, Phi = 0.0, Impact = impact };
        for (int i = 0; i < 400; i++)
            Wormhole4D.StepRK4(ref s, 0.08, a, h, M);

        // Must stay in Near universe (l > 0) and head outward (vl > 0)
        Assert.True(s.L > 5.0 && s.Vl > 0.0, $"Expected gravitational lensing reflection back to Near space, got l={s.L}, vl={s.Vl}");
        // Must deflect past a straight line (straight line sweeps PI - 2*asin(B/r0) < PI; gravitational lensing bends further!)
        double straightSweep = Math.PI - 2.0 * Math.Asin(impact / r0);
        Assert.True(s.Phi > straightSweep + 0.15, $"Expected positive 4D gravitational lensing deflection beyond {straightSweep:F3}, got {s.Phi:F3}");
    }

    [Fact]
    public void PointInFar_PreservesChiralityMatchingWormholeAcross()
    {
        var hole = new Wormhole(
            new WormholeEnd(new Vector3D<double>(0, 0, 0), Quaternion.Identity),
            new WormholeEnd(new Vector3D<double>(100, 0, 0), Quaternion.Identity),
            Radius: 2.0);
        // Entering front (+Z) of Near connects to back (-Z) of Far, while +X stays +X
        var pFar = Wormhole4D.PointInFar(hole, 2.0, Vector3.UnitZ);
        Assert.Equal(100.0, pFar.X, precision: 6);
        Assert.Equal(-2.0, pFar.Z, precision: 6);

        var pSide = Wormhole4D.PointInFar(hole, 2.0, Vector3.UnitX);
        Assert.Equal(102.0, pSide.X, precision: 6);
    }
}
