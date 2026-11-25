using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Systems.Physics;

public sealed partial class BepuPhysicsSystem : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;

    private readonly QueryDescription _physicsInitQueryDesc = new QueryDescription()
        .WithAll<RigidBodyComponent, TransformComponent>();

    private readonly QueryDescription _physicsUpdateQueryDesc = new QueryDescription()
        .WithAll<RigidBodyComponent, TransformComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Physics;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    [Event]
    public void OnDestroy(ref ComponentRemovedEvent ev)
    {
        if (ev.ComponentType != typeof(RigidBodyComponent) || !ev.Entity.Has<RigidBodyComponent>())
            return;

        var body = ev.Entity.Get<RigidBodyComponent>();
        if (body.IsCreated || _physics.Simulation.Bodies.BodyExists(body.Handle))
        {
            _physics.Simulation.Bodies.Remove(body.Handle);
            body.IsCreated = false;
            SetComponent(ev.Entity, body);
        }
    }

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
            var pose = new RigidPose(transform.Position.ToFloat(), transform.Rotation);

            BodyDescription bodyDescription = CreateBodyDescription(ref body, pose, mass, speculativeMargin);

            body.Handle = _physics.Simulation.Bodies.Add(bodyDescription);
            body.IsCreated = true;
        });

        // =========================================================================
        // 2. PHYSICS EXECUTION & SYNC PASS
        // =========================================================================
        if (deltaTime <= 0f) return;

        _physics.Update(deltaTime);

        Core.World.Query(in _physicsUpdateQueryDesc, (Entity entity, ref RigidBodyComponent body, ref TransformComponent transform) =>
        {
            if (!body.IsCreated) return;

            BodyReference bodyRef = _physics.Simulation.Bodies[body.Handle];

            // Skip syncing asleep bodies to avoid unnecessary dirty flags
            if (!bodyRef.Awake && body.MotionKind == RigidBodyMotionKind.Dynamic)
                return;

            transform.Position = bodyRef.Pose.Position.ToDouble();
            transform.Rotation = bodyRef.Pose.Orientation;

            if (!entity.Has<TransformDirtyComponent>())
                AddComponent(entity, new TransformDirtyComponent());
        });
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
        var collidable = new CollidableDescription(shapeIndex, speculativeMargin);
        var activity = BodyDescription.GetDefaultActivity(shape);

        if (motionKind == RigidBodyMotionKind.Kinematic)
            return BodyDescription.CreateKinematic(pose, collidable, activity);

        BodyInertia inertia = shape.ComputeInertia(mass);
        return BodyDescription.CreateDynamic(pose, inertia, collidable, activity);
    }
}