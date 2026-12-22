namespace Asswipe.Shared.Events.Hands;

public record struct AttemptPickupEvent(Entity Item, Entity Hand, bool Cancelled = false);
public record struct AttachedPickupResultEvent(Entity Item, Entity Owner, bool Taken);
public record struct ItemPickedUpEvent(Entity Item, Entity Hand);
public record struct ItemReleasedEvent(Entity Item, Entity Hand);
public record struct GripRequirementEvent(int Count);
public record struct ActiveHandChangedEvent(Entity Previous, Entity Current);
public record struct HandRemovedEvent(Entity Hand, Entity Held);
