using Asswipe.Shared.Components.Hands;

namespace Asswipe.Shared.Events.Hands;

/// <summary>Raised on the target at contact, then on the held item if still unhandled.</summary>
public record struct ItemInteractionEvent(Entity Actor, Entity Hand, Entity Tool, Entity Target,
    PickupSource? Source, int X, int Y, bool Handled = false);

public record struct AttemptPickupEvent(Entity Item, Entity Hand, bool Cancelled = false);
public record struct AttachedPickupResultEvent(Entity Item, Entity Owner, bool Taken);
public record struct ItemPickedUpEvent(Entity Item, Entity Hand);
public record struct ItemReleasedEvent(Entity Item, Entity Hand);
public record struct GripRequirementEvent(int Count);
public record struct ActiveHandChangedEvent(Entity Previous, Entity Current);
public record struct HandRemovedEvent(Entity Hand, Entity Held);

/// <summary>Raised on the body taken hold of, then on the holder.</summary>
public record struct HoldTakenEvent(Entity Holder, Entity Hand, Entity Body, Entity Part);
/// <summary>Raised on the body let go of, then on the holder.</summary>
public record struct HoldReleasedEvent(Entity Holder, Entity Hand, Entity Body, Entity Part);
