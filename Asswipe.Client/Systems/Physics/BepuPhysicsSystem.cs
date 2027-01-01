using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Owns the Bepu simulation step and the RigidBodyComponent <-> body sync. Ragdoll bodies and joints are created through
/// the API in BepuPhysicsSystem.Ragdoll.cs (driven by RagdollSystem), and are not RigidBodyComponent entities: their poses
/// are written back into bone transforms by RagdollPoseWritebackSystem instead of the sync pass below.
/// </summary>
public sealed partial class BepuPhysicsSystem : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;

    private readonly QueryDescription _physicsInitQueryDesc = new QueryDescription()
        .WithAll<RigidBodyComponent, TransformComponent>();

    private readonly QueryDescription _physicsUpdateQueryDesc = new QueryDescription()
        .WithAll<RigidBodyComponent, TransformComponent>();

    private readonly QueryDescription _staticColliderQueryDesc = new QueryDescription()
        .WithAll<ColliderSetComponent, TransformComponent>()
        .WithNone<RigidBodyComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Physics;

    /// <summary>Simulation step length (s). Frames step the simulation 0..<see cref="MaxStepsPerFrame"/> times.</summary>
    public const float FixedStep = 1f / 60f;

    /// <summary>Upper bound on steps per frame; time beyond it is dropped (slow motion instead of a spiral of death).</summary>
    public const int MaxStepsPerFrame = 2;
    public int DroppedSteps { get; private set; }

    [Dependency] private Spaces.PhysicsProxySystem _proxies = default!;
    private float _accumulator;

    /// <summary>Simulated time the next <see cref="Update"/> will advance for a frame of <paramref name="deltaTime"/> (0 when it will not step).</summary>
    public float PeekStepTime(float deltaTime)
    {
        if (deltaTime <= 0f) return 0f;
        int steps = Math.Min(MaxStepsPerFrame, (int)((_accumulator + deltaTime) / FixedStep));
        return steps * FixedStep;
    }

    private int TakeSteps(float deltaTime)
    {
        _accumulator += deltaTime;
        int steps = (int)(_accumulator / FixedStep);
        // Discard excess whole steps, retaining the fractional phase. Never repay overload next frame.
        _accumulator -= steps * FixedStep;
        int cap = deltaTime > 0.025f ? 1 : MaxStepsPerFrame;
        DroppedSteps = Math.Max(0, steps - cap);
        return Math.Min(steps, cap);
    }

    public override void RegisterSystem()
    {
        // Character movement, the aim rig and weapons ray-cast static geometry through Core.WorldQuery (shared code);
        // on the client that is this simulation's statics (terrain chunks and map boxes).
        Core.WorldQuery = new BepuWorldQuery(this);
    }

    private sealed class BepuWorldQuery : IWorldQuery
    {
        private readonly BepuPhysicsSystem _bepu;
        public BepuWorldQuery(BepuPhysicsSystem bepu) => _bepu = bepu;

        private struct AnyStatic : BepuUtilities.IBreakableForEach<CollidableReference>
        {
            public bool Found;
            public bool LoopBody(CollidableReference hit)
            {
                Found |= hit.Mobility == CollidableMobility.Static;
                return !Found;
            }
        }

        public bool MayHitStatic(Vector3D<double> center, Vector3 half)
        {
            if (_bepu._physics is not { } physics) return true;
            var at = physics.Places.In(center);
            var query = new AnyStatic();
            physics.Simulation.BroadPhase.GetOverlaps(at - half, at + half, ref query);
            return query.Found || _bepu.Core.Ground?.MayHitGround(center, half) == true;
        }

        public bool RaycastWorld(Vector3D<double> origin, System.Numerics.Vector3 direction, float maxDistance, out WorldHit hit) => Cast(origin, direction, maxDistance, out hit, underPiles: false);

        public bool RaycastUnderPiles(Vector3D<double> origin, System.Numerics.Vector3 direction, float maxDistance, out WorldHit hit) => Cast(origin, direction, maxDistance, out hit, underPiles: true);

        private bool Cast(Vector3D<double> origin, System.Numerics.Vector3 direction, float maxDistance, out WorldHit hit, bool underPiles)
        {
            bool ok = _bepu.RaycastWorld(origin, direction, maxDistance, out var h, underPiles: underPiles);
            Entity surface = ok ? _bepu.OwnerOf(h.Collidable) : Entity.Null;
            hit = new WorldHit { Distance = h.Distance, Normal = h.Normal, Surface = surface };
            // GroundColliderSystem already streams exact planet terrain triangles as ownerless Bepu statics near every
            // character/body: if Bepu already hit an ownerless terrain mesh, skip the expensive PlanetGround noise march!
            if (ok && surface == Entity.Null) return true;
            if (maxDistance <= 0f || direction.LengthSquared() < 1e-12f || _bepu.Core.Ground is not { } ground
                || !ground.Raycast(origin, System.Numerics.Vector3.Normalize(direction), ok ? h.Distance : maxDistance, out var below)) return ok;
            hit = below;
            return true;
        }
    }

    private readonly List<Entity> _dirtyScratch = new();

    [Event]
    public void OnEntityBeforeDeleted(ref EntityBeforeDeletedEvent ev)
    {
        var e = ev.Entity;
        if (e.Has<ColliderSetComponent>())
        {
            var set = e.Get<ColliderSetComponent>();
            if (set.StaticCreated)
            {
                RemoveStatic(set.StaticHandle);
                set.StaticCreated = false;
                SetComponent(e, set);
            }
        }
        if (e.Has<RigidBodyComponent>())
        {
            var body = e.Get<RigidBodyComponent>();
            if (body.IsCreated && _physics.Simulation.Bodies.BodyExists(body.Handle))
            {
                _physics.Simulation.Bodies.Remove(body.Handle);
                body.IsCreated = false;
                SetComponent(e, body);
            }
        }
    }

    [Event]
    public void OnColliderSetRemoved(ref ComponentRemovedEvent ev)
    {
        if (ev.ComponentType != typeof(ColliderSetComponent) || !ev.Entity.Has<ColliderSetComponent>()) return;
        var set = ev.Entity.Get<ColliderSetComponent>();
        if (!set.StaticCreated) return;
        RemoveStatic(set.StaticHandle);
        set.StaticCreated = false;
        SetComponent(ev.Entity, set);
    }

    [Event]
    public void OnDestroy(ref ComponentRemovedEvent ev)
    {
        if (ev.ComponentType != typeof(RigidBodyComponent) || !ev.Entity.Has<RigidBodyComponent>())
            return;

        var body = ev.Entity.Get<RigidBodyComponent>();
        if (body.IsCreated && _physics.Simulation.Bodies.BodyExists(body.Handle))
        {
            _physics.Simulation.Bodies.Remove(body.Handle);
            body.IsCreated = false;
            SetComponent(ev.Entity, body);
        }
    }

    public int StepsLastFrame { get; private set; }
    public int ActiveBodies { get; private set; }
    public double SolverMs { get; private set; }
    public double CallbackMs { get; private set; }
    public double ProxyMs { get; private set; }

    public override void Update(float deltaTime)
    {
        // =========================================================================
        // 1. INITIALIZATION PASS (Handles uncreated rigidbodies on load/spawn)
        // =========================================================================
        Core.World.Query(in _physicsInitQueryDesc, (Entity entity, ref RigidBodyComponent body, ref TransformComponent transform) =>
        {
            if (body.IsCreated) return;

            float mass = body.Mass > 0f ? body.Mass : 1f;
            float speculativeMargin = body.SpeculativeMargin > 0f ? body.SpeculativeMargin : 0.05f;
            var place = new WorldPose(transform.Position, transform.Rotation);
            var pose = _physics.Places.In(place);

            if (body.ShapeKind == RigidBodyShapeKind.Compound)
            {
                // Several shapes from the entity's collider set in one compound body.
                var set = entity.Has<ColliderSetComponent>() ? Proto.TryIndex<ColliderSetPrototype>(entity.Get<ColliderSetComponent>().Set) : null;
                if (set == null || set.Colliders.Count == 0) return;
                body.Handle = AddCompoundBody(set, place, transform.Scale, body.MotionKind == RigidBodyMotionKind.Kinematic, speculativeMargin, out body.CenterOfMass);
                body.IsCreated = true;
                return;
            }

            BodyDescription bodyDescription = CreateBodyDescription(ref body, pose, mass, speculativeMargin);

            body.Handle = _physics.Simulation.Bodies.Add(bodyDescription);
            _physics.Places.Put(body.Handle, place);
            body.IsCreated = true;
        });

        // Static meshes: a collider set with no rigid body becomes one static compound collider.
        Core.World.Query(in _staticColliderQueryDesc, (Entity entity, ref ColliderSetComponent set, ref TransformComponent transform) =>
        {
            if (set.StaticCreated) return;
            var proto = Proto.TryIndex<ColliderSetPrototype>(set.Set);
            if (proto == null || proto.Colliders.Count == 0) return;
            set.StaticHandle = AddStaticCollider(proto, transform.Position, transform.Rotation, transform.Scale);
            set.StaticCreated = true;
            SetStaticOwner(set.StaticHandle, entity);
        });

        // =========================================================================
        // 2. PHYSICS EXECUTION & SYNC PASS
        // =========================================================================
        StepsLastFrame = DroppedSteps = 0;
        SolverMs = CallbackMs = ProxyMs = 0;
        ActiveBodies = _physics.Simulation.Bodies.ActiveSet.Count;
        if (deltaTime <= 0f) return;

        // Fixed timestep: ragdoll joints and contacts are only stable with a bounded step, whatever the frame rate.
        int steps = StepsLastFrame = TakeSteps(deltaTime);
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        if (steps == 0) return;
        try
        {
            _proxies.Attach(steps * FixedStep);
            for (int i = 0; i < steps; i++)
            {
                long before = System.Diagnostics.Stopwatch.GetTimestamp();
                _physics.Update(FixedStep);
                SolverMs += _physics.LastSolverMs;
                CallbackMs += System.Diagnostics.Stopwatch.GetElapsedTime(before).TotalMilliseconds - _physics.LastSolverMs;
                _proxies.CheckImpacts();
            }
        }
        finally { _proxies.Detach(); }
        ProxyMs = Math.Max(0, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds - SolverMs - CallbackMs);

        _dirtyScratch.Clear();
        Core.World.Query(in _physicsUpdateQueryDesc, (Entity entity, ref RigidBodyComponent body, ref TransformComponent transform) =>
        {
            if (!body.IsCreated) return;

            BodyReference bodyRef = _physics.Simulation.Bodies[body.Handle];

            // Skip syncing asleep bodies to avoid unnecessary dirty flags
            if (!bodyRef.Awake && body.MotionKind == RigidBodyMotionKind.Dynamic)
                return;

            // Compound bodies sit at their centre of mass; the entity origin is that point moved back.
            transform.Position = _physics.Places.Of(body.Handle).Position - Vector3.Transform(body.CenterOfMass, bodyRef.Pose.Orientation).ToDouble();
            transform.Rotation = bodyRef.Pose.Orientation;

            if (!entity.Has<TransformDirtyComponent>())
                _dirtyScratch.Add(entity);
        });
        foreach (var entity in _dirtyScratch)
            if (entity.IsAlive() && !entity.Has<TransformDirtyComponent>())
                AddComponent(entity, new TransformDirtyComponent());
    }

    private BodyDescription CreateBodyDescription(
        ref RigidBodyComponent body,
        RigidPose pose,
        float mass,
        float speculativeMargin)
    {
        Vector3 dims = body.Dimensions;

        switch (body.ShapeKind)
        {
            case RigidBodyShapeKind.Sphere:
            {
                float radius = dims.X > 0f ? dims.X : 0.5f;
                body.Dimensions = new Vector3(radius, 0f, 0f);
                var shape = new Sphere(radius);
                return BuildDescriptionForShape(shape, pose, mass, speculativeMargin, body.MotionKind);
            }

            case RigidBodyShapeKind.Cylinder:
            {
                float radius = dims.X > 0f ? dims.X : 0.5f;
                float length = dims.Y > 0f ? dims.Y : 1f;
                body.Dimensions = new Vector3(radius, length, 0f);
                var shape = new Cylinder(radius, length);
                return BuildDescriptionForShape(shape, pose, mass, speculativeMargin, body.MotionKind);
            }

            case RigidBodyShapeKind.Capsule:
            {
                float radius = dims.X > 0f ? dims.X : 0.3f;
                float length = dims.Y > 0f ? dims.Y : 1f;
                body.Dimensions = new Vector3(radius, length, 0f);
                var shape = new Capsule(radius, length);
                return BuildDescriptionForShape(shape, pose, mass, speculativeMargin, body.MotionKind);
            }

            case RigidBodyShapeKind.Box:
            default:
            {
                float width = dims.X > 0f ? dims.X : 1f;
                float height = dims.Y > 0f ? dims.Y : 1f;
                float depth = dims.Z > 0f ? dims.Z : 1f;
                body.Dimensions = new Vector3(width, height, depth);
                var shape = new Box(width, height, depth);
                return BuildDescriptionForShape(shape, pose, mass, speculativeMargin, body.MotionKind);
            }
        }
    }

    private BodyDescription BuildDescriptionForShape<TShape>(
        TShape shape,
        RigidPose pose,
        float mass,
        float speculativeMargin,
        RigidBodyMotionKind motionKind)
        where TShape : unmanaged, IConvexShape
    {
        TypedIndex shapeIndex = _physics.Simulation.Shapes.Add(shape);
        // Small and fast things look along their whole way, or they would pass through a thin wall in one step.
        var collidable = new CollidableDescription(shapeIndex, 0f, speculativeMargin, ContinuousDetection.Continuous());
        var activity = BodyDescription.GetDefaultActivity(shape);

        if (motionKind == RigidBodyMotionKind.Kinematic)
            return BodyDescription.CreateKinematic(pose, collidable, activity);

        BodyInertia inertia = shape.ComputeInertia(mass);
        return BodyDescription.CreateDynamic(pose, inertia, collidable, activity);
    }
}