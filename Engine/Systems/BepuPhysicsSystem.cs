using System.Numerics;
using Asswipe.Engine.Components;
using Asswipe.Engine.Pipelines;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Engine.Systems;

public sealed partial class BepuPhysicsSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        // 1. Initialization System (OnLoad)
        world.System<TransformComponent, RigidBodyComponent>("PhysicsInitSystem")
            .Kind(Ecs.OnLoad)
            .Iter((Iter it, Span<TransformComponent> transforms, Span<RigidBodyComponent> bodies) =>
            {
                if (!world.Has<PhysicsContextComponent>())
                    return;

                ref var ctx = ref world.GetMut<PhysicsContextComponent>();

                var boxShape = new Box(1f, 1f, 1f);
                var shapeIndex = ctx.PhysicsContext.Simulation.Shapes.Add(boxShape);

                BodyInertia inertia = boxShape.ComputeInertia(1f);
                float speculativeMargin = 0.01f;
                var collidable = new CollidableDescription(shapeIndex, speculativeMargin);
                var activity = BodyDescription.GetDefaultActivity(boxShape);

                for (int i = 0; i < it.Count(); i++)
                {
                    ref var body = ref bodies[i];
                    if (body.IsCreated) continue;

                    ref var transform = ref transforms[i];

                    var bodyDescription = BodyDescription.CreateDynamic(
                        new RigidPose(transform.Position, transform.Rotation),
                        inertia,
                        collidable,
                        activity
                    );

                    body.Handle = ctx.PhysicsContext.Simulation.Bodies.Add(bodyDescription);
                    body.IsCreated = true;
                }
            });

        // 2. Physics Execution System (Iter-based)
        world.System<TransformComponent, RigidBodyComponent>("PhysicsUpdateSystem")
            .Kind<PhysicsPipeline>()
            .Iter((Iter it, Span<TransformComponent> transforms, Span<RigidBodyComponent> bodies) =>
            {
                if (!world.Has<PhysicsContextComponent>())
                    return;

                ref var ctx = ref world.GetMut<PhysicsContextComponent>();
                float deltaTime = world.DeltaTime();

                ctx.PhysicsContext.Update(deltaTime);

                for (int i = 0; i < it.Count(); i++)
                {
                    ref var body = ref bodies[i];
                    if (!body.IsCreated) continue;

                    BodyReference bodyRef = ctx.PhysicsContext.Simulation.Bodies[body.Handle];
                    ref var transform = ref transforms[i];

                    transform.Position = bodyRef.Pose.Position;
                    transform.Rotation = bodyRef.Pose.Orientation;

                    it.Entity(i).Add<TransformDirtyComponent>();
                }
            });
    }
}