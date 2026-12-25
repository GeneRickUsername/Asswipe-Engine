namespace Asswipe.Shared.Events.Hands;

/// <summary>Raised on a gun when the hand lets go of one of its working parts, <paramref name="At"/> metres from home.</summary>
public record struct WeaponPartReleasedEvent(Entity Actor, Entity Gun, int Part, float At);
