using Asswipe.Engine.Components;
using Silk.NET.Input;

namespace Asswipe.Engine.Systems;

public class PlayerMovementSystem
{
    public static void Register(World world)
    {
        world.System<TransformComponent, PlayerComponent>("PlayerMovementSystem")
            .Each((ref TransformComponent transform, ref PlayerComponent _) =>
            {
                float speed = 5.0f * world.DeltaTime();

                if (Input.IsKeyDown(Key.W)) transform.Position.Z -= speed;
                if (Input.IsKeyDown(Key.S)) transform.Position.Z += speed;
                if (Input.IsKeyDown(Key.A)) transform.Position.X -= speed;
                if (Input.IsKeyDown(Key.D)) transform.Position.X += speed;
            });
    }
}