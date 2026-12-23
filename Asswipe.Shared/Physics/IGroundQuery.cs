using System.Numerics;

namespace Asswipe.Shared.Physics;

/// <summary>Ray queries against the ground of planets, the same on the client and the server. <see cref="IWorldQuery"/> uses it.</summary>
public interface IGroundQuery
{
    /// <param name="direction">A unit vector.</param>
    bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out WorldHit hit);
}
