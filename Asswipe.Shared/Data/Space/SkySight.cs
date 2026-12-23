using System.Numerics;
using Asswipe.Shared.Prototypes.Space;

namespace Asswipe.Shared.Data.Space;

/// <summary>Something in the sky as a map sees it.</summary>
/// <param name="Direction">Toward it, in the map's axes.</param>
/// <param name="Distance">To its middle (m).</param>
/// <param name="Turned">From its own axes to the map's.</param>
public readonly record struct SkySight(SkyBody Body, Vector3 Direction, double Distance, Quaternion Turned)
{
    /// <summary>Half of how wide it looks (radians).</summary>
    public double Radius => Math.Asin(Math.Min(1.0, Body.Radius * 1000.0 / Distance));
}
