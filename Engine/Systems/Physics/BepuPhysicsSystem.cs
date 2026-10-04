using Asswipe.Engine.Components;
using Asswipe.Engine.Extensions;
using Asswipe.Engine.Pipelines;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Engine.Systems.Physics;

public sealed partial class BepuPhysicsSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        // 1. Initialization System (OnLoad)
        world.System<RigidBodyComponent, TransformComponent>("PhysicsInitSystem")
            .Kind(Ecs.OnLoad)
            .Iter((Iter it, Span<RigidBodyComponent> bodies, Span<TransformComponent> transforms) =>
            {
                var boxShape = new Box(1f, 1f, 1f);
                var shapeIndex = core.PhysicsContext.Simulation.Shapes.Add(boxShape);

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

                    body.Handle = core.PhysicsContext.Simulation.Bodies.Add(bodyDescription);
                    body.IsCreated = true;
                }
            });

        // 2. Physics Execution System (Iter-based)
        world.System<RigidBodyComponent, TransformComponent>("PhysicsUpdateSystem")
            .Kind<PhysicsPipeline>()
            .Iter((Iter it, Span<RigidBodyComponent> bodies, Span<TransformComponent> transforms) =>
            {
                float deltaTime = world.DeltaTime();

                core.PhysicsContext.Update(deltaTime);

                for (int i = 0; i < it.Count(); i++)
                {
                    ref var body = ref bodies[i];
                    if (!body.IsCreated) continue;

                    BodyReference bodyRef = core.PhysicsContext.Simulation.Bodies[body.Handle];
                    ref var transform = ref transforms[i];

                    transform.Position = bodyRef.Pose.Position.ToDouble();
                    transform.Rotation = bodyRef.Pose.Orientation;

                    it.Entity(i).Add<TransformDirtyComponent>();
                }
            });
    }
}