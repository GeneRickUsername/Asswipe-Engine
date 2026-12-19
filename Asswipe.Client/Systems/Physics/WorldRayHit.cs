using System.Numerics;
using BepuPhysics.Collidables;

namespace Asswipe.Systems.Physics;

/// <summary>Result of <see cref="BepuPhysicsSystem.RaycastWorld"/>.</summary>
public struct WorldRayHit
{
    public float Distance;
    public Vector3 Normal;
    public CollidableReference Collidable;
}

