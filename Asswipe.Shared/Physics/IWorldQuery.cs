using System.Numerics;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Ray queries against static level geometry, shared by character movement, the aim rig and weapons so the same code runs
/// on the client (Bepu statics: terrain chunks, map boxes) and on the dedicated server (no Bepu: map boxes analytically).
/// <see cref="Core.WorldQuery"/> holds the active provider.
/// </summary>
public interface IWorldQuery
{
    bool RaycastWorld(Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit);

    /// <summary>The same, but straight through heaps of powder to what they lie on.</summary>
    bool RaycastUnderPiles(Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit) => RaycastWorld(origin, direction, maxDistance, out hit);
}

