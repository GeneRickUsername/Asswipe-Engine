using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Physics;

/// <summary>Ray queries against the ground of planets, the same on the client and the server. <see cref="IWorldQuery"/> uses it.</summary>
public interface IGroundQuery
{
    /// <param name="direction">A unit vector.</param>
    bool Raycast(in Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldHit hit);
}
