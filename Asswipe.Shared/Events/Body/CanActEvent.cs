namespace Asswipe.Shared.Events.Body;

/// <summary>
/// Raised on a body to ask whether it can act: fight, use its hands, handle gear. Whatever stops it (pain,
/// unconsciousness, death) cancels it. Walking is not acting: legs keep a body in pain up.
/// </summary>
public record struct CanActEvent(bool Cancelled = false);
