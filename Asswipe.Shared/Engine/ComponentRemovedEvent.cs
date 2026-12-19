namespace Asswipe.Shared.Engine;

public readonly record struct ComponentRemovedEvent(Entity Entity, Type ComponentType);

