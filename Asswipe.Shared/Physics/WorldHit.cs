using System.Numerics;

namespace Asswipe.Shared.Physics;

/// <summary>Closest static-geometry hit of a world ray.</summary>
public struct WorldHit
{
    public float Distance;
    public Vector3 Normal;
    /// <summary>The entity whose collider was hit; <see cref="Entity.Null"/> when nobody claims it (terrain).</summary>
    public Entity Surface;
}

