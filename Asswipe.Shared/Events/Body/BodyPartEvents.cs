namespace Asswipe.Shared.Events.Body;

// Raised on the owning body once per affected subtree, after the link changes.
public record struct BodyPartAttachedEvent(Entity Part, Entity Parent);
public record struct BodyPartDetachedEvent(Entity Part, Entity PreviousParent);
