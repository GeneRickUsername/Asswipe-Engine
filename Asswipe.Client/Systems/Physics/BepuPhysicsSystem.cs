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

    public override void RegisterSystem()
    {
        // 1. Initialization System (OnLoad)
        World.System<RigidBodyComponent, TransformComponent>("PhysicsInitSystem")
            .Kind(Ecs.OnLoad)
            .Iter((Iter it, Field<RigidBodyComponent> bodies, Field<TransformComponent> transforms) =>
            {
                var boxShape = new Box(1f, 1f, 1f);
                var shapeIndex = _physics.Simulation.Shapes.Add(boxShape);

                BodyInertia inertia = boxShape.ComputeInertia(1f);
                float speculativeMargin = 0.05f;
                var collidable = new CollidableDescription(shapeIndex, speculativeMargin);
                var activity = BodyDescription.GetDefaultActivity(boxShape);

                for (int i = 0; i < it.Count(); i++)
                {
                    ref var body = ref bodies[i];
                    if (body.IsCreated) continue;

                    ref var transform = ref transforms[i];

                    var bodyDescription = BodyDescription.CreateDynamic(
                        new RigidPose(transform.Position.ToFloat(), transform.Rotation),
                        inertia,
                        collidable,
                        activity
                    );

                    body.Handle = _physics.Simulation.Bodies.Add(bodyDescription);
                    body.IsCreated = true;
                }
            });

        // 2. Physics Execution System (Iter-based)
        World.System<RigidBodyComponent, TransformComponent>("PhysicsUpdateSystem")
            .Kind<PhysicsPipeline>()
            .Iter((Iter it, Field<RigidBodyComponent> bodies, Field<TransformComponent> transforms) =>
            {
                float deltaTime = World.DeltaTime();

                _physics.Update(deltaTime);

                for (int i = 0; i < it.Count(); i++)
                {
                    ref var body = ref bodies[i];
                    if (!body.IsCreated) continue;

                    BodyReference bodyRef = _physics.Simulation.Bodies[body.Handle];
                    ref var transform = ref transforms[i];

                    transform.Position = bodyRef.Pose.Position.ToDouble();
                    transform.Rotation = bodyRef.Pose.Orientation;

                    it.Entity(i).Add<TransformDirtyComponent>();
                }
            });
    }
}
