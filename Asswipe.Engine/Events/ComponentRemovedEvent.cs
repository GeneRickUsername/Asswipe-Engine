using Arch.Core;

namespace Asswipe.Engine.Events;

public struct ComponentRemovedEvent<T> where T : struct
{
    public Entity Entity;
    public T Component;

    public ComponentRemovedEvent(Entity entity, T component)
    {
        Entity = entity;
        Component = component;
    }
}