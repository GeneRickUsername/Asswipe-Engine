using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>
/// What all the other bodies of a solar system do at one moment to something near one of them, beside the pull of that one. Never
/// changes, so any thread may ask.
/// </summary>
/// <param name="falls">What the body itself speeds up by along its path (m/s^2). Whatever is counted from its middle doesn't notice that part.</param>
/// <param name="others">From the middle of the body to theirs, in the system's axes, with their Mu (m^3/s^2) and radius (m).</param>
public sealed class OtherPulls(Vector3D<double> falls, (Vector3D<double> At, double Mu, double Radius)[] others)
{
    /// <summary>Metres per second squared, in the system's axes.</summary>
    /// <param name="from">From the middle of the body, in the same axes.</param>
    public Vector3D<double> At(in Vector3D<double> from)
    {
        var pull = -falls;
        foreach (var other in others) pull += Of(other.Mu, other.Radius, from - other.At);
        return pull;
    }

    /// <summary>The pull of one body. Under its surface less and less of it is below.</summary>
    public static Vector3D<double> Of(double mu, double radius, in Vector3D<double> from) =>
        Math.Max(from.Length, radius) is > 0.0 and var distance ? from * (-mu / (distance * distance * distance)) : default;
}
