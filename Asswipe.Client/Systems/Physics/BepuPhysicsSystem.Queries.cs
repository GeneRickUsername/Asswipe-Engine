using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using Asswipe.Shared.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Trees;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Scene queries for character movement (ground probes, wall-run and ledge checks). Only static geometry (terrain
/// chunks, level boxes) and, optionally, kinematic bodies are hit, so a character's own ragdoll bodies and loose props
/// never count as floor or wall.
/// </summary>
public sealed partial class BepuPhysicsSystem
{
    private readonly Dictionary<StaticHandle, Entity> _staticOwners = new();

    /// <summary>Records which entity a static collider belongs to, so a ray can tell what it hit.</summary>
    public void SetStaticOwner(StaticHandle handle, Entity owner) => _staticOwners[handle] = owner;

    /// <summary>The entity a static belongs to, or <see cref="Entity.Null"/>.</summary>
    public Entity OwnerOf(CollidableReference collidable) =>
        collidable.Mobility == CollidableMobility.Static && _staticOwners.TryGetValue(collidable.StaticHandle, out var owner) ? owner : Entity.Null;

    private readonly HashSet<StaticHandle> _piles = new();

    /// <summary>Marks a static as a heap of powder, for rays that look for the ground under it.</summary>
    public void MarkPile(StaticHandle handle) => _piles.Add(handle);

    private struct ClosestHitHandler : IRayHitHandler
    {
        /// <summary>Statics it goes through.</summary>
        public HashSet<StaticHandle>? Through;
        public bool IncludeKinematic;
        public float T;
        public Vector3 Normal;
        public CollidableReference Collidable;
        public bool Hit;

        public bool AllowTest(CollidableReference collidable) =>
            collidable.Mobility == CollidableMobility.Static ? Through?.Contains(collidable.StaticHandle) != true : (IncludeKinematic && collidable.Mobility == CollidableMobility.Kinematic);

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
    public bool RaycastWorld(Vector3D<double> origin, Vector3 direction, float maxDistance, out WorldRayHit hit, bool includeKinematic = false, bool underPiles = false)
    {
        hit = default;
        var simulation = _physics?.Simulation;
        if (simulation == null || !float.IsFinite(maxDistance) || maxDistance <= 0f) return false;
        if (!double.IsFinite(origin.X) || !double.IsFinite(origin.Y) || !double.IsFinite(origin.Z)) return false;
        if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || !float.IsFinite(direction.Z) || direction.LengthSquared() < 1e-12f) return false;
        Vector3 localOrigin = _physics!.Places.In(origin);
        if (!float.IsFinite(localOrigin.X) || !float.IsFinite(localOrigin.Y) || !float.IsFinite(localOrigin.Z)) return false;

        var handler = new ClosestHitHandler { IncludeKinematic = includeKinematic, Through = underPiles ? _piles : null, T = float.MaxValue };
        simulation.RayCast(localOrigin, direction, maxDistance, ref handler);
        if (!handler.Hit) return false;

        Vector3 n = handler.Normal.LengthSquared() > 1e-12f ? Vector3.Normalize(handler.Normal) : -direction;
        if (Vector3.Dot(n, direction) > 0f) n = -n;
        hit = new WorldRayHit { Distance = handler.T, Normal = n, Collidable = handler.Collidable };
        return true;
    }

    /// <summary>Result of <see cref="SweepSphere"/>.</summary>
    public struct SweepHit
    {
        public float Distance;
        public Vector3D<double> Point;
        public Vector3 Normal;
        public CollidableReference Collidable;
    }

    private struct ClosestSweepHandler : ISweepHitHandler
    {
        public int IgnoreGroup;
        public float MinBodyMass;
        public BepuPhysics.Bodies Bodies;
        public BodyCollisionGroups Groups;
        public float T;
        public Vector3 Point, Normal;
        public CollidableReference Collidable;
        public bool Hit;

        public bool AllowTest(CollidableReference collidable)
        {
            if (collidable.Mobility == CollidableMobility.Static) return true;
            var handle = collidable.BodyHandle;
            if (!Bodies.BodyExists(handle)) return false;
            if (IgnoreGroup != 0 && Groups.Get(handle) == IgnoreGroup) return false; // its own bodies
            float inv = Bodies[handle].LocalInertia.InverseMass;
            return inv <= 0f || 1f / inv >= MinBodyMass;
        }

        public bool AllowTest(CollidableReference collidable, int childIndex) => true;

        public void OnHit(ref float maximumT, float t, in Vector3 hitLocation, in Vector3 hitNormal, CollidableReference collidable)
        {
            if (t >= maximumT) return;
            maximumT = t;
            T = t; Point = hitLocation; Normal = hitNormal; Collidable = collidable; Hit = true;
        }

        public void OnHitAtZeroT(ref float maximumT, CollidableReference collidable)
        {
            // Already touching at the start: no usable contact point.
        }
    }

    /// <summary>
    /// Closest thing a sphere of <paramref name="radius"/> hits moving from <paramref name="origin"/> along the unit
    /// <paramref name="direction"/> for <paramref name="maxDistance"/>: statics, kinematic bodies, and dynamic bodies of at
    /// least <paramref name="minBodyMass"/> kg, never the bodies of collision group <paramref name="ignoreGroup"/>.
    /// </summary>
    public bool SweepSphere(Vector3D<double> origin, float radius, Vector3 direction, float maxDistance, float minBodyMass, int ignoreGroup, out SweepHit hit)
    {
        hit = default;
        var simulation = _physics?.Simulation;
        if (simulation == null || !float.IsFinite(maxDistance) || maxDistance <= 0f || !float.IsFinite(radius) || radius <= 0f) return false;
        if (!double.IsFinite(origin.X) || !double.IsFinite(origin.Y) || !double.IsFinite(origin.Z)) return false;
        if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || !float.IsFinite(direction.Z) || direction.LengthSquared() < 1e-12f) return false;
        Vector3 localOrigin = _physics!.Places.In(origin);
        if (!float.IsFinite(localOrigin.X) || !float.IsFinite(localOrigin.Y) || !float.IsFinite(localOrigin.Z)) return false;
        var handler = new ClosestSweepHandler
        {
            IgnoreGroup = ignoreGroup,
            MinBodyMass = minBodyMass,
            Bodies = simulation.Bodies,
            Groups = _physics!.CollisionGroups,
            T = float.MaxValue
        };
        var sphere = new Sphere(radius);
        simulation.Sweep(sphere, new RigidPose(localOrigin), new BodyVelocity(direction), maxDistance, _physics.BufferPool, ref handler);
        if (!handler.Hit) return false;
        Vector3 n = handler.Normal.LengthSquared() > 1e-12f ? Vector3.Normalize(handler.Normal) : -direction;
        if (Vector3.Dot(n, direction) > 0f) n = -n;
        hit = new SweepHit { Distance = handler.T, Point = _physics.Places.Out(handler.Point), Normal = n, Collidable = handler.Collidable };
        return true;
    }
}

