using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Wormholes;

/// <summary>One mouth: a sphere around <see cref="Center"/>. <see cref="Facing"/> turns its own +Y to its up and its own +Z to its
/// front. Who walks straight into the front of one mouth walks straight out of the back of the other.</summary>
public readonly record struct WormholeEnd(Vector3D<double> Center, Quaternion Facing);

/// <summary>A straight piece of a line that may go through wormholes. <see cref="Turn"/> is how far it was turned on the way there.</summary>
public readonly record struct LinePiece(Vector3D<double> Origin, Vector3 Direction, float Length, float Before, Quaternion Turn)
{
    /// <summary>Which way the line goes where the piece ends. In a throat it runs around in a curve.</summary>
    public Vector3 Onward { get; init; } = Direction;
}

/// <summary>
/// Two spheres whose surfaces are the same surface: what goes into the near one comes out of the far one, as deep past its
/// surface as it was inside. Space is flat outside them. Gluing them alone would turn everyone into their mirror image, so the
/// far side is mirrored once more, from front to back. With a <paramref name="Length"/> there is a <see cref="WormholeThroat"/>
/// between the two surfaces.
/// </summary>
/// <param name="Length">From one end of the throat to the other (m). 0 for none.</param>
/// <param name="Throat">The middle of the throat's floor, in the space it has to itself.</param>
/// <param name="Flipped">Seen from the end that lies toward the throat's own -Z.</param>
/// <param name="Raise">How high the middle of both mouths is over the floor (m). At 0 half a ball stands on it.</param>
public readonly record struct Wormhole(WormholeEnd Near, WormholeEnd Far, double Radius, double Length = 0.0, Vector3D<double> Throat = default, bool Flipped = false, double Raise = 0.0)
{
    /// <summary>The same wormhole from the other side.</summary>
    public Wormhole Back => new(Far, Near, Radius, Length, Throat, !Flipped, Raise);

    public bool HasThroat => Length > 0.0;

    /// <summary>It joins the same two places, whatever lies between them.</summary>
    public bool Joins(in Wormhole other) => Near == other.Near && Far == other.Far && Radius == other.Radius && Raise == other.Raise;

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
    public bool Takes(in Vector3D<double> feet) => Before(feet) < 0.0;

    /// <summary>How far someone with their feet at a point still has to go to get in (m).</summary>
    public double Before(in Vector3D<double> feet) => (feet + Lift - Near.Center).Length - Radius;

    /// <summary><see cref="Across"/> for a whole body, from its feet to its feet.</summary>
    public Vector3D<double> Carry(in Vector3D<double> feet, out Quaternion turn)
    {
        var there = Across(feet + Lift, out turn);
        return there - Vector3.Transform(Lift.ToFloat(), turn).ToDouble();
    }

    /// <summary>From someone's feet to the part of them that is level with the middle of the near mouth.</summary>
    public Vector3D<double> Lift => Vector3.Transform(Vector3.UnitY, Near.Facing).ToDouble() * Raise;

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

    /// <summary>How many times further away what is behind the near mouth seems for every metre in front of it.</summary>
    /// <param name="inside">Metres of throat on the way.</param>
    public double Spread(double inside, double after) => 1.0 + inside / Radius + after * (2.0 + inside / Radius) / Radius;

    /// <summary>How far away something seems that is <paramref name="after"/> past the far mouth, from <paramref name="before"/> in front of
    /// this one, with <paramref name="inside"/> of throat between them: a mouth makes everything behind it smaller, and so does the
    /// throat, in which light spreads as it does over a globe.</summary>
    public double Seems(double before, double inside, double after) => inside + after * (1.0 + inside / Radius) + before * Spread(inside, after);

    public double Seems(double before, double after) => Seems(before, Length, after);

    /// <summary>How far past the far mouth something can be to seem no more than <paramref name="far"/> away. Below 0 when the mouth itself
    /// is further than that.</summary>
    public double Reach(double far, double before) => (far - Seems(before, 0.0)) / (Seems(before, 1.0) - Seems(before, 0.0));

    /// <summary>How far away something seems, straight or through the one mouth that brings it nearest.</summary>
    /// <param name="through">From the side of <paramref name="from"/>. Whoever is in its throat already looks toward its far end.</param>
    public static double Apparent(IReadOnlyList<Wormhole> holes, in Vector3D<double> from, in Vector3D<double> to, out Wormhole? through)
    {
        double nearest = (to - from).Length;
        through = null;
        for (int i = 0; i < holes.Count; i++)
        {
            var hole = holes[i];
            double left = hole.Length, before = 0.0, after = 0.0;
            bool leaves = WormholeThroat.Holds(hole, from), stays = WormholeThroat.Holds(hole, to);
            if (leaves && stays) return (to - from).Length;
            if (leaves) left -= WormholeThroat.At(hole, from).Depth;
            else before = Math.Max(0.0, (from - hole.Near.Center).Length - hole.Radius);
            if (stays) left = WormholeThroat.At(hole, to).Depth;
            else after = Math.Max(0.0, (to - hole.Far.Center).Length - hole.Radius);
            if (before >= nearest) continue;
            double seems = hole.Seems(before, Math.Max(0.0, left), after);
            if (seems < nearest) (nearest, through) = (seems, hole);
        }
        return nearest;
    }

    /// <summary>Cuts a line into its straight pieces.</summary>
    /// <param name="most">Mouths it can go into.</param>
    public static List<LinePiece> Along(IReadOnlyList<Wormhole> holes, Vector3D<double> origin, Vector3 direction, float length, int most)
    {
        var pieces = new List<LinePiece>();
        var turned = Quaternion.Identity;
        float before = 0f;
        for (int n = 0; ;)
        {
            Quaternion turn;
            if (WormholeThroat.Around(holes, origin) is { } around)
            {
                var way = WormholeThroat.Follow(around, origin, direction, length);
                pieces.Add(new LinePiece(origin, way.Straight, way.Reach, before, turned) { Onward = way.Onward });
                if (way.Out is not { } mouth) return pieces;
                origin = WormholeThroat.Out(mouth, way.End, out turn);
                direction = way.Onward;
                length -= way.Length;
                before += way.Length;
            }
            else
            {
                Wormhole? into = null;
                double nearest = length;
                if (n < most)
                    foreach (var hole in holes)
                        if (hole.Meets(origin, direction, out double at) && at < nearest) (into, nearest) = (hole, at);
                pieces.Add(new LinePiece(origin, direction, (float)nearest, before, turned));
                if (into is not { } next) return pieces;
                n++;
                var on = origin + direction.ToDouble() * nearest;
                origin = next.HasThroat ? WormholeThroat.Into(next, on, out turn) : next.Across(on, out turn);
                length -= (float)nearest;
                before += (float)nearest;
            }
            direction = Vector3.Normalize(Vector3.Transform(direction, turn));
            turned = Quaternion.Normalize(turn * turned);
        }
    }
}
