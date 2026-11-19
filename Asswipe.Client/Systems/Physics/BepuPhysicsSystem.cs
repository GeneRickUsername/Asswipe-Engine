using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Pipelines;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Systems.Physics;

public sealed partial class BepuPhysicsSystem : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;

    // Arch: Declarative query descriptions for physics entities
    private readonly QueryDescription _physicsInitQueryDesc = new QueryDescription()
        .WithAll<RigidBodyComponent, TransformComponent>();

    private readonly QueryDescription _physicsUpdateQueryDesc = new QueryDescription()
        .WithAll<RigidBodyComponent, TransformComponent>();

    // Route execution to the Physics phase in your SystemRegistry schedule
    public override ExecutionPhase Phase => ExecutionPhase.Physics;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        // =========================================================================
        // 1. INITIALIZATION PASS (Handles uncreated rigidbodies on load/spawn)
        // =========================================================================
        Core.World.Query(in _physicsInitQueryDesc, (Entity entity, ref RigidBodyComponent body, ref TransformComponent transform) =>
        {
            if (body.IsCreated) return;

            var boxShape = new Box(1f, 1f, 1f);
            var shapeIndex = _physics.Simulation.Shapes.Add(boxShape);

            BodyInertia inertia = boxShape.ComputeInertia(1f);
            float speculativeMargin = 0.05f;
            var collidable = new CollidableDescription(shapeIndex, speculativeMargin);
            var activity = BodyDescription.GetDefaultActivity(boxShape);

            var bodyDescription = BodyDescription.CreateDynamic(
                new RigidPose(transform.Position.ToFloat(), transform.Rotation),
                inertia,
                collidable,
                activity
            );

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

            transform.Position = bodyRef.Pose.Position.ToDouble();
            transform.Rotation = bodyRef.Pose.Orientation;

            // Flag entity so TransformObserverSystem updates matrices (Arch: Add or set component)
            if (!entity.Has<TransformDirtyComponent>())
                AddComponent(entity, new TransformDirtyComponent());
        });
    }
}