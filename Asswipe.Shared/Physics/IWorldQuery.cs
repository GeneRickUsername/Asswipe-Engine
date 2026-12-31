using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Ray queries against static level geometry, shared by character movement, the aim rig and weapons so the same code runs
/// on the client (Bepu statics: terrain chunks, map boxes) and on the dedicated server (no Bepu: map boxes analytically).
/// <see cref="Core.WorldQuery"/> holds the active provider. Where a ray starts is in doubles, so it is as exact far from the middle of
/// the coordinates as near it.
/// </summary>
public interface IWorldQuery
{
    // False only when no static ray inside this box can hit.
    bool MayHitStatic(Vector3D<double> center, Vector3 half) => true;

    bool RaycastWorld(Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit);

    /// <summary>The same, but straight through heaps of powder to what they lie on.</summary>
    bool RaycastUnderPiles(Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit) => RaycastWorld(origin, direction, maxDistance, out hit);
}

/// <summary>For whoever only has a rounded place to start from.</summary>
public static class WorldQueryExtensions
{
    public static bool RaycastWorld(this IWorldQuery world, Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit) =>
        world.RaycastWorld(origin.ToDouble(), direction, maxDistance, out hit);

    public static bool RaycastUnderPiles(this IWorldQuery world, Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit) =>
        world.RaycastUnderPiles(origin.ToDouble(), direction, maxDistance, out hit);
}
