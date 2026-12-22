namespace Asswipe.Shared.Events.Body;

/// <summary>
/// Raised on a body to ask whether it can act: move, fight, use its hands, handle gear. Whatever stops it (pain,
/// unconsciousness, death) cancels it.
/// </summary>
public record struct CanActEvent(bool Cancelled = false);
