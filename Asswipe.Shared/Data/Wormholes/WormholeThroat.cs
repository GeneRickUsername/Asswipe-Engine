using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Wormholes;

/// <summary>A place in a throat, as someone sees it who came in by the near end.</summary>
/// <param name="Side">To their right (m). Half of the way around from the middle, on either side, is the same place.</param>
/// <param name="Up">Over the floor (m).</param>
/// <param name="Depth">Past the near end (m).</param>
public readonly record struct ThroatPlace(double Side, double Up, double Depth);

/// <summary>What becomes of a line in a throat.</summary>
/// <param name="Straight">The way to where it ends, in the throat's flat space, and how far that is.</param>
/// <param name="Length">How long the line itself is until there.</param>
/// <param name="End">Where it ends.</param>
/// <param name="Onward">Which way it goes there.</param>
/// <param name="Out">The mouth it leaves by, seen from outside of it. Null when it ends in the throat.</param>
public readonly record struct ThroatLine(Vector3 Straight, float Reach, float Length, Vector3D<double> End, Vector3 Onward, Wormhole? Out);

/// <summary>
/// The space between the two mouths of a wormhole. Across it is the surface of a ball as big as the mouths, and that ball is drawn
/// out along a fourth direction, the depth. So whoever walks to the side comes back to where they were, and light runs around it
/// in circles. Bodies are small next to that ball: for them the throat is laid out flat, in a space of its own, with a floor where
/// the floors of both sides meet the mouths: at the ball's equator, or below it when the mouths are raised. Lines keep to the ball.
/// </summary>
public static class WormholeThroat
{
    /// <summary>How far past its ends and its sides the flat space still counts as the throat (m).</summary>
    public const double Margin = 4.0;
    /// <summary>A line that hits the floor goes on for this long (m), so that whatever looks for a floor finds it.</summary>
    private const float Under = 0.1f;

    /// <summary>Once around (m).</summary>
    public static double AroundLength(in Wormhole hole) => Math.Tau * hole.Radius;

    /// <summary>From the floor to straight overhead (m), where all ways up meet.</summary>
    public static double Top(in Wormhole hole) => (Math.PI / 2.0 + Sunk(hole)) * hole.Radius;

    /// <summary>How far under the ball's equator the floor is, as an angle.</summary>
    public static double Sunk(in Wormhole hole) => Math.Asin(Math.Clamp(hole.Raise / hole.Radius, 0.0, 0.95));

    public static ThroatPlace At(in Wormhole hole, in Vector3D<double> point)
    {
        var off = point - hole.Throat;
        double way = hole.Flipped ? -1.0 : 1.0;
        return new ThroatPlace(off.X * way, off.Y, hole.Length / 2.0 - off.Z * way);
    }

    public static Vector3D<double> PointAt(in Wormhole hole, in ThroatPlace place)
    {
        double way = hole.Flipped ? -1.0 : 1.0;
        return hole.Throat + new Vector3D<double>(place.Side * way, place.Up, (hole.Length / 2.0 - place.Depth) * way);
    }

    public static bool Holds(in Wormhole hole, in Vector3D<double> point)
    {
        if (!hole.HasThroat) return false;
        var off = point - hole.Throat;
        return Math.Abs(off.Z) < hole.Length / 2.0 + Margin && Math.Abs(off.X) < AroundLength(hole) / 2.0 + Margin && Math.Abs(off.Y) < Top(hole) + Margin;
    }

    /// <summary>The wormhole whose throat a point is in.</summary>
    public static Wormhole? Around(IReadOnlyList<Wormhole> holes, in Vector3D<double> point)
    {
        for (int i = 0; i < holes.Count; i++) if (Holds(holes[i], point)) return holes[i];
        return null;
    }

    /// <summary>Where a point at the near mouth is in the throat, as deep as it is inside the sphere, and how something there gets
    /// turned. The floor holds up whatever comes from below it.</summary>
    public static Vector3D<double> Into(in Wormhole hole, in Vector3D<double> point, out Quaternion turn)
    {
        var out3 = point - hole.Near.Center;
        double length = out3.Length;
        Vector3 normal = length > 1e-9 ? Vector3.Normalize(Vector3.Transform((out3 / length).ToFloat(), Quaternion.Conjugate(hole.Near.Facing))) : Vector3.UnitZ;
        var (side, up) = OnFloor(hole, normal);
        turn = Quaternion.Normalize(Way(hole) * Quaternion.Conjugate(Basis(hole, side, up)) * Quaternion.Conjugate(hole.Near.Facing));
        return PointAt(hole, new ThroatPlace(side, Math.Max(0.0, up), hole.Radius - length));
    }

    /// <summary>Where a point in the throat is outside its near mouth.</summary>
    public static Vector3D<double> Out(in Wormhole hole, in Vector3D<double> point, out Quaternion turn)
    {
        var place = At(hole, point);
        turn = Quaternion.Normalize(hole.Near.Facing * Basis(hole, place.Side, place.Up) * Quaternion.Conjugate(Way(hole)));
        return hole.Near.Center + Vector3.Normalize(Vector3.Transform(Normal(hole, place.Side, place.Up), hole.Near.Facing)).ToDouble() * (hole.Radius - place.Depth);
    }

    /// <summary><see cref="Into"/> for a whole body, from its feet to its feet: people stay upright (<see cref="Wormhole.Takes"/>).</summary>
    public static Vector3D<double> Enter(in Wormhole hole, in Vector3D<double> feet, out Quaternion turn)
    {
        var place = At(hole, Into(hole, feet + hole.Lift, out turn));
        return PointAt(hole, place with { Up = Math.Max(0.0, place.Up - Sunk(hole) * hole.Radius) });
    }

