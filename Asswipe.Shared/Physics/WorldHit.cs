using System.Numerics;

namespace Asswipe.Shared.Physics;

/// <summary>Closest static-geometry hit of a world ray.</summary>
public struct WorldHit
{
    public float Distance;
    public Vector3 Normal;
    /// <summary>The entity whose collider was hit; <see cref="Entity.Null"/> when nobody claims it (terrain).</summary>
    public Entity Surface;
    /// <summary>Child space that supplied this collider. Zero for the surrounding world.</summary>
    public int HitSlot;
}

