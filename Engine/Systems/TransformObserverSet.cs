using Asswipe.Engine.Components;

namespace Asswipe.Engine.Systems;

public sealed partial class TransformObserverSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        // Triggers instantly whenever Set<TransformComponent>() or Modified<TransformComponent>() is called
        world.Observer<TransformComponent>("OnTransformChanged")
            .Event(Ecs.OnAdd)
            .Event(Ecs.OnSet)
            .Each((Entity entity, ref TransformComponent transform) =>
            {
                entity.Add<TransformDirtyComponent>();
            });
    }
}