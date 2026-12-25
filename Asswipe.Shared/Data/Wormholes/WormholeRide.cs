using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Wormholes;

/// <summary>
/// How something stiff and bigger than a person goes through a wormhole: all of it at once, turned as the spot on the ground under its
/// middle is, so that it stays level and as high over the floor as it was. "Foot" is that spot, or right over it.
/// </summary>
public static class WormholeRide
{
    /// <summary>The way on from where a foot is, seen from the near side: into the mouth, or out of the throat by it. Null when it stays.</summary>
    public static SpacePose? Next(in Wormhole hole, in Vector3D<double> foot) =>
        IsPast(hole, foot, WormholeThroat.Holds(hole, foot)) ? Way(hole, foot) : null;

    /// <summary>Where a point of it really is, when that is past the mouth and its foot isn't: what is solid there is what it runs into.</summary>
    public static SpacePose? Ahead(in Wormhole hole, in Vector3D<double> foot, in Vector3D<double> point)
    {
        bool inside = WormholeThroat.Holds(hole, foot);
        return IsPast(hole, point, inside) && !IsPast(hole, foot, inside) ? Way(hole, foot) : null;
    }

    /// <summary>Out of the throat by the near end, wherever in it the foot is, to <paramref name="off"/> metres before the mouth.</summary>
    public static SpacePose Out(in Wormhole hole, in Vector3D<double> foot, double off)
    {
        var moved = WormholeThroat.PointAt(hole, WormholeThroat.At(hole, foot) with { Depth = -off });
        return new SpacePose(moved - foot, Quaternion<double>.Identity).Then(Way(hole, moved));
    }

    /// <summary>Past the mouth, as far up as the ball reaches over the floor.</summary>
    private static bool IsPast(in Wormhole hole, in Vector3D<double> point, bool inside)
    {
        if (inside) return WormholeThroat.At(hole, point).Depth < 0.0;
        var level = OnFloor(hole, point, out double high);
        return Math.Abs(high) < hole.Radius && hole.Takes(level);
    }

    private static SpacePose Way(in Wormhole hole, in Vector3D<double> foot)
    {
        Vector3D<double> from, to;
        Quaternion turn;
        if (WormholeThroat.Holds(hole, foot))
        {
            from = WormholeThroat.PointAt(hole, WormholeThroat.At(hole, foot) with { Up = 0.0 });
            to = WormholeThroat.Leave(hole, from, out turn);
        }
        else
        {
            from = OnFloor(hole, foot, out _);
            to = hole.HasThroat ? WormholeThroat.Enter(hole, from, out turn) : hole.Carry(from, out turn);
        }
        var turned = Quaternion<double>.Normalize(turn.ToDouble());
        return new SpacePose(to - Vector3D.Transform(from, turned), turned);
    }

    /// <summary>The spot right under (or over) a point on the floor that the mouth stands in.</summary>
    private static Vector3D<double> OnFloor(in Wormhole hole, in Vector3D<double> point, out double high)
    {
        var up = Vector3D.Normalize(Vector3D.Transform(Vector3D<double>.UnitY, hole.Near.Facing.ToDouble()));
        high = Vector3D.Dot(point - hole.Near.Center, up) + hole.Raise;
        return point - up * high;
    }
}
