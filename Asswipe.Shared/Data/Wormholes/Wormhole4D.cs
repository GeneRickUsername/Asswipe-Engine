using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Wormholes;

/// <summary>
/// True 4D-embedded Morris-Thorne / Ellis curved-space wormhole geometry (following the 4D spatial metric
/// <c>ds^2 = dl^2 + r(l)^2 dOmega^2</c> embedded in R^4 as <c>(r(l) * n, w(l))</c> with <c>(dr/dl)^2 + (dw/dl)^2 = 1</c>).
/// <list type="bullet">
/// <item><c>l &gt; +h</c>: Near 3D universe curving smoothly into the 4th spatial dimension <c>w</c>.</item>
/// <item><c>-h &lt;= l &lt;= +h</c>: Curved 4D cylindrical throat <c>S^2 x [-h, +h]</c> at constant radius <c>r(l) = a</c> where movement is purely along <c>w</c>.</item>
/// <item><c>l &lt; -h</c>: Far 3D universe flaring smoothly back out into asymptotically flat 3D space.</item>
/// </list>
/// Mirrors the exact equations in <c>Assets/Shaders/wormhole_view.frag</c>.
/// </summary>
public static class Wormhole4D
{
    /// <summary>Curvature flare radius M (m) controlling how gently space bends into the 4th dimension around the mouths.</summary>
    public static double Flare(double radius, double bend) => Math.Max(radius * 0.05, radius * Math.Clamp(bend * 0.42, 0.05, 1.5));

    /// <summary>Circumferential 3D radius r(l) at proper 4D coordinate <paramref name="l"/>.</summary>
    public static double RadiusAt(double l, double radius, double halfLength, double flare)
    {
        double x = Math.Max(0.0, Math.Abs(l) - halfLength);
        return radius + Math.Sqrt(flare * flare + x * x) - flare;
    }

    /// <summary>Derivative dr/dl at proper 4D coordinate <paramref name="l"/> (0 inside the throat, +/-1 asymptotically far away).</summary>
    public static double RadiusDeriv(double l, double halfLength, double flare)
    {
        double a = Math.Abs(l);
        if (a <= halfLength) return 0.0;
        double x = a - halfLength;
        double d = x / Math.Sqrt(flare * flare + x * x);
        return l >= 0.0 ? d : -d;
    }

    /// <summary>Exact 4th spatial coordinate w(l) in the R^4 embedding (dw/dl = sqrt(1 - (dr/dl)^2)).</summary>
    public static double WCoord(double l, double halfLength, double flare)
    {
        double a = Math.Abs(l);
        double w = a <= halfLength
            ? a
            : halfLength + flare * Math.Asinh((a - halfLength) / Math.Max(flare, 1e-6));
        return l >= 0.0 ? w : -w;
    }

    /// <summary>Closed-form inverse mapping from 3D radial distance <paramref name="r"/> (&gt;= radius) to positive proper coordinate <c>l &gt;= halfLength</c>.</summary>
    public static double ProperFromRadius(double r, double radius, double halfLength, double flare)
    {
        double d = Math.Max(0.0, r - radius);
        double term = d + flare;
        double x = Math.Sqrt(Math.Max(0.0, term * term - flare * flare));
        return halfLength + x;
    }

    /// <summary>State of a geodesic photon/particle in the orbital plane (n0, t0) of the 4D metric.</summary>
    public struct GeodesicState
    {
        public double L;      // proper distance along 4D manifold (+near, 0 throat center, -far)
        public double Vl;     // dl/ds
        public double Phi;    // orbital angle around S^2 (radians)
        public double Impact; // conserved 4D angular momentum B = r(l)^2 * dphi/ds
    }

    /// <summary>
    /// Advances a 4D curved-space geodesic by affine step <paramref name="ds"/> using 4th-order Runge-Kutta on:
    /// <c>dl/ds = vl</c>, <c>dvl/ds = B^2 * r'(l) / r(l)^3</c>, <c>dphi/ds = B / r(l)^2</c>.
    /// </summary>
    public static void StepRK4(ref GeodesicState s, double ds, double radius, double halfLength, double flare)
    {
        double b = s.Impact;
        double b2 = b * b;

        void Deriv(double l, double vl, out double dl, out double dvl, out double dphi)
        {
            double r = RadiusAt(l, radius, halfLength, flare);
            double rp = RadiusDeriv(l, halfLength, flare);
            double invR2 = 1.0 / (r * r);
            dl = vl;
            dvl = b2 * rp * invR2 / r;
            dphi = b * invR2;
        }

        Deriv(s.L, s.Vl, out double k1l, out double k1v, out double k1p);
        Deriv(s.L + 0.5 * ds * k1l, s.Vl + 0.5 * ds * k1v, out double k2l, out double k2v, out double k2p);
        Deriv(s.L + 0.5 * ds * k2l, s.Vl + 0.5 * ds * k2v, out double k3l, out double k3v, out double k3p);
        Deriv(s.L + ds * k3l, s.Vl + ds * k3v, out double k4l, out double k4v, out double k4p);

        s.L += (ds / 6.0) * (k1l + 2.0 * k2l + 2.0 * k3l + k4l);
        s.Vl += (ds / 6.0) * (k1v + 2.0 * k2v + 2.0 * k3v + k4v);
        s.Phi += (ds / 6.0) * (k1p + 2.0 * k2p + 2.0 * k3p + k4p);
    }

    /// <summary>Maps a 4D geodesic point in the Near region (<c>l &gt; +h</c>) to Near 3D world space.</summary>
    public static Vector3D<double> PointInNear(in Wormhole hole, double r, Vector3 unitSphereLocal) =>
        hole.Near.Center + Vector3.Transform(unitSphereLocal, hole.Near.Facing).ToDouble() * r;

    /// <summary>Maps a 4D geodesic point in the Far region (<c>l &lt; -h</c>) to Far 3D world space (preserving chirality via front-back Z mirror).</summary>
    public static Vector3D<double> PointInFar(in Wormhole hole, double r, Vector3 unitSphereLocal)
    {
        var mirrored = new Vector3(unitSphereLocal.X, unitSphereLocal.Y, -unitSphereLocal.Z);
        return hole.Far.Center + Vector3.Transform(mirrored, hole.Far.Facing).ToDouble() * r;
    }

    /// <summary>Maps a 4D geodesic point inside the curved throat (<c>|l| &lt;= h</c>) to the throat's local-origin 3D space.</summary>
    public static Vector3D<double> PointInThroat(in Wormhole hole, double l, Vector3 unitSphereLocal)
    {
        double around = Math.IEEERemainder(Math.Atan2(unitSphereLocal.X, unitSphereLocal.Z) - Math.PI * 0.5, Math.Tau);
        double side = around * hole.Radius;
        double up = (Math.Asin(Math.Clamp(unitSphereLocal.Y, -1.0, 1.0)) + WormholeThroat.Sunk(hole)) * hole.Radius;
        double way = hole.Flipped ? -1.0 : 1.0;
        return hole.Throat + new Vector3D<double>(side * way, up, l * way);
    }
}
