using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;

namespace Asswipe.Systems;

public sealed partial class TransformObserverSystem : EntitySystem
{
    public override void RegisterSystem()
    {
        // Triggers instantly whenever Set<TransformComponent>() or Modified<TransformComponent>() is called
        World.Observer<TransformComponent>("OnTransformChanged")
            .Event(Ecs.OnAdd)
            .Event(Ecs.OnSet)
            .Each((entity, ref transform) =>
            {
                entity.Add<TransformDirtyComponent>();
            });
    }
}
