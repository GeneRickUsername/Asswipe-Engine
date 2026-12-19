using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Trees;
using Asswipe.Shared.Physics;

namespace Asswipe.Systems.Physics;

/// <summary>Result of <see cref="BepuPhysicsSystem.RaycastWorld"/>.</summary>
public struct WorldRayHit
{
    public float Distance;
    public Vector3 Normal;
    public CollidableReference Collidable;
}

