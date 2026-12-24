using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>
/// The path of something that only gravity moves, around one body. A formula says where it is at any time, so everyone who
/// has the same row gets the same answer, and it never drifts. Metres and seconds.
/// </summary>
/// <param name="Mu">What it goes round: the gravitational constant times its mass.</param>
/// <param name="Since">When it was at the position with the velocity, relative to that body.</param>
public readonly record struct Orbit(Vector3D<double> Position, Vector3D<double> Velocity, double Mu, double Since)
{
    private const int MostRounds = 60;

    /// <summary>From the shape of the path. Angles in degrees, and +Y is north of the plane they are measured from.</summary>
    /// <param name="size">Half the long axis (m).</param>
    /// <param name="mean">The mean anomaly at time 0.</param>
    public static Orbit Of(double mu, double size, double eccentricity, double inclination, double node, double periapsis, double mean)
    {
        const double deg = Math.PI / 180.0;
        double e = Math.Clamp(eccentricity, 0.0, 0.99), m = Math.IEEERemainder(mean * deg, Math.Tau), a = m;
        for (int i = 0; i < MostRounds; i++)
        {
            double step = (a - e * Math.Sin(a) - m) / (1.0 - e * Math.Cos(a));
            a -= step;
            if (Math.Abs(step) < 1e-15) break;
        }
        double wide = Math.Sqrt(1.0 - e * e), rate = Math.Sqrt(mu / size) / (1.0 - e * Math.Cos(a));
        var (sinN, cosN) = Math.SinCos(node * deg);
        var (sinP, cosP) = Math.SinCos(periapsis * deg);
        var (sinI, cosI) = Math.SinCos(inclination * deg);
        Vector3D<double> toward = North(cosN * cosP - sinN * sinP * cosI, sinN * cosP + cosN * sinP * cosI, sinP * sinI);
        Vector3D<double> across = North(-cosN * sinP - sinN * cosP * cosI, -sinN * sinP + cosN * cosP * cosI, cosP * sinI);
        return new Orbit(toward * (size * (Math.Cos(a) - e)) + across * (size * wide * Math.Sin(a)), toward * (-rate * Math.Sin(a)) + across * (rate * wide * Math.Cos(a)), mu, 0.0);
    }

    /// <summary>Astronomers count up the plane with Z; here up is Y.</summary>
    public static Vector3D<double> North(double x, double y, double z) => new(x, z, -y);

    /// <summary>One time round (s). Infinite when it never comes back.</summary>
    public double Period => Bound is var bound && bound > 0.0 ? Math.Tau / (Math.Sqrt(Mu) * bound * Math.Sqrt(bound)) : double.PositiveInfinity;

    /// <summary>1 over half the long axis. Below 0 it leaves.</summary>
    private double Bound => 2.0 / Position.Length - Velocity.LengthSquared / Mu;

    /// <summary>The nearest and farthest it gets from the middle (m). The farthest is infinite when it never comes back.</summary>
    public (double Low, double High) Range
    {
        get
        {
            double distance = Position.Length, bound = Bound;
            double stretched = ((Position * (Velocity.LengthSquared / Mu - 1.0 / distance)) - Velocity * (Vector3D.Dot(Position, Velocity) / Mu)).Length;
            double turning = Vector3D.Cross(Position, Velocity).LengthSquared / Mu;
            return (turning / (1.0 + stretched), bound > 0.0 && stretched < 1.0 ? turning / (1.0 - stretched) : double.PositiveInfinity);
        }
    }

    /// <summary>Where it is, and how fast it goes, at a time.</summary>
    public (Vector3D<double> Position, Vector3D<double> Velocity) At(double time)
    {
        double passed = time - Since, distance = Position.Length, bound = Bound, period = Period, root = Math.Sqrt(Mu);
        if (double.IsFinite(period)) passed = Math.IEEERemainder(passed, period);
        if (passed == 0.0 || !(Mu > 0.0) || distance == 0.0) return (Position + Velocity * passed, Velocity);

        // One angle for circles, ellipses and paths that leave (universal variables). The time it stands for only grows with
        // it, so the answer is always between a low and a high guess.
        double outward = Vector3D.Dot(Position, Velocity) / root;
        double Time(double x, out double radius)
        {
            double z = bound * x * x;
            var (c, s) = Stumpff(z);
            radius = x * x * c + outward * x * (1.0 - z * s) + distance * (1.0 - z * c);
            return (x * x * x * s + outward * x * x * c + distance * x * (1.0 - z * s)) / root;
        }
        double sign = Math.Sign(passed), low = 0.0, high = sign * Math.Max(1.0, root * Math.Abs(passed) / distance);
        for (int i = 0; i < MostRounds && sign * (Time(high, out _) - passed) < 0.0; i++) (low, high) = (high, high * 2.0);
        double x = double.IsFinite(period) ? Between(root * passed * bound, low, high) : 0.5 * (low + high);
        for (int i = 0; i < MostRounds; i++)
        {
            double off = Time(x, out double radius) - passed;
            if (off == 0.0) break;
            if (sign * off > 0.0) high = x; else low = x;
            double next = x - off * root / radius;
            if (sign * (next - low) <= 0.0 || sign * (high - next) <= 0.0) next = 0.5 * (low + high);
            bool done = Math.Abs(next - x) <= 1e-15 * Math.Abs(x);
            x = next;
            if (done) break;
        }

        double angle = bound * x * x;
        var (cos, sin) = Stumpff(angle);
        double f = 1.0 - x * x / distance * cos, g = passed - x * x * x / root * sin;
        var at = Position * f + Velocity * g;
        double now = at.Length;
        double fast = root / (now * distance) * x * (angle * sin - 1.0), gast = 1.0 - x * x / now * cos;
        return (at, Position * fast + Velocity * gast);
    }

    private static double Between(double x, double a, double b) => Math.Clamp(x, Math.Min(a, b), Math.Max(a, b));

    /// <summary>The two functions that stand in for cosine and sine, whichever kind of path it is.</summary>
    private static (double C, double S) Stumpff(double z)
    {
        if (Math.Abs(z) < 0.1)
        {
            double c = 0.0, s = 0.0, term = 0.5;
            for (int k = 0; k < 9; k++)
            {
                c += term;
                s += term / (2 * k + 3);
                term *= -z / ((2 * k + 3) * (2 * k + 4));
            }
            return (c, s);
        }
        double root = Math.Sqrt(Math.Abs(z));
        return z > 0.0
            ? ((1.0 - Math.Cos(root)) / z, (root - Math.Sin(root)) / (root * z))
            : ((Math.Cosh(root) - 1.0) / -z, (Math.Sinh(root) - root) / (root * -z));
    }
}
