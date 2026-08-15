using Asswipe.Engine.Components;
using Silk.NET.Input;

namespace Asswipe.Engine.Systems;

public sealed partial class PlayerMovementSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        world.System<TransformComponent>("PlayerMovementSystem")
            .With<PlayerComponent>()
            .Each((ref TransformComponent transform) =>
            {
                float speed = 5.0f * world.DeltaTime();

                if (Input.IsKeyDown(Key.W)) transform.Position.Z -= speed;
                if (Input.IsKeyDown(Key.S)) transform.Position.Z += speed;
                if (Input.IsKeyDown(Key.A)) transform.Position.X -= speed;
                if (Input.IsKeyDown(Key.D)) transform.Position.X += speed;
                if (Input.IsKeyDown(Key.ControlLeft)) transform.Position.Y -= speed;
                if (Input.IsKeyDown(Key.Space)) transform.Position.Y += speed;
            });
    }
}