using Asswipe.Engine.Components;
using Silk.NET.Input;

namespace Asswipe.Engine.Systems;

public sealed partial class PlayerMovementSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        world.System<TransformComponent>("PlayerMovementSystem")
            .With<PlayerComponent>()
            .Each((Entity entity, ref TransformComponent transform) =>
            {
                float speed = 5.0f * world.DeltaTime();
                bool moved = false;

                if (Input.IsKeyDown(Key.W)) { transform.Position.Z -= speed; moved = true; }
                if (Input.IsKeyDown(Key.S)) { transform.Position.Z += speed; moved = true; }
                if (Input.IsKeyDown(Key.A)) { transform.Position.X -= speed; moved = true; }
                if (Input.IsKeyDown(Key.D)) { transform.Position.X += speed; moved = true; }
                if (Input.IsKeyDown(Key.ControlLeft)) { transform.Position.Y -= speed; moved = true; }
                if (Input.IsKeyDown(Key.Space)) { transform.Position.Y += speed; moved = true; }

                if (moved)
                    entity.Modified<TransformComponent>();
            });
    }
}