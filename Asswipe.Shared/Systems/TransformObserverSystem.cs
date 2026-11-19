using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems;

public sealed partial class TransformObserverSystem : EntitySystem
{
    public override void RegisterSystem() { }

    [Event]
    public void OnTransformComponentAdded(ref ComponentAddedEvent ev)
    {
        HandleTransformMutation(ev.Entity, ev.ComponentType);
    }

    [Event]
    public void OnTransformComponentSet(ref ComponentSetEvent ev)
    {
        HandleTransformMutation(ev.Entity, ev.ComponentType);
    }

    private void HandleTransformMutation(Entity entity, Type componentType)
    {
        if (componentType != typeof(TransformComponent) || !entity.Has<TransformComponent>() || !entity.IsAlive())
            return;

        // Mark entity with a TransformDirtyComponent if it isn't already flagged
        if (!entity.Has<TransformDirtyComponent>())
            AddComponent(entity, new TransformDirtyComponent());
    }

    public override void Update(float deltaTime)
    {
        // Routine per-frame logic if needed
    }
}