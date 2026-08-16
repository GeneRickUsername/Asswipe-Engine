using Asswipe.Engine.Components;

namespace Asswipe.Engine.Systems;

public sealed partial class TransformObserverSystem : EntitySystem
{
    public override void RegisterSystem(World world)
    {
        // Triggers instantly whenever Set<TransformComponent>() or Modified<TransformComponent>() is called
        world.Observer<TransformComponent>("OnTransformChanged")
            .Event(Ecs.OnSet)
            .Each((Entity entity, ref TransformComponent transform) =>
            {
                // Mark entity as dirty for TransformSystem processing
                entity.Add<TransformDirtyComponent>();
            });
    }
}