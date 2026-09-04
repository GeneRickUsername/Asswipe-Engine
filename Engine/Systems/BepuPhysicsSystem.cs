using System.Runtime.InteropServices;
using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Graphics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Engine.Systems;

public sealed partial class BepuPhysicsSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {



        // 1. Create Bepu bodies for new entities containing Transform + RigidBody
        world.System<TransformComponent, RigidBodyComponent>("PhysicsInitSystem")
            .Kind(Ecs.OnLoad)
            .Each((Entity entity, ref TransformComponent transform, ref RigidBodyComponent body) =>
            {
                if (body.IsCreated) return;

                if (!world.Has<PhysicsContextComponent>())
                    return;
                ref var ctx = ref world.GetMut<PhysicsContextComponent>();

                // Create a standard unit box collider shape
                var boxShape = new Box(1f, 1f, 1f);
                var shapeIndex = ctx.PhysicsContext.Simulation.Shapes.Add(boxShape);

                BodyInertia inertia = boxShape.ComputeInertia(1f);
                float speculativeMargin = 0.01f;
                var collidable = new CollidableDescription(shapeIndex, speculativeMargin);
                var activity = BodyDescription.GetDefaultActivity(boxShape);

                var bodyDescription = BodyDescription.CreateDynamic(
                    new RigidPose(transform.Position, transform.Rotation),
                    inertia,
                    collidable,
                    activity
                );

                body.Handle = ctx.PhysicsContext.Simulation.Bodies.Add(bodyDescription);
                body.IsCreated = true;
            });

        // 2. Step simulation and sync transforms back to ECS
        world.System<TransformComponent, RigidBodyComponent>("PhysicsUpdateSystem")
            .Kind(Ecs.OnUpdate)
            .Each((Entity entity, ref TransformComponent transform, ref RigidBodyComponent body) =>
            {
                if (!body.IsCreated) return;

                if (!world.Has<PhysicsContextComponent>())
                    return;
                ref var ctx = ref world.GetMut<PhysicsContextComponent>();

                // Retrieve updated pose from Bepu
                BodyReference bodyRef = ctx.PhysicsContext.Simulation.Bodies[body.Handle];

                transform.Position = bodyRef.Pose.Position;
                transform.Rotation = bodyRef.Pose.Orientation;

                // Flag transform as dirty so TransformRecursionSystem updates WorldMatrix
                entity.Add<TransformDirtyComponent>();
            });
    }
}