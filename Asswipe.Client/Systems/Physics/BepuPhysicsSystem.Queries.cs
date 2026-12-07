using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Trees;

namespace Asswipe.Systems.Physics;

/// <summary>Result of <see cref="BepuPhysicsSystem.RaycastWorld"/>.</summary>
public struct WorldRayHit
{
    public float Distance;
    public Vector3 Normal;
    public CollidableReference Collidable;
}

/// <summary>
/// Scene queries for character movement (ground probes, wall-run and ledge checks). Only static geometry (terrain
/// chunks, level boxes) and, optionally, kinematic bodies are hit, so a character's own ragdoll bodies and loose props
/// never count as floor or wall.
/// </summary>
public sealed partial class BepuPhysicsSystem
{
    private struct ClosestHitHandler : IRayHitHandler
    {
        public bool IncludeKinematic;
        public float T;
        public Vector3 Normal;
        public CollidableReference Collidable;
        public bool Hit;

        public bool AllowTest(CollidableReference collidable) =>
            collidable.Mobility == CollidableMobility.Static || (IncludeKinematic && collidable.Mobility == CollidableMobility.Kinematic);

        public bool AllowTest(CollidableReference collidable, int childIndex) => true;

        public void OnRayHit(in RayData ray, ref float maximumT, float t, in Vector3 normal, CollidableReference collidable, int childIndex)
        {
            if (t >= maximumT) return;
            maximumT = t;
            T = t;
            Normal = normal;
            Collidable = collidable;
            Hit = true;
        }
    }

    /// <summary>
    /// Closest static (and optionally kinematic) hit along a ray. <paramref name="direction"/> must be normalised; the
    /// hit normal is unit length and faces the ray origin.
    /// </summary>
    public bool RaycastWorld(Vector3 origin, Vector3 direction, float maxDistance, out WorldRayHit hit, bool includeKinematic = false)
    {
        hit = default;
        var simulation = _physics?.Simulation;
        if (simulation == null || maxDistance <= 0f) return false;

        var handler = new ClosestHitHandler { IncludeKinematic = includeKinematic, T = float.MaxValue };
        simulation.RayCast(origin, direction, maxDistance, ref handler);
        if (!handler.Hit) return false;

        Vector3 n = handler.Normal.LengthSquared() > 1e-12f ? Vector3.Normalize(handler.Normal) : -direction;
        if (Vector3.Dot(n, direction) > 0f) n = -n;
        hit = new WorldRayHit { Distance = handler.T, Normal = n, Collidable = handler.Collidable };
        return true;
    }
}
