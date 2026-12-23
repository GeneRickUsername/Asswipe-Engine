using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Wormholes;

/// <summary>One mouth: a sphere around <see cref="Center"/>. <see cref="Facing"/> turns its own +Y to its up and its own +Z to its
/// front. Who walks straight into the front of one mouth walks straight out of the back of the other.</summary>
public readonly record struct WormholeEnd(Vector3D<double> Center, Quaternion Facing);

/// <summary>A straight piece of a line that may go through wormholes. <see cref="Turn"/> is how far it was turned on the way there.</summary>
public readonly record struct LinePiece(Vector3D<double> Origin, Vector3 Direction, float Length, float Before, Quaternion Turn);

/// <summary>
/// Two spheres whose surfaces are the same surface: what goes into the near one comes out of the far one, as deep past its
/// surface as it was inside. Space is flat outside them. Gluing them alone would turn everyone into their mirror image, so the
/// far side is mirrored once more, from front to back.
/// </summary>
/// <param name="Raise">How high the middle of both mouths is over the floor (m). At 0 half a ball stands on it.</param>
public readonly record struct Wormhole(WormholeEnd Near, WormholeEnd Far, double Radius, double Raise = 0.0)
{
    /// <summary>The same wormhole from the other side.</summary>
    public Wormhole Back => new(Far, Near, Radius, Raise);

    public bool Holds(in Vector3D<double> point) => (point - Near.Center).LengthSquared < Radius * Radius;

    /// <summary>Where a point near this mouth is, seen from the other one, and how something there gets turned.</summary>
    public Vector3D<double> Across(in Vector3D<double> point, out Quaternion turn)
    {
        var out3 = point - Near.Center;
        double length = out3.Length;
        Vector3 normal = length > 1e-9 ? (out3 / length).ToFloat() : Vector3.Transform(Vector3.UnitZ, Near.Facing);
        turn = TurnAt(normal);
        Vector3 local = Vector3.Transform(normal, Quaternion.Conjugate(Near.Facing));
        local.Z = -local.Z;
        return Far.Center + Vector3.Normalize(Vector3.Transform(local, Far.Facing)).ToDouble() * (2.0 * Radius - length);
    }

    /// <summary>Whether someone with their feet at a point has gone in. What counts is the part of them that is level with the middle, so
    /// that people on level ground stay upright and the two floors join.</summary>
    public bool Takes(in Vector3D<double> feet) => Holds(feet + Lift(Near));

    /// <summary><see cref="Across"/> for a whole body, from its feet to its feet.</summary>
    public Vector3D<double> Carry(in Vector3D<double> feet, out Quaternion turn)
    {
        var lift = Lift(Near);
        var there = Across(feet + lift, out turn);
        return there - Vector3.Transform(lift.ToFloat(), turn).ToDouble();
    }

    private Vector3D<double> Lift(in WormholeEnd end) => Vector3.Transform(Vector3.UnitY, end.Facing).ToDouble() * Raise;

    /// <summary>How something that crosses where the sphere faces <paramref name="normal"/> gets turned: turned back by the sphere and
    /// mirrored from front to back, which together are a rotation.</summary>
    public Quaternion TurnAt(Vector3 normal)
    {
        Vector3 local = Vector3.Transform(normal, Quaternion.Conjugate(Near.Facing));
        var mirrored = new Quaternion(Vector3.UnitZ, 0f) * new Quaternion(local, 0f);
        return Quaternion.Normalize(Far.Facing * mirrored * Quaternion.Conjugate(Near.Facing));
    }

    /// <summary>Where a line from outside first meets this mouth. A line that leaves it never does.</summary>
    public bool Meets(in Vector3D<double> origin, Vector3 direction, out double distance)
    {
        distance = 0.0;
        var from = origin - Near.Center;
        double toward = -Vector3D.Dot(from, direction.ToDouble());
        if (toward <= 0.0) return false;
        double off = from.LengthSquared - Radius * Radius, under = toward * toward - off;
        if (under < 0.0) return false;
        distance = Math.Max(0.0, toward - Math.Sqrt(under));
        return true;
    }

    /// <summary>How far away something seems that is <paramref name="after"/> past the far mouth, from <paramref name="before"/> in front of
    /// this one: a mouth makes everything behind it smaller.</summary>
    public double Seems(double before, double after) => before + after + 2.0 * before * after / Radius;

    /// <summary>How far away something seems, straight or through the one mouth that brings it nearest.</summary>
    public static double Apparent(IReadOnlyList<Wormhole> holes, in Vector3D<double> from, in Vector3D<double> to, out Wormhole? through)
    {
        double nearest = (to - from).Length;
        through = null;
        for (int i = 0; i < holes.Count; i++)
        {
            var hole = holes[i];
            double before = Math.Max(0.0, (from - hole.Near.Center).Length - hole.Radius);
            if (before >= nearest) continue;
            double seems = hole.Seems(before, Math.Max(0.0, (to - hole.Far.Center).Length - hole.Radius));
            if (seems < nearest) (nearest, through) = (seems, hole);
        }
        return nearest;
    }

    /// <summary>How far past the far mouth something can be to seem no more than <paramref name="far"/> away. Below 0 when the mouth itself
    /// is further than that.</summary>
    public double Reach(double far, double before) => (far - before) / (1.0 + 2.0 * before / Radius);

    /// <summary>Cuts a line into its straight pieces.</summary>
    /// <param name="most">Mouths it can go through.</param>
    public static List<LinePiece> Along(IReadOnlyList<Wormhole> holes, Vector3D<double> origin, Vector3 direction, float length, int most)
    {
        var pieces = new List<LinePiece>();
        var turned = Quaternion.Identity;
        float before = 0f;
        for (int n = 0; ; n++)
        {
            Wormhole? into = null;
            double nearest = length;
            if (n < most)
                foreach (var hole in holes)
                    if (hole.Meets(origin, direction, out double at) && at < nearest) (into, nearest) = (hole, at);
            pieces.Add(new LinePiece(origin, direction, (float)nearest, before, turned));
            if (into is not { } next) return pieces;
            origin = next.Across(origin + direction.ToDouble() * nearest, out var turn);
            direction = Vector3.Normalize(Vector3.Transform(direction, turn));
            turned = Quaternion.Normalize(turn * turned);
            length -= (float)nearest;
            before += (float)nearest;
        }
    }
}