    /// <summary><see cref="Out"/> for a whole body.</summary>
    public static Vector3D<double> Leave(in Wormhole hole, in Vector3D<double> feet, out Quaternion turn)
    {
        var place = At(hole, feet);
        return Out(hole, PointAt(hole, place with { Up = place.Up + Sunk(hole) * hole.Radius }), out turn) - hole.Lift;
    }

    /// <summary>Follows a line around the ball to an end of the throat, to its floor, or as far as it is long.</summary>
    public static ThroatLine Follow(in Wormhole hole, in Vector3D<double> origin, Vector3 direction, float length)
    {
        var place = At(hole, origin);
        Vector3 local = Vector3.Transform(direction, Way(hole)); // half a turn is its own opposite
        var (right, north) = Tangents(hole, place.Side, place.Up);
        Vector3 on = Normal(hole, place.Side, place.Up), along = right * local.X + north * local.Y;
        double inward = -local.Z, around = along.Length();
        if (around > 1e-6) along /= (float)around;

        double left = length;
        bool leaves = false, falls = false;
        double toEnd = inward > 1e-9 ? (hole.Length - place.Depth) / inward : inward < -1e-9 ? place.Depth / -inward : double.PositiveInfinity;
        if (toEnd < left) (left, leaves) = (Math.Max(0.0, toEnd), true);
        if (around > 1e-6)
        {
            // Its height goes up and down like a wave. It never gets to a sunken floor when it runs flatter than that.
            double floor = -Math.Sin(Sunk(hole)), high = Math.Sqrt(on.Y * on.Y + along.Y * along.Y);
            double angle = high < 1e-5 || high < -floor ? double.PositiveInfinity : Math.Max(0.0, Math.Atan2(along.Y, on.Y) + Math.Acos(floor / high));
            double toFloor = angle * hole.Radius / around;
            if (toFloor < left) (left, leaves, falls) = (toFloor, false, true);
        }
        float turned = (float)(left * around / hole.Radius), cos = MathF.Cos(turned), sin = MathF.Sin(turned);
        Vector3 there = Vector3.Normalize(on * cos + along * sin), onward = along * cos - on * sin;
        var (side, up) = OnFloor(hole, there);
        double once = AroundLength(hole);
        side += Math.Round((place.Side - side) / once) * once;
        var end = PointAt(hole, new ThroatPlace(side, falls ? 0.0 : Math.Max(0.0, up), place.Depth + inward * left));
        (right, north) = Tangents(hole, side, up);
        Vector3 goes = Vector3.Normalize(Vector3.Transform(new Vector3((float)(Vector3.Dot(onward, right) * around), (float)(Vector3.Dot(onward, north) * around), local.Z), Way(hole)));

        var straight = end - origin;
        double reach = straight.Length;
        Vector3 toward = reach > 1e-6 ? (straight / reach).ToFloat() : direction;
        return new ThroatLine(toward, (float)reach + (falls ? Under : 0f), (float)left, end, goes, !leaves ? null : inward > 0.0 ? hole.Back : hole);
    }

    /// <summary>From how someone sees it who came by the near end to how it lies.</summary>
    private static Quaternion Way(in Wormhole hole) => hole.Flipped ? new Quaternion(0f, 1f, 0f, 0f) : Quaternion.Identity;

    /// <summary>The fronts of both mouths lie a quarter of the way around from the middle, one on each side.</summary>
    private static (double Side, double Up) OnFloor(in Wormhole hole, Vector3 normal) =>
        (Math.IEEERemainder(Math.Atan2(normal.X, normal.Z) - Math.PI / 2.0, Math.Tau) * hole.Radius, (Math.Asin(Math.Clamp(normal.Y, -1f, 1f)) + Sunk(hole)) * hole.Radius);

    private static (double Around, double Up) Angles(in Wormhole hole, double side, double up) => (side / hole.Radius + Math.PI / 2.0, Math.Clamp(up / hole.Radius - Sunk(hole), -1.55, 1.55));

    /// <summary>The spot on the near sphere, as the mouth sees it.</summary>
    private static Vector3 Normal(in Wormhole hole, double side, double up)
    {
        var (around, high) = Angles(hole, side, up);
        return new Vector3((float)(Math.Sin(around) * Math.Cos(high)), (float)Math.Sin(high), (float)(Math.Cos(around) * Math.Cos(high)));
    }

    private static (Vector3 Right, Vector3 Up) Tangents(in Wormhole hole, double side, double up)
    {
        var (around, high) = Angles(hole, side, up);
        return (new Vector3((float)Math.Cos(around), 0f, (float)-Math.Sin(around)), new Vector3((float)(-Math.Sin(around) * Math.Sin(high)), (float)Math.Cos(high), (float)(-Math.Cos(around) * Math.Sin(high))));
    }

    /// <summary>Turns the throat's right, up and way back to those of a spot on the sphere.</summary>
    private static Quaternion Basis(in Wormhole hole, double side, double up)
    {
        var (right, north) = Tangents(hole, side, up);
        var normal = Normal(hole, side, up);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(right.X, right.Y, right.Z, 0f, north.X, north.Y, north.Z, 0f, normal.X, normal.Y, normal.Z, 0f, 0f, 0f, 0f, 1f));
    }
}
