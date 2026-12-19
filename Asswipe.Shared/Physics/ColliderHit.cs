using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Physics;

/// <summary>Result of an analytic ray/sweep test against a bone collider.</summary>
public struct ColliderHit
{
    /// <summary>Distance along the (normalised) ray.</summary>
    public float Distance;
    public Vector3D<double> Point;
    /// <summary>Outward surface normal at the hit (world).</summary>
    public Vector3 Normal;
}

