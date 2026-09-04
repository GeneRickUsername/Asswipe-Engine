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
            .Kind<PhysicsPipeline>()
            .Each((Entity entity, ref TransformComponent transform, ref RigidBodyComponent body) =>
            {
                if (!body.IsCreated) return;

                if (!world.Has<PhysicsContextComponent>())
                    return;
                ref var ctx = ref world.GetMut<PhysicsContextComponent>();

                // Retrieve updated pose from Bepu
                BodyReference bodyRef = ctx.PhysicsContext.Simulation.Bodies[body.Handle];


                bodyRef.Awake = true;

                // --- Gravitational Attraction ---
                Vector3 origin = Vector3.Zero;
                Vector3 position = bodyRef.Pose.Position;
                Vector3 directionToOrigin = origin - position;
                float distance = directionToOrigin.Length();

                if (distance > 0.001f)
                {
                    Vector3 normalizedDir = directionToOrigin / distance;

                    // Standard gravity magnitude (adjust strength factor as needed)
                    float attractionStrength = 9.81f * 0.0001f;
                    float deltaTime = world.DeltaTime();

                    // Apply acceleration directly to linear velocity: v = v + a * dt
                    ref Vector3 linearVelocity = ref bodyRef.Velocity.Linear;
                    linearVelocity += normalizedDir * attractionStrength * deltaTime;
                }

                ctx.PhysicsContext.Update(world.DeltaTime());
                LogInfo($"1: {transform.Position}");
                transform.Position = bodyRef.Pose.Position;
                LogInfo($"2: {transform.Position}");
                transform.Rotation = bodyRef.Pose.Orientation;
                entity.Add<TransformDirtyComponent>();
            });
    }
}