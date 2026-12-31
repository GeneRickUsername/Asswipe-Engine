using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>Tells from how a ship moved a moment ago, and how it moves now, that something stopped it.</summary>
public static class ShipCrash
{
    /// <summary>How fast (m/s) a point of the hull was going the way it was stopped in. 0 when it only sped up, or was pushed off from rest.</summary>
    /// <param name="point">From the ship's middle, in its own axes.</param>
    /// <param name="into">The way it was stopped in, in the space around it.</param>
    public static double SpeedLost(in ShipMotion before, in ShipMotion now, in Vector3D<double> point, out Vector3D<double> into)
    {
        var was = before.VelocityAt(point);
        var lost = was - now.VelocityAt(point);
        double amount = lost.Length;
        into = amount > 1e-9 ? lost / amount : default;
        return Math.Clamp(Vector3D.Dot(was, into), 0.0, amount);
    }
}
