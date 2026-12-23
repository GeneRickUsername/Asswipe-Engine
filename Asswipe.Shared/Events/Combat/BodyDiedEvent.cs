namespace Asswipe.Shared.Events.Combat;

/// <summary>Raised on a body when this machine's simulation of it has just killed it (not when the server says it is dead).</summary>
public record struct BodyDiedEvent(string Cause);

/// <summary>Raised on a dead body when this machine has just brought it back to life.</summary>
public record struct BodyRevivedEvent;
